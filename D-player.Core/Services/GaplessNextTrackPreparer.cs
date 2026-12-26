using DPlayer.Models;
using DPlayer.Services.Audio;
using DPlayer.Services.Cue;

namespace DPlayer.Services;

internal enum ContiguousArmResult
{
    Armed,
    Stale,
    FallbackToOpen
}

internal delegate bool TryArmNextCandidate(
    PlaybackChain targetChain,
    Track track,
    IAudioSource candidate,
    bool preferAlbumGain,
    long version,
    ReplayGainTrackData rgData,
    out ReplayGainConfigSnapshot? armedSnapshot);

internal delegate ContiguousArmResult TryArmContiguousNextCandidate(
    PlaybackChain targetChain,
    Track track,
    SharedAudioSourceHandle expectedHandle,
    long nextStartFrame,
    long? nextEndFrame,
    bool preferAlbumGain,
    long version,
    ReplayGainTrackData rgData,
    out ReplayGainConfigSnapshot? armedSnapshot);

/// <summary>
/// 无锁的下一曲后台预装载器：优先尝试同物理音源的 CUE 连续无缝交接（零开流、零 Seek），
/// 否则在线程池上打开候选音源、校验采样格式并解析 ReplayGain 数据，
/// 通过宿主回调在单锁 <c>_chainGate</c> 内完成原子装填与代际核验，绝不持有或暴露宿主锁。
/// </summary>
internal sealed class GaplessNextTrackPreparer
{
    private readonly IAudioSourceFactory _sourceFactory;
    private readonly Func<string, ReplayGainTrackData> _resolveReplayGainData;
    private readonly Func<ReplayGainConfigSnapshot> _ensureLatestReplayGainConfigSnapshot;
    private readonly Action<PlaybackChain, long> _clearNextIfVersionCurrent;
    private readonly TryArmNextCandidate _tryArmCandidate;
    private readonly TryArmContiguousNextCandidate? _tryArmContiguousCandidate;

    /// <summary>最近一次后台预装载任务，供确定性单测无延时等待完成。</summary>
    private Task _pendingTask = Task.CompletedTask;

    public GaplessNextTrackPreparer(
        IAudioSourceFactory sourceFactory,
        Func<string, ReplayGainTrackData> resolveReplayGainData,
        Func<ReplayGainConfigSnapshot> ensureLatestReplayGainConfigSnapshot,
        Action<PlaybackChain, long> clearNextIfVersionCurrent,
        TryArmNextCandidate tryArmCandidate,
        TryArmContiguousNextCandidate? tryArmContiguousCandidate = null)
    {
        _sourceFactory = sourceFactory ?? throw new ArgumentNullException(nameof(sourceFactory));
        _resolveReplayGainData = resolveReplayGainData ?? throw new ArgumentNullException(nameof(resolveReplayGainData));
        _ensureLatestReplayGainConfigSnapshot = ensureLatestReplayGainConfigSnapshot ?? throw new ArgumentNullException(nameof(ensureLatestReplayGainConfigSnapshot));
        _clearNextIfVersionCurrent = clearNextIfVersionCurrent ?? throw new ArgumentNullException(nameof(clearNextIfVersionCurrent));
        _tryArmCandidate = tryArmCandidate ?? throw new ArgumentNullException(nameof(tryArmCandidate));
        _tryArmContiguousCandidate = tryArmContiguousCandidate;
    }

    internal Task PendingTask => Volatile.Read(ref _pendingTask);

    public Task PrepareAsync(
        PlaybackChain targetChain,
        Track track,
        bool preferAlbumGain,
        long version)
    {
        var task = Task.Run(() =>
        {
            if (_tryArmContiguousCandidate is not null
                && TryResolveContiguousSlice(
                    targetChain,
                    track.FilePath,
                    out var expectedHandle,
                    out var nextStartFrame,
                    out var nextEndFrame))
            {
                ReplayGainTrackData contiguousRgData;
                try
                {
                    contiguousRgData = _resolveReplayGainData(track.FilePath);
                }
                catch
                {
                    _clearNextIfVersionCurrent(targetChain, version);
                    return;
                }

                var result = _tryArmContiguousCandidate(
                    targetChain,
                    track,
                    expectedHandle!,
                    nextStartFrame,
                    nextEndFrame,
                    preferAlbumGain,
                    version,
                    contiguousRgData,
                    out var contiguousArmedSnapshot);

                if (result == ContiguousArmResult.Armed)
                {
                    var latestSnapshot = _ensureLatestReplayGainConfigSnapshot();
                    if (latestSnapshot.Version > contiguousArmedSnapshot!.Version)
                        targetChain.Gapless.UpdateReplayGainConfig(latestSnapshot.Config, latestSnapshot.Version);
                    return;
                }

                if (result == ContiguousArmResult.Stale)
                    return;
            }

            IAudioSource? candidate = null;
            ReplayGainTrackData rgData;
            try
            {
                candidate = _sourceFactory.Create(track.FilePath);
                if (!GaplessSampleProvider.IsFormatCompatible(
                        targetChain.Gapless.WaveFormat,
                        candidate.ToSampleProvider().WaveFormat))
                {
                    candidate.Dispose();
                    _clearNextIfVersionCurrent(targetChain, version);
                    return;
                }

                rgData = _resolveReplayGainData(track.FilePath);
            }
            catch
            {
                try { candidate?.Dispose(); } catch { }
                _clearNextIfVersionCurrent(targetChain, version);
                return;
            }

            bool armed = _tryArmCandidate(
                targetChain,
                track,
                candidate,
                preferAlbumGain,
                version,
                rgData,
                out var armedSnapshot);

            if (armed)
            {
                var latestSnapshot = _ensureLatestReplayGainConfigSnapshot();
                if (latestSnapshot.Version > armedSnapshot!.Version)
                    targetChain.Gapless.UpdateReplayGainConfig(latestSnapshot.Config, latestSnapshot.Version);
            }
            else
            {
                try { candidate.Dispose(); } catch { }
            }
        });

        Volatile.Write(ref _pendingTask, task);
        return task;
    }

    private bool TryResolveContiguousSlice(
        PlaybackChain targetChain,
        string candidatePath,
        out SharedAudioSourceHandle? expectedHandle,
        out long nextStartFrame,
        out long? nextEndFrame)
    {
        expectedHandle = null;
        nextStartFrame = 0;
        nextEndFrame = null;

        if (!TrackLocator.IsCueTrack(candidatePath)
            || !targetChain.Gapless.TrySnapshotActiveSlice(out var handle, out var activeSlice, out var format)
            || handle is null
            || !activeSlice.EndFrame.HasValue
            || activeSlice.EndFrame.Value <= activeSlice.StartFrame)
        {
            return false;
        }

        string nextPhysicalPath;
        long startCueFrames;
        long? endCueFrames;
        if (_sourceFactory is CompositeAudioSourceFactory composite)
        {
            if (!composite.TryResolveCueSlice(candidatePath, out nextPhysicalPath, out startCueFrames, out endCueFrames))
                return false;
        }
        else
        {
            if (!CueSheetCache.Default.TryGetTrack(candidatePath, out _, out var entry) || entry is null)
                return false;

            nextPhysicalPath = entry.AudioFilePath;
            startCueFrames = entry.StartCueFrames;
            endCueFrames = entry.EndCueFrames;
        }

        if (!GaplessSampleProvider.PathsEqual(activeSlice.PhysicalAudioPath, nextPhysicalPath))
            return false;

        int sampleRate = Math.Max(1, format.SampleRate);
        long computedStart = CompositeAudioSourceFactory.CueFramesToSampleFrames(Math.Max(0L, startCueFrames), sampleRate);
        if (computedStart != activeSlice.EndFrame.Value)
            return false;

        long? computedEnd = endCueFrames.HasValue
            ? Math.Max(computedStart, CompositeAudioSourceFactory.CueFramesToSampleFrames(Math.Max(0L, endCueFrames.Value), sampleRate))
            : null;

        expectedHandle = handle;
        nextStartFrame = computedStart;
        nextEndFrame = computedEnd;
        return true;
    }
}
