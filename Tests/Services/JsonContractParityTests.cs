using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using Xunit;

namespace DPlayer.Tests.Services;

/// <summary>
/// Phase 29 源生成契约守卫: 同一对象分别用反射元数据和源生成元数据序列化,
/// 输出必须逐字节一致。两边共用同一套写入选项(WriteIndented / JsonStringEnumConverter),
/// 因此差异只可能来自元数据来源本身。
/// </summary>
public sealed class JsonContractParityTests
{
    private static readonly JsonSerializerOptions Reflection = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    private static readonly JsonSerializerOptions SourceGen = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = DPlayerJsonContext.Default,
    };

    [Fact]
    public void QueueState_SourceGenMatchesReflection()
    {
        var state = new QueueState
        {
            Playlists = new[]
            {
                new Playlist("p1", "P", new[] { @"C:\Music\a.mp3" }, 1,
                    true, RepeatMode.One),
            },
            CurrentPlaylistId = "p1",
            ShuffleEnabled = true,
            RepeatMode = RepeatMode.List,
            LibraryPlayback = new Playlist(
                "__library-playback__", "库", Array.Empty<string>(), -1,
                false, RepeatMode.Off),
            UpNextItems = new[] { @"C:\Music\next1.flac", @"C:\Music\next2.mp3" },
            ActiveUpNextPath = @"C:\Music\active-upnext.flac",
        };

        Assert.Equal(
            JsonSerializer.Serialize(state, Reflection),
            JsonSerializer.Serialize(state, SourceGen));
    }

    [Fact]
    public void AppSettings_SourceGenMatchesReflection()
    {
        var settings = new AppSettings
        {
            DefaultVolume = 0.35f,
            OutputMode = "Asio",
            LibraryFolders = new[] { @"C:\Music" },
            LyricsFolders = new[] { @"C:\Music\Lyrics" },
            PreferredDeviceId = "dev-1",
            PreferredDeviceName = "USB DAC",
            PreferredAsioDriver = "Gustard USB Audio Device",
            CloseToTray = true,
            TrackInfoCoverCollapsed = true,
            EqualizerBands = new double[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 },
            ReplayGainMode = "Album",
            ReplayGainPreampWithRgDb = -2.5,
            ReplayGainPreampWithoutRgDb = 3.0,
            ReplayGainPreventClipping = false,
            ThemeMode = "System",
            EnableAcrylicBackdrop = false,
        };

        Assert.Equal(
            JsonSerializer.Serialize(settings, Reflection),
            JsonSerializer.Serialize(settings, SourceGen));
    }

    [Fact]
    public void LibraryCacheDictionary_SourceGenMatchesReflection()
    {
        var cache = new Dictionary<string, List<LibraryCacheEntry>>
        {
            [@"C:\Music"] = new()
            {
                new LibraryCacheEntry(@"C:\Music\a.mp3", "A", "Artist",
                    "Album", null, 2024, System.TimeSpan.FromMinutes(3),
                    44100, 1),
                new LibraryCacheEntry(@"C:\Music\b.flac", "B", "Artist",
                    "Album", null, 2024, System.TimeSpan.FromMinutes(4),
                    96000, 1, DiscNumber: 2),
            },
        };

        Assert.Equal(
            JsonSerializer.Serialize(cache, Reflection),
            JsonSerializer.Serialize(cache, SourceGen));
    }

    [Fact]
    public void ReplayGainCacheDocument_SourceGenMatchesReflection()
    {
        var document = new ReplayGainCacheDocument
        {
            SchemaVersion = 1,
            Entries = new Dictionary<string, ReplayGainCacheEntry>(StringComparer.OrdinalIgnoreCase)
            {
                [@"C:\MUSIC\A.FLAC"] = new ReplayGainCacheEntry(
                    FileSizeBytes: 12345678,
                    LastWriteTimeUtcTicks: 638700000000000000L,
                    TrackGainDb: -6.42,
                    TrackPeak: 0.987654,
                    AlbumGainDb: -7.15,
                    AlbumPeak: 0.998877,
                    IsScanFailed: false),
                [@"C:\MUSIC\BROKEN.MP3"] = new ReplayGainCacheEntry(
                    FileSizeBytes: 1024,
                    LastWriteTimeUtcTicks: 638700000000000001L,
                    TrackGainDb: null,
                    TrackPeak: null,
                    AlbumGainDb: null,
                    AlbumPeak: null,
                    IsScanFailed: true),
            },
        };

        Assert.Equal(
            JsonSerializer.Serialize(document, Reflection),
            JsonSerializer.Serialize(document, SourceGen));
    }
}
