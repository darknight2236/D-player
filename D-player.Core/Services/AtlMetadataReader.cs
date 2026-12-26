using System.IO;
using System.Runtime.CompilerServices;
using DPlayer.Models;
using DPlayer.Services.Cue;

namespace DPlayer.Services;

/// <summary>
/// 基于 z440.atl.core 的元数据读取实现。
/// 支持常规音频（含 .opus 48kHz 采样率兜底与目录封面回落）及外部 CUE 虚拟分轨
/// （每张底层整轨音频仅读一次轻量头信息并缓存）。
/// </summary>
public sealed class AtlMetadataReader : ITrackMetadataReader, IMetadataOnlyTrackReader
{
    private const int OpusDefaultSampleRate = 48000;

    private static readonly ConditionalWeakTable<AudioFileHeaderInfo, ImageFallbackTags> FallbackTags = new();

    private readonly CueSheetCache _cueCache;
    private readonly Action<string>? _onAudioHeaderRead;

    public AtlMetadataReader()
        : this(CueSheetCache.Default, null)
    {
    }

    internal AtlMetadataReader(CueSheetCache cueCache, Action<string>? onAudioHeaderRead = null)
    {
        ArgumentNullException.ThrowIfNull(cueCache);
        _cueCache = cueCache;
        _onAudioHeaderRead = onAudioHeaderRead;
    }

    /// <summary>
    /// 通过 z440.atl.core 读取音频标签（ID3、Vorbis Comment、APE 等）及内嵌或目录回落封面。
    /// 文件损坏或读不出有效音频时回落到仅含文件名的 fallback Track。
    /// </summary>
    public Task<Track> ReadAsync(string filePath)
        => ReadCoreAsync(filePath, includeAlbumArt: true);

    /// <summary>读取音频标签但跳过 EmbeddedPictures 与目录封面磁盘读取。</summary>
    public Task<Track> ReadMetadataOnlyAsync(string filePath)
        => ReadCoreAsync(filePath, includeAlbumArt: false);

    private Task<Track> ReadCoreAsync(string filePath, bool includeAlbumArt)
    {
        return Task.Run<Track>(() =>
        {
            try
            {
                if (TrackLocator.TryParseCueTrack(filePath, out var cuePath, out _))
                    return ReadCueTrack(filePath, cuePath, includeAlbumArt);

                return ReadNormalTrack(filePath, includeAlbumArt);
            }
            catch
            {
                return CreateFallback(filePath);
            }
        });
    }

    private Track ReadNormalTrack(string filePath, bool includeAlbumArt)
    {
        var atlTrack = new ATL.Track(filePath);

        // DurationMs == 0 通常意味着没有解析到有效音频数据 → 走 fallback
        if (atlTrack.DurationMs <= 0)
            return CreateFallback(filePath);

        var title = !string.IsNullOrWhiteSpace(atlTrack.Title)
            ? atlTrack.Title
            : Path.GetFileNameWithoutExtension(filePath);

        // 仅在需要封面时访问 EmbeddedPictures，避免扫库/水化产生无用封面字节分配；
        // 内嵌为空时再回落到当前目录常见封面文件（绝不覆盖已有内嵌封面）。
        byte[]? albumArt = null;
        if (includeAlbumArt)
        {
            albumArt = TryGetEmbeddedArt(atlTrack);
            if (albumArt is not { Length: > 0 })
                albumArt = FolderCoverArtResolver.TryLoad(filePath);
        }

        return new Track(
            FilePath: filePath,
            Title: title,
            Artist: atlTrack.Artist,
            Album: atlTrack.Album,
            Genre: atlTrack.Genre,
            Year: atlTrack.Year > 0 ? atlTrack.Year : null,
            SampleRate: ResolveSampleRate(filePath, atlTrack.SampleRate),
            AlbumArt: albumArt,
            Duration: TimeSpan.FromMilliseconds(atlTrack.DurationMs),
            TrackNumber: atlTrack.TrackNumber > 0 ? atlTrack.TrackNumber : null,
            DiscNumber: atlTrack.DiscNumber > 0 ? atlTrack.DiscNumber : null);
    }

    private Track ReadCueTrack(string filePath, string cuePath, bool includeAlbumArt)
    {
        if (!_cueCache.TryGetTrack(filePath, out var sheet, out var entry)
            || sheet is null
            || entry is null)
        {
            return CreateFallback(filePath);
        }

        byte[]? embeddedArtFromLoad = null;
        bool artReadDuringHeaderLoad = false;

        var header = _cueCache.TryGetAudioHeader(entry.AudioFilePath, audioPath =>
        {
            _onAudioHeaderRead?.Invoke(audioPath);
            var atlTrack = new ATL.Track(audioPath);
            if (atlTrack.DurationMs <= 0)
                return null;

            var info = new AudioFileHeaderInfo(
                TimeSpan.FromMilliseconds(atlTrack.DurationMs),
                ResolveSampleRate(audioPath, atlTrack.SampleRate));
            FallbackTags.AddOrUpdate(info, ImageFallbackTags.From(atlTrack));

            if (includeAlbumArt)
            {
                embeddedArtFromLoad = TryGetEmbeddedArt(atlTrack);
                artReadDuringHeaderLoad = true;
            }

            return info;
        });

        if (header is null || header.Duration <= TimeSpan.Zero)
            return CreateFallback(filePath);

        var needsFallbackTag = string.IsNullOrWhiteSpace(entry.Album)
            || string.IsNullOrWhiteSpace(entry.Artist)
            || string.IsNullOrWhiteSpace(entry.Genre)
            || entry.Year is null or <= 0
            || entry.DiscNumber is null or <= 0;

        FallbackTags.TryGetValue(header, out var fallbackTags);
        if (fallbackTags is null && needsFallbackTag)
            fallbackTags = FallbackTags.GetValue(header, _ => LoadFallbackTags(entry.AudioFilePath));

        var duration = ComputeCueTrackDuration(entry, header.Duration);
        var title = !string.IsNullOrWhiteSpace(entry.Title)
            ? entry.Title
            : TrackLocator.GetDisplayFileName(filePath);
        var artist = NullIfWhiteSpace(entry.Artist) ?? fallbackTags?.Artist;
        var album = NullIfWhiteSpace(entry.Album) ?? NullIfWhiteSpace(sheet.AlbumTitle) ?? fallbackTags?.Album;
        var genre = NullIfWhiteSpace(entry.Genre) ?? fallbackTags?.Genre;
        var year = entry.Year is > 0 ? entry.Year : fallbackTags?.Year;
        var discNumber = entry.DiscNumber is > 0 ? entry.DiscNumber : fallbackTags?.DiscNumber;

        byte[]? albumArt = null;
        if (includeAlbumArt)
        {
            albumArt = artReadDuringHeaderLoad
                ? embeddedArtFromLoad
                : TryReadEmbeddedArt(entry.AudioFilePath);
            if (albumArt is not { Length: > 0 })
                albumArt = FolderCoverArtResolver.TryLoad(entry.AudioFilePath, cuePath);
        }

        return new Track(
            FilePath: filePath,
            Title: title,
            Artist: artist,
            Album: album,
            Genre: genre,
            Year: year,
            SampleRate: header.SampleRate,
            AlbumArt: albumArt,
            Duration: duration,
            TrackNumber: entry.TrackNumber > 0 ? entry.TrackNumber : null,
            DiscNumber: discNumber);
    }

    /// <summary>退化版 Track：仅含文件路径与展示文件名作为标题。同步、无 IO。</summary>
    public Track CreateFallback(string filePath)
    {
        return new Track(
            FilePath: filePath,
            Title: TrackLocator.GetDisplayFileName(filePath),
            Artist: null,
            Album: null,
            Genre: null,
            Year: null,
            SampleRate: null,
            AlbumArt: null,
            Duration: TimeSpan.Zero,
            TrackNumber: null,
            DiscNumber: null);
    }

    private static int? ResolveSampleRate(string filePath, double sampleRate)
    {
        if (sampleRate > 0)
            return (int)sampleRate;

        return string.Equals(Path.GetExtension(filePath), ".opus", StringComparison.OrdinalIgnoreCase)
            ? OpusDefaultSampleRate
            : null;
    }

    private static TimeSpan ComputeCueTrackDuration(CueTrackEntry entry, TimeSpan audioDuration)
    {
        var start = entry.StartTime < TimeSpan.Zero ? TimeSpan.Zero : entry.StartTime;
        if (start >= audioDuration)
            return TimeSpan.Zero;

        if (entry.EndTime is { } endTime)
        {
            var clampedEnd = endTime > audioDuration ? audioDuration : endTime;
            return clampedEnd > start ? clampedEnd - start : TimeSpan.Zero;
        }

        return audioDuration - start;
    }

    private static byte[]? TryGetEmbeddedArt(ATL.Track atlTrack)
    {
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

    private static byte[]? TryReadEmbeddedArt(string audioFilePath)
    {
        try
        {
            return TryGetEmbeddedArt(new ATL.Track(audioFilePath));
        }
        catch
        {
            return null;
        }
    }

    private static ImageFallbackTags LoadFallbackTags(string audioFilePath)
    {
        try
        {
            return ImageFallbackTags.From(new ATL.Track(audioFilePath));
        }
        catch
        {
            return ImageFallbackTags.Empty;
        }
    }

    private static string? NullIfWhiteSpace(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value;

    private sealed record ImageFallbackTags(
        string? Album,
        string? Artist,
        string? Genre,
        int? Year,
        int? DiscNumber)
    {
        public static readonly ImageFallbackTags Empty = new(null, null, null, null, null);

        public static ImageFallbackTags From(ATL.Track atlTrack) => new(
            Album: NullIfWhiteSpace(atlTrack.Album),
            Artist: NullIfWhiteSpace(atlTrack.Artist),
            Genre: NullIfWhiteSpace(atlTrack.Genre),
            Year: atlTrack.Year > 0 ? atlTrack.Year : null,
            DiscNumber: atlTrack.DiscNumber > 0 ? atlTrack.DiscNumber : null);
    }
}
