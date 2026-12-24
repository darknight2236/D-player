using System.IO;
using NAudio.Wave;
using DPlayer.Models;
using DPlayer.Services.ReplayGain;

namespace DPlayer.Services;

/// <summary>
/// 链头无锁采样拼接器：将同规格（编码/位深/采样率/声道完全一致）的当前曲与预装载下一曲
/// 在单次 WASAPI 音频回调中零静音帧连续拼接，保持下游 EQ、FFT 与独占 DAC 时钟不断流。
///
/// 并发不变量：
///   - 音频线程 <see cref="Read(Span{float})"/> 全程零锁、零同步 COM/文件释放、稳态零逐帧堆分配；
///   - 每个槽位通过原子 <c>_pinCount</c> 保护并发的 <see cref="TryGetCurrentTime"/> / <see cref="TrySeek"/> / <see cref="Read(Span{float})"/>
///     与退役释放互斥，归零时才释放底层 <see cref="IAudioSource"/>；
///   - <c>_nextSlot</c> 通过 <see cref="Interlocked.Exchange{T}(ref T, T)"/> 独占交接，无双释、无泄漏。
/// </summary>
internal sealed class GaplessSampleProvider : ISampleProvider, IDisposable
{
    private static long s_transitionSeq;

    private static readonly ReplayGainConfig DisabledConfig =
        ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true);

    private readonly int _channels;
    private Action<Track>? _onTransitioned;
    private Action<Track, long, long>? _onSlotTransitioned;

    private GaplessSlot? _activeSlot;
    private GaplessSlot? _nextSlot;
    private Track _lastKnownTrack;
    private VersionedReplayGainConfig _latestConfig;
    private float _currentLinearGain;
    private float _rampTargetGain;
    private int _rampFramesRemaining;
    private int _disposed;

    public GaplessSampleProvider(
        Track initialTrack,
        IAudioSource initialSource,
        Action<Track>? onTransitioned = null,
        long initialTransitionSeq = 0,
        ReplayGainConfig? initialReplayGainConfig = null,
        ReplayGainTrackData? initialTrackData = null,
        bool initialPreferAlbumGain = false,
        long initialReplayGainConfigVersion = 0)
    {
        ArgumentNullException.ThrowIfNull(initialTrack);
        ArgumentNullException.ThrowIfNull(initialSource);

        var initialProvider = initialSource.ToSampleProvider();
        WaveFormat = initialProvider.WaveFormat;
        _channels = Math.Max(1, WaveFormat.Channels);
        _onTransitioned = onTransitioned;

        var initialCfg = initialReplayGainConfig ?? DisabledConfig;
        _latestConfig = new VersionedReplayGainConfig(initialReplayGainConfigVersion, initialCfg);
        var initialGainState = CreateGainState(initialCfg, initialTrackData, initialPreferAlbumGain, initialReplayGainConfigVersion);
        var initialSlot = new GaplessSlot(
            initialTrack, initialSource, initialProvider, version: 0, initialTransitionSeq, initialGainState);
        _activeSlot = initialSlot;
        _lastKnownTrack = initialSlot.ActualTrack;
        _currentLinearGain = initialGainState.TargetLinearGain;
        _rampTargetGain = _currentLinearGain;
    }

    public WaveFormat WaveFormat { get; }

    public Track ActiveTrack => Volatile.Read(ref _lastKnownTrack);

    public static bool IsFormatCompatible(WaveFormat activeFormat, WaveFormat candidateFormat)
    {
        ArgumentNullException.ThrowIfNull(activeFormat);
        ArgumentNullException.ThrowIfNull(candidateFormat);

        return activeFormat.Encoding == candidateFormat.Encoding
            && activeFormat.BitsPerSample == candidateFormat.BitsPerSample
            && activeFormat.SampleRate == candidateFormat.SampleRate
            && activeFormat.Channels == candidateFormat.Channels;
    }

    public void SetTransitionCallback(Action<Track, long, long>? onSlotTransitioned) =>
        Volatile.Write(ref _onSlotTransitioned, onSlotTransitioned);

    /// <summary>
    /// 尝试预装载同规格下一曲。返回 <c>false</c> 表示未接管所有权（已释放或规格不兼容），
    /// 由调用方负责释放 <paramref name="candidateSource"/>；返回 <c>true</c> 表示所有权已移交本拼接器。
    /// </summary>
    public bool TryArmNext(
        Track candidateTrack,
        IAudioSource candidateSource,
        long version = 0,
        ReplayGainConfig? replayGainConfig = null,
        ReplayGainTrackData? candidateTrackData = null,
        bool candidatePreferAlbumGain = false,
        long replayGainConfigVersion = 0)
    {
        ArgumentNullException.ThrowIfNull(candidateTrack);
        ArgumentNullException.ThrowIfNull(candidateSource);

        if (Volatile.Read(ref _disposed) != 0)
            return false;

        var candidateProvider = candidateSource.ToSampleProvider();
        if (!IsFormatCompatible(WaveFormat, candidateProvider.WaveFormat))
            return false;

        var effectiveCfg = ResolveConfigForSlot(replayGainConfig, replayGainConfigVersion);
        var candidateGainState = CreateGainState(
            effectiveCfg.Config, candidateTrackData, candidatePreferAlbumGain, effectiveCfg.Version);
        var slot = new GaplessSlot(
            candidateTrack, candidateSource, candidateProvider, version, transitionSeq: 0, candidateGainState);
        var replaced = Interlocked.Exchange(ref _nextSlot, slot);
        replaced?.ReleasePin();

        if (Volatile.Read(ref _disposed) != 0)
            Interlocked.Exchange(ref _nextSlot, null)?.ReleasePin();

        return true;
    }

    /// <summary>原子摘下尚未被消费的预备槽位但不立即释放底层资源，供调用方在锁外释放以避免 TOCTOU。</summary>
    public IDisposable? DetachNext() =>
        Interlocked.Exchange(ref _nextSlot, null);

    public void ClearNext() =>
        DetachNext()?.Dispose();

    public TimeSpan TryGetCurrentTime()
    {
        if (!TryAcquireActivePin(out var slot)) return TimeSpan.Zero;
        try { return ClampToDuration(slot.Source.CurrentTime, slot.ActualTrack.Duration); }
        catch (ObjectDisposedException) { return TimeSpan.Zero; }
        finally { slot.ReleasePin(); }
    }

    public (Track Track, TimeSpan Position) SnapshotActiveState()
    {
        var (track, pos, _) = SnapshotActiveStateWithSeq();
        return (track, pos);
    }

    public (Track Track, TimeSpan Position, long TransitionSeq) SnapshotActiveStateWithSeq()
    {
        var snap = SnapshotActiveStateWithReplayGain();
        return (snap.Track, snap.Position, snap.TransitionSeq);
    }

    internal (ReplayGainTrackData Data, bool PreferAlbumGain, ReplayGainResolution Resolution)
        SnapshotActiveReplayGainState()
    {
        var snap = SnapshotActiveStateWithReplayGain();
        return (snap.Data, snap.PreferAlbumGain, snap.Resolution);
    }

    internal (bool HasActiveSlot, Track Track, TimeSpan Position, long TransitionSeq,
        ReplayGainTrackData Data, bool PreferAlbumGain, ReplayGainResolution Resolution) SnapshotActiveStateWithReplayGain()
    {
        if (!TryAcquireActivePin(out var slot))
            return (false, ActiveTrack, TimeSpan.Zero, 0, ReplayGainTrackData.Empty, false, ReplayGainResolution.Disabled);
        try
        {
            TimeSpan pos;
            try { pos = ClampToDuration(slot.Source.CurrentTime, slot.ActualTrack.Duration); }
            catch (ObjectDisposedException) { pos = TimeSpan.Zero; }
            var state = ReconcileSlotConfig(slot);
            return (true, slot.ActualTrack, pos, slot.TransitionSeq, state.Data, state.PreferAlbumGain, state.Resolution);
        }
        finally { slot.ReleasePin(); }
    }

    internal (bool HasActiveSlot, Track Track, ReplayGainTrackData Data, bool PreferAlbumGain, ReplayGainResolution Resolution)
        SnapshotActiveReplayGainSlot()
    {
        if (!TryAcquireActivePin(out var slot))
            return (false, ActiveTrack, ReplayGainTrackData.Empty, false, ReplayGainResolution.Disabled);
        try
        {
            var state = ReconcileSlotConfig(slot);
            return (true, slot.ActualTrack, state.Data, state.PreferAlbumGain, state.Resolution);
        }
        finally { slot.ReleasePin(); }
    }

    internal (string? ActiveFilePath, string? NextFilePath) SnapshotSlotFilePaths()
    {
        string? activePath = null;
        string? nextPath = null;
        if (TryAcquireActivePin(out var active))
            try { activePath = active.ActualTrack.FilePath; } finally { active.ReleasePin(); }
        if (TryAcquireSlotPin(ref _nextSlot, out var next))
            try { nextPath = next.ActualTrack.FilePath; } finally { next.ReleasePin(); }
        return (activePath, nextPath);
    }

    internal ReplayGainResolution? UpdateReplayGainConfig(ReplayGainConfig config, long configVersion = 0)
    {
        ArgumentNullException.ThrowIfNull(config);
        var effective = AdvanceLatestConfig(config, configVersion);
        if (effective is null)
            return TryGetActiveResolution();

        // 先更新预备槽位再更新活跃槽位；即使恰好落入切槽交接窗口，音频线程也会在切槽及 Read 时按 _latestConfig 补齐。
        if (TryAcquireSlotPin(ref _nextSlot, out var next))
            try { ApplyConfigToSlot(next, effective); }
            finally { next.ReleasePin(); }
        if (!TryAcquireActivePin(out var active))
            return null;
        try { return ApplyConfigToSlot(active, effective).Resolution; }
        finally { active.ReleasePin(); }
    }

    internal ReplayGainResolution? UpdateActiveReplayGainContext(ReplayGainConfig config, bool preferAlbumGain)
    {
        ArgumentNullException.ThrowIfNull(config);
        var effective = ResolveConfigForMetadata(config);
        if (!TryAcquireActivePin(out var active))
            return null;
        try { return active.UpdateGainState(s => CreateGainState(effective.Config, s.Data, preferAlbumGain, effective.Version)).Resolution; }
        finally { active.ReleasePin(); }
    }

    /// <summary>尝试按大小写不敏感路径刷新当前预备槽位上下文（仅覆盖可见的 <c>_nextSlot</c>，配置始终对齐 <c>_latestConfig</c>）。</summary>
    internal void TryUpdateNextReplayGainContext(ReplayGainConfig config, string filePath, bool preferAlbumGain)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrWhiteSpace(filePath) || !TryAcquireSlotPin(ref _nextSlot, out var next))
            return;
        var effective = ResolveConfigForMetadata(config);
        try
        {
            if (PathsEqual(next.ActualTrack.FilePath, filePath))
                next.UpdateGainState(s => CreateGainState(effective.Config, s.Data, preferAlbumGain, effective.Version));
        }
        finally { next.ReleasePin(); }
    }

    /// <summary>按大小写不敏感路径刷新可见的预备槽位与活跃槽位响度数据（不覆盖更高版本配置；切槽交接瞬间不在槽字段中的对象不作保证）。</summary>
    internal (bool ActiveMatched, ReplayGainResolution? ActiveResolution) TryUpdateTrackReplayGainData(
        ReplayGainConfig config, string filePath, ReplayGainTrackData newData)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrWhiteSpace(filePath))
            return (false, null);

        var safeData = newData ?? ReplayGainTrackData.Empty;
        var effective = ResolveConfigForMetadata(config);
        if (TryAcquireSlotPin(ref _nextSlot, out var next))
        {
            try
            {
                if (PathsEqual(next.ActualTrack.FilePath, filePath))
                    next.UpdateGainState(s => CreateGainState(effective.Config, safeData, s.PreferAlbumGain, effective.Version));
            }
            finally { next.ReleasePin(); }
        }

        if (!TryAcquireActivePin(out var active))
            return (false, null);
        try
        {
            if (!PathsEqual(active.ActualTrack.FilePath, filePath))
                return (false, null);
            return (true, active.UpdateGainState(s => CreateGainState(effective.Config, safeData, s.PreferAlbumGain, effective.Version)).Resolution);
        }
        finally { active.ReleasePin(); }
    }

    internal static bool PathsEqual(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;
        if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase))
            return true;
        try { return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    public TimeSpan TrySeek(TimeSpan position)
    {
        if (!TryAcquireActivePin(out var slot)) return TimeSpan.Zero;
        try
        {
            var target = ClampToDuration(position, slot.ActualTrack.Duration);
            slot.Source.CurrentTime = target;
            return ClampToDuration(slot.Source.CurrentTime, slot.ActualTrack.Duration);
        }
        catch (ObjectDisposedException) { return TimeSpan.Zero; }
        finally { slot.ReleasePin(); }
    }

    public bool IsAtNaturalEnd(TimeSpan tolerance)
    {
        if (!TryAcquireActivePin(out var slot)) return false;
        try { return slot.ActualTrack.Duration > TimeSpan.Zero && (slot.ActualTrack.Duration - slot.Source.CurrentTime) <= tolerance; }
        catch { return false; }
        finally { slot.ReleasePin(); }
    }

    public int Read(Span<float> buffer)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return 0;

        int aligned = buffer.Length - (buffer.Length % _channels);
        if (aligned <= 0)
            return 0;

        int totalRead = 0;
        while (totalRead < aligned)
        {
            if (!TryAcquireActivePin(out var active))
                break;

            int read;
            try
            {
                read = active.SampleProvider.Read(buffer.Slice(totalRead, aligned - totalRead));
            }
            finally
            {
                active.ReleasePin();
            }

            if (read > 0)
            {
                ApplyGainToSlice(buffer.Slice(totalRead, read), ReconcileSlotConfig(active).TargetLinearGain);
                totalRead += read;
                continue;
            }

            var next = Interlocked.Exchange(ref _nextSlot, null);
            if (next is null)
                break;

            if (Volatile.Read(ref _disposed) != 0)
            {
                next.ReleasePin();
                break;
            }

            long transitionSeq = Interlocked.Increment(ref s_transitionSeq);
            next.SetTransitionSeq(transitionSeq);

            var retired = Interlocked.Exchange(ref _activeSlot, next);
            if (retired is null)
            {
                Interlocked.Exchange(ref _activeSlot, null)?.ReleasePin();
                break;
            }

            // 切槽时先对齐 _latestConfig 再重置斜坡状态，确保 B 第 0 个采样即按最新目标增益生效且无跨曲拖影。
            var nextGain = ReconcileSlotConfig(next).TargetLinearGain;
            _currentLinearGain = nextGain;
            _rampTargetGain = nextGain;
            _rampFramesRemaining = 0;
            Volatile.Write(ref _lastKnownTrack, next.ActualTrack);

            // 切槽回调在音频线程同步执行，确保 _syncContext.Post 按 FIFO 严格先于后续同线程 OnPlaybackStopped；
            // 仅将可能阻塞的底层 COM 解码器释放卸载到线程池异步执行。
            Volatile.Read(ref _onTransitioned)?.Invoke(next.ActualTrack);
            Volatile.Read(ref _onSlotTransitioned)?.Invoke(next.ActualTrack, next.Version, transitionSeq);
            ThreadPool.UnsafeQueueUserWorkItem(static s => s.ReleasePin(), retired, preferLocal: false);
        }

        return totalRead;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        Interlocked.Exchange(ref _nextSlot, null)?.ReleasePin();
        Interlocked.Exchange(ref _activeSlot, null)?.ReleasePin();
    }

    private bool TryAcquireActivePin(out GaplessSlot slot) =>
        TryAcquireSlotPin(ref _activeSlot, out slot);

    private bool TryAcquireSlotPin(ref GaplessSlot? slotField, out GaplessSlot slot)
    {
        while (Volatile.Read(ref _disposed) == 0)
        {
            var current = Volatile.Read(ref slotField);
            if (current is null)
                break;

            if (current.TryAcquirePin())
            {
                slot = current;
                return true;
            }
        }

        slot = null!;
        return false;
    }

    private void ApplyGainToSlice(Span<float> slice, float target)
    {
        if (target != _rampTargetGain)
        {
            _rampTargetGain = target;
            _rampFramesRemaining = _currentLinearGain == target ? 0 : Math.Max(1, WaveFormat.SampleRate / 100);
        }
        if (_currentLinearGain == 1.0f && target == 1.0f)
            return;
        if (_rampFramesRemaining <= 0 || _currentLinearGain == target)
        {
            _currentLinearGain = target;
            _rampFramesRemaining = 0;
            ReplayGainCalculator.ApplyConstant(slice, target);
            return;
        }
        var readFrames = slice.Length / _channels;
        _currentLinearGain = ReplayGainCalculator.ApplyRamp(slice, _channels, _currentLinearGain, target, _rampFramesRemaining);
        if (readFrames >= _rampFramesRemaining) { _rampFramesRemaining = 0; _currentLinearGain = target; }
        else _rampFramesRemaining -= readFrames;
    }

    private VersionedReplayGainConfig? AdvanceLatestConfig(ReplayGainConfig config, long configVersion)
    {
        while (true)
        {
            var current = Volatile.Read(ref _latestConfig);
            if (configVersion > 0 && configVersion < current.Version) return null;
            if (configVersion > 0 && configVersion == current.Version) return current;
            var next = new VersionedReplayGainConfig(configVersion > 0 ? configVersion : current.Version + 1, config);
            if (ReferenceEquals(Interlocked.CompareExchange(ref _latestConfig, next, current), current)) return next;
        }
    }

    private VersionedReplayGainConfig ResolveConfigForSlot(ReplayGainConfig? config, long configVersion)
    {
        var latest = Volatile.Read(ref _latestConfig);
        if (configVersion > 0)
            return AdvanceLatestConfig(config ?? DisabledConfig, configVersion) ?? Volatile.Read(ref _latestConfig);
        return latest.Version > 0 || config is null ? latest : new VersionedReplayGainConfig(0, config);
    }

    private VersionedReplayGainConfig ResolveConfigForMetadata(ReplayGainConfig config)
    {
        var latest = Volatile.Read(ref _latestConfig);
        return latest.Version > 0 ? latest : new VersionedReplayGainConfig(0, config);
    }

    private SlotReplayGainState ReconcileSlotConfig(GaplessSlot slot)
    {
        var state = slot.GainState;
        var latest = Volatile.Read(ref _latestConfig);
        return state.ConfigVersion >= latest.Version ? state : ApplyConfigToSlot(slot, latest);
    }

    private static SlotReplayGainState ApplyConfigToSlot(GaplessSlot slot, VersionedReplayGainConfig latest) =>
        slot.UpdateGainState(s => s.ConfigVersion >= latest.Version
            ? s : CreateGainState(latest.Config, s.Data, s.PreferAlbumGain, latest.Version));

    private ReplayGainResolution? TryGetActiveResolution()
    {
        if (!TryAcquireActivePin(out var active)) return null;
        try { return active.GainState.Resolution; }
        finally { active.ReleasePin(); }
    }

    private static SlotReplayGainState CreateGainState(
        ReplayGainConfig? config, ReplayGainTrackData? data, bool preferAlbumGain, long configVersion)
    {
        var safeData = data ?? ReplayGainTrackData.Empty;
        var resolution = config is null
            ? ReplayGainResolution.Disabled
            : ReplayGainCalculator.Compute(config, safeData, preferAlbumGain);
        return new SlotReplayGainState(safeData, preferAlbumGain, resolution, resolution.LinearGain, configVersion);
    }

    private static TimeSpan ClampToDuration(TimeSpan pos, TimeSpan total)
    {
        if (pos < TimeSpan.Zero) return TimeSpan.Zero;
        if (total > TimeSpan.Zero && pos > total) return total;
        return pos;
    }

    private sealed record VersionedReplayGainConfig(long Version, ReplayGainConfig Config);

    private sealed record SlotReplayGainState(
        ReplayGainTrackData Data,
        bool PreferAlbumGain,
        ReplayGainResolution Resolution,
        float TargetLinearGain,
        long ConfigVersion);

    private sealed class GaplessSlot : IDisposable
    {
        private int _pinCount = 1;
        private SlotReplayGainState _gainState;

        public GaplessSlot(
            Track track,
            IAudioSource source,
            ISampleProvider sampleProvider,
            long version,
            long transitionSeq,
            SlotReplayGainState gainState)
        {
            ActualTrack = track with
            {
                Duration = source.TotalTime,
                SampleRate = source.WaveFormat.SampleRate
            };
            Source = source;
            SampleProvider = sampleProvider;
            Version = version;
            TransitionSeq = transitionSeq;
            _gainState = gainState;
        }

        public Track ActualTrack { get; }
        public IAudioSource Source { get; }
        public ISampleProvider SampleProvider { get; }
        public long Version { get; }
        public long TransitionSeq { get; private set; }
        public SlotReplayGainState GainState => Volatile.Read(ref _gainState);

        public void SetTransitionSeq(long seq) => TransitionSeq = seq;

        public SlotReplayGainState UpdateGainState(Func<SlotReplayGainState, SlotReplayGainState> updater)
        {
            while (true)
            {
                var current = Volatile.Read(ref _gainState);
                var next = updater(current);
                if (ReferenceEquals(current, next)
                    || ReferenceEquals(Interlocked.CompareExchange(ref _gainState, next, current), current))
                {
                    return next;
                }
            }
        }

        public bool TryAcquirePin()
        {
            while (true)
            {
                int current = Volatile.Read(ref _pinCount);
                if (current <= 0)
                    return false;

                if (Interlocked.CompareExchange(ref _pinCount, current + 1, current) == current)
                    return true;
            }
        }

        public void ReleasePin()
        {
            if (Interlocked.Decrement(ref _pinCount) == 0)
            {
                try { Source.Dispose(); } catch { }
            }
        }

        void IDisposable.Dispose() => ReleasePin();
    }
}
