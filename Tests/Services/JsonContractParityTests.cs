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
                new Playlist("p2", "Smart Most Played", new[] { @"C:\Music\b.flac" }, 0,
                    false, RepeatMode.List,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 50, SortColumn: "Title", SortDescending: true)),
                new Playlist("p3", "Smart Played All", Array.Empty<string>(), -1,
                    false, RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.Played, null)),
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

        var reflectionJson = JsonSerializer.Serialize(state, Reflection);
        var sourceGenJson = JsonSerializer.Serialize(state, SourceGen);
        Assert.Equal(reflectionJson, sourceGenJson);

        var roundTripped = JsonSerializer.Deserialize<QueueState>(sourceGenJson, SourceGen);
        Assert.NotNull(roundTripped);
        Assert.Equal(3, roundTripped.SchemaVersion);
        Assert.Null(roundTripped.Playlists[0].SmartRule);
        Assert.Equal(new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 50, "Title", true), roundTripped.Playlists[1].SmartRule);
        Assert.Equal(new SmartPlaylistRule(SmartPlaylistPreset.Played, null), roundTripped.Playlists[2].SmartRule);
        Assert.Null(roundTripped.Playlists[2].SmartRule!.SortColumn);
        Assert.False(roundTripped.Playlists[2].SmartRule!.SortDescending);
    }

    [Fact]
    public void QueueState_LegacyJsonWithoutSmartRule_DeserializesSmartRuleAsNull()
    {
        const string legacyJson = """
            {
              "SchemaVersion": 3,
              "Playlists": [
                {
                  "Id": "p1",
                  "Name": "普通歌单",
                  "Items": [ "C:\\Music\\a.mp3" ],
                  "CurrentIndex": 0,
                  "ShuffleEnabled": false,
                  "RepeatMode": "Off",
                  "SourceFolder": null
                },
                {
                  "Id": "p2",
                  "Name": "文件夹歌单",
                  "Items": [],
                  "CurrentIndex": -1,
                  "ShuffleEnabled": false,
                  "RepeatMode": "List",
                  "SourceFolder": "C:\\Music\\Folder"
                }
              ],
              "CurrentPlaylistId": "p1",
              "ShuffleEnabled": false,
              "RepeatMode": "Off",
              "LibraryPlayback": {
                "Id": "__library-playback__",
                "Name": "库",
                "Items": [],
                "CurrentIndex": -1,
                "ShuffleEnabled": false,
                "RepeatMode": "Off"
              }
            }
            """;

        var fromSourceGen = JsonSerializer.Deserialize<QueueState>(legacyJson, SourceGen);
        var fromReflection = JsonSerializer.Deserialize<QueueState>(legacyJson, Reflection);

        Assert.NotNull(fromSourceGen);
        Assert.NotNull(fromReflection);
        Assert.Equal(3, fromSourceGen.SchemaVersion);
        Assert.Equal(2, fromSourceGen.Playlists.Count);
        Assert.Null(fromSourceGen.Playlists[0].SmartRule);
        Assert.Null(fromSourceGen.Playlists[1].SmartRule);
        Assert.Equal(@"C:\Music\Folder", fromSourceGen.Playlists[1].SourceFolder);
        Assert.NotNull(fromSourceGen.LibraryPlayback);
        Assert.Null(fromSourceGen.LibraryPlayback.SmartRule);
        Assert.Equal(
            JsonSerializer.Serialize(fromReflection, Reflection),
            JsonSerializer.Serialize(fromSourceGen, SourceGen));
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
            NowPlayingAutoOpenEnabled = true,
            NowPlayingAutoOpenIdleSeconds = 300,
            DesktopLyricsEnabled = true,
            DesktopLyricsLocked = true,
            DesktopLyricsFontSize = 34,
            DesktopLyricsPalette = "FrostCyan",
            DesktopLyricsLeft = 240.5,
            DesktopLyricsTop = 820.25,
            DesktopLyricsWidth = 920.0,
            MiniPlayerAutoOpenOnMinimize = true,
            MiniPlayerLeft = 1480.5,
            MiniPlayerTop = 24.75,
        };

        var reflectionJson = JsonSerializer.Serialize(settings, Reflection);
        var sourceGenJson = JsonSerializer.Serialize(settings, SourceGen);
        Assert.Equal(reflectionJson, sourceGenJson);

        var legacy = JsonSerializer.Deserialize<AppSettings>("{}", SourceGen);
        Assert.NotNull(legacy);
        Assert.False(legacy.NowPlayingAutoOpenEnabled);
        Assert.Equal(180, legacy.NowPlayingAutoOpenIdleSeconds);
        Assert.False(legacy.DesktopLyricsEnabled);
        Assert.False(legacy.DesktopLyricsLocked);
        Assert.Equal(28, legacy.DesktopLyricsFontSize);
        Assert.Equal("TwilightCrystal", legacy.DesktopLyricsPalette);
        Assert.Null(legacy.DesktopLyricsLeft);
        Assert.Null(legacy.DesktopLyricsTop);
        Assert.Equal(760.0, legacy.DesktopLyricsWidth);
        Assert.False(legacy.MiniPlayerAutoOpenOnMinimize);
        Assert.Null(legacy.MiniPlayerLeft);
        Assert.Null(legacy.MiniPlayerTop);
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

    [Fact]
    public void PlayHistoryDocument_SourceGenMatchesReflection()
    {
        var document = new PlayHistoryDocument
        {
            SchemaVersion = 1,
            BackfillCompleted = true,
            Entries = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase)
            {
                [@"C:\MUSIC\ALBUM\01.FLAC"] = new PlayHistoryEntry(
                    PlayCount: 3,
                    LastPlayedUtc: new System.DateTime(2026, 12, 26, 12, 0, 0, System.DateTimeKind.Utc),
                    FirstSeenUtc: new System.DateTime(2025, 3, 1, 8, 0, 0, System.DateTimeKind.Utc)),
                [@"C:\MUSIC\LIVE.CUE|03"] = new PlayHistoryEntry(
                    PlayCount: 0,
                    LastPlayedUtc: null,
                    FirstSeenUtc: new System.DateTime(2026, 12, 20, 10, 0, 0, System.DateTimeKind.Utc)),
            },
        };

        var reflectionJson = JsonSerializer.Serialize(document, Reflection);
        var sourceGenJson = JsonSerializer.Serialize(document, SourceGen);
        Assert.Equal(reflectionJson, sourceGenJson);

        var roundTripped = JsonSerializer.Deserialize<PlayHistoryDocument>(sourceGenJson, SourceGen);
        Assert.NotNull(roundTripped);
        Assert.Equal(1, roundTripped.SchemaVersion);
        Assert.True(roundTripped.BackfillCompleted);
        Assert.Equal(2, roundTripped.Entries.Count);
        Assert.Equal(document.Entries[@"C:\MUSIC\ALBUM\01.FLAC"], roundTripped.Entries[@"C:\MUSIC\ALBUM\01.FLAC"]);
        Assert.Equal(document.Entries[@"C:\MUSIC\LIVE.CUE|03"], roundTripped.Entries[@"C:\MUSIC\LIVE.CUE|03"]);
    }
}
