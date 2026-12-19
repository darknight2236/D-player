using NAudio.Wave;
using NAudio.Wave.Asio;
using NAudio.Wave.SampleProviders;

namespace DPlayer.Services;

/// <summary>
/// ASIO 音频输出托管 <see cref="IWavePlayer"/>：
/// 1) 全部 COM/驱动生命周期经 <see cref="AsioStaThreadHost"/> 串行封送至专属 STA 线程；
/// 2) 聚焦双声道 Hi-Fi DAC 原生采样率 PCM 直通（2ch→[0,1]、1ch 镜像→[0,1] 或 [0]、&gt;2ch 明确拒绝）；
/// 3) <see cref="Pause"/> 走软件静音门控持续喂送全零帧（锁死 DAC 时钟、零咔哒声、瞬时恢复）；
/// 4) 固定 <c>autoStopOnEndOfStream: false</c>，由内部 <see cref="AsioStreamWaveProvider"/> 在真实 EOF 或上游异常时
///    清零缓冲并原子单次投递至 STA 线程串行停机，彻底阻断 MTA 线程池停流竞态；
/// 5) 响应 <c>DriverResetRequest</c> 自动执行 <c>Stop → Reinitialize → Start</c> 热恢复。
/// </summary>
internal sealed class AsioManagedWavePlayer : IWavePlayer
{
    private readonly string _driverName;
    private readonly AsioStaThreadHost _host;

    private IAsioSession? _session;
    private ExclusiveSilenceGateWaveProvider? _silenceGate;
    private AsioStreamWaveProvider? _streamProvider;
    private WaveFormat _outputWaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);
    private volatile PlaybackState _playbackState = PlaybackState.Stopped;
    private volatile bool _isGatedPause;
    private bool _isResetting;
    private bool _suppressUnderlyingStopped;
    private float _volume = 1.0f;
    private int _disposed;

    public AsioManagedWavePlayer(string driverName, AsioStaThreadHost host)
    {
        if (string.IsNullOrWhiteSpace(driverName))
            throw new ArgumentException("ASIO driver name cannot be empty.", nameof(driverName));

        _driverName = driverName.Trim();
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    public PlaybackState PlaybackState =>
        Volatile.Read(ref _disposed) != 0 ? PlaybackState.Stopped :
        _isGatedPause ? PlaybackState.Paused : _playbackState;

    public float Volume
    {
        get => _volume;
        set => _volume = Math.Clamp(value, 0f, 1f);
    }

    public WaveFormat OutputWaveFormat => _outputWaveFormat;

    public event EventHandler<StoppedEventArgs>? PlaybackStopped;

    public void Init(IWaveProvider waveProvider)
    {
        ArgumentNullException.ThrowIfNull(waveProvider);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        _host.Invoke(() => InitOnSta(waveProvider));
    }

    public void Play()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        _host.Invoke(() =>
        {
            var session = _session ?? throw new InvalidOperationException("ASIO 播放器尚未初始化。");
            _isGatedPause = false;
            if (_silenceGate is not null)
            {
                _silenceGate.IsPaused = false;
                _silenceGate.ResetEndOfStream();
            }

            _streamProvider?.ResetStopSignal();
            try
            {
                if (session.State != AsioDeviceState.Running)
                    session.Start();

                _playbackState = PlaybackState.Playing;
            }
            catch (Exception ex)
            {
                _playbackState = PlaybackState.Stopped;
                throw TranslateAsioException(_driverName, ex, _outputWaveFormat.SampleRate);
            }
        });
    }

    public void Pause()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        _host.Invoke(() =>
        {
            if (_session is { State: AsioDeviceState.Running } && !_isResetting && _silenceGate is not null)
            {
                _silenceGate.IsPaused = true;
                _isGatedPause = true;
                _playbackState = PlaybackState.Paused;
            }
        });
    }

    public void Stop()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        _host.Invoke(() =>
        {
            var session = _session;
            bool wasActive = _playbackState != PlaybackState.Stopped || session is { State: AsioDeviceState.Running };
            _isGatedPause = false;
            _playbackState = PlaybackState.Stopped;

            if (session is not null)
            {
                _suppressUnderlyingStopped = true;
                try
                {
                    if (session.State == AsioDeviceState.Running)
                        session.Stop();
                }
                catch
                {
                    // 显式停机阶段的底层异常不阻断清理
                }
                finally
                {
                    _suppressUnderlyingStopped = false;
                }
            }

            if (_silenceGate is not null)
            {
                _silenceGate.IsPaused = false;
                _silenceGate.ResetEndOfStream();
            }

            _streamProvider?.ResetStopSignal();
            if (wasActive)
                PlaybackStopped?.Invoke(this, new StoppedEventArgs());
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _isGatedPause = false;
        _playbackState = PlaybackState.Stopped;

        try
        {
            _host.Invoke(() =>
            {
                var session = _session;
                _session = null;
                if (session is not null)
                {
                    session.Stopped -= OnSessionStopped;
                    session.DriverResetRequest -= OnDriverResetRequest;
                    _host.ReleasePlaybackSessionOnSta(session);
                }

                if (_silenceGate is not null)
                    _silenceGate.IsPaused = false;
            });
        }
        catch (ObjectDisposedException)
        {
            // 宿主已先一步随容器释放时，忽略重复清理
        }
    }

    private void InitOnSta(IWaveProvider waveProvider)
    {
        if (_session is not null)
            throw new InvalidOperationException("ASIO 播放器已初始化，无法重复 Init。");

        IAsioSession? session = null;
        int sampleRate = waveProvider.WaveFormat.SampleRate;
        int channels = waveProvider.WaveFormat.Channels;

        try
        {
            session = _host.OpenPlaybackSessionOnSta(_driverName);

            // 1) 硬件就绪/通道数检查优先于采样率检查（避免断电 USB DAC 误报不支持采样率）
            if (session.OutputChannelCount <= 0)
            {
                throw new AudioOutputUnavailableException(
                    _driverName,
                    $"ASIO 驱动「{_driverName}」对应的音频设备未连接或未开启电源，请检查 USB 连接与解码器电源后重试。");
            }

            // 2) 双声道聚焦与声道适配
            (IWaveProvider adapted, int[] outputChannels) = AdaptChannels(waveProvider, session.OutputChannelCount, sampleRate, channels);

            // 3) 原生采样率直通校验（不做软件重采样）
            if (!session.IsSampleRateSupported(sampleRate))
            {
                throw new AudioOutputUnavailableException(
                    _driverName,
                    $"ASIO 驱动「{_driverName}」不支持当前曲目的采样率（{sampleRate:N0} Hz），请检查解码器连接或切换输出模式。");
            }

            var silenceGate = new ExclusiveSilenceGateWaveProvider(adapted);
            var streamProvider = new AsioStreamWaveProvider(silenceGate, OnStreamStopFromAudioCallback);

            session.Stopped += OnSessionStopped;
            session.DriverResetRequest += OnDriverResetRequest;
            session.InitPlayback(streamProvider, outputChannels, autoStopOnEndOfStream: false);

            _session = session;
            _silenceGate = silenceGate;
            _streamProvider = streamProvider;
            _outputWaveFormat = adapted.WaveFormat;
            _isGatedPause = false;
            _playbackState = PlaybackState.Stopped;
            session = null;
        }
        catch (Exception ex)
        {
            if (session is not null)
            {
                session.Stopped -= OnSessionStopped;
                session.DriverResetRequest -= OnDriverResetRequest;
                _host.ReleasePlaybackSessionOnSta(session);
            }

            throw TranslateAsioException(_driverName, ex, sampleRate);
        }
    }

    private (IWaveProvider Adapted, int[] OutputChannels) AdaptChannels(
        IWaveProvider waveProvider, int driverOutputChannels, int sampleRate, int sourceChannels)
    {
        if (sourceChannels == 2)
        {
            if (driverOutputChannels < 2)
            {
                throw new AudioOutputUnavailableException(
                    _driverName,
                    $"ASIO 驱动「{_driverName}」仅提供 {driverOutputChannels} 个输出通道，不支持立体声双声道输出。");
            }

            return (waveProvider, [0, 1]);
        }

        if (sourceChannels == 1)
        {
            if (driverOutputChannels >= 2)
            {
                var stereo = new MonoToStereoSampleProvider(waveProvider.ToSampleProvider()).ToWaveProvider();
                return (stereo, [0, 1]);
            }

            return (waveProvider, [0]);
        }

        throw new AudioOutputUnavailableException(
            _driverName,
            $"ASIO 模式仅支持单声道或立体声双声道输出，当前曲目为 {sampleRate:N0} Hz / {sourceChannels} 声道，请切换至 WASAPI 共享模式播放。");
    }

    private void OnStreamStopFromAudioCallback(Exception? fault)
    {
        var sessionSnapshot = _session;
        _host.Post(() => HandleStreamStopOnSta(sessionSnapshot, fault));
    }

    private void HandleStreamStopOnSta(IAsioSession? session, Exception? fault)
    {
        if (Volatile.Read(ref _disposed) != 0 || _isResetting || session is null || !ReferenceEquals(_session, session))
            return;

        _isGatedPause = false;
        if (_silenceGate is not null)
            _silenceGate.IsPaused = false;
        _playbackState = PlaybackState.Stopped;

        _suppressUnderlyingStopped = true;
        try
        {
            if (session.State == AsioDeviceState.Running)
                session.Stop();
        }
        catch (Exception stopEx)
        {
            fault ??= stopEx;
        }
        finally
        {
            _suppressUnderlyingStopped = false;
        }

        var translated = fault is null ? null : TranslateAsioException(_driverName, fault, _outputWaveFormat.SampleRate);
        PlaybackStopped?.Invoke(this, new StoppedEventArgs(translated));
    }

    private void OnSessionStopped(object? sender, StoppedEventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0 || _isResetting || _suppressUnderlyingStopped)
            return;

        _isGatedPause = false;
        if (_silenceGate is not null)
            _silenceGate.IsPaused = false;
        _playbackState = PlaybackState.Stopped;

        var translated = e.Exception is null ? null : TranslateAsioException(_driverName, e.Exception, _outputWaveFormat.SampleRate);
        PlaybackStopped?.Invoke(this, new StoppedEventArgs(translated));
    }

    private void OnDriverResetRequest(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0 || _session is not { } session)
            return;

        _isResetting = true;
        bool wasRunning = session.State == AsioDeviceState.Running;
        bool wasPaused = _isGatedPause;

        try
        {
            if (wasRunning)
                session.Stop();

            session.Reinitialize();

            if (_silenceGate is not null)
                _silenceGate.IsPaused = wasPaused;

            if (wasRunning)
            {
                session.Start();
                _playbackState = wasPaused ? PlaybackState.Paused : PlaybackState.Playing;
            }
        }
        catch (Exception ex)
        {
            _isGatedPause = false;
            _playbackState = PlaybackState.Stopped;
            _isResetting = false;
            PlaybackStopped?.Invoke(this, new StoppedEventArgs(TranslateAsioException(_driverName, ex, _outputWaveFormat.SampleRate)));
            return;
        }
        finally
        {
            _isResetting = false;
        }
    }

    internal static AudioOutputUnavailableException TranslateAsioException(string driverName, Exception ex, int? sampleRate = null)
    {
        if (ex is AudioOutputUnavailableException existing)
            return existing;

        var asioError = AsioStaThreadHost.TryGetAsioError(ex);
        if (asioError is AsioError.ASE_NotPresent or AsioError.ASE_NoClock or AsioError.ASE_NoMemory ||
            ex.Message.Contains("ASE_NotPresent", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("not present", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("not connected", StringComparison.OrdinalIgnoreCase))
        {
            return new AudioOutputUnavailableException(
                driverName,
                $"ASIO 驱动「{driverName}」对应的音频设备未连接或未开启电源，请检查 USB 连接与解码器电源后重试。",
                ex);
        }

        if (ex is NotSupportedException ||
            (ex is ArgumentException &&
             (ex.Message.Contains("Buffer Type", StringComparison.OrdinalIgnoreCase) ||
              ex.Message.Contains("AsioSampleType", StringComparison.OrdinalIgnoreCase) ||
              ex.Message.Contains("sample type", StringComparison.OrdinalIgnoreCase) ||
              ex.Message.Contains("not yet supported", StringComparison.OrdinalIgnoreCase))))
        {
            return new AudioOutputUnavailableException(
                driverName,
                $"暂不支持 ASIO 驱动「{driverName}」的原生采样编码格式，请尝试切换至 WASAPI 独占或共享模式。",
                ex);
        }

        if (ex is ArgumentException &&
            (ex.Message.Contains("not installed", StringComparison.OrdinalIgnoreCase) ||
             ex.Message.Contains("driver", StringComparison.OrdinalIgnoreCase)))
        {
            return new AudioOutputUnavailableException(
                driverName,
                $"ASIO 驱动「{driverName}」未安装或已被卸载，请重新安装驱动或在底部输出菜单切换其他输出设备。",
                ex);
        }

        string rateSuffix = sampleRate is > 0 ? $"（{sampleRate.Value:N0} Hz）" : string.Empty;
        string detail = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
        return new AudioOutputUnavailableException(
            driverName,
            $"ASIO 驱动「{driverName}」{rateSuffix}无法打开、已断开连接或正被其他程序占用：{detail}",
            ex);
    }

    private sealed class AsioStreamWaveProvider(
        ExclusiveSilenceGateWaveProvider source,
        Action<Exception?> onStop) : IWaveProvider
    {
        private int _stopSignaled;

        public WaveFormat WaveFormat => source.WaveFormat;

        public void ResetStopSignal() => Interlocked.Exchange(ref _stopSignaled, 0);

        public int Read(Span<byte> buffer)
        {
            if (buffer.Length == 0)
                return 0;

            try
            {
                int read = source.Read(buffer);
                if (read > 0)
                    return read;
            }
            catch (Exception ex)
            {
                buffer.Clear();
                SignalStopOnce(ex);
                return buffer.Length;
            }

            buffer.Clear();
            SignalStopOnce(null);
            return buffer.Length;
        }

        private void SignalStopOnce(Exception? fault)
        {
            if (Interlocked.CompareExchange(ref _stopSignaled, 1, 0) == 0)
                onStop(fault);
        }
    }
}
