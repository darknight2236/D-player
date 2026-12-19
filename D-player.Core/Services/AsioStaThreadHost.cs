using System.Runtime.InteropServices;
using NAudio.Wave;
using NAudio.Wave.Asio;

namespace DPlayer.Services;

internal interface IAsioBackend
{
    IReadOnlyList<string> GetDriverNames();
    IAsioSession OpenSession(string driverName);
}

internal interface IAsioSession : IDisposable
{
    string DriverName { get; }
    int OutputChannelCount { get; }
    AsioDeviceState State { get; }
    bool IsSampleRateSupported(int sampleRate);
    void ShowControlPanel();
    void InitPlayback(IWaveProvider source, int[] outputChannels, bool autoStopOnEndOfStream);
    void Start();
    void Stop();
    void Reinitialize();
    event EventHandler<StoppedEventArgs>? Stopped;
    event EventHandler? DriverResetRequest;
}

internal sealed class NAudioAsioBackend : IAsioBackend
{
    public IReadOnlyList<string> GetDriverNames() => AsioDevice.GetDriverNames();
    public IAsioSession OpenSession(string driverName) => new NAudioAsioSession(AsioDevice.Open(driverName));

    private sealed class NAudioAsioSession(AsioDevice device) : IAsioSession
    {
        public string DriverName => device.DriverName;
        public int OutputChannelCount => device.Capabilities.NbOutputChannels;
        public AsioDeviceState State => device.State;
        public event EventHandler<StoppedEventArgs>? Stopped { add => device.Stopped += value; remove => device.Stopped -= value; }
        public event EventHandler? DriverResetRequest { add => device.DriverResetRequest += value; remove => device.DriverResetRequest -= value; }
        public bool IsSampleRateSupported(int sampleRate) => device.IsSampleRateSupported(sampleRate);
        public void ShowControlPanel() => device.ShowControlPanel();
        public void Start() => device.Start();
        public void Stop() => device.Stop();
        public void Reinitialize() => device.Reinitialize();
        public void Dispose() => device.Dispose();
        public void InitPlayback(IWaveProvider source, int[] outputChannels, bool autoStopOnEndOfStream) =>
            device.InitPlayback(new AsioPlaybackOptions
            {
                Source = source,
                OutputChannels = outputChannels,
                AutoStopOnEndOfStream = autoStopOnEndOfStream
            });
    }
}

/// <summary>
/// 惰性常驻后台 STA 线程与纯 Win32 <c>HWND_MESSAGE</c> 消息泵宿主（100% WPF-free）。
/// 仅在首次执行 ASIO 打开、播放或控制面板操作时启动单条后台 STA 线程，串行托管 COM 生命周期。
/// </summary>
internal sealed class AsioStaThreadHost : IDisposable
{
    private const uint WmInvoke = 0x8001; // WM_APP + 1
    private static readonly IntPtr HwndMessage = new(-3);
    private static long s_classSequence;

    private readonly record struct WorkItem(Action Execute, Action? Cancel);

    private readonly IAsioBackend _backend;
    private readonly Lock _startLock = new();
    private readonly Lock _queueLock = new();
    private readonly Queue<WorkItem> _queue = new();
    private readonly List<IAsioSession> _deferredDisposals = new();

    private Thread? _thread;
    private int _staThreadId;
    private IntPtr _hwnd;
    private WndProcDelegate? _wndProc;
    private volatile bool _isThreadStarted;
    private bool _pumpExited;
    private int _disposed;

    // 以下字段仅在 STA 线程上读写
    private IAsioSession? _activeSession;
    private IAsioSession? _idlePanelSession;
    private IAsioSession? _panelSessionOnStack;
    private int _controlPanelDepth;
    private bool _shutdownRequested;

    public AsioStaThreadHost() : this(new NAudioAsioBackend()) { }

    internal AsioStaThreadHost(IAsioBackend backend) =>
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));

    internal bool IsThreadStarted => _isThreadStarted;

    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public IReadOnlyList<string> GetDriverNames() => _backend.GetDriverNames();

    public void Invoke(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        EnsureStarted();
        if (Environment.CurrentManagedThreadId == _staThreadId) { action(); return; }
        InvokeAsync(action).GetAwaiter().GetResult();
    }

    public T Invoke<T>(Func<T> func)
    {
        ArgumentNullException.ThrowIfNull(func);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        EnsureStarted();
        if (Environment.CurrentManagedThreadId == _staThreadId) return func();

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        EnqueueAndWake(
            () =>
            {
                try { tcs.TrySetResult(func()); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            },
            () => tcs.TrySetException(new ObjectDisposedException(nameof(AsioStaThreadHost))));
        return tcs.Task.GetAwaiter().GetResult();
    }

    public Task InvokeAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        EnsureStarted();
        if (Environment.CurrentManagedThreadId == _staThreadId) { action(); return Task.CompletedTask; }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EnqueueAndWake(
            () =>
            {
                try { action(); tcs.TrySetResult(); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            },
            () => tcs.TrySetException(new ObjectDisposedException(nameof(AsioStaThreadHost))));
        return tcs.Task;
    }

    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (Volatile.Read(ref _disposed) != 0) return;
        EnsureStarted();
        EnqueueAndWake(action, cancel: null);
    }

    internal IAsioSession OpenPlaybackSessionOnSta(string driverName)
    {
        if (_idlePanelSession is { } idle)
        {
            _idlePanelSession = null;
            DisposeOrDeferOnSta(idle);
        }

        var session = _backend.OpenSession(driverName);
        _activeSession = session;
        return session;
    }

    internal void ReleasePlaybackSessionOnSta(IAsioSession session)
    {
        if (ReferenceEquals(_activeSession, session)) _activeSession = null;
        DisposeOrDeferOnSta(session);
    }

    public Task OpenControlPanelAsync(string driverName)
    {
        if (string.IsNullOrWhiteSpace(driverName))
            return Task.FromException(new AudioOutputUnavailableException(null, "尚未选择有效的 ASIO 驱动，无法打开控制面板。"));

        var trimmed = driverName.Trim();
        return InvokeAsync(() => OpenControlPanelOnSta(trimmed));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Thread? thread;
        lock (_startLock) { thread = _thread; }
        if (thread is null) return;

        EnqueueShutdown(() =>
        {
            _shutdownRequested = true;
            if (_idlePanelSession is { } idle)
            {
                _idlePanelSession = null;
                DisposeOrDeferOnSta(idle);
            }

            if (_controlPanelDepth == 0)
                FinishShutdownOnSta();
        });

        if (Environment.CurrentManagedThreadId != _staThreadId)
            thread.Join(TimeSpan.FromSeconds(2));
    }

    private void FinishShutdownOnSta()
    {
        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        PostQuitMessage(0);
    }

    private void OpenControlPanelOnSta(string driverName)
    {
        IAsioSession target;
        bool isFreshIdle = false;
        try
        {
            if (_activeSession is not null &&
                string.Equals(_activeSession.DriverName, driverName, StringComparison.OrdinalIgnoreCase))
            {
                target = _activeSession;
            }
            else if (_idlePanelSession is not null &&
                     string.Equals(_idlePanelSession.DriverName, driverName, StringComparison.OrdinalIgnoreCase))
            {
                target = _idlePanelSession;
            }
            else
            {
                if (_idlePanelSession is { } oldIdle) { _idlePanelSession = null; DisposeOrDeferOnSta(oldIdle); }
                target = _backend.OpenSession(driverName);
                _idlePanelSession = target;
                isFreshIdle = true;
            }
        }
        catch (Exception ex) when (ex is not AudioOutputUnavailableException)
        {
            throw new AudioOutputUnavailableException(
                driverName, $"无法打开 ASIO 驱动「{driverName}」的控制面板：{FormatPanelError(ex)}", ex);
        }

        var prevOnStack = _panelSessionOnStack;
        _panelSessionOnStack = target;
        _controlPanelDepth++;
        try
        {
            target.ShowControlPanel();
        }
        catch (Exception ex) when (ex is not AudioOutputUnavailableException)
        {
            if (isFreshIdle && ReferenceEquals(_idlePanelSession, target))
            {
                _idlePanelSession = null;
                _deferredDisposals.Add(target);
            }

            throw new AudioOutputUnavailableException(
                driverName, $"无法打开 ASIO 驱动「{driverName}」的控制面板：{FormatPanelError(ex)}", ex);
        }
        finally
        {
            _controlPanelDepth--;
            _panelSessionOnStack = prevOnStack;
            if (_controlPanelDepth == 0)
            {
                if (_deferredDisposals.Count > 0)
                {
                    var snapshot = _deferredDisposals.ToArray();
                    _deferredDisposals.Clear();
                    foreach (var session in snapshot) SafeDispose(session);
                }

                if (_shutdownRequested)
                    FinishShutdownOnSta();
            }
        }
    }

    private void DisposeOrDeferOnSta(IAsioSession session)
    {
        if (_controlPanelDepth > 0 && ReferenceEquals(_panelSessionOnStack, session))
        {
            SafeStop(session);
            if (!_deferredDisposals.Contains(session)) _deferredDisposals.Add(session);
            return;
        }

        SafeDispose(session);
    }

    private void EnsureStarted()
    {
        if (_isThreadStarted) return;
        lock (_startLock)
        {
            if (_isThreadStarted) return;
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            using var ready = new ManualResetEventSlim(false);
            Exception? startupError = null;
            var thread = new Thread(() => RunStaPump(ready, ex => startupError = ex))
            {
                Name = "DPlayer.AsioSta",
                IsBackground = true
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
            if (startupError is not null)
                throw new InvalidOperationException("无法启动 ASIO STA 消息泵线程。", startupError);
            _thread = thread;
            _isThreadStarted = true;
        }
    }

    private void RunStaPump(ManualResetEventSlim ready, Action<Exception> setStartupError)
    {
        string className = $"DPlayerAsioSta_{Interlocked.Increment(ref s_classSequence)}";
        IntPtr hInstance = GetModuleHandleW(null);
        ushort atom = 0;
        try
        {
            _staThreadId = Environment.CurrentManagedThreadId;
            _wndProc = WndProc;
            var wc = new WndClassExW
            {
                CbSize = (uint)Marshal.SizeOf<WndClassExW>(),
                LpfnWndProc = _wndProc,
                HInstance = hInstance,
                LpszClassName = className
            };
            atom = RegisterClassExW(ref wc);
            if (atom == 0)
                throw new InvalidOperationException($"RegisterClassExW 失败 ({Marshal.GetLastWin32Error()})。");

            _hwnd = CreateWindowExW(
                0, className, string.Empty, 0, 0, 0, 0, 0,
                HwndMessage, IntPtr.Zero, hInstance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
                throw new InvalidOperationException($"CreateWindowExW 失败 ({Marshal.GetLastWin32Error()})。");

            SynchronizationContext.SetSynchronizationContext(new AsioStaSynchronizationContext(this));
            ready.Set();
            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessageW(ref msg); }
        }
        catch (Exception ex)
        {
            if (!ready.IsSet) { setStartupError(ex); ready.Set(); }
        }
        finally
        {
            WorkItem[] leftover;
            lock (_queueLock)
            {
                _pumpExited = true;
                leftover = _queue.ToArray();
                _queue.Clear();
            }

            foreach (var item in leftover)
            {
                try { item.Cancel?.Invoke(); }
                catch { }
            }

            if (_hwnd != IntPtr.Zero) { DestroyWindow(_hwnd); _hwnd = IntPtr.Zero; }
            if (atom != 0) UnregisterClassW(className, hInstance);
        }
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, UIntPtr wParam, IntPtr lParam)
    {
        if (msg == WmInvoke)
        {
            while (TryDequeue(out var work))
            {
                try { work.Execute(); }
                catch { /* 单项回调未捕获异常不击穿 STA 消息泵 */ }
            }

            return IntPtr.Zero;
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private bool TryDequeue(out WorkItem item)
    {
        lock (_queueLock)
        {
            if (_queue.Count > 0)
            {
                item = _queue.Dequeue();
                return true;
            }
        }

        item = default;
        return false;
    }

    private void EnqueueAndWake(Action action, Action? cancel)
    {
        IntPtr hwnd;
        lock (_queueLock)
        {
            if (_pumpExited || Volatile.Read(ref _disposed) != 0)
            {
                hwnd = IntPtr.Zero;
                goto Rejected;
            }

            _queue.Enqueue(new WorkItem(action, cancel));
            hwnd = _hwnd;
        }

        if (hwnd != IntPtr.Zero) PostMessageW(hwnd, WmInvoke, UIntPtr.Zero, IntPtr.Zero);
        return;

    Rejected:
        cancel?.Invoke();
    }

    private void EnqueueShutdown(Action shutdownAction)
    {
        IntPtr hwnd;
        lock (_queueLock)
        {
            if (_pumpExited) return;
            _queue.Enqueue(new WorkItem(shutdownAction, null));
            hwnd = _hwnd;
        }

        if (hwnd != IntPtr.Zero) PostMessageW(hwnd, WmInvoke, UIntPtr.Zero, IntPtr.Zero);
    }

    internal static AsioError? TryGetAsioError(Exception ex) =>
        ex.Data["ASIOError"] is AsioError code ? code : null;

    internal static bool IsHardwareDisconnectedError(Exception ex)
    {
        if (TryGetAsioError(ex) is AsioError.ASE_NotPresent or AsioError.ASE_NoClock or AsioError.ASE_NoMemory)
            return true;

        var msg = ex.Message;
        return msg.Contains("ASE_NotPresent", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("not present", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("not connected", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("no device is connected", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("no device connected", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("disconnected", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatPanelError(Exception ex) =>
        IsHardwareDisconnectedError(ex)
            ? "对应硬件未连接或未开启电源，请检查 USB 连接与解码器电源。"
            : string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;

    private static void SafeStop(IAsioSession session) { try { session.Stop(); } catch { } }
    private static void SafeDispose(IAsioSession session) { try { session.Dispose(); } catch { } }

    private sealed class AsioStaSynchronizationContext(AsioStaThreadHost host) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => host.Post(() => d(state));
        public override void Send(SendOrPostCallback d, object? state) => host.Invoke(() => d(state));
        public override SynchronizationContext CreateCopy() => new AsioStaSynchronizationContext(host);
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, UIntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassExW
    {
        public uint CbSize, Style;
        public WndProcDelegate LpfnWndProc;
        public int CbClsExtra, CbWndExtra;
        public IntPtr HInstance, HIcon, HCursor, HbrBackground;
        public string? LpszMenuName;
        public string LpszClassName;
        public IntPtr HIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMsg
    {
        public IntPtr Hwnd;
        public uint Message;
        public UIntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int PtX, PtY;
        public uint LPrivate;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WndClassExW lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint uMsg, UIntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, UIntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMessageW(out NativeMsg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref NativeMsg lpMsg);
    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref NativeMsg lpMsg);
}
