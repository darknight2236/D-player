using System.Globalization;
using System.IO;
using DPlayer.Models;
using DPlayer.Services.Cue;

namespace DPlayer.Services;

public sealed partial class TrackInspectorService
{
    private static readonly (string Label, Func<ATL.Track, string?> Extractor, bool Monospace)[] ExtendedTagExtractors =
    [
        ("作曲", t => FirstNonEmpty(t.Composer, TryGetAdditionalField(t, "COMPOSER", "TCOM")), false),
        ("作词", t => FirstNonEmpty(t.Lyricist, TryGetAdditionalField(t, "LYRICIST", "TEXT", "WRITER")), false),
        ("指挥", t => NullIfWhiteSpace(t.Conductor), false),
        ("发行厂牌", t => FirstNonEmpty(t.Publisher, TryGetAdditionalField(t, "LABEL", "ORGANIZATION", "PUBLISHER", "TPUB")), false),
        ("版权", t => NullIfWhiteSpace(t.Copyright), false),
        ("目录编号", t => FirstNonEmpty(t.CatalogNumber, TryGetAdditionalField(t, "CATALOGNUMBER", "CATALOG", "CATALOGID")), false),
        ("ISRC", t => NullIfWhiteSpace(t.ISRC), true),
        ("BPM", t => t.BPM is > 0f ? FormatBpm(t.BPM.Value) : null, true),
        ("编码人员", t => NullIfWhiteSpace(t.EncodedBy), false),
        ("编码工具", t => FirstNonEmpty(t.Encoder, TryGetAdditionalField(t, "ENCODER", "TSSE", "TOOL")), false),
        ("注释", t => NullIfWhiteSpace(t.Comment), false),
    ];

    private TrackBatchPropertiesReport InspectBatchTracks(IReadOnlyList<Track> tracks, CancellationToken ct)
    {
        var trackPaths = new string[tracks.Count];
        TimeSpan totalDuration = TimeSpan.Zero;
        long totalPhysicalSizeBytes = 0;
        int distinctPhysicalFileCount = 0;
        int replayGainCoveredCount = 0;
        int cueTrackCount = 0;

        var seenPhysicalFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var distinctDirectories = new List<string>();
        var formatCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        var seenArtists = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var distinctArtists = new List<string>();
        bool hasMissingArtist = false;

        var seenAlbums = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var distinctAlbums = new List<string>();
        bool hasMissingAlbum = false;

        byte[]? batchCoverBytes = null;

        for (int i = 0; i < tracks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var track = tracks[i];
            trackPaths[i] = track.FilePath;

            if (batchCoverBytes is null && track.AlbumArt is { Length: > 0 })
                batchCoverBytes = track.AlbumArt;

            if (track.Duration > TimeSpan.Zero)
                totalDuration += track.Duration;

            if (ResolveReplayGainSafe(track.FilePath).HasAnyGain)
                replayGainCoveredCount++;

            CollectArtistAndAlbumBuckets(
                track,
                seenArtists,
                distinctArtists,
                ref hasMissingArtist,
                seenAlbums,
                distinctAlbums,
                ref hasMissingAlbum);

            if (TrackLocator.TryParseCueTrack(track.FilePath, out var rawCuePath, out _))
            {
                cueTrackCount++;
                var normalizedCue = TryNormalizePath(rawCuePath);
                AddDirectoryIfValid(normalizedCue, seenDirectories, distinctDirectories);
                AccumulatePhysicalFileOnce(normalizedCue, seenPhysicalFiles, ref distinctPhysicalFileCount, ref totalPhysicalSizeBytes);

                string? cueAudioPath = null;
                if (_cueCache.TryGetTrack(track.FilePath, out var sheet, out var entry))
                    cueAudioPath = entry?.AudioFilePath ?? TryInferDeclaredCueAudioPath(sheet, normalizedCue ?? rawCuePath);

                var normalizedCueAudio = TryNormalizePath(cueAudioPath);
                AddDirectoryIfValid(normalizedCueAudio, seenDirectories, distinctDirectories);
                AccumulatePhysicalFileOnce(normalizedCueAudio, seenPhysicalFiles, ref distinctPhysicalFileCount, ref totalPhysicalSizeBytes);

                var formatKey = NormalizeFormatBadgeFromPath(cueAudioPath ?? rawCuePath);
                formatCounts[formatKey] = formatCounts.GetValueOrDefault(formatKey) + 1;
            }
            else
            {
                var normalizedAudio = TryNormalizePath(track.FilePath);
                AddDirectoryIfValid(normalizedAudio, seenDirectories, distinctDirectories);
                AccumulatePhysicalFileOnce(normalizedAudio, seenPhysicalFiles, ref distinctPhysicalFileCount, ref totalPhysicalSizeBytes);

                var formatKey = NormalizeFormatBadgeFromPath(track.FilePath);
                formatCounts[formatKey] = formatCounts.GetValueOrDefault(formatKey) + 1;
            }
        }

        if (batchCoverBytes is null)
            batchCoverBytes = TryLoadFirstTrackFallbackCover(tracks[0]);

        string? commonDirectoryPath = distinctDirectories.Count == 1 ? distinctDirectories[0] : null;
        string commonArtistText = FormatCommonBucket(distinctArtists, hasMissingArtist, "未知艺术家", "多位艺术家", "位", out bool singleCommonArtist);
        string commonAlbumText = FormatCommonBucket(distinctAlbums, hasMissingAlbum, "未知专辑", "多张专辑", "张", out bool singleCommonAlbum);

        var heroPills = BuildBatchHeroPills(totalDuration, totalPhysicalSizeBytes, cueTrackCount);
        var summarySections = BuildBatchSummarySections(
            tracks.Count,
            distinctDirectories.Count,
            totalDuration,
            totalPhysicalSizeBytes,
            distinctPhysicalFileCount,
            formatCounts,
            cueTrackCount,
            replayGainCoveredCount,
            commonArtistText,
            singleCommonArtist,
            commonAlbumText,
            singleCommonAlbum,
            commonDirectoryPath);

        return new TrackBatchPropertiesReport(
            DialogTitle: $"曲目属性 · 已选 {tracks.Count} 首曲目",
            TrackCount: tracks.Count,
            TrackPaths: trackPaths,
            HeroTitle: $"已选 {tracks.Count} 首曲目",
            HeroSubtitle: $"{commonArtistText} · {commonAlbumText}",
            CoverArtBytes: batchCoverBytes,
            HeroPills: heroPills,
            TotalDuration: totalDuration,
            DistinctPhysicalFileCount: distinctPhysicalFileCount,
            TotalPhysicalSizeBytes: totalPhysicalSizeBytes,
            ReplayGainCoveredCount: replayGainCoveredCount,
            CommonDirectoryPath: commonDirectoryPath,
            SummarySections: summarySections);
    }

    private byte[]? TryLoadFirstTrackFallbackCover(Track firstTrack)
    {
        try
        {
            if (TrackLocator.TryParseCueTrack(firstTrack.FilePath, out var rawCuePath, out _))
            {
                var normalizedCue = TryNormalizePath(rawCuePath) ?? rawCuePath;
                if (_cueCache.TryGetTrack(firstTrack.FilePath, out _, out var entry) && entry is not null)
                {
                    var embedded = TryGetEmbeddedArt(TryOpenAtlTrack(entry.AudioFilePath));
                    return embedded ?? FolderCoverArtResolver.TryLoad(entry.AudioFilePath, normalizedCue);
                }

                return null;
            }

            var normalizedAudio = TryNormalizePath(firstTrack.FilePath);
            if (string.IsNullOrWhiteSpace(normalizedAudio) || !File.Exists(normalizedAudio))
                return null;

            var normalEmbedded = TryGetEmbeddedArt(TryOpenAtlTrack(normalizedAudio));
            return normalEmbedded ?? FolderCoverArtResolver.TryLoad(normalizedAudio);
        }
        catch
        {
            return null;
        }
    }

    private static IReadOnlyList<TrackHeroPill> BuildBatchHeroPills(
        TimeSpan totalDuration,
        long totalPhysicalSizeBytes,
        int cueTrackCount)
    {
        var pills = new List<TrackHeroPill>(3)
        {
            new($"共 {FormatDurationClock(totalDuration)}", IsAccent: true),
            new($"物理大小 {TrackPropertiesSummaryFormatter.FormatFileSize(totalPhysicalSizeBytes, includeExactBytes: false)}", IsAccent: false),
        };

        if (cueTrackCount > 0)
            pills.Add(new TrackHeroPill($"含 {cueTrackCount} 首 CUE 分轨", IsAccent: false));

        return pills;
    }

    private static IReadOnlyList<TrackPropertySection> BuildBatchSummarySections(
        int trackCount,
        int distinctDirectoryCount,
        TimeSpan totalDuration,
        long totalPhysicalSizeBytes,
        int distinctPhysicalFileCount,
        Dictionary<string, int> formatCounts,
        int cueTrackCount,
        int replayGainCoveredCount,
        string commonArtistText,
        bool singleCommonArtist,
        string commonAlbumText,
        bool singleCommonAlbum,
        string? commonDirectoryPath)
    {
        string selectionDistribution = distinctDirectoryCount <= 1
            ? $"{trackCount} 首 (同一目录)"
            : $"{trackCount} 首 (跨 {distinctDirectoryCount} 个目录)";

        string physicalSizeSummary = distinctPhysicalFileCount > 0
            ? $"{TrackPropertiesSummaryFormatter.FormatFileSize(totalPhysicalSizeBytes, includeExactBytes: true)} · 共 {distinctPhysicalFileCount} 个物理文件"
            : MissingFileNotice;

        var sortedFormats = formatCounts
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => $"{kv.Key} ({kv.Value} 首)");
        string formatSummary = string.Join("、", sortedFormats);
        if (cueTrackCount > 0)
            formatSummary = $"{formatSummary}（含 {cueTrackCount} 首 CUE 分轨）";

        var directoryRow = commonDirectoryPath is not null
            ? new TrackPropertyRow(
                "所在目录",
                commonDirectoryPath,
                UseMonospace: true,
                CopyText: commonDirectoryPath,
                RevealTargetPath: commonDirectoryPath)
            : new TrackPropertyRow(
                "所在目录",
                distinctDirectoryCount > 1 ? $"跨 {distinctDirectoryCount} 个不同文件夹" : EmptyPlaceholder);

        return
        [
            new TrackPropertySection(
                "多曲汇总统计",
                [
                    new TrackPropertyRow("选中曲目", selectionDistribution),
                    new TrackPropertyRow("总播放时长", FormatDurationClock(totalDuration), UseMonospace: true),
                    new TrackPropertyRow("物理文件总大小", physicalSizeSummary, UseMonospace: distinctPhysicalFileCount > 0),
                    new TrackPropertyRow("音频格式分布", string.IsNullOrEmpty(formatSummary) ? EmptyPlaceholder : formatSummary),
                    new TrackPropertyRow("响度覆盖度", $"{replayGainCoveredCount} / {trackCount} 首已具备 ReplayGain 数据", UseMonospace: true),
                ]),
            new TrackPropertySection(
                "公共元数据与目录",
                [
                    new TrackPropertyRow("艺术家", commonArtistText, CopyText: singleCommonArtist ? commonArtistText : null),
                    new TrackPropertyRow("专辑", commonAlbumText, CopyText: singleCommonAlbum ? commonAlbumText : null),
                    directoryRow,
                ]),
        ];
    }

    private static IReadOnlyList<TrackPropertySection> BuildMetadataTagSections(
        MergedBasicTags basic,
        ATL.Track? atlTrack)
    {
        var basicRows = new TrackPropertyRow[]
        {
            BuildCopyableTagRow("标题", basic.Title),
            BuildCopyableTagRow("艺术家", basic.Artist),
            BuildCopyableTagRow("专辑艺术家", basic.AlbumArtist),
            BuildCopyableTagRow("专辑", basic.Album),
            BuildCopyableTagRow("音轨号", FormatIndexAndTotal(basic.TrackNumber, basic.TrackTotal), monospace: true),
            BuildCopyableTagRow("碟号", FormatIndexAndTotal(basic.DiscNumber, basic.DiscTotal), monospace: true),
            BuildCopyableTagRow("年份", basic.Year is > 0 ? basic.Year.Value.ToString(CultureInfo.InvariantCulture) : null, monospace: true),
            BuildCopyableTagRow("流派", basic.Genre),
        };

        var sections = new List<TrackPropertySection>(2) { new("基础标签", basicRows) };

        if (atlTrack is not null)
        {
            var extendedRows = new List<TrackPropertyRow>();
            foreach (var (label, extractor, monospace) in ExtendedTagExtractors)
            {
                var raw = NullIfWhiteSpace(extractor(atlTrack))?.Trim();
                if (!string.IsNullOrEmpty(raw))
                    extendedRows.Add(new TrackPropertyRow(label, raw, UseMonospace: monospace, CopyText: raw));
            }

            if (extendedRows.Count > 0)
                sections.Add(new TrackPropertySection("制作与扩展标签", extendedRows));
        }

        return sections;
    }

    private static MergedBasicTags MergeBasicTags(
        Track track,
        bool isCue,
        int? cueTrackNumber,
        CueSheet? cueSheet,
        CueTrackEntry? cueEntry,
        ATL.Track? atlTrack)
    {
        if (isCue)
        {
            string cueTitle = FirstNonEmpty(cueEntry?.Title, track.Title, TrackLocator.GetDisplayFileName(track.FilePath)) ?? EmptyPlaceholder;
            string? cueArtist = FirstNonEmpty(cueEntry?.Artist, cueSheet?.AlbumPerformer, atlTrack?.Artist, track.Artist);
            string? cueAlbumArtist = FirstNonEmpty(cueSheet?.AlbumPerformer, atlTrack?.AlbumArtist);
            string? cueAlbum = FirstNonEmpty(cueEntry?.Album, cueSheet?.AlbumTitle, atlTrack?.Album, track.Album);
            int? cueTrackNo = PositiveOrNull(cueEntry?.TrackNumber) ?? PositiveOrNull(cueTrackNumber) ?? PositiveOrNull(track.TrackNumber);
            int? cueTrackTotal = PositiveOrNull(cueSheet?.Tracks.Count);
            int? cueDiscNo = PositiveOrNull(cueEntry?.DiscNumber) ?? PositiveOrNull(cueSheet?.DiscNumber) ?? PositiveOrNull(atlTrack?.DiscNumber) ?? PositiveOrNull(track.DiscNumber);
            int? cueDiscTotal = PositiveOrNull(atlTrack?.DiscTotal);
            int? cueYear = PositiveOrNull(cueEntry?.Year) ?? PositiveOrNull(cueSheet?.Year) ?? PositiveOrNull(atlTrack?.Year) ?? PositiveOrNull(track.Year);
            string? cueGenre = FirstNonEmpty(cueEntry?.Genre, cueSheet?.Genre, atlTrack?.Genre, track.Genre);

            return new MergedBasicTags(cueTitle, cueArtist, cueAlbumArtist, cueAlbum, cueTrackNo, cueTrackTotal, cueDiscNo, cueDiscTotal, cueYear, cueGenre);
        }

        var fileStem = Path.GetFileNameWithoutExtension(track.FilePath);
        var cleanAtlTitle = NullIfWhiteSpace(atlTrack?.Title)?.Trim();
        var cleanTrackTitle = NullIfWhiteSpace(track.Title)?.Trim();
        string title = !string.IsNullOrEmpty(cleanAtlTitle)
            && !string.Equals(cleanAtlTitle, fileStem, StringComparison.Ordinal)
            ? cleanAtlTitle
            : FirstNonEmpty(cleanTrackTitle, cleanAtlTitle, TrackLocator.GetDisplayFileName(track.FilePath)) ?? EmptyPlaceholder;
        string? artist = FirstNonEmpty(atlTrack?.Artist, track.Artist);
        string? albumArtist = NullIfWhiteSpace(atlTrack?.AlbumArtist)?.Trim();
        string? album = FirstNonEmpty(atlTrack?.Album, track.Album);
        int? trackNo = PositiveOrNull(atlTrack?.TrackNumber) ?? PositiveOrNull(track.TrackNumber);
        int? trackTotal = PositiveOrNull(atlTrack?.TrackTotal);
        int? discNo = PositiveOrNull(atlTrack?.DiscNumber) ?? PositiveOrNull(track.DiscNumber);
        int? discTotal = PositiveOrNull(atlTrack?.DiscTotal);
        int? year = PositiveOrNull(atlTrack?.Year) ?? PositiveOrNull(track.Year);
        string? genre = FirstNonEmpty(atlTrack?.Genre, track.Genre);

        return new MergedBasicTags(title, artist, albumArtist, album, trackNo, trackTotal, discNo, discTotal, year, genre);
    }

    private static TrackPropertyRow BuildCopyableTagRow(string label, string? rawValue, bool monospace = false)
    {
        var clean = NullIfWhiteSpace(rawValue)?.Trim();
        return string.IsNullOrEmpty(clean)
            ? new TrackPropertyRow(label, EmptyPlaceholder, UseMonospace: monospace)
            : new TrackPropertyRow(label, clean, UseMonospace: monospace, CopyText: clean);
    }

    private static string? FormatIndexAndTotal(int? index, int? total)
    {
        if (index is not > 0)
            return null;

        return total is > 0
            ? $"{index.Value.ToString(CultureInfo.InvariantCulture)} / {total.Value.ToString(CultureInfo.InvariantCulture)}"
            : index.Value.ToString(CultureInfo.InvariantCulture);
    }

    private static string FormatBpm(float bpm)
        => Math.Abs(bpm - MathF.Round(bpm)) < 0.01f
            ? ((int)MathF.Round(bpm)).ToString(CultureInfo.InvariantCulture)
            : bpm.ToString("0.##", CultureInfo.InvariantCulture);

    private static string? TryGetAdditionalField(ATL.Track track, params ReadOnlySpan<string> keys)
    {
        if (track.AdditionalFields is not { Count: > 0 } dict)
            return null;

        foreach (var key in keys)
        {
            if (dict.TryGetValue(key, out var exact) && !string.IsNullOrWhiteSpace(exact))
                return exact.Trim();

            foreach (var kv in dict)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(kv.Value))
                {
                    return kv.Value.Trim();
                }
            }
        }

        return null;
    }

    private static void CollectArtistAndAlbumBuckets(
        Track track,
        HashSet<string> seenArtists,
        List<string> distinctArtists,
        ref bool hasMissingArtist,
        HashSet<string> seenAlbums,
        List<string> distinctAlbums,
        ref bool hasMissingAlbum)
    {
        var artist = NullIfWhiteSpace(track.Artist)?.Trim();
        if (artist is null)
            hasMissingArtist = true;
        else if (seenArtists.Add(artist))
            distinctArtists.Add(artist);

        var album = NullIfWhiteSpace(track.Album)?.Trim();
        if (album is null)
            hasMissingAlbum = true;
        else if (seenAlbums.Add(album))
            distinctAlbums.Add(album);
    }

    private static string FormatCommonBucket(
        IReadOnlyList<string> distinctValues,
        bool hasMissing,
        string emptyFallback,
        string multiPrefix,
        string unit,
        out bool isSingleCommon)
    {
        if (distinctValues.Count == 1 && !hasMissing)
        {
            isSingleCommon = true;
            return distinctValues[0];
        }

        isSingleCommon = false;
        if (distinctValues.Count == 0)
            return emptyFallback;

        int totalBuckets = distinctValues.Count + (hasMissing ? 1 : 0);
        return $"{multiPrefix} ({totalBuckets} {unit})";
    }

    private static void AccumulatePhysicalFileOnce(
        string? normalizedPath,
        HashSet<string> seenPhysicalFiles,
        ref int distinctCount,
        ref long totalBytes)
    {
        var info = TryGetExistingFileInfo(normalizedPath);
        if (info is null || !seenPhysicalFiles.Add(info.FullName))
            return;

        distinctCount++;
        totalBytes += Math.Max(0L, info.Length);
    }

    private static void AddDirectoryIfValid(
        string? normalizedFilePath,
        HashSet<string> seenDirectories,
        List<string> distinctDirectories)
    {
        if (string.IsNullOrWhiteSpace(normalizedFilePath))
            return;

        var dir = Path.GetDirectoryName(normalizedFilePath);
        if (string.IsNullOrWhiteSpace(dir))
            return;

        var trimmed = Path.TrimEndingDirectorySeparator(dir);
        if (!string.IsNullOrWhiteSpace(trimmed) && seenDirectories.Add(trimmed))
            distinctDirectories.Add(trimmed);
    }

    private static string NormalizeFormatBadgeFromPath(string? path)
    {
        var ext = Path.GetExtension(path ?? string.Empty);
        if (string.IsNullOrWhiteSpace(ext))
            return "未知";

        var upper = ext.TrimStart('.').ToUpperInvariant();
        return upper == "AIF" ? "AIFF" : upper;
    }

    private sealed record MergedBasicTags(
        string Title,
        string? Artist,
        string? AlbumArtist,
        string? Album,
        int? TrackNumber,
        int? TrackTotal,
        int? DiscNumber,
        int? DiscTotal,
        int? Year,
        string? Genre);
}
