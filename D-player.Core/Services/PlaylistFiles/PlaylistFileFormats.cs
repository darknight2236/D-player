using System.Collections.Generic;
using DPlayer.Models;

namespace DPlayer.Services.PlaylistFiles;

/// <summary>
/// 播放列表文件格式常量与后缀判定（Phase 18；Phase 49 起后缀集合单一事实源下沉至 <see cref="AudioConstants"/>）。
///
/// IsPlaylistFile 是静态而非实例方法：View 层拖拽判定（DragDropExtensions）
/// 不该为了一个后缀判断去 DI 取服务。
/// 后缀集合委托给 <see cref="AudioConstants.PlaylistExtensions"/>，DragDropExtensions.PlaylistFileExtensions 代理到这里。
/// </summary>
public static class PlaylistFileFormats
{
    /// <summary>支持的播放列表后缀（小写，含点）。顺序是公开契约，勿改。</summary>
    public static readonly IReadOnlyList<string> Extensions = AudioConstants.PlaylistExtensions;

    /// <summary>导入用文件对话框过滤器。</summary>
    public const string OpenFilter = "播放列表|*.m3u;*.m3u8;*.pls|所有文件|*.*";

    /// <summary>导出用保存对话框过滤器。</summary>
    public const string SaveFilter = "M3U8 播放列表|*.m3u8";

    public static bool IsPlaylistFile(string? path) => AudioConstants.IsPlaylistFile(path);
}
