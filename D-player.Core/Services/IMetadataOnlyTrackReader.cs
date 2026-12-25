using DPlayer.Models;

namespace DPlayer.Services;

/// <summary>
/// 可选的免封面元数据读取能力（internal），避免扩充公开接口 ITrackMetadataReader（维持 2 成员）。
/// </summary>
internal interface IMetadataOnlyTrackReader
{
    /// <summary>异步读标签但跳过内嵌封面字节。读失败返回 fallback Track（绝不抛）。</summary>
    Task<Track> ReadMetadataOnlyAsync(string filePath);
}
