using Microsoft.Extensions.DependencyInjection;
using NAudio.Wave;
using DPlayer.Models;
using DPlayer.Services.Audio;

namespace DPlayer.Services;

/// <summary>
/// 基于 NAudio 的播放服务实现。
///
/// 播放链路：MediaFoundationAudioSource → EqualizerSampleProvider → SampleAggregator → VolumeSampleProvider → WasapiPlayer(Shared)。
/// 线程模型（Phase 30）：整条链封装为 <see cref="PlaybackChain"/> 快照，_current 指向当前链；
/// 装载与拆链均在 _chainGate 之外完成，闸门内只交换引用与配置快照；所有事件经 _syncContext.Post 派发。
/// </summary>
public sealed partial class NAudioPlaybackService : IPlaybackService
{
    private readonly SynchronizationContext _syncContext;
    private readonly PlaybackChainFactory _chainFactory;
    private readonly PlaybackReplayGainBridge _replayGainBridge;
    private readonly GaplessTransitionPublisher _transitionPublisher;
    private readonly PlaybackPositionPoller _positionPoller;
    private readonly GaplessNextTrackPreparer _nextTrackPreparer;

    /// <summary>
    /// 链发布闸门：只保护 _current 引用与随链配置快照交接；解码/Init/拆链不得持锁。
    /// 纪律：持锁期间不得 await 或阻塞等待 UI 线程；OnPlaybackStopped 不得取此锁（只用 Volatile.Read 判定代际），否则与 Stop/Dispose 死锁。
    /// </summary>
    private readonly object _chainGate = new();

    /// <summary>装载闸门：串行化 LoadAsync / SwitchOutputAsync / AttachOutputAndPlayAsync，避免与 UI 传输命令共用 _chainGate。</summary>
    private readonly SemaphoreSlim _loadGate = new(1, 1);

    /// <summary>当前播放链；null 表示无链（未装载、装载中、卸载后或已释放）。</summary>
    private PlaybackChain? _current;

    /// <summary>装载取消代际：Unload/Dispose 递增；装载完成时若代际已变，则丢弃新链不安装。</summary>
    private long _loadCancelVersion;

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
            new CompositeAudioSourceFactory(),
            new WasapiAudioOutputFactory(new WasapiAudioDeviceManager()),
            // App.OnStartup 在 UI 线程解析本服务，因此 Current 一定非空；
            // 容错给一个新 SyncContext，避免单元测试场景 NRE。
            SynchronizationContext.Current ?? new SynchronizationContext())
    {
    }

    [ActivatorUtilitiesConstructor]
    public NAudioPlaybackService(IAudioOutputFactory outputFactory, IReplayGainService? replayGainService = null)
        : this(
            new CompositeAudioSourceFactory(),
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
        ArgumentNullException.ThrowIfNull(sourceFactory);
        ArgumentNullException.ThrowIfNull(outputFactory);
        ArgumentNullException.ThrowIfNull(syncContext);
        _syncContext = syncContext;
        _replayGainBridge = new PlaybackReplayGainBridge(
            replayGainService, _syncContext, () => Volatile.Read(ref _current),
            () => _disposed, UpdateDesiredNextReplayGainContext);
        _transitionPublisher = new GaplessTransitionPublisher(
            _syncContext, () => Volatile.Read(ref _current), () => _disposed, () => Volatile.Read(ref _loadCancelVersion),
            _replayGainBridge.ReportActiveState, _replayGainBridge.ClearActiveStateIfNoCurrentChain,
            pos => PositionChanged?.Invoke(pos), dur => DurationChanged?.Invoke(dur),
            track => TrackChanged?.Invoke(track), track => GaplessTransitioned?.Invoke(track), msg => PlaybackError?.Invoke(msg));
        _positionPoller = new PlaybackPositionPoller(
            () => Volatile.Read(ref _current), () => _state == PlayState.Playing, pos => RaiseOnUIThread(PositionChanged, pos));
        _nextTrackPreparer = new GaplessNextTrackPreparer(
            sourceFactory, ResolveReplayGainData, EnsureLatestReplayGainConfigSnapshot,
            ClearNextIfVersionCurrent, TryArmCandidateLocked, TryArmContiguousCandidateLocked);
        _chainFactory = new PlaybackChainFactory(
            sourceFactory, outputFactory, OnChainGaplessTransitioned,
            (chain, data) => { if (ReferenceEquals(Volatile.Read(ref _current), chain)) RaiseOnUIThread(SpectrumDataAvailable, data); },
            OnPlaybackStopped);
    }

    /// <summary>加载曲目：锁内摘旧链，线程池锁外拆旧建新，最后锁内按代际安装或丢弃新链。</summary>
    public async Task LoadAsync(Track track, bool attachOutput = true)
    {
        ArgumentNullException.ThrowIfNull(track);
        if (_disposed) throw new ObjectDisposedException(nameof(NAudioPlaybackService));
        bool preferAlbum = _replayGainBridge.ConsumeActivePlaybackContext(track.FilePath);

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
                // Unload/Dispose 已取消本次装载时丢弃过期错误；封送前与 UI 线程上各核对一次代际。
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

            _transitionPublisher.PostChainLoaded(chain);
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

        _positionPoller.Start(session); // fire-and-forget：会话代际/无链/非 Playing 时自然退出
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
        PlaybackChain? reArmChain = null;
        (Track Track, bool PreferAlbumGain, long Version)? pendingReArm = null;
        lock (_chainGate)
        {
            var chain = _current;
            if (chain == null) return;
            clamped = chain.Gapless.TrySeek(position, out bool clearedContiguousNext);
            if (clearedContiguousNext && !_disposed && !chain.StopRequested)
            {
                reArmChain = chain;
                pendingReArm = ScheduleReArmNextTrackLocked(chain);
            }
        }

        if (reArmChain != null)
            StartScheduledReArm(reArmChain, pendingReArm);

        // 主动广播一次新位置：暂停态下轮询已退出，否则 VM.Position 不刷新，
        // 进度条会停留在旧位置直到用户按 Play 才被轮询拽回（用户视角看起来像"没跳转"）。
        RaiseOnUIThread(PositionChanged, clamped);
    }

    /// <summary>卸载当前曲：闸门内摘链并递增取消代际，锁外释放资源并清屏广播，不等待在途装载。</summary>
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
    /// 播放线程回调（严禁取 _chainGate，仅用 Volatile.Read 判定代际）：
    /// 非当前链忽略；StopRequested 仅置 Stopped；异常则置 OutputFaulted/Paused 并报断线；
    /// 无异常且距 TotalTime 在 200ms 容差内视为自然播完并触发 TrackEnded。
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
        // 拆成三步以保持拆除顺序：先解订阅阻止新刷新，再释放旧链等待音频线程退出，最后清空活跃响度状态。
        _replayGainBridge.Unsubscribe();
        old?.Dispose();
        _replayGainBridge.ClearActiveStateImmediate();
    }
}
