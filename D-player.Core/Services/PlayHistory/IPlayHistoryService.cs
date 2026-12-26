using DPlayer.Models;

namespace DPlayer.Services.PlayHistory;

/// <summary>
/// 本地播放历史与曲目首次入库时间的内存快照、防抖落盘及变更通知服务抽象（Phase 43）。
/// </summary>
public interface IPlayHistoryService : IDisposable
{
    event Action? HistoryChanged;
    Task EnsureInitializedAsync(CancellationToken ct = default);
    PlayHistoryDocument GetSnapshot();
    void RecordCompletedPlay(string filePath, DateTime completedAtUtc);
    Task<bool> RecordLibrarySnapshotAsync(IReadOnlyList<Track> libraryTracks, bool completeBackfillIfPending, CancellationToken ct = default);
    Task FlushAsync(CancellationToken ct = default);
    Task CleanupAsync();
}
