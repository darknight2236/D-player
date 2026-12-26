using System.Globalization;
using System.IO;
using DPlayer.Models;
using DPlayer.Services.Cue;

namespace DPlayer.Services.ReplayGain;

/// <summary>
/// 只读解析音频文件内嵌 ReplayGain / R128 标签，并按层级与本地缓存合并。
/// </summary>
public static class ReplayGainTagReader
{
    private const string TxxxPrefix = "TXXX:";
    private const string DbSuffix = "dB";
    private const double MinGainDb = -60.0;
    private const double MaxGainDb = 60.0;
    private const double MaxPeak = 10.0;
    private const double R128ToReplayGainOffsetDb = 5.0;

    public static ReplayGainTrackData ParseFields(IDictionary<string, string>? additionalFields)
    {
        if (additionalFields is null || additionalFields.Count == 0)
            return ReplayGainTrackData.Empty;

        double? rgTrackGain = null;
        double? rgAlbumGain = null;
        double? r128TrackGain = null;
        double? r128AlbumGain = null;
        double? trackPeak = null;
        double? albumPeak = null;

        foreach (var (rawKey, rawValue) in additionalFields)
        {
            if (string.IsNullOrWhiteSpace(rawKey))
                continue;

            switch (NormalizeKey(rawKey))
            {
                case "REPLAYGAIN_TRACK_GAIN":
                    if (!rgTrackGain.HasValue && TryParseGainDb(rawValue, out var trackGain))
                        rgTrackGain = trackGain;
                    break;
                case "REPLAYGAIN_ALBUM_GAIN":
                    if (!rgAlbumGain.HasValue && TryParseGainDb(rawValue, out var albumGain))
                        rgAlbumGain = albumGain;
                    break;
                case "REPLAYGAIN_TRACK_PEAK":
                    if (!trackPeak.HasValue && TryParsePeak(rawValue, out var parsedTrackPeak))
                        trackPeak = parsedTrackPeak;
                    break;
                case "REPLAYGAIN_ALBUM_PEAK":
                    if (!albumPeak.HasValue && TryParsePeak(rawValue, out var parsedAlbumPeak))
                        albumPeak = parsedAlbumPeak;
                    break;
                case "R128_TRACK_GAIN":
                    if (!r128TrackGain.HasValue && TryParseR128GainDb(rawValue, out var r128Track))
                        r128TrackGain = r128Track;
                    break;
                case "R128_ALBUM_GAIN":
                    if (!r128AlbumGain.HasValue && TryParseR128GainDb(rawValue, out var r128Album))
                        r128AlbumGain = r128Album;
                    break;
            }
        }

        var finalTrackGain = rgTrackGain ?? r128TrackGain;
        var finalAlbumGain = rgAlbumGain ?? r128AlbumGain;
        var trackSource = finalTrackGain.HasValue ? ReplayGainDataSource.FileTag : ReplayGainDataSource.None;
        var albumSource = finalAlbumGain.HasValue ? ReplayGainDataSource.FileTag : ReplayGainDataSource.None;

        return new ReplayGainTrackData(
            TrackGainDb: finalTrackGain,
            TrackPeak: trackPeak,
            AlbumGainDb: finalAlbumGain,
            AlbumPeak: albumPeak,
            TrackSource: trackSource,
            AlbumSource: albumSource);
    }

    public static ReplayGainTrackData ReadFromFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return ReplayGainTrackData.Empty;

        var isCueTrack = TrackLocator.TryParseCueTrack(filePath, out _, out _);
        var physicalPath = filePath;
        if (isCueTrack)
        {
            if (!CueSheetCache.Default.TryGetTrack(filePath, out _, out var entry) || entry is null)
                return ReplayGainTrackData.Empty;

            physicalPath = entry.AudioFilePath;
        }

        if (string.IsNullOrWhiteSpace(physicalPath) || !File.Exists(physicalPath))
            return ReplayGainTrackData.Empty;

        try
        {
            var track = new ATL.Track(physicalPath);
            var parsed = ParseFields(track.AdditionalFields);
            if (!isCueTrack)
                return parsed;

            return parsed with
            {
                TrackGainDb = null,
                TrackPeak = null,
                TrackSource = ReplayGainDataSource.None,
            };
        }
        catch
        {
            return ReplayGainTrackData.Empty;
        }
    }

    public static ReplayGainTrackData MergeWithCache(ReplayGainTrackData fileTags, ReplayGainCacheEntry? cacheEntry)
    {
        var usableCache = cacheEntry is { IsScanFailed: false } ? cacheEntry : null;

        var (trackGain, trackPeak, trackSource) = SelectLevel(
            fileTags.HasTrackGain, fileTags.TrackGainDb, fileTags.TrackPeak,
            usableCache?.TrackGainDb, usableCache?.TrackPeak);

        var (albumGain, albumPeak, albumSource) = SelectLevel(
            fileTags.HasAlbumGain, fileTags.AlbumGainDb, fileTags.AlbumPeak,
            usableCache?.AlbumGainDb, usableCache?.AlbumPeak);

        return new ReplayGainTrackData(trackGain, trackPeak, albumGain, albumPeak, trackSource, albumSource);
    }

    private static (double? GainDb, double? Peak, ReplayGainDataSource Source) SelectLevel(
        bool hasFileGain,
        double? fileGain,
        double? filePeak,
        double? cacheGain,
        double? cachePeak)
    {
        if (hasFileGain)
            return (fileGain, filePeak, ReplayGainDataSource.FileTag);

        if (cacheGain is double cached && double.IsFinite(cached))
            return (cached, cachePeak, ReplayGainDataSource.LocalCache);

        return (null, null, ReplayGainDataSource.None);
    }

    private static string NormalizeKey(string key)
    {
        var trimmed = key.Trim();
        if (trimmed.StartsWith(TxxxPrefix, StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[TxxxPrefix.Length..].TrimStart();

        return trimmed.ToUpperInvariant();
    }

    private static bool TryParseGainDb(string? raw, out double gainDb)
    {
        gainDb = 0.0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim();
        if (trimmed.EndsWith(DbSuffix, StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^DbSuffix.Length].TrimEnd();

        if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return false;

        if (!double.IsFinite(value) || value < MinGainDb || value > MaxGainDb)
            return false;

        gainDb = value == 0.0 ? 0.0 : value;
        return true;
    }

    private static bool TryParsePeak(string? raw, out double peak)
    {
        peak = 0.0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        if (!double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return false;

        if (!double.IsFinite(value) || value <= 0.0 || value > MaxPeak)
            return false;

        peak = value;
        return true;
    }

    private static bool TryParseR128GainDb(string? raw, out double gainDb)
    {
        gainDb = 0.0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawInt))
            return false;

        var value = rawInt / 256.0 + R128ToReplayGainOffsetDb;
        if (!double.IsFinite(value) || value < MinGainDb || value > MaxGainDb)
            return false;

        gainDb = value == 0.0 ? 0.0 : value;
        return true;
    }
}
