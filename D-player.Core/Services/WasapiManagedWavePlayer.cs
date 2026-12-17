using System.Runtime.InteropServices;
using DPlayer.Models;
using NAudio.Wave;

namespace DPlayer.Services;

/// <summary>
/// WASAPI 播放输出统一托管包装器：
/// 1) 负责托管可选 <see cref="IDisposable"/>（<c>MMDevice</c>）COM 句柄随播放器同步释放；
/// 2) 独占模式下在 <see cref="Init"/> 内串联高位深格式协商、软件静音门控与三档同步周期回退；
/// 3) 独占模式下 <see cref="Pause"/> 走软件静音门控持续喂送全零帧（保外置 DAC 时钟且零 DMA 残音）；
/// 4) 将底层 WASAPI HRESULT / 格式异常精准翻译为携带设备名与原因的中文 <see cref="AudioOutputUnavailableException"/>。
/// </summary>
internal sealed class WasapiManagedWavePlayer : IWavePlayer
{
    private const int AudclntEDeviceInvalidated = unchecked((int)0x88890004);
    private const int AudclntEUnsupportedFormat = unchecked((int)0x88890008);
    private const int AudclntEDeviceInUse = unchecked((int)0x8889000A);
    private const int AudclntEExclusiveModeNotAllowed = unchecked((int)0x8889000E);
    private const int AudclntEEventHandleNotExpected = unchecked((int)0x88890011);
    private const int AudclntEBufferSizeError = unchecked((int)0x88890016);
    private const int AudclntEInvalidDevicePeriod = unchecked((int)0x88890020);

    private static readonly ExclusiveSyncStrategy[] ExclusiveStrategies =
    {
        ExclusiveSyncStrategy.EventPreferred,
        ExclusiveSyncStrategy.EventDevicePeriod,
        ExclusiveSyncStrategy.PollingFallback,
    };

    private IWavePlayer? _inner;
    private readonly IDisposable? _deviceHandle;
    private readonly string? _deviceId;
    private readonly string _displayName;
    private readonly AudioOutputMode _mode;
    private readonly IWasapiOutputBackend _backend;

    private ExclusiveSilenceGateWaveProvider? _silenceGate;
    private volatile bool _isExclusiveGatedPause;
    private EventHandler<StoppedEventArgs>? _externalStopped;
    private bool _innerSubscribed;
    private int _disposed;

    public WasapiManagedWavePlayer(
        IWavePlayer inner,
        IDisposable? deviceHandle,
        string? deviceId,
        string displayName,
        AudioOutputMode mode,
        IWasapiOutputBackend backend)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _deviceHandle = deviceHandle;
        _deviceId = deviceId;
        _displayName = string.IsNullOrWhiteSpace(displayName) ? "所选输出设备" : displayName.Trim();
        _mode = AudioOutputModes.Normalize(mode);
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));

        // 独占模式预挂底层停止监听，确保即使上层尚未订阅，底层故障停止也能立即复位静音门控态；
        // 共享模式按需随外部订阅挂/摘，完整保留既有共享包装器事件订阅语义。
        if (_mode == AudioOutputMode.WasapiExclusive)
        {
            AttachInnerSubscription();
        }
    }

    public PlaybackState PlaybackState
    {
        get
        {
            var inner = _inner;
            if (inner is null)
            {
                return PlaybackState.Stopped;
            }

            if (_isExclusiveGatedPause && inner.PlaybackState == PlaybackState.Playing)
            {
                return PlaybackState.Paused;
            }

            return inner.PlaybackState;
        }
    }

    public float Volume
    {
        get => _inner?.Volume ?? 0f;
        set
        {
            if (_inner is not null)
            {
                _inner.Volume = value;
            }
        }
    }

    public WaveFormat OutputWaveFormat => _inner!.OutputWaveFormat;

    public event EventHandler<StoppedEventArgs>? PlaybackStopped
    {
        add
        {
            if (value is null)
            {
                return;
            }

            bool wasEmpty = _externalStopped is null;
            _externalStopped += value;
            if (wasEmpty && _mode == AudioOutputMode.WasapiShared)
            {
                AttachInnerSubscription();
            }
        }
        remove
        {
            if (value is null)
            {
                return;
            }

            _externalStopped -= value;
            if (_externalStopped is null && _mode == AudioOutputMode.WasapiShared)
            {
                DetachInnerSubscription();
            }
        }
    }

    public void Init(IWaveProvider waveProvider)
    {
        ArgumentNullException.ThrowIfNull(waveProvider);

        if (_mode == AudioOutputMode.WasapiShared)
        {
            try
            {
                _inner!.Init(waveProvider);
            }
            catch (Exception ex) when (IsTranslatableInitException(ex))
            {
                throw new AudioOutputUnavailableException(
                    _deviceId,
                    FormatInitFailureMessage(ex, waveProvider),
                    ex);
            }

            return;
        }

        InitExclusiveWithFallback(waveProvider);
    }

    public void Play()
    {
        _isExclusiveGatedPause = false;
        if (_silenceGate is not null)
        {
            _silenceGate.IsPaused = false;
            _silenceGate.ResetEndOfStream();
        }

        _inner!.Play();
    }

    public void Pause()
    {
        var inner = _inner!;
        if (_mode == AudioOutputMode.WasapiExclusive && _silenceGate is not null)
        {
            if (inner.PlaybackState == PlaybackState.Playing)
            {
                _silenceGate.IsPaused = true;
                _isExclusiveGatedPause = true;
            }

            return;
        }

        inner.Pause();
    }

    public void Stop()
    {
        _isExclusiveGatedPause = false;
        try
        {
            _inner!.Stop();
        }
        finally
        {
            if (_silenceGate is not null)
            {
                _silenceGate.IsPaused = false;
                _silenceGate.ResetEndOfStream();
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _isExclusiveGatedPause = false;

        try
        {
            var inner = _inner;
            if (inner is not null)
            {
                DetachInnerSubscription();
                inner.Dispose();
                _inner = null;
            }
        }
        finally
        {
            if (_silenceGate is not null)
            {
                _silenceGate.IsPaused = false;
            }

            _deviceHandle?.Dispose();
        }
    }

    private void InitExclusiveWithFallback(IWaveProvider waveProvider)
    {
        _isExclusiveGatedPause = false;
        _silenceGate = null;

        for (int i = 0; i < ExclusiveStrategies.Length; i++)
        {
            try
            {
                if (i > 0)
                {
                    ReplaceInnerForStrategy(ExclusiveStrategies[i]);
                }

                var currentInner = _inner!;
                var negotiated = ExclusiveWaveFormatNegotiator.Negotiate(
                    waveProvider,
                    fmt => _backend.IsFormatSupported(currentInner, fmt));
                var gated = new ExclusiveSilenceGateWaveProvider(negotiated);

                currentInner.Init(gated);
                _silenceGate = gated;
                return;
            }
            catch (COMException ex) when (
                IsSyncPeriodFallbackCandidate(ex.HResult) &&
                _deviceHandle is not null &&
                i + 1 < ExclusiveStrategies.Length)
            {
                // 当前同步周期/缓冲策略被驱动拒绝，继续释放旧内层并尝试下一档独占策略
            }
            catch (Exception ex) when (IsTranslatableInitException(ex))
            {
                throw new AudioOutputUnavailableException(
                    _deviceId,
                    FormatInitFailureMessage(ex, waveProvider),
                    ex);
            }
        }
    }

    private void ReplaceInnerForStrategy(ExclusiveSyncStrategy nextStrategy)
    {
        var previous = _inner;
        if (previous is not null)
        {
            DetachInnerSubscription();
            _inner = null;
            DisposeQuietly(previous);
        }

        _inner = _backend.CreateDeviceOutput(_deviceHandle!, AudioOutputMode.WasapiExclusive, nextStrategy);
        AttachInnerSubscription();
    }

    private void AttachInnerSubscription()
    {
        if (_inner is null || _innerSubscribed)
        {
            return;
        }

        _inner.PlaybackStopped += OnInnerPlaybackStopped;
        _innerSubscribed = true;
    }

    private void DetachInnerSubscription()
    {
        if (_inner is null || !_innerSubscribed)
        {
            return;
        }

        _inner.PlaybackStopped -= OnInnerPlaybackStopped;
        _innerSubscribed = false;
    }

    private void OnInnerPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        bool reachedEof = _silenceGate?.ReachedEndOfStream == true;
        _isExclusiveGatedPause = false;
        if (_silenceGate is not null)
        {
            _silenceGate.IsPaused = false;
            _silenceGate.ResetEndOfStream();
        }

        // NAudio.Wasapi 3.3.0 的 WasapiPlayer.FillBuffer 在 Exclusive + EventSync 模式读到曲尾 0 字节时
        // 调用 ReleaseBuffer(0, Silent)，会触发 AUDCLNT_E_BUFFER_SIZE_ERROR (0x88890016)。
        // 仅当上游解码源确实已到达 EOF 时将其归一化为正常曲尾停止，绝不掩盖曲中错误或真实设备拔出 (0x88890004)。
        if (_mode == AudioOutputMode.WasapiExclusive &&
            reachedEof &&
            e.Exception is COMException { HResult: AudclntEBufferSizeError })
        {
            _externalStopped?.Invoke(this, new StoppedEventArgs());
            return;
        }

        _externalStopped?.Invoke(this, e);
    }

    private static bool IsSyncPeriodFallbackCandidate(int hResult) =>
        hResult is AudclntEInvalidDevicePeriod
            or AudclntEBufferSizeError
            or AudclntEEventHandleNotExpected;

    private static bool IsTranslatableInitException(Exception ex) =>
        ex is COMException
            or NotSupportedException
            or ArgumentException
            or (InvalidOperationException and not AudioOutputUnavailableException);

    private string FormatInitFailureMessage(Exception ex, IWaveProvider? waveProvider)
    {
        if (_mode != AudioOutputMode.WasapiExclusive)
        {
            return $"输出设备「{_displayName}」无法打开或已断开连接。\n请检查设备电源或在底部播放栏切换其他输出设备。";
        }

        if (ex is COMException comEx)
        {
            return comEx.HResult switch
            {
                AudclntEDeviceInUse =>
                    $"输出设备「{_displayName}」正被其他程序占用，无法开启 WASAPI 独占模式。\n请关闭正在发声的其他程序，或在底部播放栏切回 WASAPI 共享模式。",
                AudclntEExclusiveModeNotAllowed =>
                    $"输出设备「{_displayName}」未允许独占控制。\n请在 Windows 声音设置中勾选“允许应用程序独占控制该设备”，或在底部播放栏切回 WASAPI 共享模式。",
                AudclntEUnsupportedFormat =>
                    FormatUnsupportedSpecMessage(waveProvider),
                AudclntEDeviceInvalidated =>
                    $"输出设备「{_displayName}」已断开连接或不可用。\n请检查设备电源或在底部播放栏切换其他输出设备。",
                _ =>
                    $"无法在输出设备「{_displayName}」上开启 WASAPI 独占模式。\n请检查设备连接与驱动状态，或在底部播放栏切回 WASAPI 共享模式。",
            };
        }

        if (ex is NotSupportedException or ArgumentException)
        {
            return FormatUnsupportedSpecMessage(waveProvider);
        }

        return $"无法在输出设备「{_displayName}」上开启 WASAPI 独占模式。\n请检查设备连接与驱动状态，或在底部播放栏切回 WASAPI 共享模式。";
    }

    private string FormatUnsupportedSpecMessage(IWaveProvider? waveProvider)
    {
        int sr = waveProvider?.WaveFormat?.SampleRate ?? 0;
        int ch = waveProvider?.WaveFormat?.Channels ?? 0;

        if (sr > 0 && ch > 2)
        {
            return $"输出设备「{_displayName}」在 WASAPI 独占模式下不支持当前曲目的音频规格（{sr:N0} Hz / {ch} 声道）。\n请切换其他输出设备，或在底部播放栏切回 WASAPI 共享模式。";
        }

        if (sr > 0 && ch <= 2)
        {
            return $"输出设备「{_displayName}」在 WASAPI 独占模式下不支持当前曲目的采样率（{sr:N0} Hz）。\n请切换其他输出设备，或在底部播放栏切回 WASAPI 共享模式。";
        }

        return $"输出设备「{_displayName}」在 WASAPI 独占模式下不支持当前曲目的音频格式。\n请切换其他输出设备，或在底部播放栏切回 WASAPI 共享模式。";
    }

    private static void DisposeQuietly(IDisposable? resource)
    {
        if (resource is null)
        {
            return;
        }

        try
        {
            resource.Dispose();
        }
        catch
        {
            // 回退清理阶段忽略旧内层的释放异常，避免覆盖真实初始化异常
        }
    }
}
