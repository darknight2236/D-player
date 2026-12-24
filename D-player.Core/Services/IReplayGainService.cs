using DPlayer.Models;

namespace DPlayer.Services;

/// <summary>
/// ReplayGain 运行时配置、曲目响度解析、播放上下文同步与手动后台扫描服务抽象。
/// </summary>
public interface IReplayGainService : IDisposable
{
    ReplayGainConfig Config { get; }
    ReplayGainScanSnapshot ScanSnapshot { get; }
    ReplayGainPlaybackSnapshot CurrentPlaybackState { get; }
    int CachedTrackCount { get; }

    void UpdateConfig(ReplayGainConfig config);
    Task EnsureCacheLoadedAsync(CancellationToken ct = default);
    ReplayGainTrackData ResolveTrackData(string filePath);

    void StageActivePlaybackContext(string filePath, bool preferAlbumGain);
    bool ConsumeActivePlaybackContext(string filePath);
    void StageNextPlaybackContext(string filePath, bool preferAlbumGain);
    bool ConsumeNextPlaybackContext(string filePath);

    void NotifyActiveContextChanged(bool preferAlbumGain);
    void UpdateNextPlaybackContext(string filePath, bool preferAlbumGain);
    void ReportActivePlaybackState(
        string? filePath,
        ReplayGainTrackData trackData,
        bool preferAlbumGain,
        ReplayGainResolution resolution);

    void EnqueueScan(ReplayGainScanRequest request);
    void CancelScan();
    Task ClearCacheAsync(CancellationToken ct = default);
    Task CleanupAsync();

    event Action<ReplayGainConfig>? ConfigChanged;
    event Action<bool>? ActiveContextChanged;
    event Action<string, bool>? NextContextChanged;
    event Action<ReplayGainPlaybackSnapshot>? ActivePlaybackStateChanged;
    event Action<IReadOnlySet<string>>? TrackDataUpdated;
    event Action<ReplayGainScanSnapshot>? ScanStateChanged;
}
