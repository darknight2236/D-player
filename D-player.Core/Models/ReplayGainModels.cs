namespace DPlayer.Models;

/// <summary>
/// ReplayGain 响度均衡工作模式。
/// </summary>
public enum ReplayGainMode
{
    Off = 0,
    Auto = 1,
    Track = 2,
    Album = 3,
}

/// <summary>
/// <see cref="ReplayGainMode"/> 与配置字符串之间的容错转换辅助。
/// </summary>
public static class ReplayGainModes
{
    public static ReplayGainMode ParseOrDefault(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return ReplayGainMode.Off;

        var trimmed = value.Trim();
        if (trimmed.Equals("Auto", StringComparison.OrdinalIgnoreCase))
            return ReplayGainMode.Auto;
        if (trimmed.Equals("Track", StringComparison.OrdinalIgnoreCase))
            return ReplayGainMode.Track;
        if (trimmed.Equals("Album", StringComparison.OrdinalIgnoreCase))
            return ReplayGainMode.Album;

        return ReplayGainMode.Off;
    }

    public static string ToSettingValue(this ReplayGainMode mode) => mode switch
    {
        ReplayGainMode.Auto => "Auto",
        ReplayGainMode.Track => "Track",
        ReplayGainMode.Album => "Album",
        _ => "Off",
    };
}

/// <summary>
/// 当前曲目 ReplayGain 数据的来源标记。
/// </summary>
public enum ReplayGainDataSource
{
    None = 0,
    FileTag = 1,
    LocalCache = 2,
    Merged = 3,
}

/// <summary>
/// 经过边界校验与规范化后的运行时 ReplayGain 配置。
/// </summary>
public sealed record ReplayGainConfig
{
    private const double MinPreampDb = -12.0;
    private const double MaxPreampDb = 12.0;

    public ReplayGainMode Mode { get; init; } = ReplayGainMode.Off;
    public double PreampWithRgDb { get; init; } = 0.0;
    public double PreampWithoutRgDb { get; init; } = 0.0;
    public bool PreventClipping { get; init; } = true;

    public bool IsEnabled => Mode != ReplayGainMode.Off;

    public static ReplayGainConfig Create(
        ReplayGainMode mode,
        double preampWithRgDb,
        double preampWithoutRgDb,
        bool preventClipping) => new()
        {
            Mode = Enum.IsDefined(mode) ? mode : ReplayGainMode.Off,
            PreampWithRgDb = SanitizePreamp(preampWithRgDb),
            PreampWithoutRgDb = SanitizePreamp(preampWithoutRgDb),
            PreventClipping = preventClipping,
        };

    private static double SanitizePreamp(double value)
    {
        if (!double.IsFinite(value))
            return 0.0;

        var clamped = Math.Clamp(value, MinPreampDb, MaxPreampDb);
        return clamped == 0.0 ? 0.0 : clamped;
    }
}

/// <summary>
/// 单曲合并后的 ReplayGain 标签与缓存数据。
/// </summary>
public sealed record ReplayGainTrackData(
    double? TrackGainDb,
    double? TrackPeak,
    double? AlbumGainDb,
    double? AlbumPeak,
    ReplayGainDataSource TrackSource = ReplayGainDataSource.None,
    ReplayGainDataSource AlbumSource = ReplayGainDataSource.None)
{
    public static ReplayGainTrackData Empty { get; } = new(null, null, null, null);

    public bool HasTrackGain => TrackGainDb is double gain && double.IsFinite(gain);
    public bool HasAlbumGain => AlbumGainDb is double gain && double.IsFinite(gain);
    public bool HasAnyGain => HasTrackGain || HasAlbumGain;
}

/// <summary>
/// 单次 ReplayGain 增益计算结果（含模式回退与防削波状态）。
/// </summary>
public sealed record ReplayGainResolution(
    bool IsEnabled,
    ReplayGainMode RequestedMode,
    ReplayGainMode EffectiveMode,
    bool UsedAlbumFallbackToTrack,
    bool HasGainData,
    ReplayGainDataSource ActiveDataSource,
    double? RawGainDb,
    double? Peak,
    double PreampDb,
    double AppliedGainDb,
    float LinearGain,
    bool WasClippingPrevented)
{
    public static ReplayGainResolution Disabled { get; } = new(
        IsEnabled: false,
        RequestedMode: ReplayGainMode.Off,
        EffectiveMode: ReplayGainMode.Off,
        UsedAlbumFallbackToTrack: false,
        HasGainData: false,
        ActiveDataSource: ReplayGainDataSource.None,
        RawGainDb: null,
        Peak: null,
        PreampDb: 0.0,
        AppliedGainDb: 0.0,
        LinearGain: 1.0f,
        WasClippingPrevented: false);

    public bool IsBypass => !IsEnabled || Math.Abs(AppliedGainDb) < 0.005;
}

/// <summary>
/// 当前播放曲目的 ReplayGain 运行时快照。
/// </summary>
public sealed record ReplayGainPlaybackSnapshot(
    string? FilePath,
    ReplayGainTrackData TrackData,
    bool PreferAlbumGain,
    ReplayGainResolution Resolution)
{
    public static ReplayGainPlaybackSnapshot Empty { get; } = new(
        FilePath: null,
        TrackData: ReplayGainTrackData.Empty,
        PreferAlbumGain: false,
        Resolution: ReplayGainResolution.Disabled);
}

/// <summary>
/// replaygain-cache.json 中的单文件扫描结果条目。
/// </summary>
public sealed record ReplayGainCacheEntry(
    long FileSizeBytes,
    long LastWriteTimeUtcTicks,
    double? TrackGainDb,
    double? TrackPeak,
    double? AlbumGainDb,
    double? AlbumPeak,
    bool IsScanFailed = false);

/// <summary>
/// replaygain-cache.json 顶层持久化文档。
/// </summary>
public sealed record ReplayGainCacheDocument
{
    public int SchemaVersion { get; init; } = 1;
    public Dictionary<string, ReplayGainCacheEntry> Entries { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// 单次 ReplayGain 扫描任务中的分组单元（可选按专辑聚合）。
/// </summary>
public sealed record ReplayGainScanGroup(
    string? AlbumKey,
    bool ComputeAlbumGain,
    bool ForceRetryFailed,
    IReadOnlyList<string> FilePaths);

/// <summary>
/// ReplayGain 批量扫描请求。
/// </summary>
public sealed record ReplayGainScanRequest(IReadOnlyList<ReplayGainScanGroup> Groups);

/// <summary>
/// ReplayGain 后台扫描阶段。
/// </summary>
public enum ReplayGainScanPhase
{
    Idle = 0,
    Running = 1,
    Completed = 2,
    Canceled = 3,
}

/// <summary>
/// ReplayGain 后台扫描进度快照。
/// </summary>
public sealed record ReplayGainScanSnapshot(
    ReplayGainScanPhase Phase,
    int CompletedCount,
    int TotalCount,
    int ScannedCount,
    int SkippedCount,
    int FailedCount,
    string? CurrentTrackName,
    int CachedTrackCount)
{
    public static ReplayGainScanSnapshot Idle(int cachedTrackCount = 0) => new(
        Phase: ReplayGainScanPhase.Idle,
        CompletedCount: 0,
        TotalCount: 0,
        ScannedCount: 0,
        SkippedCount: 0,
        FailedCount: 0,
        CurrentTrackName: null,
        CachedTrackCount: cachedTrackCount);

    public bool IsScanning => Phase == ReplayGainScanPhase.Running;
}
