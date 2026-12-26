namespace DPlayer.Models;

/// <summary>
/// play-history.json 中单首曲目的播放次数、最近完整播放时间与首次入库时间记录。
/// </summary>
public sealed record PlayHistoryEntry(
    int PlayCount,
    DateTime? LastPlayedUtc,
    DateTime? FirstSeenUtc);

/// <summary>
/// play-history.json 顶层持久化文档（Phase 43）。
/// </summary>
public sealed class PlayHistoryDocument
{
    public int SchemaVersion { get; init; } = 1;
    public bool BackfillCompleted { get; init; }
    public Dictionary<string, PlayHistoryEntry> Entries { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}
