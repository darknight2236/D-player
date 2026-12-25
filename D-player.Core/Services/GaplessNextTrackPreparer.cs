using DPlayer.Models;

namespace DPlayer.Services;

internal delegate bool TryArmNextCandidate(
    PlaybackChain targetChain,
    Track track,
    IAudioSource candidate,
    bool preferAlbumGain,
    long version,
    ReplayGainTrackData rgData,
    out ReplayGainConfigSnapshot? armedSnapshot);

/// <summary>
/// 无锁的下一曲后台预装载器：在线程池上打开候选音源、校验采样格式并解析 ReplayGain 数据，
/// 通过宿主回调在单锁 <c>_chainGate</c> 内完成原子装填与代际核验，绝不持有或暴露宿主锁。
/// </summary>
internal sealed class GaplessNextTrackPreparer
{
    private readonly IAudioSourceFactory _sourceFactory;
    private readonly Func<string, ReplayGainTrackData> _resolveReplayGainData;
    private readonly Func<ReplayGainConfigSnapshot> _ensureLatestReplayGainConfigSnapshot;
    private readonly Action<PlaybackChain, long> _clearNextIfVersionCurrent;
    private readonly TryArmNextCandidate _tryArmCandidate;

    /// <summary>最近一次后台预装载任务，供确定性单测无延时等待完成。</summary>
    private Task _pendingTask = Task.CompletedTask;

    public GaplessNextTrackPreparer(
        IAudioSourceFactory sourceFactory,
        Func<string, ReplayGainTrackData> resolveReplayGainData,
        Func<ReplayGainConfigSnapshot> ensureLatestReplayGainConfigSnapshot,
        Action<PlaybackChain, long> clearNextIfVersionCurrent,
        TryArmNextCandidate tryArmCandidate)
    {
        _sourceFactory = sourceFactory ?? throw new ArgumentNullException(nameof(sourceFactory));
        _resolveReplayGainData = resolveReplayGainData ?? throw new ArgumentNullException(nameof(resolveReplayGainData));
        _ensureLatestReplayGainConfigSnapshot = ensureLatestReplayGainConfigSnapshot ?? throw new ArgumentNullException(nameof(ensureLatestReplayGainConfigSnapshot));
        _clearNextIfVersionCurrent = clearNextIfVersionCurrent ?? throw new ArgumentNullException(nameof(clearNextIfVersionCurrent));
        _tryArmCandidate = tryArmCandidate ?? throw new ArgumentNullException(nameof(tryArmCandidate));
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
}
