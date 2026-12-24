using System.IO;
using DPlayer.Models;
using DPlayer.Services.ReplayGain;
using Xunit;

namespace DPlayer.Tests.Services.ReplayGain;

public sealed class ReplayGainTagReaderTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), $"dplayer-rg-tag-{Guid.NewGuid():N}");

    public ReplayGainTagReaderTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup races
        }
    }

    [Fact]
    public void ParseFields_ParsesStandardReplayGainTagsWithUnitsCaseAndTxxxPrefix()
    {
        var fields = new Dictionary<string, string>
        {
            ["  txxx:replaygain_track_gain  "] = " -6.54 dB ",
            ["REPLAYGAIN_TRACK_PEAK"] = "0.987654",
            ["TXXX:RePlayGain_Album_Gain"] = "+2.15DB",
            ["  replaygain_album_peak"] = "1.084200",
        };

        var result = ReplayGainTagReader.ParseFields(fields);

        Assert.Equal(-6.54, result.TrackGainDb!.Value, precision: 6);
        Assert.Equal(0.987654, result.TrackPeak!.Value, precision: 6);
        Assert.Equal(ReplayGainDataSource.FileTag, result.TrackSource);
        Assert.Equal(2.15, result.AlbumGainDb!.Value, precision: 6);
        Assert.Equal(1.0842, result.AlbumPeak!.Value, precision: 6);
        Assert.Equal(ReplayGainDataSource.FileTag, result.AlbumSource);
        Assert.True(result.HasTrackGain);
        Assert.True(result.HasAlbumGain);
    }

    [Fact]
    public void ParseFields_FallsBackToR128Q78AndOffsetsByPlus5Db()
    {
        var r128Only = new Dictionary<string, string>
        {
            ["R128_TRACK_GAIN"] = "-1280", // -5.0 + 5.0 = 0.0 dB
            ["txxx:r128_album_gain"] = "256", // +1.0 + 5.0 = +6.0 dB
        };

        var fallbackResult = ReplayGainTagReader.ParseFields(r128Only);

        Assert.Equal(0.0, fallbackResult.TrackGainDb!.Value, precision: 6);
        Assert.Null(fallbackResult.TrackPeak);
        Assert.Equal(ReplayGainDataSource.FileTag, fallbackResult.TrackSource);
        Assert.Equal(6.0, fallbackResult.AlbumGainDb!.Value, precision: 6);
        Assert.Null(fallbackResult.AlbumPeak);
        Assert.Equal(ReplayGainDataSource.FileTag, fallbackResult.AlbumSource);

        // Standard REPLAYGAIN_*_GAIN must take precedence regardless of dictionary insertion order.
        var bothPresent = new Dictionary<string, string>
        {
            ["R128_TRACK_GAIN"] = "512",
            ["REPLAYGAIN_TRACK_GAIN"] = "-4.2 dB",
            ["R128_ALBUM_GAIN"] = "-512",
            ["REPLAYGAIN_ALBUM_GAIN"] = "-1.5 dB",
        };

        var rgWins = ReplayGainTagReader.ParseFields(bothPresent);

        Assert.Equal(-4.2, rgWins.TrackGainDb!.Value, precision: 6);
        Assert.Equal(-1.5, rgWins.AlbumGainDb!.Value, precision: 6);
    }

    [Fact]
    public void ParseFields_RejectsOutOfRangeOrMalformedValues()
    {
        var invalid = new Dictionary<string, string>
        {
            ["REPLAYGAIN_TRACK_GAIN"] = "not-a-number dB",
            ["REPLAYGAIN_TRACK_PEAK"] = "0.0",
            ["REPLAYGAIN_ALBUM_GAIN"] = "60.1 dB",
            ["REPLAYGAIN_ALBUM_PEAK"] = "10.1",
            ["R128_TRACK_GAIN"] = "-25600", // -100 + 5 = -95 dB (out of [-60, 60])
            ["R128_ALBUM_GAIN"] = "12.5",   // not integer Q7.8
        };

        var result = ReplayGainTagReader.ParseFields(invalid);

        Assert.Equal(ReplayGainTrackData.Empty, result);
        Assert.Null(result.TrackGainDb);
        Assert.Null(result.TrackPeak);
        Assert.Null(result.AlbumGainDb);
        Assert.Null(result.AlbumPeak);
        Assert.Equal(ReplayGainDataSource.None, result.TrackSource);
        Assert.Equal(ReplayGainDataSource.None, result.AlbumSource);

        var negativeAndInf = new Dictionary<string, string>
        {
            ["REPLAYGAIN_TRACK_GAIN"] = "-60.1 dB",
            ["REPLAYGAIN_TRACK_PEAK"] = "-0.5",
            ["REPLAYGAIN_ALBUM_GAIN"] = "NaN",
            ["REPLAYGAIN_ALBUM_PEAK"] = "Infinity",
        };

        Assert.Equal(ReplayGainTrackData.Empty, ReplayGainTagReader.ParseFields(negativeAndInf));
        Assert.Equal(ReplayGainTrackData.Empty, ReplayGainTagReader.ParseFields(null));
    }

    [Fact]
    public void MergeWithCache_PrefersFileTagPerLevel_KeepsGainAndPeakPaired_AndIgnoresFailedSentinel()
    {
        // Track comes from FileTag (with null peak); Album missing in FileTag so falls back to LocalCache.
        var fileTags = new ReplayGainTrackData(
            TrackGainDb: -5.0,
            TrackPeak: null,
            AlbumGainDb: null,
            AlbumPeak: 0.91, // Orphan peak without album gain must NOT mix with cache gain.
            TrackSource: ReplayGainDataSource.FileTag,
            AlbumSource: ReplayGainDataSource.None);

        var cacheEntry = new ReplayGainCacheEntry(
            FileSizeBytes: 1234,
            LastWriteTimeUtcTicks: 5678,
            TrackGainDb: -8.0,
            TrackPeak: 0.99, // Must NOT bleed into FileTag track entry!
            AlbumGainDb: -7.2,
            AlbumPeak: 1.05,
            IsScanFailed: false);

        var merged = ReplayGainTagReader.MergeWithCache(fileTags, cacheEntry);

        Assert.Equal(-5.0, merged.TrackGainDb);
        Assert.Null(merged.TrackPeak);
        Assert.Equal(ReplayGainDataSource.FileTag, merged.TrackSource);
        Assert.Equal(-7.2, merged.AlbumGainDb);
        Assert.Equal(1.05, merged.AlbumPeak);
        Assert.Equal(ReplayGainDataSource.LocalCache, merged.AlbumSource);

        // Failed cache sentinel must be ignored completely.
        var failedSentinel = cacheEntry with { IsScanFailed = true };
        var mergedWithFailed = ReplayGainTagReader.MergeWithCache(ReplayGainTrackData.Empty, failedSentinel);

        Assert.Equal(ReplayGainTrackData.Empty, mergedWithFailed);
        Assert.Equal(ReplayGainDataSource.None, mergedWithFailed.TrackSource);
        Assert.Equal(ReplayGainDataSource.None, mergedWithFailed.AlbumSource);
    }

    [Fact]
    public void ReadFromFile_ReadsRealAtlMp3ReplayGainTags_AndNeverThrowsOnMissingFile()
    {
        Assert.Equal(ReplayGainTrackData.Empty, ReplayGainTagReader.ReadFromFile(string.Empty));
        Assert.Equal(ReplayGainTrackData.Empty, ReplayGainTagReader.ReadFromFile("   "));
        Assert.Equal(ReplayGainTrackData.Empty, ReplayGainTagReader.ReadFromFile(Path.Combine(_dir, "missing.mp3")));

        var corruptPath = Path.Combine(_dir, "corrupt.mp3");
        File.WriteAllBytes(corruptPath, [0x01, 0x02, 0x03, 0x04]);
        Assert.Equal(ReplayGainTrackData.Empty, ReplayGainTagReader.ReadFromFile(corruptPath));

        var mp3Path = CreateMinimalMp3WithReplayGainTags("rg_sample.mp3");
        var data = ReplayGainTagReader.ReadFromFile(mp3Path);

        Assert.Equal(-6.35, data.TrackGainDb!.Value, precision: 6);
        Assert.Equal(0.9721, data.TrackPeak!.Value, precision: 6);
        Assert.Equal(ReplayGainDataSource.FileTag, data.TrackSource);
        Assert.Equal(-5.80, data.AlbumGainDb!.Value, precision: 6);
        Assert.Equal(1.0234, data.AlbumPeak!.Value, precision: 6);
        Assert.Equal(ReplayGainDataSource.FileTag, data.AlbumSource);
    }

    private string CreateMinimalMp3WithReplayGainTags(string fileName)
    {
        var path = Path.Combine(_dir, fileName);
        const int frameSize = 417;
        const int frameCount = 10;
        var buffer = new byte[frameSize * frameCount];
        for (int i = 0; i < frameCount; i++)
        {
            int offset = i * frameSize;
            buffer[offset] = 0xFF;
            buffer[offset + 1] = 0xFB;
            buffer[offset + 2] = 0x90;
            buffer[offset + 3] = 0x00;
        }

        File.WriteAllBytes(path, buffer);

        var track = new ATL.Track(path);
        track.AdditionalFields["REPLAYGAIN_TRACK_GAIN"] = "-6.35 dB";
        track.AdditionalFields["REPLAYGAIN_TRACK_PEAK"] = "0.9721";
        track.AdditionalFields["REPLAYGAIN_ALBUM_GAIN"] = "-5.80 dB";
        track.AdditionalFields["REPLAYGAIN_ALBUM_PEAK"] = "1.0234";
        Assert.True(track.Save());

        return path;
    }
}
