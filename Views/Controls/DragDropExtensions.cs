using System.Windows;
using DPlayer.Models;
using DPlayer.Services.PlaylistFiles;

namespace DPlayer.Views.Controls;

/// <summary>
/// 拖拽相关的 attached DependencyProperty 与静态辅助（Phase 5）。
///
/// IsDragOver: 由 PlaylistView code-behind 在 DragEnter/DragLeave 切换，
/// XAML 用 Style.Trigger 高亮根 Border 的 BorderBrush。
///
/// AudioExtensions: 代理到 Models.AudioConstants, 与 IFileDialogService 在 OpenFiles 中使用的过滤器
/// "*.mp3;*.wma;*.flac;*.aac;*.wav" 严格对齐，单一来源，避免漂移。
/// Phase 18 起 Drop 目标必须同时查 FilterAudioPaths 与 FilterPlaylistPaths，两个白名单互不重叠。
/// </summary>
public static class DragDropExtensions
{
    /// <summary>支持的音频后缀白名单（小写，含点）。代理到 Models.AudioConstants。</summary>
    public static readonly IReadOnlyList<string> AudioExtensions = AudioConstants.AudioExtensions;

    /// <summary>过滤一组路径，仅保留后缀在白名单中的（大小写不敏感）。文件夹/缺失文件会被自动剔除。</summary>
    public static IReadOnlyList<string> FilterAudioPaths(IEnumerable<string>? paths)
    {
        if (paths is null) return Array.Empty<string>();

        var result = new List<string>();
        foreach (var path in paths)
        {
            if (AudioConstants.IsAudioFile(path))
                result.Add(path);
        }
        return result;
    }

    /// <summary>过滤一组路径，仅保留受支持的实体音频或外部 .cue 文件（大小写不敏感）。</summary>
    public static IReadOnlyList<string> FilterAudioAndCuePaths(IEnumerable<string>? paths)
    {
        if (paths is null) return Array.Empty<string>();

        var result = new List<string>();
        foreach (var path in paths)
        {
            if (AudioConstants.IsSupportedInputFile(path))
                result.Add(path);
        }
        return result;
    }

    /// <summary>支持的播放列表后缀（Phase 18）。代理到 PlaylistFileFormats，单一来源避免漂移。</summary>
    public static readonly IReadOnlyList<string> PlaylistFileExtensions = PlaylistFileFormats.Extensions;

    /// <summary>过滤出播放列表文件（.m3u/.m3u8/.pls，大小写不敏感）。文件夹自动剔除。</summary>
    public static IReadOnlyList<string> FilterPlaylistPaths(IEnumerable<string>? paths)
    {
        if (paths is null) return Array.Empty<string>();

        var result = new List<string>();
        foreach (var path in paths)
        {
            if (PlaylistFileFormats.IsPlaylistFile(path)) result.Add(path);
        }
        return result;
    }

    // —— IsDragOver attached property ——

    public static readonly DependencyProperty IsDragOverProperty =
        DependencyProperty.RegisterAttached(
            "IsDragOver",
            typeof(bool),
            typeof(DragDropExtensions),
            new PropertyMetadata(false));

    public static void SetIsDragOver(DependencyObject element, bool value) =>
        element.SetValue(IsDragOverProperty, value);

    public static bool GetIsDragOver(DependencyObject element) =>
        (bool)element.GetValue(IsDragOverProperty);
}
