using System.IO;
using DPlayer.Models;
using DPlayer.Services.Cue;

namespace DPlayer.Services;

/// <summary>
/// 按需只读曲目属性检视与资源管理器定位计划服务。
/// 单曲模式离 UI 线程深度读取底层音频规格、标签、外部 .cue 分轨双路径以及同源封面/歌词/ReplayGain；
/// 多曲模式走零逐轨解码快路径并对底层物理音频与 .cue 文件严格按大小写不敏感路径去重求和。
/// </summary>
public sealed partial class TrackInspectorService : ITrackInspectorService
{
    private const int OpusDefaultSampleRate = 48000;
    private const double CueFramesPerSecond = 75.0;
    private const string EmptyPlaceholder = "—";
    private const string MissingFileNotice = "文件不存在或无法读取";

    private readonly IReplayGainService _replayGainService;
    private readonly CueSheetCache _cueCache;
    private readonly LyricsService _lyricsService;

    public TrackInspectorService(
        IReplayGainService replayGainService,
        ISettingsPersistence? settingsPersistence = null)
        : this(replayGainService, settingsPersistence, CueSheetCache.Default)
    {
    }

    internal TrackInspectorService(
        IReplayGainService replayGainService,
        ISettingsPersistence? settingsPersistence,
        CueSheetCache cueCache)
    {
        ArgumentNullException.ThrowIfNull(replayGainService);
        ArgumentNullException.ThrowIfNull(cueCache);
        _replayGainService = replayGainService;
        _cueCache = cueCache;
        _lyricsService = new LyricsService(settingsPersistence, cueCache);
    }

    public Task<TrackInspectionResult> InspectAsync(IReadOnlyList<Track> tracks, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        if (tracks.Count == 0)
            throw new ArgumentException("At least one track must be provided for inspection.", nameof(tracks));

        for (int i = 0; i < tracks.Count; i++)
        {
            if (tracks[i] is null)
                throw new ArgumentException("Track list must not contain null elements.", nameof(tracks));
        }

        return Task.Run(() => InspectCoreAsync(tracks, ct), ct);
    }

    public ExplorerRevealPlan PlanRevealForTracks(IReadOnlyList<Track> tracks, Track? anchorTrack = null)
    {
        var paths = tracks?.Where(t => t is not null).Select(t => t.FilePath).ToArray() ?? [];
        return ExplorerRevealPlanner.PlanForTrackSelection(
            paths,
            anchorTrack?.FilePath,
            ResolveCueAudioPath);
    }

    public ExplorerRevealPlan PlanRevealForAlbum(IReadOnlyList<Track> albumTracks)
    {
        var paths = albumTracks?.Where(t => t is not null).Select(t => t.FilePath).ToArray() ?? [];
        return ExplorerRevealPlanner.PlanForAlbum(paths, ResolveCueAudioPath);
    }

    private string? ResolveCueAudioPath(string virtualPath)
        => _cueCache.TryGetTrack(virtualPath, out _, out var entry) ? entry?.AudioFilePath : null;

    private async Task<TrackInspectionResult> InspectCoreAsync(IReadOnlyList<Track> tracks, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await EnsureReplayGainCacheLoadedSafeAsync(ct).ConfigureAwait(false);

        if (tracks.Count == 1)
        {
            var single = await InspectSingleTrackAsync(tracks[0], ct).ConfigureAwait(false);
            return TrackInspectionResult.FromSingle(single);
        }

        var batch = InspectBatchTracks(tracks, ct);
        return TrackInspectionResult.FromBatch(batch);
    }

    private async Task<TrackPropertiesReport> InspectSingleTrackAsync(Track track, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        bool isCue = TrackLocator.TryParseCueTrack(track.FilePath, out var rawCuePath, out var parsedCueTrackNo);
        int? cueTrackNumber = isCue ? parsedCueTrackNo : null;

        CueSheet? cueSheet = null;
        CueTrackEntry? cueEntry = null;
        string? normalizedCuePath = null;
        FileInfo? cueFileInfo = null;
        string? physicalAudioPath;

        if (isCue)
        {
            normalizedCuePath = TryNormalizePath(rawCuePath) ?? rawCuePath;
            cueFileInfo = TryGetExistingFileInfo(normalizedCuePath);
            _cueCache.TryGetTrack(track.FilePath, out cueSheet, out cueEntry);
            if (cueSheet is null && !string.IsNullOrWhiteSpace(normalizedCuePath))
                _cueCache.TryGetSheet(normalizedCuePath, out cueSheet);

            physicalAudioPath = cueEntry?.AudioFilePath
                ?? TryInferDeclaredCueAudioPath(cueSheet, normalizedCuePath);
        }
        else
        {
            physicalAudioPath = TryNormalizePath(track.FilePath) ?? track.FilePath;
        }

        var normalizedAudioPath = TryNormalizePath(physicalAudioPath) ?? physicalAudioPath;
        var audioFileInfo = TryGetExistingFileInfo(normalizedAudioPath);
        bool audioExists = audioFileInfo is not null;

        ct.ThrowIfCancellationRequested();
        var atlTrack = audioExists ? TryOpenAtlTrack(audioFileInfo!.FullName) : null;
        bool hasValidAtl = atlTrack is not null
            && atlTrack.DurationMs > 0
            && !string.IsNullOrWhiteSpace(atlTrack.AudioFormat?.ShortName);

        var codecInfo = ResolveCodecDescriptor(normalizedAudioPath, atlTrack, hasValidAtl, audioExists);
        int? sampleRateHz = ResolveSampleRateHz(normalizedAudioPath, atlTrack, hasValidAtl, audioExists, track.SampleRate);
        int? bitDepth = hasValidAtl && atlTrack!.BitDepth > 0 ? atlTrack.BitDepth : null;

        TimeSpan wholeAudioDuration = hasValidAtl
            ? TimeSpan.FromMilliseconds(atlTrack!.DurationMs)
            : TimeSpan.Zero;
        TimeSpan effectiveDuration = ResolveEffectiveDuration(isCue, cueEntry, wholeAudioDuration, track.Duration);

        byte[]? embeddedArt = atlTrack is not null ? TryGetEmbeddedArt(atlTrack) : null;
        ExternalCoverMatch? externalCover = null;
        if (embeddedArt is not { Length: > 0 } && !string.IsNullOrWhiteSpace(normalizedAudioPath))
        {
            externalCover = FolderCoverArtResolver.TryResolveMatch(
                normalizedAudioPath,
                isCue ? normalizedCuePath : null);
        }

        byte[]? coverArtBytes = embeddedArt
            ?? externalCover?.Bytes
            ?? (track.AlbumArt is { Length: > 0 } ? track.AlbumArt : null);

        ct.ThrowIfCancellationRequested();
        var replayGainData = ResolveReplayGainSafe(track.FilePath);
        var lyricsInspection = await _lyricsService.InspectAsync(track.FilePath, ct).ConfigureAwait(false);

        var mergedTags = MergeBasicTags(track, isCue, cueTrackNumber, cueSheet, cueEntry, atlTrack);
        var heroPills = BuildSingleTrackHeroPills(
            isCue,
            cueTrackNumber,
            codecInfo,
            sampleRateHz,
            bitDepth,
            hasValidAtl ? atlTrack!.ChannelsArrangement : null,
            audioExists);

        var audioSection = BuildAudioSpecSection(
            isCue,
            cueEntry,
            wholeAudioDuration,
            effectiveDuration,
            codecInfo,
            sampleRateHz,
            bitDepth,
            atlTrack,
            hasValidAtl);

        var fileSection = isCue
            ? BuildCueDualFileSection(normalizedCuePath ?? rawCuePath, cueFileInfo, normalizedAudioPath, audioFileInfo)
            : BuildNormalFileSection(normalizedAudioPath ?? track.FilePath, audioFileInfo);

        var resourceSection = BuildLoudnessAndSidecarSection(
            replayGainData,
            embeddedArt,
            externalCover,
            track.AlbumArt,
            lyricsInspection);

        var metadataSections = BuildMetadataTagSections(mergedTags, atlTrack);

        return new TrackPropertiesReport(
            DialogTitle: isCue ? "曲目属性 · CUE 虚拟分轨" : "曲目属性",
            TrackPath: track.FilePath,
            IsCueTrack: isCue,
            CueTrackNumber: cueTrackNumber,
            HeroTitle: mergedTags.Title,
            HeroSubtitle: BuildHeroSubtitle(mergedTags.Artist, mergedTags.Album),
            CoverArtBytes: coverArtBytes,
            HeroPills: heroPills,
            AudioAndFileSections: [audioSection, fileSection, resourceSection],
            MetadataTagSections: metadataSections);
    }

    private async Task EnsureReplayGainCacheLoadedSafeAsync(CancellationToken ct)
    {
        try
        {
            await _replayGainService.EnsureCacheLoadedAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Cache read failure must never prevent properties inspection
        }
    }

    private ReplayGainTrackData ResolveReplayGainSafe(string filePath)
    {
        try
        {
            return _replayGainService.ResolveTrackData(filePath) ?? ReplayGainTrackData.Empty;
        }
        catch
        {
            return ReplayGainTrackData.Empty;
        }
    }

    private static string? TryInferDeclaredCueAudioPath(CueSheet? sheet, string? cuePath)
    {
        if (sheet is not { FileSections.Count: > 0 })
            return null;

        var section = sheet.FileSections[0];
        if (!string.IsNullOrWhiteSpace(section.ResolvedAudioFilePath))
            return section.ResolvedAudioFilePath;

        var dir = !string.IsNullOrWhiteSpace(cuePath) ? Path.GetDirectoryName(cuePath) : null;
        return !string.IsNullOrWhiteSpace(dir) && !string.IsNullOrWhiteSpace(section.DeclaredFileName)
            ? Path.Combine(dir, Path.GetFileName(section.DeclaredFileName))
            : null;
    }

    private static ATL.Track? TryOpenAtlTrack(string? audioFilePath)
    {
        if (string.IsNullOrWhiteSpace(audioFilePath))
            return null;

        try
        {
            return new ATL.Track(audioFilePath);
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? TryGetEmbeddedArt(ATL.Track? atlTrack)
    {
        if (atlTrack is null)
            return null;

        try
        {
            if (atlTrack.EmbeddedPictures.Count == 0)
                return null;

            var data = atlTrack.EmbeddedPictures[0].PictureData;
            return data is { Length: > 0 } ? data : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? TryNormalizePath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Contains(TrackLocator.Separator))
            return null;

        try
        {
            return Path.GetFullPath(rawPath.Trim());
        }
        catch
        {
            return null;
        }
    }

    private static FileInfo? TryGetExistingFileInfo(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return null;

        try
        {
            var info = new FileInfo(fullPath);
            return info.Exists ? info : null;
        }
        catch
        {
            return null;
        }
    }

    private static int? PositiveOrNull(int? value) => value is > 0 ? value : null;

    private static string? FirstNonEmpty(params ReadOnlySpan<string?> values)
    {
        foreach (var v in values)
        {
            if (!string.IsNullOrWhiteSpace(v))
                return v.Trim();
        }

        return null;
    }

    private static string? NullIfWhiteSpace(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value;
}
