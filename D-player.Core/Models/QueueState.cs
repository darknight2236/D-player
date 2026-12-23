namespace DPlayer.Models;

/// <summary>
/// v3 队列持久化快照(Phase 10)。包含所有命名歌单 + "正在播放"指针。
/// 历史: v1 仅承载单一队列, 由 JsonPlaylistService.LoadAsync 一次性迁移到 v2;
/// v2→v3 新增 Playlist.SourceFolder, 无迁移(缺失字段反序列化为 null)。
/// SchemaVersion 永远写 3; ViewedPlaylistId 不持久化; LibraryPlayback 是向后兼容的加法字段（旧文件缺失为 null）。
/// </summary>
public sealed record QueueState
{
    public int SchemaVersion { get; init; } = 3;
    public IReadOnlyList<Playlist> Playlists { get; init; } = Array.Empty<Playlist>();
    public string CurrentPlaylistId { get; init; } = string.Empty;

    /// <summary>全局随机模式（所有歌单共享）；v3 缺失时反序列化为 false。</summary>
    public bool ShuffleEnabled { get; init; }

    /// <summary>全局循环模式（所有歌单共享）；v3 缺失时反序列化为 Off。</summary>
    public RepeatMode RepeatMode { get; init; }

    /// <summary>库播放队列（Phase 24）；null = 尚未从库中播放过。</summary>
    public Playlist? LibraryPlayback { get; init; }

    /// <summary>Phase 38: 待播插队列表（文件路径顺序）；旧文件缺失反序列化为 null。</summary>
    public IReadOnlyList<string>? UpNextItems { get; init; }

    /// <summary>Phase 38: 关闭时若正在播放插队曲，记录其文件路径以支持无缝断点续播；否则为 null。</summary>
    public string? ActiveUpNextPath { get; init; }
}
