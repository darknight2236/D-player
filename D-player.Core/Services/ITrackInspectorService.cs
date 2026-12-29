using DPlayer.Models;

namespace DPlayer.Services;

/// <summary>
/// 曲目深度属性检视与资源管理器文件定位计划服务契约。
/// </summary>
public interface ITrackInspectorService
{
    Task<TrackInspectionResult> InspectAsync(IReadOnlyList<Track> tracks, CancellationToken ct = default);

    ExplorerRevealPlan PlanRevealForTracks(IReadOnlyList<Track> tracks, Track? anchorTrack = null);

    ExplorerRevealPlan PlanRevealForAlbum(IReadOnlyList<Track> albumTracks);
}
