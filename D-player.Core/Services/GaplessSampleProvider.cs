using NAudio.Wave;
using DPlayer.Models;
using DPlayer.Services.Audio;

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

    private readonly int _channels;
    private readonly GaplessReplayGainTracker _gainTracker;
    private Action<Track>? _onTransitioned;
    private Action<Track, long, long>? _onSlotTransitioned;

    private GaplessSlot? _activeSlot;
    private GaplessSlot? _nextSlot;
    private Track _lastKnownTrack;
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

        var initialCfg = initialReplayGainConfig ?? GaplessReplayGainTracker.DefaultDisabledConfig;
        var initialGainState = GaplessSlot.CreateGainState(
            initialCfg, initialTrackData, initialPreferAlbumGain, initialReplayGainConfigVersion);
        var initialSlot = new GaplessSlot(
            initialTrack, initialSource, initialProvider, version: 0, initialTransitionSeq, initialGainState);
        _activeSlot = initialSlot;
        _lastKnownTrack = initialSlot.ActualTrack;
        _gainTracker = new GaplessReplayGainTracker(
            WaveFormat.SampleRate, _channels, initialCfg, initialReplayGainConfigVersion, initialGainState.TargetLinearGain);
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

        var effectiveCfg = _gainTracker.ResolveForSlot(replayGainConfig, replayGainConfigVersion);
        var candidateGainState = GaplessSlot.CreateGainState(
            effectiveCfg.Config, candidateTrackData, candidatePreferAlbumGain, effectiveCfg.Version);
        var slot = new GaplessSlot(
            candidateTrack, candidateSource, candidateProvider, version, transitionSeq: 0, candidateGainState);
        ArmSlot(slot);
        return true;
    }

    internal bool TrySnapshotActiveSlice(
        out SharedAudioSourceHandle? handle,
        out CueSliceMetadata metadata,
        out WaveFormat format)
    {
        handle = null;
        metadata = default;
        format = WaveFormat;
        if (!TryAcquireActivePin(out var slot))
            return false;
        try
        {
            if (slot.Source is not SlicedAudioSource slice)
                return false;

            handle = slice.SharedHandle;
            metadata = slice.SliceMetadata;
            format = slice.SharedHandle.SampleProvider.WaveFormat;
            return true;
        }
        finally
        {
            slot.ReleasePin();
        }
    }

    public bool TryArmContiguousNext(
        Track candidateTrack,
        SharedAudioSourceHandle expectedHandle,
        long nextStartFrame,
        long? nextEndFrame,
        long version = 0,
        ReplayGainConfig? replayGainConfig = null,
        ReplayGainTrackData? candidateTrackData = null,
        bool candidatePreferAlbumGain = false,
        long replayGainConfigVersion = 0)
    {
        ArgumentNullException.ThrowIfNull(candidateTrack);
        ArgumentNullException.ThrowIfNull(expectedHandle);

        if (Volatile.Read(ref _disposed) != 0
            || nextStartFrame < 0
            || (nextEndFrame.HasValue && nextEndFrame.Value < nextStartFrame)
            || !expectedHandle.TryAcquireRef())
        {
            return false;
        }

        try
        {
            if (!IsFormatCompatible(WaveFormat, expectedHandle.SampleProvider.WaveFormat))
                return false;
        }
        finally
        {
            expectedHandle.ReleaseRef();
        }

        var effectiveCfg = _gainTracker.ResolveForSlot(replayGainConfig, replayGainConfigVersion);
        var candidateGainState = GaplessSlot.CreateGainState(
            effectiveCfg.Config, candidateTrackData, candidatePreferAlbumGain, effectiveCfg.Version);
        var slot = GaplessSlot.CreateContiguousHandoff(
            candidateTrack, expectedHandle, nextStartFrame, nextEndFrame, version, candidateGainState);
        ArmSlot(slot);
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
        try { return slot.Source is null ? TimeSpan.Zero : ClampToDuration(slot.Source.CurrentTime, slot.ActualTrack.Duration); }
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
            try { pos = slot.Source is null ? TimeSpan.Zero : ClampToDuration(slot.Source.CurrentTime, slot.ActualTrack.Duration); }
            catch (ObjectDisposedException) { pos = TimeSpan.Zero; }
            var state = _gainTracker.Reconcile(slot);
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
            var state = _gainTracker.Reconcile(slot);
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
        var effective = _gainTracker.Advance(config, configVersion);
        if (effective is null)
            return TryGetActiveResolution();

        // 先更新预备槽位再更新活跃槽位；即使恰好落入切槽交接窗口，音频线程也会在切槽及 Read 时按最新配置补齐。
        if (TryAcquireSlotPin(ref _nextSlot, out var next))
            try { GaplessReplayGainTracker.ApplyConfig(next, effective); }
            finally { next.ReleasePin(); }
        if (!TryAcquireActivePin(out var active))
            return null;
        try { return GaplessReplayGainTracker.ApplyConfig(active, effective).Resolution; }
        finally { active.ReleasePin(); }
    }

    internal ReplayGainResolution? UpdateActiveReplayGainContext(ReplayGainConfig config, bool preferAlbumGain)
    {
        ArgumentNullException.ThrowIfNull(config);
        var effective = _gainTracker.ResolveForMetadata(config);
        if (!TryAcquireActivePin(out var active))
            return null;
        try { return active.UpdateGainState(s => GaplessSlot.CreateGainState(effective.Config, s.Data, preferAlbumGain, effective.Version)).Resolution; }
        finally { active.ReleasePin(); }
    }

    /// <summary>尝试按大小写不敏感路径刷新当前预备槽位上下文（仅覆盖可见的 <c>_nextSlot</c>，配置始终对齐最新配置）。</summary>
    internal void TryUpdateNextReplayGainContext(ReplayGainConfig config, string filePath, bool preferAlbumGain)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrWhiteSpace(filePath) || !TryAcquireSlotPin(ref _nextSlot, out var next))
            return;
        var effective = _gainTracker.ResolveForMetadata(config);
        try
        {
            if (PathsEqual(next.ActualTrack.FilePath, filePath))
                next.UpdateGainState(s => GaplessSlot.CreateGainState(effective.Config, s.Data, preferAlbumGain, effective.Version));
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
        var effective = _gainTracker.ResolveForMetadata(config);
        if (TryAcquireSlotPin(ref _nextSlot, out var next))
        {
            try
            {
                if (PathsEqual(next.ActualTrack.FilePath, filePath))
                    next.UpdateGainState(s => GaplessSlot.CreateGainState(effective.Config, safeData, s.PreferAlbumGain, effective.Version));
            }
            finally { next.ReleasePin(); }
        }

        if (!TryAcquireActivePin(out var active))
            return (false, null);
        try
        {
            if (!PathsEqual(active.ActualTrack.FilePath, filePath))
                return (false, null);
            return (true, active.UpdateGainState(s => GaplessSlot.CreateGainState(effective.Config, safeData, s.PreferAlbumGain, effective.Version)).Resolution);
        }
        finally { active.ReleasePin(); }
    }

    internal static bool PathsEqual(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;
        if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase))
            return true;
        return TrackLocator.TryNormalizeKey(left, out var leftKey)
            && TrackLocator.TryNormalizeKey(right, out var rightKey)
            && string.Equals(leftKey, rightKey, StringComparison.OrdinalIgnoreCase);
    }

    public TimeSpan TrySeek(TimeSpan position) => TrySeek(position, out _);

    public TimeSpan TrySeek(TimeSpan position, out bool clearedContiguousNext)
    {
        clearedContiguousNext = false;
        if (!TryAcquireActivePin(out var slot)) return TimeSpan.Zero;
        try
        {
            if (slot.Source is null || !slot.TryBeginSeek())
                return TimeSpan.Zero;

            try
            {
                if (slot.Source is SlicedAudioSource)
                    clearedContiguousNext = ClearContiguousNext();

                var target = ClampToDuration(position, slot.ActualTrack.Duration);
                slot.Source.CurrentTime = target;
                return ClampToDuration(slot.Source.CurrentTime, slot.ActualTrack.Duration);
            }
            finally
            {
                clearedContiguousNext |= slot.EndSeek();
            }
        }
        catch (ObjectDisposedException) { return TimeSpan.Zero; }
        finally { slot.ReleasePin(); }
    }

    public bool IsAtNaturalEnd(TimeSpan tolerance)
    {
        if (!TryAcquireActivePin(out var slot)) return false;
        try { return slot.Source is not null && slot.ActualTrack.Duration > TimeSpan.Zero && (slot.ActualTrack.Duration - slot.Source.CurrentTime) <= tolerance; }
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

            try
            {
                if (active.SampleProvider is not { } activeProvider)
                    break;

                int read = activeProvider.Read(buffer.Slice(totalRead, aligned - totalRead));
                if (read > 0)
                {
                    _gainTracker.ApplyToSlice(buffer.Slice(totalRead, read), _gainTracker.Reconcile(active).TargetLinearGain);
                    totalRead += read;
                    continue;
                }

                var claimStatus = TryClaimNextForTransition(active, out var promoted);
                if (claimStatus == ClaimStatus.Retry)
                    continue;
                if (claimStatus == ClaimStatus.Stop || promoted is null)
                    break;

                long transitionSeq = Interlocked.Increment(ref s_transitionSeq);
                promoted.SetTransitionSeq(transitionSeq);

                var retired = Interlocked.Exchange(ref _activeSlot, promoted);
                if (retired is null)
                {
                    Interlocked.Exchange(ref _activeSlot, null)?.ReleasePin();
                    break;
                }

                // 切槽时先对齐最新配置再重置斜坡状态，确保 B 第 0 个采样即按最新目标增益生效且无跨曲拖影。
                _gainTracker.ResetForTransition(_gainTracker.Reconcile(promoted).TargetLinearGain);
                Volatile.Write(ref _lastKnownTrack, promoted.ActualTrack);

                // 切槽回调在音频线程同步执行，确保 _syncContext.Post 按 FIFO 严格先于后续同线程 OnPlaybackStopped；
                // 仅将可能阻塞的底层 COM 解码器释放卸载到线程池异步执行。
                Volatile.Read(ref _onTransitioned)?.Invoke(promoted.ActualTrack);
                Volatile.Read(ref _onSlotTransitioned)?.Invoke(promoted.ActualTrack, promoted.Version, transitionSeq);
                ThreadPool.UnsafeQueueUserWorkItem(static s => s.ReleasePin(), retired, preferLocal: false);
            }
            finally
            {
                active.ReleasePin();
            }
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

    private enum ClaimStatus { Claimed, Retry, Stop }

    private ClaimStatus TryClaimNextForTransition(GaplessSlot active, out GaplessSlot? promoted)
    {
        promoted = null;
        var candidate = Volatile.Read(ref _nextSlot);
        if (candidate is null)
            return ClaimStatus.Stop;

        if (Volatile.Read(ref _disposed) != 0)
        {
            Interlocked.Exchange(ref _nextSlot, null)?.ReleasePin();
            return ClaimStatus.Stop;
        }

        if (!candidate.IsContiguousHandoff)
        {
            var claimed = Interlocked.CompareExchange(ref _nextSlot, null, candidate);
            if (!ReferenceEquals(claimed, candidate))
                return claimed is not null ? ClaimStatus.Retry : ClaimStatus.Stop;

            if (Volatile.Read(ref _disposed) != 0)
            {
                candidate.ReleasePin();
                return ClaimStatus.Stop;
            }

            promoted = candidate;
            return ClaimStatus.Claimed;
        }

        if (!active.TrySealForContiguousHandoff())
            return ClaimStatus.Stop;

        if (Volatile.Read(ref _disposed) != 0)
        {
            active.UnsealContiguousHandoff();
            Interlocked.Exchange(ref _nextSlot, null)?.ReleasePin();
            return ClaimStatus.Stop;
        }

        bool isActiveCurrent = ReferenceEquals(Volatile.Read(ref _activeSlot), active);
        if (!isActiveCurrent || active.Source is not SlicedAudioSource activeSlice || !activeSlice.IsAtSliceEnd)
        {
            active.UnsealContiguousHandoff();
            return ClaimStatus.Stop;
        }

        var claimedContiguous = Interlocked.CompareExchange(ref _nextSlot, null, candidate);
        if (!ReferenceEquals(claimedContiguous, candidate))
        {
            active.UnsealContiguousHandoff();
            return claimedContiguous is not null ? ClaimStatus.Retry : ClaimStatus.Stop;
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            active.UnsealContiguousHandoff();
            candidate.ReleasePin();
            return ClaimStatus.Stop;
        }

        promoted = candidate.PromoteContiguousFromSealedActive(active, isActiveCurrent);
        return promoted is not null ? ClaimStatus.Claimed : ClaimStatus.Stop;
    }

    private void ArmSlot(GaplessSlot slot)
    {
        Interlocked.Exchange(ref _nextSlot, slot)?.ReleasePin();
        if (Volatile.Read(ref _disposed) != 0)
            Interlocked.Exchange(ref _nextSlot, null)?.ReleasePin();
    }

    private bool ClearContiguousNext()
    {
        var current = Volatile.Read(ref _nextSlot);
        if (current is { IsContiguousHandoff: true }
            && ReferenceEquals(Interlocked.CompareExchange(ref _nextSlot, null, current), current))
        {
            current.ReleasePin();
            return true;
        }

        return false;
    }

    private ReplayGainResolution? TryGetActiveResolution()
    {
        if (!TryAcquireActivePin(out var active)) return null;
        try { return active.GainState.Resolution; }
        finally { active.ReleasePin(); }
    }

    private static TimeSpan ClampToDuration(TimeSpan pos, TimeSpan total)
    {
        if (pos < TimeSpan.Zero) return TimeSpan.Zero;
        if (total > TimeSpan.Zero && pos > total) return total;
        return pos;
    }
}
