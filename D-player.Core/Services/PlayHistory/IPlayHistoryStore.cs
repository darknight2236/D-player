using DPlayer.Models;

namespace DPlayer.Services.PlayHistory;

/// <summary>
/// play-history.json 的本地持久化存储抽象（Phase 43）。
/// </summary>
public interface IPlayHistoryStore : IDisposable
{
    string NormalizeKey(string filePath);
    Task<PlayHistoryDocument> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(PlayHistoryDocument document, CancellationToken ct = default);
}
