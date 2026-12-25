using Microsoft.Extensions.DependencyInjection;
using NAudio.Wave;
using DPlayer.Models;

namespace DPlayer.Services;

/// <summary>
/// 基于 NAudio 的播放服务实现。
///
/// 播放链路：MediaFoundationAudioSource(MediaFoundationReader) → EqualizerSampleProvider → SampleAggregator → VolumeSampleProvider → WasapiPlayer(Shared)
///   - MediaFoundationReader（经 MediaFoundationAudioSource 适配）：调用 Windows Media Foundation 原生解码 MP3/WMA/FLAC/AAC/WAV
///   - EqualizerSampleProvider：10 段图形均衡器（Phase 14），置于 SampleAggregator 之前 → 频谱反映 EQ 后信号
///   - SampleAggregator     ：透明截取 PCM 数据执行 FFT 频谱分析（Phase 13）
///   - VolumeSampleProvider ：在样本层做线性音量缩放
///   - WasapiPlayer         ：共享模式 + 事件同步输出，100ms 缓冲（低延迟与稳定性的折中）
///
/// 线程模型（Phase 30）：整条播放链封装为 <see cref="PlaybackChain"/> 快照，_current 指向当前链；
/// 装载（打开解码器、初始化输出）、拆除旧链都在 _chainGate 之外完成，闸门内只交换引用与配置快照。
/// 装载期间传输命令看到 _current == null，按"无链"语义立即 no-op，不再阻塞 UI 线程。
/// 构造时捕获 UI 线程 SynchronizationContext，所有事件通过 _syncContext.Post 派发，VM 可直接绑定属性。
/// </summary>
public sealed partial class NAudioPlaybackService : IPlaybackService
{
    private readonly SynchronizationContext _syncContext;
    private readonly IAudioSourceFactory _sourceFactory;
    private readonly IAudioOutputFactory _outputFactory;
    private readonly IReplayGainService? _replayGainService;
    private readonly PlaybackChainFactory _chainFactory;
    private readonly PlaybackReplayGainBridge _replayGainBridge;

    /// <summary>
    /// 链发布闸门：只保护 _current 引用与随链配置快照的交接，持锁时间是几次字段读写。
    /// 打开解码器 / 初始化输出 / 拆除旧链等重量级操作**不得**在锁内执行——否则 UI 线程的
    /// Play/Pause/Stop/Seek/Unload 会被设备初始化阻塞（Phase 30 之前的实测行为：装载中按
    /// Play 会卡住 UI 线程直到 Init 返回）。装载由独立的 _loadGate 串行化。
    ///
    /// 纪律：持锁期间不得 await；不得阻塞等待 UI 线程（事件一律 Post 异步派发）；
    /// 播放线程回调 OnPlaybackStopped **不能**取此锁——持锁方可能正阻塞在输出类的
    /// Stop()/Dispose() 上等待播放线程退出（3.1.0 文档只把 Dispose 标为 blocking），取锁即死锁。
    /// 因此 OnPlaybackStopped 只用 Volatile.Read 判定链代际。
    /// </summary>
    private readonly object _chainGate = new();

    /// <summary>
    /// 装载闸门：串行化 LoadAsync，保证同一时刻只有一次装载在构建/安装链。
    /// 与 _chainGate 分离的原因：装载可能阻塞数百毫秒（打开 reader、Init 输出），
    /// 而传输命令与 Unload 必须保持即时返回；两者共用一把锁会把"装载中"变成"UI 冻结"。
    /// </summary>
    private readonly SemaphoreSlim _loadGate = new(1, 1);

    /// <summary>当前播放链；null 表示无链（未装载、装载中、卸载后或已释放）。</summary>
    private PlaybackChain? _current;

    /// <summary>装载取消代际：Unload/Dispose 递增；装载完成时若代际已变，则丢弃新链不安装。</summary>
    private long _loadCancelVersion;

    /// <summary>播放会话代际：每次 Play 递增，轮询循环发现代际变化即退出，避免旧循环叠加。</summary>
    private long _playSession;

    /// <summary>播放意图代际：Play/Pause/Stop/LoadAsync/SwitchOutputAsync/Unload/Dispose 变更，用于取消在途补挂。</summary>
    private long _playIntentVersion;

    /// <summary>最近一次后台补挂任务，供确定性单测无延时等待完成。</summary>
    private Task _pendingAttachTask = Task.CompletedTask;

    private volatile bool _disposed;
    private volatile PlayState _state = PlayState.Stopped;
    private float _volume = 0.8f;

    // Phase 13: 频谱配置（建链快照 + 当前链 Enabled 实时下发）
    private SpectrumConfig _spectrumConfig = new();

    // Phase 14: 均衡器配置（建链快照 + 当前链无锁 Update 实时下发）
    private EqualizerConfig _equalizerConfig = new();

    /// <summary>「自然播完」判定容差：播放头距 TotalTime 在此范围内视为正常播完，区别于用户 Stop。</summary>
    private static readonly TimeSpan NaturalEndTolerance = TimeSpan.FromMilliseconds(200);

    private const string DeviceDisconnectedMessage =
        "当前音频输出设备已断开连接，播放已暂停。\n请检查设备电源或在底部播放栏切换其他输出设备。";

    internal Task PendingAttachTask => Volatile.Read(ref _pendingAttachTask);
    internal Task PendingReplayGainRefreshTask => _replayGainBridge.PendingRefreshTask;

    public PlayState State => _state;
    public Track? CurrentTrack => Volatile.Read(ref _current)?.Gapless.ActiveTrack;
    public TimeSpan Duration => Volatile.Read(ref _current)?.Gapless.ActiveTrack.Duration ?? TimeSpan.Zero;

    public bool IsOutputUnavailable
    {
        get
        {
            var chain = Volatile.Read(ref _current);
            return chain != null && (chain.Output == null || chain.OutputFaulted);
        }
    }

    public TimeSpan Position
    {
        get
        {
            var chain = Volatile.Read(ref _current);
            return chain == null ? TimeSpan.Zero : TryGetPosition(chain);
        }
    }

    public float Volume
    {
        get => _volume;
        set
        {
            var clamped = Math.Clamp(value, 0f, 1f);
            lock (_chainGate)
            {
                _volume = clamped;
                var chain = _current;
                if (chain != null)
                    chain.Volume.Volume = clamped;
            }
        }
    }

    public event Action<PlayState>? StateChanged;
    public event Action<TimeSpan>? PositionChanged;
    public event Action<TimeSpan>? DurationChanged;
    public event Action<Track?>? TrackChanged;
    public event Action<string>? PlaybackError;
    public event Action<string>? OutputDeviceError;
    public event Action? TrackEnded;

    // Phase 13: 频谱事件和配置
    public event Action<float[]>? SpectrumDataAvailable;

    public SpectrumConfig SpectrumConfig
    {
        get => _spectrumConfig;
        set
        {
            lock (_chainGate)
            {
                _spectrumConfig = value;
                // 运行时只支持 Enabled（FftSize/BarCount 是建链参数，见 Phase 30 设计 §8）
                var chain = _current;
                if (chain != null)
                    chain.Aggregator.Enabled = value.Enabled;
            }
        }
    }

    // Phase 14: 均衡器配置（setter 语义对齐 SpectrumConfig：存字段 + 在链 provider 实时下发）
    public EqualizerConfig EqualizerConfig
    {
        get => _equalizerConfig;
        set
        {
            lock (_chainGate)
            {
                _equalizerConfig = value;
                // EQ 走无锁发布（Phase 30 Task 8）：音频线程在下一个 Read 取走配置
                _current?.Equalizer.Update(value);
            }
        }
    }

    public NAudioPlaybackService()
        : this(
            new MediaFoundationAudioSourceFactory(),
            new WasapiAudioOutputFactory(new WasapiAudioDeviceManager()),
            // App.OnStartup 在 UI 线程解析本服务，因此 Current 一定非空；
            // 容错给一个新 SyncContext，避免单元测试场景 NRE。
            SynchronizationContext.Current ?? new SynchronizationContext())
    {
    }

    [ActivatorUtilitiesConstructor]
    public NAudioPlaybackService(IAudioOutputFactory outputFactory, IReplayGainService? replayGainService = null)
        : this(
            new MediaFoundationAudioSourceFactory(),
            outputFactory,
            SynchronizationContext.Current ?? new SynchronizationContext(),
            replayGainService)
    {
    }

    internal NAudioPlaybackService(
        IAudioSourceFactory sourceFactory,
        IAudioOutputFactory outputFactory,
        SynchronizationContext syncContext,
        IReplayGainService? replayGainService = null)
    {
        _sourceFactory = sourceFactory ?? throw new ArgumentNullException(nameof(sourceFactory));
        _outputFactory = outputFactory ?? throw new ArgumentNullException(nameof(outputFactory));
        _syncContext = syncContext ?? throw new ArgumentNullException(nameof(syncContext));
        _replayGainService = replayGainService;
        _replayGainBridge = new PlaybackReplayGainBridge(
            _replayGainService, _syncContext, () => Volatile.Read(ref _current),
            () => _disposed, UpdateDesiredNextReplayGainContext);
        _chainFactory = new PlaybackChainFactory(
            _sourceFactory, _outputFactory, OnChainGaplessTransitioned,
            (chain, data) => { if (ReferenceEquals(Volatile.Read(ref _current), chain)) RaiseOnUIThread(SpectrumDataAvailable, data); },
            OnPlaybackStopped);
    }

    /// <summary>
    /// 加载一首曲目：先在闸门内摘下旧链，再在线程池上拆除旧链并新建解码器/音量/输出，
    /// 最后回到闸门安装新链（期间若发生 Unload/Dispose 则丢弃新链）。
    /// 装载重活不持 <see cref="_chainGate"/>，因此装载期间的传输命令立即 no-op 而非阻塞。
    /// </summary>
    public async Task LoadAsync(Track track, bool attachOutput = true)
    {
        ArgumentNullException.ThrowIfNull(track);
        if (_disposed) throw new ObjectDisposedException(nameof(NAudioPlaybackService));
        bool preferAlbum = _replayGainService?.ConsumeActivePlaybackContext(track.FilePath) ?? false;

        await _loadGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) throw new ObjectDisposedException(nameof(NAudioPlaybackService));

            PlaybackChain? old;
            long cancelVersion;
            ChainBuildConfig config;

            lock (_chainGate)
            {
                old = _current;
                _current = null;
                _playIntentVersion++;
                ResetDesiredNextTrackLocked();
                if (old != null) old.StopRequested = true; // 拆除同样是我们发起的停止，别让它冒充"自然播完"
                cancelVersion = _loadCancelVersion;
                config = SnapshotBuildConfigLocked();
                SetState(PlayState.Stopped);
            }

            // 旧链拆除与新链构建都在锁外、线程池上：设备 Stop/Dispose 可能阻塞数百毫秒。
            PlaybackChain chain;
            try
            {
                chain = await Task.Run(() =>
                {
                    old?.Dispose();
                    var rgData = ResolveReplayGainData(track.FilePath);
                    return _chainFactory.BuildChain(
                        track,
                        null,
                        attachOutput: attachOutput,
                        allowHeadlessOnOutputUnavailable: true,
                        config,
                        out _,
                        initialReplayGainData: rgData,
                        initialPreferAlbumGain: preferAlbum);
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // 装载期间 Unload/Dispose 已经取消了这次装载（或服务已释放）：
                // 这条错误不属于任何仍在进行的装载，报给 UI 只会让已被清屏/换了新曲的
                // 界面弹出一条过期错误。封送前与 UI 线程上各核对一次代际。
                if (!_disposed && cancelVersion == Volatile.Read(ref _loadCancelVersion))
                {
                    _syncContext.Post(_ =>
                    {
                        if (_disposed || cancelVersion != Volatile.Read(ref _loadCancelVersion)) return;
                        PlaybackError?.Invoke(ex.Message);
                    }, null);
                }
                throw;
            }

            bool install;
            lock (_chainGate)
            {
                // 装载期间 Unload/Dispose 会递增代际：新链已过时，绝不安装。
                install = !_disposed && cancelVersion == _loadCancelVersion;
                if (install)
                {
                    _current = chain;
                    ApplyLiveConfigsLocked(chain);
                }
            }

            if (!install)
            {
                chain.Dispose();
                return;
            }

            // 先归零 Position，再广播新 Duration —— 否则切换到时长更短的曲目时，
            // VM 的旧 Position（如上一首播完的 4:05）会和新 Duration（3:20）短暂并存，
            // 进度条出现"4:05 / 3:20"的越界显示，直到下一帧位置轮询才纠正。
            //
            // 三条事件合成一次封送，并在 UI 线程上重新核对链身份：装完链到 UI 真正执行
            // 之间可能发生 Unload/Dispose，逐个 Post 会在 TrackChanged(null) 之后又报回
            // 旧 Track/Duration（M2）。身份不符即整组丢弃。
            _syncContext.Post(_ =>
            {
                if (!ReferenceEquals(Volatile.Read(ref _current), chain)) return;
                var activeTrack = chain.Gapless.ActiveTrack;
                ReportChainActiveReplayGainState(chain);
                PositionChanged?.Invoke(TimeSpan.Zero);
                DurationChanged?.Invoke(activeTrack.Duration);
                TrackChanged?.Invoke(activeTrack);
            }, null);
        }
        finally
        {
            _loadGate.Release();
        }
    }

    public void Play()
    {
        long session = 0;
        long attachIntent = 0;
        PlaybackChain? chainToAttach = null;
        PlaybackChain? startedChain = null;
        (Track Track, bool PreferAlbumGain, long Version)? pendingReArm = null;

        lock (_chainGate)
        {
            var chain = _current;
            if (_disposed || chain == null) return; // 无链（含装载中/已释放）：按设计立即 no-op

            if (chain.Output != null && !chain.OutputFaulted)
            {
                _playIntentVersion++;
                if (TryStartOutputLocked(chain, out session, out _))
                {
                    startedChain = chain;
                    pendingReArm = ScheduleReArmNextTrackLocked(chain);
                }
                else
                {
                    attachIntent = ++_playIntentVersion;
                    chainToAttach = chain;
                }
            }
            else
            {
                attachIntent = ++_playIntentVersion;
                chainToAttach = chain;
            }
        }

        if (chainToAttach != null)
        {
            Volatile.Write(ref _pendingAttachTask, AttachOutputAndPlayAsync(chainToAttach, attachIntent));
            return;
        }

        if (startedChain != null)
            StartScheduledReArm(startedChain, pendingReArm);

        _ = PollPositionAsync(session); // fire-and-forget：会话代际/无链/非 Playing 时自然退出
    }

    public void Pause()
    {
        lock (_chainGate)
        {
            _playIntentVersion++;
            var chain = _current;
            if (chain == null) return;
            if (chain.Output != null && !chain.OutputFaulted)
                TryControlOutput(chain, static output => output.Pause());
            SetState(PlayState.Paused);
        }
    }

    public void Stop()
    {
        bool stoppedChain = false;
        IDisposable? detachedNext = null;
        lock (_chainGate)
        {
            _playIntentVersion++;
            ResetDesiredNextTrackLocked();
            var chain = _current;
            if (chain == null) return;
            chain.StopRequested = true; // 必须在调用输出类的停止之前置位：回调可能在其内部同步发生
            detachedNext = chain.Gapless.DetachNext();
            TryControlOutput(chain, static output => output.Stop());
            // 同时将当前活跃槽归零，下次 Play 从头开始
            chain.Gapless.TrySeek(TimeSpan.Zero);
            SetState(PlayState.Stopped);
            stoppedChain = true;
        }

        detachedNext?.Dispose();
        if (stoppedChain)
            RaiseOnUIThread(PositionChanged, TimeSpan.Zero);
    }

    public void Seek(TimeSpan position)
    {
        TimeSpan clamped;
        lock (_chainGate)
        {
            var chain = _current;
            if (chain == null) return;
            clamped = chain.Gapless.TrySeek(position);
        }

        // 主动广播一次新位置：暂停态下轮询已退出，否则 VM.Position 不刷新，
        // 进度条会停留在旧位置直到用户按 Play 才被轮询拽回（用户视角看起来像"没跳转"）。
        RaiseOnUIThread(PositionChanged, clamped);
    }

    /// <summary>
    /// 卸载当前曲：在闸门内摘下链并递增装载取消代际（装载中的新链随后会被丢弃），
    /// 锁外释放底层 reader/wavePlayer，并广播 TrackChanged(null) / DurationChanged(Zero)
    /// 让 VM 清屏（标题/封面/时长归零）。下次 Play() 会因无链直接 no-op。
    /// 装载进行中调用本方法会立即返回（不等待装载完成），并阻止该次装载安装新链。
    /// </summary>
    public void Unload()
    {
        PlaybackChain? old;
        lock (_chainGate)
        {
            old = _current;
            _current = null;
            _loadCancelVersion++;
            _playIntentVersion++;
            ResetDesiredNextTrackLocked();
            if (old != null) old.StopRequested = true;
            SetState(PlayState.Stopped);
        }

        old?.Dispose();
        _replayGainBridge.ClearActiveStateOnUiThread();
        RaiseOnUIThread(TrackChanged, (Track?)null);
        RaiseOnUIThread(DurationChanged, TimeSpan.Zero);
        RaiseOnUIThread(PositionChanged, TimeSpan.Zero);
    }

    private void SetState(PlayState newState)
    {
        if (_state == newState) return; // 去重，避免连续触发同状态事件
        _state = newState;
        RaiseOnUIThread(StateChanged, newState);
    }

    /// <summary>
    /// NAudio 在以下情况触发 PlaybackStopped：
    /// (1) 播放到曲尾  (2) 用户调用 Stop()  (3) 设备出错/断开
    /// 区分逻辑：
    ///   - 回调捕获链，若链已不是当前链（已切歌/卸载/释放）→ 直接忽略；
    ///   - 链标记了 StopRequested（Stop/Unload/Dispose/切歌发起）→ 仅置 Stopped；
    ///   - 有异常 → 标记 OutputFaulted、保留进度并置 Paused、向 OutputDeviceError 派发中文提示；
    ///   - 无异常 + 播放位置接近 TotalTime (200ms 容差) → 自然播完 → 触发 TrackEnded。
    ///     注：归零发生在输出类 Stop() 之后，回调时播放头可能仍停在曲尾，故须由 StopRequested 区分意图。
    ///
    /// 本方法由播放线程回调，**不能**取 _chainGate —— 持锁方可能正阻塞在输出类的
    /// Stop()/Dispose() 上等待播放线程退出（后者文档明确 blocking），取锁会立即死锁。
    /// 因此这里只用 Volatile.Read 判定代际，并对读取源做防御性 try/catch（源可能正被并发释放）。
    /// </summary>
    private void OnPlaybackStopped(PlaybackChain chain, StoppedEventArgs e)
    {
        if (!ReferenceEquals(Volatile.Read(ref _current), chain)) return;

        // 我们主动发起的停止（Stop/Unload/Dispose/切歌）也会走到这里，且可能在播放头接近曲尾
        // 或设备已不可用时伴随异常；停止意图由发起方显式标记，避免误报断线或误判自然播完。
        if (chain.StopRequested)
        {
            SetState(PlayState.Stopped);
            return;
        }

        if (e.Exception != null)
        {
            chain.OutputFaulted = true;
            SetState(PlayState.Paused);
            RaiseOnUIThread(OutputDeviceError, DeviceDisconnectedMessage);
            return;
        }

        // 自然播完判定：按当前活跃槽校验播放头距 TotalTime 不超过容差。
        bool naturalEnd = chain.Gapless.IsAtNaturalEnd(NaturalEndTolerance);

        if (naturalEnd)
        {
            RaiseOnUIThread(TrackEnded);
            // 状态仍设为 Stopped；VM 的 TrackEnded handler 决定是否随即 Play 下一首
        }

        SetState(PlayState.Stopped);
    }

    /// <summary>
    /// 后台轮询循环：PeriodicTimer 以 33ms（≈30Hz，覆盖 60Hz 屏"每两帧一次"）上报 Position。
    /// 定时器按会话创建、随循环结束释放，因此无需额外的 DateTime 节流——周期即节流。
    /// 退出条件（每 tick 检查一次）：播放会话代际变化（新 Play）、链已摘除（切歌/Unload/Dispose）
    /// 或状态不再 Playing（Pause/Stop）。fire-and-forget 调用方不等待本任务。
    /// </summary>
    private async Task PollPositionAsync(long session)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(33));
        try
        {
            while (await timer.WaitForNextTickAsync().ConfigureAwait(false))
            {
                var chain = Volatile.Read(ref _current);
                if (session != Volatile.Read(ref _playSession) || chain is null || _state != PlayState.Playing)
                    break;

                var position = chain.Gapless.TryGetCurrentTime();
                RaiseOnUIThread(PositionChanged, position);
            }
        }
        catch (ObjectDisposedException)
        {
            // 服务/轮询定时器已释放
        }
    }

    /// <summary>将事件回调封送到 UI 线程；VM 中所有 handler 可直接更新绑定属性。</summary>
    private void RaiseOnUIThread<T>(Action<T>? handler, T value)
    {
        if (handler == null) return;
        _syncContext.Post(_ => handler(value), null);
    }

    /// <summary>将无参事件回调封送到 UI 线程。</summary>
    private void RaiseOnUIThread(Action? handler)
    {
        if (handler == null) return;
        _syncContext.Post(_ => handler(), null);
    }

    public void Dispose()
    {
        PlaybackChain? old;
        lock (_chainGate)
        {
            if (_disposed) return;
            _disposed = true;
            _loadCancelVersion++;
            _playIntentVersion++;
            ResetDesiredNextTrackLocked();
            old = _current;
            _current = null;
            if (old != null) old.StopRequested = true;
        }
        _replayGainBridge.Unsubscribe();
        old?.Dispose();
        _replayGainBridge.ClearActiveStateImmediate();
    }
}
