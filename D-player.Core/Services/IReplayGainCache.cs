using DPlayer.Models;

namespace DPlayer.Services;

/// <summary>
/// replaygain-cache.json 的本地 ReplayGain 扫描缓存抽象。
/// 契约：LoadAsync 绝不抛（缺失/损坏/版本不匹配返回空文档且不覆盖原文件），SaveAsync / ClearAsync 遇 IO 失败抛出。
/// </summary>
public interface IReplayGainCache : IDisposable
{
    Task<ReplayGainCacheDocument> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(ReplayGainCacheDocument document, CancellationToken ct = default);
    Task ClearAsync(CancellationToken ct = default);
    string NormalizeKey(string filePath);
}
