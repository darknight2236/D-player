using System.Globalization;

namespace DPlayer.Models;

/// <summary>
/// Phase 43 内置智能歌单预设类型。
/// </summary>
public enum SmartPlaylistPreset
{
    WholeLibrary,
    NeverPlayed,
    Played,
    MostPlayed,
    RecentlyAdded,
    NotPlayedFor,
}

/// <summary>
/// 智能歌单规则（1 个预设 + 至多 1 个可选整型参数 + 可选表头排序覆盖）。
/// </summary>
public sealed record SmartPlaylistRule(
    SmartPlaylistPreset Preset,
    int? Parameter = null,
    string? SortColumn = null,
    bool SortDescending = false);

/// <summary>
/// 智能歌单预设参数的单个固定下拉档位。
/// </summary>
public sealed record SmartPlaylistParameterOption(int? Value, string DisplayText);

/// <summary>
/// 智能歌单预设的元数据描述（展示名、参数标签、默认参数与可选档位列表）。
/// </summary>
public sealed record SmartPlaylistPresetDescriptor(
    SmartPlaylistPreset Preset,
    string DisplayName,
    string? ParameterLabel,
    int? DefaultParameter,
    IReadOnlyList<SmartPlaylistParameterOption> ParameterOptions);

/// <summary>
/// Phase 43 智能歌单预设目录、参数归一化与建议名称生成。
/// </summary>
public static class SmartPlaylistPresetCatalog
{
    private static readonly SmartPlaylistPresetDescriptor WholeLibraryDescriptor = new(
        Preset: SmartPlaylistPreset.WholeLibrary,
        DisplayName: "整个媒体库",
        ParameterLabel: null,
        DefaultParameter: null,
        ParameterOptions: Array.Empty<SmartPlaylistParameterOption>());

    private static readonly SmartPlaylistPresetDescriptor NeverPlayedDescriptor = new(
        Preset: SmartPlaylistPreset.NeverPlayed,
        DisplayName: "从没播放过的歌",
        ParameterLabel: null,
        DefaultParameter: null,
        ParameterOptions: Array.Empty<SmartPlaylistParameterOption>());

    private static readonly SmartPlaylistPresetDescriptor PlayedDescriptor = new(
        Preset: SmartPlaylistPreset.Played,
        DisplayName: "有播放记录的歌",
        ParameterLabel: "时间范围",
        DefaultParameter: null,
        ParameterOptions:
        [
            new(null, "不限"),
            new(7, "最近 7 天"),
            new(30, "最近 30 天"),
            new(90, "最近 90 天"),
            new(365, "最近 365 天"),
        ]);

    private static readonly SmartPlaylistPresetDescriptor MostPlayedDescriptor = new(
        Preset: SmartPlaylistPreset.MostPlayed,
        DisplayName: "最常播放的歌",
        ParameterLabel: "数量上限",
        DefaultParameter: 100,
        ParameterOptions:
        [
            new(25, "前 25 首"),
            new(50, "前 50 首"),
            new(100, "前 100 首"),
            new(200, "前 200 首"),
            new(500, "前 500 首"),
        ]);

    private static readonly SmartPlaylistPresetDescriptor RecentlyAddedDescriptor = new(
        Preset: SmartPlaylistPreset.RecentlyAdded,
        DisplayName: "最近添加的歌",
        ParameterLabel: "添加时间",
        DefaultParameter: 30,
        ParameterOptions:
        [
            new(7, "7 天内"),
            new(14, "14 天内"),
            new(30, "30 天内"),
            new(90, "90 天内"),
            new(180, "180 天内"),
            new(365, "365 天内"),
        ]);

    private static readonly SmartPlaylistPresetDescriptor NotPlayedForDescriptor = new(
        Preset: SmartPlaylistPreset.NotPlayedFor,
        DisplayName: "很久没听的歌",
        ParameterLabel: "未播放时长",
        DefaultParameter: 90,
        ParameterOptions:
        [
            new(30, "超过 30 天"),
            new(60, "超过 60 天"),
            new(90, "超过 90 天"),
            new(180, "超过 180 天"),
            new(365, "超过 365 天"),
        ]);

    public static IReadOnlyList<SmartPlaylistPresetDescriptor> All { get; } =
    [
        WholeLibraryDescriptor,
        NeverPlayedDescriptor,
        PlayedDescriptor,
        MostPlayedDescriptor,
        RecentlyAddedDescriptor,
        NotPlayedForDescriptor,
    ];

    public static SmartPlaylistPresetDescriptor GetDescriptor(SmartPlaylistPreset preset) =>
        TryGetDescriptor(preset, out var descriptor) ? descriptor : WholeLibraryDescriptor;

    public static SmartPlaylistRule CreateDefaultRule(SmartPlaylistPreset preset)
    {
        var descriptor = GetDescriptor(preset);
        return new SmartPlaylistRule(descriptor.Preset, descriptor.DefaultParameter);
    }

    public static bool TryNormalizeSortColumn(string? column, out string normalizedColumn)
    {
        if (string.IsNullOrWhiteSpace(column))
        {
            normalizedColumn = string.Empty;
            return false;
        }

        switch (column.Trim().ToUpperInvariant())
        {
            case "TRACKNUMBER":
                normalizedColumn = "TrackNumber";
                return true;
            case "TITLE":
                normalizedColumn = "Title";
                return true;
            case "ARTIST":
                normalizedColumn = "Artist";
                return true;
            case "ALBUM":
                normalizedColumn = "Album";
                return true;
            case "DURATION":
                normalizedColumn = "Duration";
                return true;
            default:
                normalizedColumn = string.Empty;
                return false;
        }
    }

    public static SmartPlaylistRule NormalizeRule(SmartPlaylistRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        string? normalizedSortColumn = TryNormalizeSortColumn(rule.SortColumn, out var canonicalColumn)
            ? canonicalColumn
            : null;
        bool normalizedSortDescending = normalizedSortColumn is not null && rule.SortDescending;

        if (!TryGetDescriptor(rule.Preset, out var descriptor))
            return new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary, null, normalizedSortColumn, normalizedSortDescending);

        int? normalizedParameter;
        if (descriptor.ParameterOptions.Count == 0)
        {
            normalizedParameter = null;
        }
        else
        {
            normalizedParameter = descriptor.DefaultParameter;
            foreach (var option in descriptor.ParameterOptions)
            {
                if (option.Value == rule.Parameter)
                {
                    normalizedParameter = rule.Parameter;
                    break;
                }
            }
        }

        if (rule.Parameter == normalizedParameter
            && string.Equals(rule.SortColumn, normalizedSortColumn, StringComparison.Ordinal)
            && rule.SortDescending == normalizedSortDescending)
        {
            return rule;
        }

        return new SmartPlaylistRule(descriptor.Preset, normalizedParameter, normalizedSortColumn, normalizedSortDescending);
    }

    public static string FormatSuggestedName(SmartPlaylistRule rule)
    {
        var normalized = NormalizeRule(rule);
        return normalized.Preset switch
        {
            SmartPlaylistPreset.WholeLibrary => "整个媒体库",
            SmartPlaylistPreset.NeverPlayed => "从没播放过的歌",
            SmartPlaylistPreset.Played => normalized.Parameter is int days
                ? string.Create(CultureInfo.InvariantCulture, $"有播放记录的歌 · 最近 {days} 天")
                : "有播放记录的歌",
            SmartPlaylistPreset.MostPlayed => string.Create(
                CultureInfo.InvariantCulture, $"最常播放的歌 · 前 {normalized.Parameter!.Value} 首"),
            SmartPlaylistPreset.RecentlyAdded => string.Create(
                CultureInfo.InvariantCulture, $"最近添加的歌 · {normalized.Parameter!.Value} 天内"),
            SmartPlaylistPreset.NotPlayedFor => string.Create(
                CultureInfo.InvariantCulture, $"很久没听的歌 · {normalized.Parameter!.Value} 天"),
            _ => "整个媒体库",
        };
    }

    private static bool TryGetDescriptor(
        SmartPlaylistPreset preset,
        out SmartPlaylistPresetDescriptor descriptor)
    {
        switch (preset)
        {
            case SmartPlaylistPreset.WholeLibrary:
                descriptor = WholeLibraryDescriptor;
                return true;
            case SmartPlaylistPreset.NeverPlayed:
                descriptor = NeverPlayedDescriptor;
                return true;
            case SmartPlaylistPreset.Played:
                descriptor = PlayedDescriptor;
                return true;
            case SmartPlaylistPreset.MostPlayed:
                descriptor = MostPlayedDescriptor;
                return true;
            case SmartPlaylistPreset.RecentlyAdded:
                descriptor = RecentlyAddedDescriptor;
                return true;
            case SmartPlaylistPreset.NotPlayedFor:
                descriptor = NotPlayedForDescriptor;
                return true;
            default:
                descriptor = WholeLibraryDescriptor;
                return false;
        }
    }
}
