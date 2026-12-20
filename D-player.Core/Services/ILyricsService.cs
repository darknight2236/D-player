using System.Threading;
using System.Threading.Tasks;
using DPlayer.Models;

namespace DPlayer.Services;

/// <summary>纯本地歌词惰性加载服务（外部 .lrc 优先、内嵌标签回落）。</summary>
public interface ILyricsService
{
    Task<LyricsDocument> LoadAsync(string audioFilePath, CancellationToken ct = default);
}
