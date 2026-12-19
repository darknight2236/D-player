using System.Runtime.InteropServices;
using DPlayer.Services;
using NAudio.Wave;
using NAudio.Wave.Asio;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class AsioStaThreadHostTests
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMsg
    {
        public IntPtr Hwnd;
        public uint Message;
        public UIntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int PtX;
        public int PtY;
        public uint LPrivate;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMessageW(out NativeMsg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref NativeMsg lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref NativeMsg lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostThreadMessageW(uint idThread, uint msg, UIntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private sealed class FakeAsioBackend : IAsioBackend
    {
        public IReadOnlyList<string> Drivers { get; set; } = new[] { "Gustard USB Audio Device", "Realtek ASIO" };
        public int OpenCount { get; private set; }
        public Func<string, IAsioSession>? SessionFactory { get; set; }
        public List<FakeAsioSession> CreatedSessions { get; } = new();

        public IReadOnlyList<string> GetDriverNames() => Drivers;

        public IAsioSession OpenSession(string driverName)
        {
            OpenCount++;
            if (SessionFactory is not null)
            {
                var custom = SessionFactory(driverName);
                if (custom is FakeAsioSession fakeCustom)
                    CreatedSessions.Add(fakeCustom);
                return custom;
            }

            var session = new FakeAsioSession(driverName);
            CreatedSessions.Add(session);
            return session;
        }
    }

    private sealed class FakeAsioSession : IAsioSession
    {
        public FakeAsioSession(string driverName)
        {
            DriverName = driverName;
        }

        public string DriverName { get; }
        public int OutputChannelCount { get; set; } = 2;
        public AsioDeviceState State { get; private set; } = AsioDeviceState.Unconfigured;
        public int ShowControlPanelCount { get; private set; }
        public int StopCount { get; private set; }
        public int DisposeCount { get; private set; }
        public Action<FakeAsioSession>? OnShowControlPanel { get; set; }

        public event EventHandler<StoppedEventArgs>? Stopped;
        public event EventHandler? DriverResetRequest;

        public bool IsSampleRateSupported(int sampleRate) => true;

        public void ShowControlPanel()
        {
            ShowControlPanelCount++;
            OnShowControlPanel?.Invoke(this);
        }

        public void InitPlayback(IWaveProvider source, int[] outputChannels, bool autoStopOnEndOfStream)
        {
            State = AsioDeviceState.Configured;
        }

        public void Start()
        {
            State = AsioDeviceState.Running;
        }

        public void Stop()
        {
            StopCount++;
            State = AsioDeviceState.Stopped;
            Stopped?.Invoke(this, new StoppedEventArgs());
        }

        public void Reinitialize()
        {
            State = AsioDeviceState.Configured;
        }

        public void RaiseReset() => DriverResetRequest?.Invoke(this, EventArgs.Empty);

        public void Dispose()
        {
            DisposeCount++;
            State = AsioDeviceState.Disposed;
        }
    }

    [Fact]
    public void Constructor_AndGetDriverNames_DoNotStartStaThread()
    {
        var backend = new FakeAsioBackend();
        using var host = new AsioStaThreadHost(backend);

        Assert.False(host.IsThreadStarted);
        var names = host.GetDriverNames();
        Assert.Equal(2, names.Count);
        Assert.False(host.IsThreadStarted);
    }

    [Fact]
    public async Task Invoke_LazilyStartsBackgroundStaThread_WithCustomSynchronizationContext_AndAllowsReentrantCalls()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = new AsioStaThreadHost(new FakeAsioBackend());
        Assert.False(host.IsThreadStarted);

        int outerThreadId = 0;
        int nestedInvokeThreadId = 0;
        int nestedAsyncThreadId = 0;
        bool isBackground = false;
        ApartmentState apartment = ApartmentState.Unknown;
        SynchronizationContext? capturedContext = null;

        host.Invoke(() =>
        {
            outerThreadId = Environment.CurrentManagedThreadId;
            isBackground = Thread.CurrentThread.IsBackground;
            apartment = Thread.CurrentThread.GetApartmentState();
            capturedContext = SynchronizationContext.Current;

            nestedInvokeThreadId = host.Invoke(() => Environment.CurrentManagedThreadId);
            var nestedTask = host.InvokeAsync(() => nestedAsyncThreadId = Environment.CurrentManagedThreadId);
            Assert.True(nestedTask.IsCompletedSuccessfully);
        });

        await host.InvokeAsync(() => { }).WaitAsync(ct);

        Assert.True(host.IsThreadStarted);
        Assert.True(isBackground);
        Assert.Equal(ApartmentState.STA, apartment);
        Assert.NotNull(capturedContext);
        Assert.Equal(outerThreadId, nestedInvokeThreadId);
        Assert.Equal(outerThreadId, nestedAsyncThreadId);
        Assert.NotEqual(Environment.CurrentManagedThreadId, outerThreadId);
    }

    [Fact]
    public async Task OpenControlPanelAsync_WhenMatchingPlaybackSessionActive_ReusesActiveSessionWithoutSecondOpen()
    {
        var ct = TestContext.Current.CancellationToken;
        var backend = new FakeAsioBackend();
        using var host = new AsioStaThreadHost(backend);

        var active = host.Invoke(() => host.OpenPlaybackSessionOnSta("Gustard USB Audio Device"));
        var fakeActive = Assert.IsType<FakeAsioSession>(active);

        await host.OpenControlPanelAsync("gustard usb audio device").WaitAsync(ct);

        Assert.Equal(1, backend.OpenCount);
        Assert.Equal(1, fakeActive.ShowControlPanelCount);
        Assert.Equal(0, fakeActive.DisposeCount);

        host.Invoke(() => host.ReleasePlaybackSessionOnSta(active));
        Assert.Equal(1, fakeActive.DisposeCount);
    }

    [Fact]
    public async Task OpenControlPanelAsync_WhenIdle_RetainsSessionForModelessPanel_AndDisposesBeforeNextPlaybackOrDifferentDriverOrHostDispose()
    {
        var ct = TestContext.Current.CancellationToken;
        var backend = new FakeAsioBackend();
        using var host = new AsioStaThreadHost(backend);

        await host.OpenControlPanelAsync("Gustard USB Audio Device").WaitAsync(ct);
        var gustardIdle = Assert.Single(backend.CreatedSessions);
        Assert.Equal(1, backend.OpenCount);
        Assert.Equal(1, gustardIdle.ShowControlPanelCount);
        Assert.Equal(0, gustardIdle.DisposeCount);

        // 再次打开同驱动面板：复用空闲会话
        await host.OpenControlPanelAsync("gustard usb audio device").WaitAsync(ct);
        Assert.Equal(1, backend.OpenCount);
        Assert.Equal(2, gustardIdle.ShowControlPanelCount);
        Assert.Equal(0, gustardIdle.DisposeCount);

        // 切换打开另一驱动面板：先释放 Gustard 空闲会话
        await host.OpenControlPanelAsync("Realtek ASIO").WaitAsync(ct);
        Assert.Equal(2, backend.OpenCount);
        Assert.Equal(1, gustardIdle.DisposeCount);
        var realtekIdle = backend.CreatedSessions[1];
        Assert.Equal(1, realtekIdle.ShowControlPanelCount);
        Assert.Equal(0, realtekIdle.DisposeCount);

        // 开始新的播放会话：先释放 Realtek 空闲会话
        var playbackSession = host.Invoke(() => host.OpenPlaybackSessionOnSta("Gustard USB Audio Device"));
        Assert.Equal(1, realtekIdle.DisposeCount);
        host.Invoke(() => host.ReleasePlaybackSessionOnSta(playbackSession));

        // 再次打开空闲面板，确认 host.Dispose() 幂等清理干净
        await host.OpenControlPanelAsync("Gustard USB Audio Device").WaitAsync(ct);
        var finalIdle = backend.CreatedSessions[^1];
        Assert.Equal(0, finalIdle.DisposeCount);

        host.Dispose();
        host.Dispose();
        Assert.Equal(1, finalIdle.DisposeCount);
    }

    [Fact]
    public async Task ModalControlPanelLoop_PumpsNestedMessagesAndDefersSessionDisposeUntilControlPanelUnwinds()
    {
        var ct = TestContext.Current.CancellationToken;
        var enteredModal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nestedPostExecuted = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var exitModal = false;
        SynchronizationContext? staContext = null;
        int staThreadId = 0;

        var backend = new FakeAsioBackend
        {
            SessionFactory = name => new FakeAsioSession(name)
            {
                OnShowControlPanel = _ =>
                {
                    staContext = SynchronizationContext.Current;
                    staThreadId = Environment.CurrentManagedThreadId;
                    enteredModal.TrySetResult();

                    // 模拟真实 Win32 模态控制面板内层消息循环
                    while (!Volatile.Read(ref exitModal))
                    {
                        int ret = GetMessageW(out var msg, IntPtr.Zero, 0, 0);
                        if (ret <= 0)
                            break;
                        TranslateMessage(ref msg);
                        DispatchMessageW(ref msg);
                    }
                }
            }
        };

        using var host = new AsioStaThreadHost(backend);
        var session = Assert.IsType<FakeAsioSession>(
            host.Invoke(() => host.OpenPlaybackSessionOnSta("Gustard USB Audio Device")));

        var panelTask = host.OpenControlPanelAsync("Gustard USB Audio Device");
        await enteredModal.Task.WaitAsync(ct);
        Assert.NotNull(staContext);

        // 模态循环位于 STA 调用栈期间，通过 SynchronizationContext.Post 投递工作必须立刻被 HWND_MESSAGE 泵送执行
        staContext!.Post(_ => nestedPostExecuted.TrySetResult(Environment.CurrentManagedThreadId), null);
        int executedThreadId = await nestedPostExecuted.Task.WaitAsync(ct);
        Assert.Equal(staThreadId, executedThreadId);

        // 模态控制面板未退出时并发释放会话：先同步 Stop，延迟 Dispose
        host.Invoke(() => host.ReleasePlaybackSessionOnSta(session));
        Assert.Equal(1, session.StopCount);
        Assert.Equal(0, session.DisposeCount);

        // 退出模态消息循环并唤醒 GetMessageW，ShowControlPanel 出栈瞬间排空延迟 Dispose
        Volatile.Write(ref exitModal, true);
        host.Post(() => { });
        await panelTask.WaitAsync(ct);

        Assert.Equal(1, session.DisposeCount);
    }

    [Fact]
    public async Task OpenControlPanelAsync_WhenBackendThrows_TranslatesToChineseAudioOutputUnavailableException()
    {
        var ct = TestContext.Current.CancellationToken;

        // 1) OpenSession 抛带 ASE_NotPresent 的异常与 COMException
        var notPresentBackend = new FakeAsioBackend
        {
            SessionFactory = _ =>
            {
                var err = new Exception("ASE_NotPresent");
                err.Data["ASIOError"] = AsioError.ASE_NotPresent;
                throw err;
            }
        };
        using (var host = new AsioStaThreadHost(notPresentBackend))
        {
            var ex = await Assert.ThrowsAsync<AudioOutputUnavailableException>(
                () => host.OpenControlPanelAsync("Topping USB Audio Device").WaitAsync(ct));
            Assert.Contains("Topping USB Audio Device", ex.Message);
            Assert.Contains("未连接", ex.Message);
        }

        var openFailBackend = new FakeAsioBackend
        {
            SessionFactory = _ => throw new COMException("Driver init failed")
        };
        using (var host = new AsioStaThreadHost(openFailBackend))
        {
            var ex = await Assert.ThrowsAsync<AudioOutputUnavailableException>(
                () => host.OpenControlPanelAsync("Topping USB Audio Device").WaitAsync(ct));
            Assert.Contains("Topping USB Audio Device", ex.Message);
        }

        // 2) ShowControlPanel 抛 ArgumentException：翻译为中文异常且清理新建的空闲会话
        var panelFailBackend = new FakeAsioBackend
        {
            SessionFactory = name => new FakeAsioSession(name)
            {
                OnShowControlPanel = _ => throw new ArgumentException("Panel unavailable")
            }
        };
        using (var host = new AsioStaThreadHost(panelFailBackend))
        {
            var ex = await Assert.ThrowsAsync<AudioOutputUnavailableException>(
                () => host.OpenControlPanelAsync("Gustard USB Audio Device").WaitAsync(ct));
            Assert.Contains("Gustard USB Audio Device", ex.Message);
            var created = Assert.Single(panelFailBackend.CreatedSessions);
            Assert.Equal(1, created.DisposeCount);
        }

        // 3) 实机 Thesycon 驱动无 ASIOError 键的 "No device is connected to the PC." 须翻译为明确硬件未连接提示
        var thesyconBackend = new FakeAsioBackend
        {
            SessionFactory = _ => throw new InvalidOperationException("No device is connected to the PC.")
        };
        using (var host = new AsioStaThreadHost(thesyconBackend))
        {
            var ex = await Assert.ThrowsAsync<AudioOutputUnavailableException>(
                () => host.OpenControlPanelAsync("Topping USB Audio Device").WaitAsync(ct));
            Assert.Contains("Topping USB Audio Device", ex.Message);
            Assert.Contains("未连接或未开启电源", ex.Message);
            Assert.DoesNotContain("No device is connected", ex.Message);
        }
    }

    [Fact]
    public async Task Dispose_DuringModalControlPanelLoop_DefersIdleSessionDisposeUntilPanelUnwinds_AndRejectsNewInvokes()
    {
        var ct = TestContext.Current.CancellationToken;
        var enteredModal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exitModal = false;
        uint nativeStaTid = 0;

        var backend = new FakeAsioBackend
        {
            SessionFactory = name => new FakeAsioSession(name)
            {
                OnShowControlPanel = _ =>
                {
                    nativeStaTid = GetCurrentThreadId();
                    enteredModal.TrySetResult();
                    while (!Volatile.Read(ref exitModal))
                    {
                        int ret = GetMessageW(out var msg, IntPtr.Zero, 0, 0);
                        if (ret <= 0)
                            break;
                        TranslateMessage(ref msg);
                        DispatchMessageW(ref msg);
                    }
                }
            }
        };

        var host = new AsioStaThreadHost(backend);
        var panelTask = host.OpenControlPanelAsync("Gustard USB Audio Device");
        await enteredModal.Task.WaitAsync(ct);

        var idleSession = Assert.Single(backend.CreatedSessions);

        // 模态面板仍在栈上时外部并发调用 Dispose()：
        // 1) 在面板退出前不得提前 Dispose 栈上的空闲会话；
        // 2) 后续 InvokeAsync 立即抛 ObjectDisposedException，绝不挂死。
        var disposeTask = Task.Run(() => host.Dispose(), ct);
        Assert.True(SpinWait.SpinUntil(() => host.IsDisposed, TimeSpan.FromSeconds(2)));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => host.InvokeAsync(() => { }).WaitAsync(ct));

        // 唤醒内层模态循环处理 Dispose 投递的收尾消息
        PostThreadMessageW(nativeStaTid, 0x0000, UIntPtr.Zero, IntPtr.Zero);
        // 给内层泵一次迭代机会后再检验未提前释放
        var probeDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Task.Run(() =>
        {
            // 用 150ms 窗口确认若存在提前 Dispose 缺陷会在此暴露；正常实现须延后到面板退出
            Thread.Sleep(150);
            probeDone.TrySetResult();
        }, ct);
        await probeDone.Task.WaitAsync(ct);
        Assert.Equal(0, idleSession.DisposeCount);

        // 退出模态循环后，空闲会话确定性释放且 Dispose 完成
        Volatile.Write(ref exitModal, true);
        PostThreadMessageW(nativeStaTid, 0x0000, UIntPtr.Zero, IntPtr.Zero);

        await panelTask.WaitAsync(ct);
        await disposeTask.WaitAsync(ct);
        Assert.Equal(1, idleSession.DisposeCount);
    }
}
