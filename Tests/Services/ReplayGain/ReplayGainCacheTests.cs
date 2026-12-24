using System.IO;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services.ReplayGain;
using Xunit;

namespace DPlayer.Tests.Services.ReplayGain;

public sealed class ReplayGainCacheTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), $"dplayer-rg-cache-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch { /* best-effort cleanup */ }
    }

    [Fact]
    public void ReplayGainConfig_Create_ClampsPreampAndSanitizesNaN()
    {
        var clamped = ReplayGainConfig.Create(
            ReplayGainMode.Track,
            preampWithRgDb: -25.0,
            preampWithoutRgDb: 18.5,
            preventClipping: true);

        Assert.Equal(ReplayGainMode.Track, clamped.Mode);
        Assert.True(clamped.IsEnabled);
        Assert.Equal(-12.0, clamped.PreampWithRgDb);
        Assert.Equal(12.0, clamped.PreampWithoutRgDb);
        Assert.True(clamped.PreventClipping);

        var sanitized = ReplayGainConfig.Create(
            (ReplayGainMode)999,
            preampWithRgDb: double.NaN,
            preampWithoutRgDb: double.PositiveInfinity,
            preventClipping: false);

        Assert.Equal(ReplayGainMode.Off, sanitized.Mode);
        Assert.False(sanitized.IsEnabled);
        Assert.Equal(0.0, sanitized.PreampWithRgDb);
        Assert.Equal(0.0, sanitized.PreampWithoutRgDb);
        Assert.False(sanitized.PreventClipping);

        var negInf = ReplayGainConfig.Create(
            ReplayGainMode.Album,
            preampWithRgDb: double.NegativeInfinity,
            preampWithoutRgDb: -0.0,
            preventClipping: true);

        Assert.Equal(ReplayGainMode.Album, negInf.Mode);
        Assert.Equal(0.0, negInf.PreampWithRgDb);
        Assert.Equal(0.0, negInf.PreampWithoutRgDb);
    }

    [Fact]
    public void ReplayGainModes_ParseOrDefault_HandlesCaseAndInvalidValues()
    {
        Assert.Equal(ReplayGainMode.Off, ReplayGainModes.ParseOrDefault(null));
        Assert.Equal(ReplayGainMode.Off, ReplayGainModes.ParseOrDefault(string.Empty));
        Assert.Equal(ReplayGainMode.Off, ReplayGainModes.ParseOrDefault("   "));
        Assert.Equal(ReplayGainMode.Off, ReplayGainModes.ParseOrDefault("unknown"));
        Assert.Equal(ReplayGainMode.Off, ReplayGainModes.ParseOrDefault("1"));
        Assert.Equal(ReplayGainMode.Off, ReplayGainModes.ParseOrDefault("off"));
        Assert.Equal(ReplayGainMode.Off, ReplayGainModes.ParseOrDefault("OFF"));
        Assert.Equal(ReplayGainMode.Auto, ReplayGainModes.ParseOrDefault("auto"));
        Assert.Equal(ReplayGainMode.Auto, ReplayGainModes.ParseOrDefault("AuTo"));
        Assert.Equal(ReplayGainMode.Track, ReplayGainModes.ParseOrDefault("  TrAcK  "));
        Assert.Equal(ReplayGainMode.Album, ReplayGainModes.ParseOrDefault("ALBUM"));

        Assert.Equal("Off", ReplayGainMode.Off.ToSettingValue());
        Assert.Equal("Auto", ReplayGainMode.Auto.ToSettingValue());
        Assert.Equal("Track", ReplayGainMode.Track.ToSettingValue());
        Assert.Equal("Album", ReplayGainMode.Album.ToSettingValue());
        Assert.Equal("Off", ((ReplayGainMode)42).ToSettingValue());
    }

    [Fact]
    public async Task JsonReplayGainCache_LoadSaveClear_RoundTripsAndNormalizesPathKeys()
    {
        var ct = TestContext.Current.CancellationToken;
        using var cache = new JsonReplayGainCache(new DPlayerDataPaths { Root = _dir });

        var unnormalizedPath = Path.Combine(_dir, "sub", "..", "Track.flac");
        var normalizedKey = Path.GetFullPath(unnormalizedPath).ToUpperInvariant();
        var failedPath = Path.Combine(_dir, "broken.mp3");
        var failedNormalizedKey = Path.GetFullPath(failedPath).ToUpperInvariant();

        Assert.Equal(normalizedKey, cache.NormalizeKey(unnormalizedPath));

        var normalEntry = new ReplayGainCacheEntry(
            FileSizeBytes: 24_576_000,
            LastWriteTimeUtcTicks: 638700000000000000L,
            TrackGainDb: -5.25,
            TrackPeak: 0.9123,
            AlbumGainDb: -6.10,
            AlbumPeak: 0.9855,
            IsScanFailed: false);

        var failedEntry = new ReplayGainCacheEntry(
            FileSizeBytes: 512,
            LastWriteTimeUtcTicks: 638700000000000001L,
            TrackGainDb: null,
            TrackPeak: null,
            AlbumGainDb: null,
            AlbumPeak: null,
            IsScanFailed: true);

        var doc = new ReplayGainCacheDocument
        {
            SchemaVersion = 1,
            Entries = new Dictionary<string, ReplayGainCacheEntry>(StringComparer.OrdinalIgnoreCase)
            {
                [unnormalizedPath] = normalEntry,
                [failedPath.ToLowerInvariant()] = failedEntry,
            },
        };

        await cache.SaveAsync(doc, ct);

        var cachePath = Path.Combine(_dir, "replaygain-cache.json");
        Assert.True(File.Exists(cachePath));

        var loaded = await cache.LoadAsync(ct);
        Assert.Equal(1, loaded.SchemaVersion);
        Assert.Equal(2, loaded.Entries.Count);
        Assert.Contains(normalizedKey, loaded.Entries.Keys);
        Assert.Contains(failedNormalizedKey, loaded.Entries.Keys);
        Assert.Equal(normalEntry, loaded.Entries[normalizedKey.ToLowerInvariant()]);
        Assert.Equal(failedEntry, loaded.Entries[failedNormalizedKey]);

        await cache.ClearAsync(ct);
        Assert.False(File.Exists(cachePath));

        var afterClear = await cache.LoadAsync(ct);
        Assert.Equal(1, afterClear.SchemaVersion);
        Assert.Empty(afterClear.Entries);
    }

    [Fact]
    public async Task JsonReplayGainCache_LoadAsync_ReturnsEmptyDocumentOnMissingOrCorruptOrWrongSchemaVersion()
    {
        var ct = TestContext.Current.CancellationToken;
        var cachePath = Path.Combine(_dir, "replaygain-cache.json");
        using var cache = new JsonReplayGainCache(new DPlayerDataPaths { Root = _dir });

        var missing = await cache.LoadAsync(ct);
        Assert.Equal(1, missing.SchemaVersion);
        Assert.Empty(missing.Entries);

        const string corruptJson = "{ not valid json";
        await File.WriteAllTextAsync(cachePath, corruptJson, ct);
        var corrupt = await cache.LoadAsync(ct);
        Assert.Equal(1, corrupt.SchemaVersion);
        Assert.Empty(corrupt.Entries);
        Assert.Equal(corruptJson, await File.ReadAllTextAsync(cachePath, ct));

        const string wrongSchemaJson = """
            {
              "SchemaVersion": 2,
              "Entries": {
                "C:\\MUSIC\\A.FLAC": {
                  "FileSizeBytes": 123,
                  "LastWriteTimeUtcTicks": 456,
                  "TrackGainDb": -4.0,
                  "TrackPeak": 0.9,
                  "AlbumGainDb": null,
                  "AlbumPeak": null,
                  "IsScanFailed": false
                }
              }
            }
            """;
        await File.WriteAllTextAsync(cachePath, wrongSchemaJson, ct);
        var wrongSchema = await cache.LoadAsync(ct);
        Assert.Equal(1, wrongSchema.SchemaVersion);
        Assert.Empty(wrongSchema.Entries);
        Assert.Equal(wrongSchemaJson, await File.ReadAllTextAsync(cachePath, ct));
    }
}
