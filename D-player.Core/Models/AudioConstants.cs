using System.Collections.Frozen;
using System.IO;
using System.Linq;

namespace DPlayer.Models;

/// <summary>
/// 支持的音频后缀白名单(Phase 10)。
/// 从 Views/Controls/DragDropExtensions 提取到 Models 层, 让 Service 层可以引用而不违反依赖方向。
/// DragDropExtensions.AudioExtensions 改为代理到此常量。
/// Phase 29 Task 7 起后缀判定统一走 <see cref="IsAudioFile"/>（OrdinalIgnoreCase），
/// 对话框过滤器统一走 <see cref="FileDialogFilter"/>，消费点不再各自维护 HashSet/循环。
/// </summary>
public static class AudioConstants
{
    /// <summary>支持的音频后缀白名单（小写，含点）。</summary>
    public static readonly IReadOnlyList<string> AudioExtensions = new[]
    {
        ".mp3", ".wma", ".flac", ".aac", ".wav", ".m4a", ".ogg", ".opus", ".aiff", ".aif"
    };

    /// <summary>外部 CUE 分轨索引文件后缀（小写，含点）。</summary>
    public const string CueExtension = ".cue";

    /// <summary>支持的播放列表文件后缀白名单（小写，含点）。顺序是公开契约，勿改。</summary>
    public static readonly IReadOnlyList<string> PlaylistExtensions = new[]
    {
        ".m3u", ".m3u8", ".pls"
    };

    /// <summary>向 Windows Shell OpenWith 登记的全部受支持文件后缀（10 音频 + .cue + 3 播放列表，共 14 项）。</summary>
    public static readonly IReadOnlyList<string> AllOpenWithExtensions =
        [.. AudioExtensions, CueExtension, .. PlaylistExtensions];

    private static readonly FrozenSet<string> AudioExtensionSet =
        AudioExtensions.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> PlaylistExtensionSet =
        PlaylistExtensions.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>文件对话框过滤器（与 <see cref="AudioExtensions"/> 及 <see cref="CueExtension"/> 严格对齐）。</summary>
    public const string FileDialogFilter =
        "Audio & CUE Files|*.mp3;*.wma;*.flac;*.aac;*.wav;*.m4a;*.ogg;*.opus;*.aiff;*.aif;*.cue";

    /// <summary>
    /// 路径后缀是否在实体音频白名单中（大小写不敏感；空/无后缀、.cue 及含 | 的虚拟路径返回 false）。
    /// 只按后缀判定、不检查文件系统：名为 x.mp3 的目录同样返回 true。
    /// </summary>
    public static bool IsAudioFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('|')) return false;
        var ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && AudioExtensionSet.Contains(ext);
    }

    /// <summary>
    /// 路径是否为外部 .cue 物理文件（大小写不敏感；空或含 | 的虚拟路径返回 false）。
    /// </summary>
    public static bool IsCueFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('|')) return false;
        return string.Equals(Path.GetExtension(path), CueExtension, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 路径后缀是否在播放列表文件白名单中（大小写不敏感；空/无后缀或含 | 的虚拟路径返回 false）。
    /// </summary>
    public static bool IsPlaylistFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('|')) return false;
        var ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && PlaylistExtensionSet.Contains(ext);
    }

    /// <summary>路径是否为受支持的外部输入文件（实体音频文件或 .cue 物理文件）。</summary>
    public static bool IsSupportedInputFile(string? path) => IsAudioFile(path) || IsCueFile(path);
}
