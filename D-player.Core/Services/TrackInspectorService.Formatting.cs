using System.Globalization;
using System.IO;
using DPlayer.Models;
using DPlayer.Services.Cue;

namespace DPlayer.Services;

public sealed partial class TrackInspectorService
{
    internal static string FormatReplayGainSource(ReplayGainDataSource source) => source switch
    {
        ReplayGainDataSource.FileTag => "内嵌标签",
        ReplayGainDataSource.LocalCache => "本地缓存",
        ReplayGainDataSource.Merged => "混合来源",
        _ => "未扫描 / 无标签",
    };

    private static IReadOnlyList<TrackHeroPill> BuildSingleTrackHeroPills(
        bool isCue,
        int? cueTrackNumber,
        CodecDescriptor codecInfo,
        int? sampleRateHz,
        int? bitDepth,
        ATL.ChannelsArrangements.ChannelsArrangement? channels,
        bool audioExists)
    {
        var pills = new List<TrackHeroPill>(4);

        if (isCue && cueTrackNumber is > 0)
        {
            pills.Add(new TrackHeroPill(
                $"CUE 分轨 #{cueTrackNumber.Value.ToString("D2", CultureInfo.InvariantCulture)}",
                IsAccent: true));
        }

        if (!string.IsNullOrWhiteSpace(codecInfo.HeroPillText))
            pills.Add(new TrackHeroPill(codecInfo.HeroPillText, IsAccent: pills.Count == 0 && audioExists));

        if (sampleRateHz is > 0)
        {
            var srText = FormatSampleRateKhz(sampleRateHz.Value);
            var srPill = bitDepth is > 0 ? $"{srText} · {bitDepth.Value}-bit" : srText;
            pills.Add(new TrackHeroPill(srPill, IsAccent: false));
        }

        var channelShort = FormatChannelShort(channels);
        if (channelShort is not null)
            pills.Add(new TrackHeroPill(channelShort, IsAccent: false));

        return pills;
    }

    private static TrackPropertySection BuildAudioSpecSection(
        bool isCue,
        CueTrackEntry? cueEntry,
        TimeSpan wholeAudioDuration,
        TimeSpan effectiveDuration,
        CodecDescriptor codecInfo,
        int? sampleRateHz,
        int? bitDepth,
        ATL.Track? atlTrack,
        bool hasValidAtl)
    {
        var rows = new List<TrackPropertyRow>(8);

        if (isCue)
        {
            rows.Add(new TrackPropertyRow(
                "分轨区间",
                FormatCueSliceRange(cueEntry, wholeAudioDuration, effectiveDuration),
                UseMonospace: true));
            rows.Add(new TrackPropertyRow(
                "CUE 帧范围",
                FormatCueFrameRange(cueEntry, wholeAudioDuration),
                UseMonospace: true));
        }

        rows.Add(new TrackPropertyRow("编码格式", codecInfo.DetailText));
        rows.Add(new TrackPropertyRow("采样率 / 位深", FormatSampleRateAndBitDepth(sampleRateHz, bitDepth), UseMonospace: true));
        rows.Add(new TrackPropertyRow("平均码率", FormatBitrate(atlTrack, hasValidAtl, isCue), UseMonospace: true));
        rows.Add(new TrackPropertyRow("声道布局", FormatChannelDetail(hasValidAtl ? atlTrack!.ChannelsArrangement : null)));
        rows.Add(new TrackPropertyRow("时长 / 总采样", FormatDurationAndSamples(effectiveDuration, sampleRateHz), UseMonospace: true));
        rows.Add(new TrackPropertyRow("标签容器", FormatMetadataContainers(atlTrack, hasValidAtl)));

        return new TrackPropertySection(isCue ? "分轨区间与音频规格" : "音频规格", rows);
    }

    private static TrackPropertySection BuildNormalFileSection(string displayPath, FileInfo? audioFileInfo)
    {
        bool exists = audioFileInfo is not null;
        string sizeValue = exists
            ? TrackPropertiesSummaryFormatter.FormatFileSize(audioFileInfo!.Length, includeExactBytes: true)
            : MissingFileNotice;
        string modifiedValue = exists
            ? audioFileInfo!.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            : EmptyPlaceholder;

        return new TrackPropertySection(
            "文件信息",
            [
                new TrackPropertyRow(
                    "文件路径",
                    displayPath,
                    UseMonospace: true,
                    CopyText: displayPath,
                    RevealTargetPath: exists ? displayPath : null),
                new TrackPropertyRow("文件大小", sizeValue, UseMonospace: exists),
                new TrackPropertyRow("修改时间", modifiedValue, UseMonospace: true),
            ]);
    }

    private static TrackPropertySection BuildCueDualFileSection(
        string cueDisplayPath,
        FileInfo? cueFileInfo,
        string? audioDisplayPath,
        FileInfo? audioFileInfo)
    {
        bool cueExists = cueFileInfo is not null;
        bool audioExists = audioFileInfo is not null && !string.IsNullOrWhiteSpace(audioDisplayPath);
        string resolvedAudioText = !string.IsNullOrWhiteSpace(audioDisplayPath)
            ? audioDisplayPath
            : "未解析到底层音频文件";

        string sizeText = audioExists
            ? (cueExists
                ? $"{TrackPropertiesSummaryFormatter.FormatFileSize(audioFileInfo!.Length)} · CUE {TrackPropertiesSummaryFormatter.FormatFileSize(cueFileInfo!.Length, includeExactBytes: false)}"
                : TrackPropertiesSummaryFormatter.FormatFileSize(audioFileInfo!.Length))
            : MissingFileNotice;

        string modifiedText = audioFileInfo?.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            ?? cueFileInfo?.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            ?? EmptyPlaceholder;

        return new TrackPropertySection(
            "双路径文件定位",
            [
                new TrackPropertyRow(
                    "CUE 索引文件",
                    cueDisplayPath,
                    UseMonospace: true,
                    CopyText: cueDisplayPath,
                    RevealTargetPath: cueExists ? cueDisplayPath : null),
                new TrackPropertyRow(
                    "底层整轨音频",
                    resolvedAudioText,
                    UseMonospace: true,
                    CopyText: !string.IsNullOrWhiteSpace(audioDisplayPath) ? audioDisplayPath : null,
                    RevealTargetPath: audioExists ? audioDisplayPath : null),
                new TrackPropertyRow("整轨物理大小", sizeText, UseMonospace: audioExists),
                new TrackPropertyRow("修改时间", modifiedText, UseMonospace: true),
            ]);
    }

    private static TrackPropertySection BuildLoudnessAndSidecarSection(
        ReplayGainTrackData rgData,
        byte[]? embeddedArt,
        ExternalCoverMatch? externalCover,
        byte[]? fallbackTrackArt,
        LyricsSourceInspection lyricsInfo)
    {
        var coverRow = BuildCoverSourceRow(embeddedArt, externalCover, fallbackTrackArt);
        var lyricsRow = BuildLyricsSourceRow(lyricsInfo);

        return new TrackPropertySection(
            "响度与附属资源",
            [
                new TrackPropertyRow(
                    "单曲响度",
                    FormatReplayGainRowValue(rgData.HasTrackGain, rgData.TrackGainDb, rgData.TrackPeak, rgData.TrackSource),
                    UseMonospace: rgData.HasTrackGain),
                new TrackPropertyRow(
                    "专辑响度",
                    FormatReplayGainRowValue(rgData.HasAlbumGain, rgData.AlbumGainDb, rgData.AlbumPeak, rgData.AlbumSource),
                    UseMonospace: rgData.HasAlbumGain),
                coverRow,
                lyricsRow,
            ]);
    }

    private static TrackPropertyRow BuildCoverSourceRow(
        byte[]? embeddedArt,
        ExternalCoverMatch? externalCover,
        byte[]? fallbackTrackArt)
    {
        if (embeddedArt is { Length: > 0 })
        {
            var probe = ImageHeaderProbe.TryProbe(embeddedArt);
            return new TrackPropertyRow("封面来源", $"内嵌封面 ({FormatImageSpecSummary(probe, embeddedArt.LongLength)})");
        }

        if (externalCover is { FilePath: var coverPath, Bytes: { Length: > 0 } coverBytes })
        {
            var probe = ImageHeaderProbe.TryProbe(coverBytes);
            var fileName = Path.GetFileName(coverPath);
            return new TrackPropertyRow(
                "封面来源",
                $"同目录外部封面 · {fileName} ({FormatImageSpecSummary(probe, coverBytes.LongLength)})",
                RevealTargetPath: coverPath);
        }

        if (fallbackTrackArt is { Length: > 0 })
        {
            var probe = ImageHeaderProbe.TryProbe(fallbackTrackArt);
            return new TrackPropertyRow("封面来源", $"内存缓存封面 ({FormatImageSpecSummary(probe, fallbackTrackArt.LongLength)})");
        }

        return new TrackPropertyRow("封面来源", "无封面");
    }

    private static string FormatImageSpecSummary(ImageProbeInfo? probe, long byteLength)
    {
        var sizeStr = TrackPropertiesSummaryFormatter.FormatFileSize(byteLength, includeExactBytes: false);
        if (probe is { Width: int w, Height: int h, FormatName: var fmt })
            return $"{fmt} · {w} × {h} · {sizeStr}";
        if (probe is { FormatName: var fmtOnly } && !string.IsNullOrWhiteSpace(fmtOnly))
            return $"{fmtOnly} · {sizeStr}";
        return sizeStr;
    }

    private static TrackPropertyRow BuildLyricsSourceRow(LyricsSourceInspection info)
    {
        if (info.Source == LyricsSource.SidecarLrc && info.LineCount > 0)
        {
            string prefix = info.IsFromConfiguredLyricsFolder ? "歌词目录外部 .lrc" : "同目录外部 .lrc";
            string fileName = !string.IsNullOrWhiteSpace(info.SidecarFilePath)
                ? Path.GetFileName(info.SidecarFilePath)
                : string.Empty;
            string detail = FormatLyricsDetail(info.Kind, info.LineCount, info.HasTranslation);
            string display = !string.IsNullOrEmpty(fileName)
                ? $"{prefix} · {fileName} ({detail})"
                : $"{prefix} ({detail})";

            return new TrackPropertyRow("歌词来源", display, RevealTargetPath: info.SidecarFilePath);
        }

        if (info.Source == LyricsSource.EmbeddedTag && info.LineCount > 0)
        {
            string detail = FormatLyricsDetail(info.Kind, info.LineCount, info.HasTranslation);
            return new TrackPropertyRow("歌词来源", $"音频内嵌歌词标签 ({detail})");
        }

        return new TrackPropertyRow("歌词来源", "未找到本地歌词");
    }

    private static string FormatLyricsDetail(LyricsKind kind, int lineCount, bool hasTranslation) => kind switch
    {
        LyricsKind.Synced when hasTranslation => $"双语同步 · {lineCount} 行",
        LyricsKind.Synced => $"单语同步 · {lineCount} 行",
        _ => $"纯文本非同步 · {lineCount} 行",
    };

    private static CodecDescriptor ResolveCodecDescriptor(
        string? physicalAudioPath,
        ATL.Track? atlTrack,
        bool hasValidAtl,
        bool audioExists)
    {
        var ext = Path.GetExtension(physicalAudioPath ?? string.Empty).ToLowerInvariant();
        string extBadge = NormalizeFormatBadgeFromPath(physicalAudioPath);

        if (!audioExists)
        {
            string pill = !string.IsNullOrWhiteSpace(extBadge) && extBadge != "未知"
                ? $"{extBadge} · 文件缺失"
                : "文件缺失";
            string detail = !string.IsNullOrWhiteSpace(extBadge) && extBadge != "未知"
                ? $"{extBadge} ({MissingFileNotice})"
                : MissingFileNotice;
            return new CodecDescriptor(pill, detail);
        }

        if (!hasValidAtl || atlTrack is null)
        {
            string pill = !string.IsNullOrWhiteSpace(extBadge) && extBadge != "未知"
                ? $"{extBadge} · 无法解析"
                : "无法解析";
            string detail = !string.IsNullOrWhiteSpace(extBadge) && extBadge != "未知"
                ? $"{extBadge} (无法解析音频头)"
                : "无法解析音频头";
            return new CodecDescriptor(pill, detail);
        }

        bool isLossless = atlTrack.CodecFamily == 1;
        string familyLabel = isLossless ? "无损" : "有损";
        string afName = atlTrack.AudioFormat?.Name ?? string.Empty;
        string dataName = atlTrack.AudioFormat?.DataFormat?.Name ?? string.Empty;

        return ext switch
        {
            ".flac" => new("FLAC · 无损", "FLAC (Free Lossless Audio Codec · 无损)"),
            ".wav" => new($"WAV · {familyLabel}", $"WAV / PCM ({familyLabel})"),
            ".aiff" or ".aif" => new($"AIFF · {familyLabel}", $"AIFF / PCM ({familyLabel})"),
            ".mp3" => new("MP3 · 有损", "MP3 / MPEG Audio Layer III (有损)"),
            ".aac" => new("AAC · 有损", "AAC (Advanced Audio Coding · 有损)"),
            ".m4a" => isLossless
                || afName.Contains("ALAC", StringComparison.OrdinalIgnoreCase)
                || afName.Contains("Apple Lossless", StringComparison.OrdinalIgnoreCase)
                || dataName.Contains("ALAC", StringComparison.OrdinalIgnoreCase)
                || dataName.Contains("Apple Lossless", StringComparison.OrdinalIgnoreCase)
                ? new("ALAC · 无损", "ALAC / M4A (Apple Lossless · 无损)")
                : new("AAC · 有损", "AAC / M4A (有损)"),
            ".ogg" => afName.Contains("Opus", StringComparison.OrdinalIgnoreCase)
                || dataName.Contains("Opus", StringComparison.OrdinalIgnoreCase)
                ? new("Ogg Opus · 有损", "Ogg Opus (有损)")
                : new("Ogg Vorbis · 有损", "Ogg Vorbis (有损)"),
            ".opus" => new("Opus · 有损", "Ogg Opus (有损)"),
            ".wma" => isLossless
                ? new("WMA Lossless · 无损", "WMA Lossless (无损)")
                : new("WMA · 有损", "Windows Media Audio (有损)"),
            _ => new($"{extBadge} · {familyLabel}", $"{FirstNonEmpty(afName, extBadge)} ({familyLabel})"),
        };
    }

    private static int? ResolveSampleRateHz(
        string? physicalAudioPath,
        ATL.Track? atlTrack,
        bool hasValidAtl,
        bool audioExists,
        int? fallbackSampleRate)
    {
        if (hasValidAtl && atlTrack!.SampleRate > 0)
            return (int)Math.Round(atlTrack.SampleRate);

        if (audioExists && string.Equals(Path.GetExtension(physicalAudioPath), ".opus", StringComparison.OrdinalIgnoreCase))
            return OpusDefaultSampleRate;

        return fallbackSampleRate is > 0 ? fallbackSampleRate : null;
    }

    private static TimeSpan ResolveEffectiveDuration(
        bool isCue,
        CueTrackEntry? cueEntry,
        TimeSpan wholeAudioDuration,
        TimeSpan fallbackDuration)
    {
        if (!isCue)
            return wholeAudioDuration > TimeSpan.Zero ? wholeAudioDuration : fallbackDuration;

        if (cueEntry is null)
            return fallbackDuration;

        var start = cueEntry.StartTime < TimeSpan.Zero ? TimeSpan.Zero : cueEntry.StartTime;
        if (cueEntry.EndTime is { } end)
        {
            var clampedEnd = wholeAudioDuration > TimeSpan.Zero && end > wholeAudioDuration ? wholeAudioDuration : end;
            return clampedEnd > start ? clampedEnd - start : TimeSpan.Zero;
        }

        return wholeAudioDuration > start ? wholeAudioDuration - start : fallbackDuration;
    }

    private static string FormatCueSliceRange(
        CueTrackEntry? cueEntry,
        TimeSpan wholeAudioDuration,
        TimeSpan effectiveDuration)
    {
        if (cueEntry is null)
            return EmptyPlaceholder;

        var start = cueEntry.StartTime < TimeSpan.Zero ? TimeSpan.Zero : cueEntry.StartTime;
        TimeSpan? end = cueEntry.EndTime;
        if (end is not null && wholeAudioDuration > TimeSpan.Zero && end.Value > wholeAudioDuration)
            end = wholeAudioDuration;
        else if (end is null && wholeAudioDuration > start)
            end = wholeAudioDuration;
        else if (end is null && effectiveDuration > TimeSpan.Zero)
            end = start + effectiveDuration;

        string startText = FormatCentisecondTimestamp(start);
        if (end is null)
            return $"{startText} → 整轨末尾";

        var slice = end.Value > start ? end.Value - start : TimeSpan.Zero;
        return $"{startText} → {FormatCentisecondTimestamp(end.Value)} ({FormatDurationClock(slice)})";
    }

    private static string FormatCueFrameRange(CueTrackEntry? cueEntry, TimeSpan wholeAudioDuration)
    {
        if (cueEntry is null)
            return EmptyPlaceholder;

        long startFrames = Math.Max(0L, cueEntry.StartCueFrames);
        long? endFrames = cueEntry.EndCueFrames;
        if (endFrames is null && wholeAudioDuration > TimeSpan.Zero)
            endFrames = Math.Max(startFrames, (long)Math.Round(wholeAudioDuration.TotalSeconds * CueFramesPerSecond));

        string startStr = startFrames.ToString("N0", CultureInfo.InvariantCulture);
        if (endFrames is null)
            return $"{startStr} → 整轨末尾 (75 fps)";

        long clampedEnd = Math.Max(startFrames, endFrames.Value);
        long span = clampedEnd - startFrames;
        return $"{startStr} → {clampedEnd.ToString("N0", CultureInfo.InvariantCulture)} ({span.ToString("N0", CultureInfo.InvariantCulture)} 帧 @ 75 fps)";
    }

    private static string FormatSampleRateAndBitDepth(int? sampleRateHz, int? bitDepth)
    {
        if (sampleRateHz is not > 0 && bitDepth is not > 0)
            return EmptyPlaceholder;

        string srText = sampleRateHz is > 0
            ? $"{FormatSampleRateKhz(sampleRateHz.Value)} ({sampleRateHz.Value.ToString("N0", CultureInfo.InvariantCulture)} Hz)"
            : EmptyPlaceholder;
        string bdText = bitDepth is > 0 ? $"{bitDepth.Value}-bit" : EmptyPlaceholder;
        return $"{srText} / {bdText}";
    }

    private static string FormatBitrate(ATL.Track? atlTrack, bool hasValidAtl, bool isCue)
    {
        if (!hasValidAtl || atlTrack is null || atlTrack.Bitrate <= 0)
            return EmptyPlaceholder;

        string kbps = $"{atlTrack.Bitrate.ToString("N0", CultureInfo.InvariantCulture)} kbps";
        bool isLossy = atlTrack.CodecFamily == 0;
        string rateMode = atlTrack.IsVBR ? "VBR" : "CBR";

        if (isCue)
            return isLossy ? $"{kbps} ({rateMode} · 底层整轨均值)" : $"{kbps} (底层整轨均值)";

        return isLossy ? $"{kbps} ({rateMode})" : kbps;
    }

    private static string? FormatChannelShort(ATL.ChannelsArrangements.ChannelsArrangement? ch)
    {
        if (ch is null || ch.NbChannels <= 0)
            return null;

        return ch.NbChannels switch
        {
            1 => "单声道",
            2 => "立体声",
            6 => "5.1 声道",
            8 => "7.1 声道",
            _ => $"{ch.NbChannels} 声道",
        };
    }

    private static string FormatChannelDetail(ATL.ChannelsArrangements.ChannelsArrangement? ch)
    {
        if (ch is null || ch.NbChannels <= 0)
            return EmptyPlaceholder;

        return ch.NbChannels switch
        {
            1 => "单声道 (1.0 · Mono)",
            2 => "立体声 (2.0 · Stereo)",
            6 => "5.1 环绕声 (6 声道)",
            8 => "7.1 环绕声 (8 声道)",
            _ when !string.IsNullOrWhiteSpace(ch.Description) => $"{ch.NbChannels} 声道 ({ch.Description})",
            _ => $"{ch.NbChannels} 声道",
        };
    }

    private static string FormatDurationAndSamples(TimeSpan duration, int? sampleRateHz)
    {
        if (duration <= TimeSpan.Zero)
            return EmptyPlaceholder;

        string clock = FormatDurationClock(duration);
        if (sampleRateHz is not > 0)
            return clock;

        long totalSamples = Math.Max(0L, (long)Math.Round(duration.TotalSeconds * sampleRateHz.Value));
        return $"{clock} ({totalSamples.ToString("N0", CultureInfo.InvariantCulture)} 采样帧)";
    }

    private static string FormatMetadataContainers(ATL.Track? atlTrack, bool hasValidAtl)
    {
        if (!hasValidAtl || atlTrack is null)
            return EmptyPlaceholder;

        if (atlTrack.MetadataFormats is not { Count: > 0 })
            return "无标签容器";

        var names = atlTrack.MetadataFormats
            .Where(f => f is not null && !string.IsNullOrWhiteSpace(f.Name))
            .Select(f => f.Name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return names.Length > 0 ? string.Join(" + ", names) : "无标签容器";
    }

    private static string FormatReplayGainRowValue(
        bool hasGain,
        double? gainDb,
        double? peak,
        ReplayGainDataSource source)
    {
        if (!hasGain || gainDb is not double g || !double.IsFinite(g))
            return FormatReplayGainSource(ReplayGainDataSource.None);

        string dbText = $"{g.ToString("+0.00;-0.00;+0.00", CultureInfo.InvariantCulture)} dB";
        string peakPart = peak is double p && double.IsFinite(p) && p >= 0
            ? $" · 峰值 {p.ToString("F6", CultureInfo.InvariantCulture)}"
            : string.Empty;
        return $"{dbText}{peakPart} ({FormatReplayGainSource(source)})";
    }

    private static string BuildHeroSubtitle(string? artist, string? album)
    {
        var a = NullIfWhiteSpace(artist)?.Trim();
        var b = NullIfWhiteSpace(album)?.Trim();
        if (a is not null && b is not null)
            return $"{a} · {b}";
        return a ?? b ?? "未知艺术家 · 未知专辑";
    }

    private static string FormatSampleRateKhz(int sampleRateHz)
        => $"{(sampleRateHz / 1000d).ToString("0.0##", CultureInfo.InvariantCulture)} kHz";

    private static string FormatDurationClock(TimeSpan duration)
    {
        long totalSeconds = Math.Max(0L, (long)Math.Round(duration.TotalSeconds));
        long hours = totalSeconds / 3600;
        long minutes = (totalSeconds % 3600) / 60;
        long seconds = totalSeconds % 60;

        return hours > 0
            ? $"{hours.ToString(CultureInfo.InvariantCulture)}:{minutes.ToString("D2", CultureInfo.InvariantCulture)}:{seconds.ToString("D2", CultureInfo.InvariantCulture)}"
            : $"{minutes.ToString("D2", CultureInfo.InvariantCulture)}:{seconds.ToString("D2", CultureInfo.InvariantCulture)}";
    }

    private static string FormatCentisecondTimestamp(TimeSpan ts)
    {
        long totalCs = Math.Max(0L, (long)Math.Round(ts.TotalSeconds * 100d));
        long minutes = totalCs / 6000;
        long seconds = (totalCs / 100) % 60;
        long cs = totalCs % 100;
        return $"{minutes.ToString("D2", CultureInfo.InvariantCulture)}:{seconds.ToString("D2", CultureInfo.InvariantCulture)}.{cs.ToString("D2", CultureInfo.InvariantCulture)}";
    }

    private readonly record struct CodecDescriptor(string HeroPillText, string DetailText);
}
