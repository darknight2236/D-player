using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.ViewModels;

/// <summary>
/// 无缝预装与过渡共享的曲目元数据合并辅助（供 PlaylistGaplessCoordinator 与 IsolatedGaplessCoordinator 复用）。
/// 补齐缺失或无效字段与 AlbumArt，不覆盖目标 Track 上已有的有效字段。
/// </summary>
internal static class GaplessTrackMetadataHelper
{
    /// <summary>异步读取目标音轨元数据并补齐候选曲目缺失字段；读取失败时回退原曲目。</summary>
    internal static async Task<Track> EnrichAsync(ITrackMetadataReader metadataReader, Track candidate)
    {
        ArgumentNullException.ThrowIfNull(metadataReader);
        ArgumentNullException.ThrowIfNull(candidate);

        try
        {
            var meta = await metadataReader.ReadAsync(candidate.FilePath).ConfigureAwait(true);
            return meta is null ? candidate : MergeMissingFields(candidate, meta);
        }
        catch
        {
            // 元数据预读失败不阻断预装，回退候选 Track 由播放服务按真实文件判定
            return candidate;
        }
    }

    /// <summary>
    /// 用 <paramref name="incoming"/> 补齐 <paramref name="existing"/> 上缺失/无效的字段，
    /// 不覆盖 <paramref name="existing"/> 已有有效数据。
    /// </summary>
    internal static Track MergeMissingFields(Track existing, Track? incoming)
    {
        ArgumentNullException.ThrowIfNull(existing);
        if (incoming is null)
            return existing;

        var title = ShouldReplaceTitle(existing, incoming) ? incoming.Title : existing.Title;
        var artist = !string.IsNullOrWhiteSpace(existing.Artist) ? existing.Artist : incoming.Artist;
        var album = !string.IsNullOrWhiteSpace(existing.Album) ? existing.Album : incoming.Album;
        var genre = !string.IsNullOrWhiteSpace(existing.Genre) ? existing.Genre : incoming.Genre;
        var year = existing.Year is > 0 ? existing.Year : (incoming.Year is > 0 ? incoming.Year : existing.Year);
        var sampleRate = existing.SampleRate is > 0
            ? existing.SampleRate
            : (incoming.SampleRate is > 0 ? incoming.SampleRate : existing.SampleRate);
        var albumArt = existing.AlbumArt is { Length: > 0 } ? existing.AlbumArt : incoming.AlbumArt;
        var duration = existing.Duration > TimeSpan.Zero ? existing.Duration : incoming.Duration;
        var trackNumber = existing.TrackNumber is > 0
            ? existing.TrackNumber
            : (incoming.TrackNumber is > 0 ? incoming.TrackNumber : existing.TrackNumber);
        var discNumber = existing.DiscNumber is > 0
            ? existing.DiscNumber
            : (incoming.DiscNumber is > 0 ? incoming.DiscNumber : existing.DiscNumber);

        if (title == existing.Title
            && artist == existing.Artist
            && album == existing.Album
            && genre == existing.Genre
            && year == existing.Year
            && sampleRate == existing.SampleRate
            && ReferenceEquals(albumArt, existing.AlbumArt)
            && duration == existing.Duration
            && trackNumber == existing.TrackNumber
            && discNumber == existing.DiscNumber)
        {
            return existing;
        }

        return existing with
        {
            Title = title,
            Artist = artist,
            Album = album,
            Genre = genre,
            Year = year,
            SampleRate = sampleRate,
            AlbumArt = albumArt,
            Duration = duration,
            TrackNumber = trackNumber,
            DiscNumber = discNumber
        };
    }

    /// <summary>仅补齐封面字节，保留目标 Track 其余全部字段不变。</summary>
    internal static Track MergeAlbumArt(Track existing, Track? incoming)
    {
        ArgumentNullException.ThrowIfNull(existing);
        if (existing.AlbumArt is { Length: > 0 } || incoming?.AlbumArt is not { Length: > 0 })
            return existing;

        return existing with { AlbumArt = incoming.AlbumArt };
    }

    private static bool ShouldReplaceTitle(Track existing, Track incoming)
    {
        if (string.IsNullOrWhiteSpace(incoming.Title))
            return false;

        if (string.IsNullOrWhiteSpace(existing.Title))
            return true;

        return !string.IsNullOrWhiteSpace(existing.FilePath)
            && (string.Equals(existing.Title, existing.FilePath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(existing.Title, TrackLocator.GetDisplayFileName(existing.FilePath), StringComparison.OrdinalIgnoreCase));
    }
}
