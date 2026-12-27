using DPlayer.Models;
using DPlayer.Services.PlayHistory;
using DPlayer.Services.SmartPlaylists;
using Xunit;

namespace DPlayer.Tests.Services;

public sealed class SmartPlaylistEvaluatorAndCatalogTests
{
    private static readonly DateTime NowUtc = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void PlayHistoryContracts_ExposeRequiredMembers()
    {
        Assert.True(typeof(IDisposable).IsAssignableFrom(typeof(IPlayHistoryStore)));
        Assert.True(typeof(IDisposable).IsAssignableFrom(typeof(IPlayHistoryService)));

        static async Task VerifySignaturesAsync(IPlayHistoryStore store, IPlayHistoryService service)
        {
            string key = store.NormalizeKey(@"C:\Music\a.flac");
            PlayHistoryDocument loaded = await store.LoadAsync(CancellationToken.None);
            await store.SaveAsync(loaded, CancellationToken.None);

            Action handler = () => { };
            service.HistoryChanged += handler;
            service.HistoryChanged -= handler;

            await service.EnsureInitializedAsync(CancellationToken.None);
            PlayHistoryDocument snapshot = service.GetSnapshot();
            service.RecordCompletedPlay(key, NowUtc);
            bool updated = await service.RecordLibrarySnapshotAsync(Array.Empty<Track>(), completeBackfillIfPending: true, CancellationToken.None);
            await service.FlushAsync(CancellationToken.None);
            await service.CleanupAsync();
            _ = snapshot;
            _ = updated;
        }

        Assert.NotNull((Func<IPlayHistoryStore, IPlayHistoryService, Task>)VerifySignaturesAsync);
    }

    [Fact]
    public void Catalog_All_MatchesExactSpecOrderAndParameterTiers()
    {
        var all = SmartPlaylistPresetCatalog.All;
        Assert.Equal(6, all.Count);

        AssertDescriptor(
            all[0],
            SmartPlaylistPreset.WholeLibrary,
            "整个媒体库",
            parameterLabel: null,
            defaultParameter: null,
            Array.Empty<(int?, string)>());

        AssertDescriptor(
            all[1],
            SmartPlaylistPreset.NeverPlayed,
            "从没播放过的歌",
            parameterLabel: null,
            defaultParameter: null,
            Array.Empty<(int?, string)>());

        AssertDescriptor(
            all[2],
            SmartPlaylistPreset.Played,
            "有播放记录的歌",
            parameterLabel: "时间范围",
            defaultParameter: null,
            new (int?, string)[]
            {
                (null, "不限"),
                (7, "最近 7 天"),
                (30, "最近 30 天"),
                (90, "最近 90 天"),
                (365, "最近 365 天"),
            });

        AssertDescriptor(
            all[3],
            SmartPlaylistPreset.MostPlayed,
            "最常播放的歌",
            parameterLabel: "数量上限",
            defaultParameter: 100,
            new (int?, string)[]
            {
                (25, "前 25 首"),
                (50, "前 50 首"),
                (100, "前 100 首"),
                (200, "前 200 首"),
                (500, "前 500 首"),
            });

        AssertDescriptor(
            all[4],
            SmartPlaylistPreset.RecentlyAdded,
            "最近添加的歌",
            parameterLabel: "添加时间",
            defaultParameter: 30,
            new (int?, string)[]
            {
                (7, "7 天内"),
                (14, "14 天内"),
                (30, "30 天内"),
                (90, "90 天内"),
                (180, "180 天内"),
                (365, "365 天内"),
            });

        AssertDescriptor(
            all[5],
            SmartPlaylistPreset.NotPlayedFor,
            "很久没听的歌",
            parameterLabel: "未播放时长",
            defaultParameter: 90,
            new (int?, string)[]
            {
                (30, "超过 30 天"),
                (60, "超过 60 天"),
                (90, "超过 90 天"),
                (180, "超过 180 天"),
                (365, "超过 365 天"),
            });
    }

    [Fact]
    public void Catalog_GetDescriptor_And_CreateDefaultRule_ReturnExpectedValues()
    {
        Assert.Equal(new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary, null),
            SmartPlaylistPresetCatalog.CreateDefaultRule(SmartPlaylistPreset.WholeLibrary));
        Assert.Equal(new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed, null),
            SmartPlaylistPresetCatalog.CreateDefaultRule(SmartPlaylistPreset.NeverPlayed));
        Assert.Equal(new SmartPlaylistRule(SmartPlaylistPreset.Played, null),
            SmartPlaylistPresetCatalog.CreateDefaultRule(SmartPlaylistPreset.Played));
        Assert.Equal(new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 100),
            SmartPlaylistPresetCatalog.CreateDefaultRule(SmartPlaylistPreset.MostPlayed));
        Assert.Equal(new SmartPlaylistRule(SmartPlaylistPreset.RecentlyAdded, 30),
            SmartPlaylistPresetCatalog.CreateDefaultRule(SmartPlaylistPreset.RecentlyAdded));
        Assert.Equal(new SmartPlaylistRule(SmartPlaylistPreset.NotPlayedFor, 90),
            SmartPlaylistPresetCatalog.CreateDefaultRule(SmartPlaylistPreset.NotPlayedFor));

        foreach (var descriptor in SmartPlaylistPresetCatalog.All)
        {
            Assert.Same(descriptor, SmartPlaylistPresetCatalog.GetDescriptor(descriptor.Preset));
        }
    }

    [Fact]
    public void Catalog_NormalizeRule_StripsParameterless_ValidatesOptions_AndFallsBackForUnknownEnum()
    {
        Assert.Equal(
            new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary, null),
            SmartPlaylistPresetCatalog.NormalizeRule(new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary, 50)));
        Assert.Equal(
            new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed, null),
            SmartPlaylistPresetCatalog.NormalizeRule(new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed, 10)));

        Assert.Equal(
            new SmartPlaylistRule(SmartPlaylistPreset.Played, null),
            SmartPlaylistPresetCatalog.NormalizeRule(new SmartPlaylistRule(SmartPlaylistPreset.Played, null)));
        Assert.Equal(
            new SmartPlaylistRule(SmartPlaylistPreset.Played, 30),
            SmartPlaylistPresetCatalog.NormalizeRule(new SmartPlaylistRule(SmartPlaylistPreset.Played, 30)));
        Assert.Equal(
            new SmartPlaylistRule(SmartPlaylistPreset.Played, null),
            SmartPlaylistPresetCatalog.NormalizeRule(new SmartPlaylistRule(SmartPlaylistPreset.Played, 14)));

        Assert.Equal(
            new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 200),
            SmartPlaylistPresetCatalog.NormalizeRule(new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 200)));
        Assert.Equal(
            new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 100),
            SmartPlaylistPresetCatalog.NormalizeRule(new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, null)));
        Assert.Equal(
            new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 100),
            SmartPlaylistPresetCatalog.NormalizeRule(new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 42)));

        Assert.Equal(
            new SmartPlaylistRule(SmartPlaylistPreset.RecentlyAdded, 14),
            SmartPlaylistPresetCatalog.NormalizeRule(new SmartPlaylistRule(SmartPlaylistPreset.RecentlyAdded, 14)));
        Assert.Equal(
            new SmartPlaylistRule(SmartPlaylistPreset.RecentlyAdded, 30),
            SmartPlaylistPresetCatalog.NormalizeRule(new SmartPlaylistRule(SmartPlaylistPreset.RecentlyAdded, null)));
        Assert.Equal(
            new SmartPlaylistRule(SmartPlaylistPreset.RecentlyAdded, 30),
            SmartPlaylistPresetCatalog.NormalizeRule(new SmartPlaylistRule(SmartPlaylistPreset.RecentlyAdded, 60)));

        Assert.Equal(
            new SmartPlaylistRule(SmartPlaylistPreset.NotPlayedFor, 60),
            SmartPlaylistPresetCatalog.NormalizeRule(new SmartPlaylistRule(SmartPlaylistPreset.NotPlayedFor, 60)));
        Assert.Equal(
            new SmartPlaylistRule(SmartPlaylistPreset.NotPlayedFor, 90),
            SmartPlaylistPresetCatalog.NormalizeRule(new SmartPlaylistRule(SmartPlaylistPreset.NotPlayedFor, null)));
        Assert.Equal(
            new SmartPlaylistRule(SmartPlaylistPreset.NotPlayedFor, 90),
            SmartPlaylistPresetCatalog.NormalizeRule(new SmartPlaylistRule(SmartPlaylistPreset.NotPlayedFor, 7)));

        Assert.Equal(
            new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary, null),
            SmartPlaylistPresetCatalog.NormalizeRule(new SmartPlaylistRule((SmartPlaylistPreset)999, 50)));
    }

    [Fact]
    public void Catalog_FormatSuggestedName_NormalizesAndFormatsExactStrings()
    {
        Assert.Equal("整个媒体库",
            SmartPlaylistPresetCatalog.FormatSuggestedName(new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary, 99)));
        Assert.Equal("从没播放过的歌",
            SmartPlaylistPresetCatalog.FormatSuggestedName(new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed, 99)));
        Assert.Equal("有播放记录的歌",
            SmartPlaylistPresetCatalog.FormatSuggestedName(new SmartPlaylistRule(SmartPlaylistPreset.Played, null)));
        Assert.Equal("有播放记录的歌 · 最近 7 天",
            SmartPlaylistPresetCatalog.FormatSuggestedName(new SmartPlaylistRule(SmartPlaylistPreset.Played, 7)));
        Assert.Equal("有播放记录的歌",
            SmartPlaylistPresetCatalog.FormatSuggestedName(new SmartPlaylistRule(SmartPlaylistPreset.Played, 15)));
        Assert.Equal("最常播放的歌 · 前 100 首",
            SmartPlaylistPresetCatalog.FormatSuggestedName(new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, null)));
        Assert.Equal("最常播放的歌 · 前 25 首",
            SmartPlaylistPresetCatalog.FormatSuggestedName(new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 25)));
        Assert.Equal("最近添加的歌 · 30 天内",
            SmartPlaylistPresetCatalog.FormatSuggestedName(new SmartPlaylistRule(SmartPlaylistPreset.RecentlyAdded, 999)));
        Assert.Equal("最近添加的歌 · 180 天内",
            SmartPlaylistPresetCatalog.FormatSuggestedName(new SmartPlaylistRule(SmartPlaylistPreset.RecentlyAdded, 180)));
        Assert.Equal("很久没听的歌 · 90 天",
            SmartPlaylistPresetCatalog.FormatSuggestedName(new SmartPlaylistRule(SmartPlaylistPreset.NotPlayedFor, null)));
        Assert.Equal("很久没听的歌 · 365 天",
            SmartPlaylistPresetCatalog.FormatSuggestedName(new SmartPlaylistRule(SmartPlaylistPreset.NotPlayedFor, 365)));
        Assert.Equal("整个媒体库",
            SmartPlaylistPresetCatalog.FormatSuggestedName(new SmartPlaylistRule((SmartPlaylistPreset)(-1), 25)));
    }

    [Fact]
    public void Evaluate_EmptyLibrary_OrEmptyHistory_BehavesAsExpected()
    {
        var emptyLibrary = Array.Empty<Track>();
        var emptyHistory = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var descriptor in SmartPlaylistPresetCatalog.All)
        {
            var rule = SmartPlaylistPresetCatalog.CreateDefaultRule(descriptor.Preset);
            Assert.Empty(SmartPlaylistEvaluator.Evaluate(rule, emptyLibrary, emptyHistory, NowUtc));
        }

        var tracks = new[]
        {
            MakeTrack(@"D:\Music\b.flac", artist: "Beta", album: "Album", trackNumber: 1),
            MakeTrack(@"D:\Music\a.flac", artist: "Alpha", album: "Album", trackNumber: 1),
        };

        var whole = SmartPlaylistEvaluator.Evaluate(
            new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary), tracks, emptyHistory, NowUtc);
        Assert.Equal(new[] { @"D:\Music\a.flac", @"D:\Music\b.flac" }, whole.Select(t => t.FilePath));

        var never = SmartPlaylistEvaluator.Evaluate(
            new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed), tracks, emptyHistory, NowUtc);
        Assert.Equal(new[] { @"D:\Music\a.flac", @"D:\Music\b.flac" }, never.Select(t => t.FilePath));

        Assert.Empty(SmartPlaylistEvaluator.Evaluate(
            new SmartPlaylistRule(SmartPlaylistPreset.Played), tracks, emptyHistory, NowUtc));
        Assert.Empty(SmartPlaylistEvaluator.Evaluate(
            new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 25), tracks, emptyHistory, NowUtc));
        Assert.Empty(SmartPlaylistEvaluator.Evaluate(
            new SmartPlaylistRule(SmartPlaylistPreset.RecentlyAdded, 30), tracks, emptyHistory, NowUtc));
        Assert.Empty(SmartPlaylistEvaluator.Evaluate(
            new SmartPlaylistRule(SmartPlaylistPreset.NotPlayedFor, 90), tracks, emptyHistory, NowUtc));
    }

    [Fact]
    public void Evaluate_WholeLibrary_UsesCanonicalTieBreakHierarchy()
    {
        var tracks = new[]
        {
            MakeTrack(@"D:\Music\z_no_artist.flac", artist: "   ", album: "A", discNumber: 1, trackNumber: 1),
            MakeTrack(@"D:\Music\y_null_artist.flac", artist: null, album: "A", discNumber: 1, trackNumber: 1),
            MakeTrack(@"D:\Music\a_no_album.flac", artist: "Alpha", album: "  ", discNumber: 1, trackNumber: 1),
            MakeTrack(@"D:\Music\a_disc_none_t2.flac", artist: " Alpha ", album: "Album1", discNumber: 0, trackNumber: 2),
            MakeTrack(@"D:\Music\a_disc_none_t_none_b.flac", artist: "alpha", album: "Album1", discNumber: null, trackNumber: 0),
            MakeTrack(@"D:\Music\a_disc_none_t_none_a.flac", artist: "ALPHA", album: "Album1", discNumber: -1, trackNumber: null),
            MakeTrack(@"D:\Music\a_disc2_t1.flac", artist: "Alpha", album: "Album1", discNumber: 2, trackNumber: 1),
            MakeTrack(@"D:\Music\a_disc1_t2.flac", artist: "Alpha", album: "Album1", discNumber: 1, trackNumber: 2),
            MakeTrack(@"D:\Music\a_disc1_t1.flac", artist: "Alpha", album: "Album1", discNumber: 1, trackNumber: 1),
            MakeTrack(@"D:\Music\b_album.flac", artist: "Beta", album: "Album0", discNumber: 1, trackNumber: 1),
        };

        var result = SmartPlaylistEvaluator.Evaluate(
            new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary),
            tracks,
            new Dictionary<string, PlayHistoryEntry>(),
            NowUtc);

        Assert.Equal(
            new[]
            {
                @"D:\Music\a_disc1_t1.flac",
                @"D:\Music\a_disc1_t2.flac",
                @"D:\Music\a_disc2_t1.flac",
                @"D:\Music\a_disc_none_t2.flac",
                @"D:\Music\a_disc_none_t_none_a.flac",
                @"D:\Music\a_disc_none_t_none_b.flac",
                @"D:\Music\a_no_album.flac",
                @"D:\Music\b_album.flac",
                @"D:\Music\y_null_artist.flac",
                @"D:\Music\z_no_artist.flac",
            },
            result.Select(t => t.FilePath));
    }

    [Fact]
    public void Evaluate_NeverPlayed_IncludesMissingZeroAndNonPositivePlayCountsOnly()
    {
        var tracks = new[]
        {
            MakeTrack(@"D:\Music\missing.flac", artist: "A", album: "Alb", trackNumber: 3),
            MakeTrack(@"D:\Music\zero.flac", artist: "A", album: "Alb", trackNumber: 1),
            MakeTrack(@"D:\Music\negative.flac", artist: "A", album: "Alb", trackNumber: 2),
            MakeTrack(@"D:\Music\played.flac", artist: "A", album: "Alb", trackNumber: 4),
        };

        var history = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\MUSIC\ZERO.FLAC"] = new(PlayCount: 0, LastPlayedUtc: null, FirstSeenUtc: NowUtc.AddDays(-5)),
            [@"D:\MUSIC\NEGATIVE.FLAC"] = new(PlayCount: -1, LastPlayedUtc: NowUtc, FirstSeenUtc: NowUtc.AddDays(-5)),
            [@"D:\MUSIC\PLAYED.FLAC"] = new(PlayCount: 1, LastPlayedUtc: NowUtc.AddDays(-1), FirstSeenUtc: NowUtc.AddDays(-5)),
        };

        var result = SmartPlaylistEvaluator.Evaluate(
            new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed),
            tracks,
            history,
            NowUtc);

        Assert.Equal(
            new[]
            {
                @"D:\Music\zero.flac",
                @"D:\Music\negative.flac",
                @"D:\Music\missing.flac",
            },
            result.Select(t => t.FilePath));
    }

    [Fact]
    public void Evaluate_Played_HandlesUnlimitedAndWindowBoundariesAndOrdering()
    {
        var exactCutoff7Days = NowUtc.AddDays(-7);
        var tracks = new[]
        {
            MakeTrack(@"D:\Music\recent_b.flac", artist: "B", album: "Alb", trackNumber: 1),
            MakeTrack(@"D:\Music\recent_a.flac", artist: "A", album: "Alb", trackNumber: 1),
            MakeTrack(@"D:\Music\boundary.flac", artist: "C", album: "Alb", trackNumber: 1),
            MakeTrack(@"D:\Music\just_outside.flac", artist: "D", album: "Alb", trackNumber: 1),
            MakeTrack(@"D:\Music\null_last_played.flac", artist: "E", album: "Alb", trackNumber: 1),
            MakeTrack(@"D:\Music\zero_count.flac", artist: "F", album: "Alb", trackNumber: 1),
        };

        var history = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\MUSIC\RECENT_B.FLAC"] = new(2, NowUtc.AddDays(-1), NowUtc.AddDays(-20)),
            [@"D:\MUSIC\RECENT_A.FLAC"] = new(1, NowUtc.AddDays(-1), NowUtc.AddDays(-20)),
            [@"D:\MUSIC\BOUNDARY.FLAC"] = new(1, exactCutoff7Days, NowUtc.AddDays(-20)),
            [@"D:\MUSIC\JUST_OUTSIDE.FLAC"] = new(5, exactCutoff7Days.AddTicks(-1), NowUtc.AddDays(-20)),
            [@"D:\MUSIC\NULL_LAST_PLAYED.FLAC"] = new(1, null, NowUtc.AddDays(-20)),
            [@"D:\MUSIC\ZERO_COUNT.FLAC"] = new(0, NowUtc, NowUtc.AddDays(-1)),
        };

        var last7Days = SmartPlaylistEvaluator.Evaluate(
            new SmartPlaylistRule(SmartPlaylistPreset.Played, 7),
            tracks,
            history,
            NowUtc);

        Assert.Equal(
            new[]
            {
                @"D:\Music\recent_a.flac",
                @"D:\Music\recent_b.flac",
                @"D:\Music\boundary.flac",
            },
            last7Days.Select(t => t.FilePath));

        var unlimited = SmartPlaylistEvaluator.Evaluate(
            new SmartPlaylistRule(SmartPlaylistPreset.Played, null),
            tracks,
            history,
            NowUtc);

        Assert.Equal(
            new[]
            {
                @"D:\Music\recent_a.flac",
                @"D:\Music\recent_b.flac",
                @"D:\Music\boundary.flac",
                @"D:\Music\just_outside.flac",
                @"D:\Music\null_last_played.flac",
            },
            unlimited.Select(t => t.FilePath));
    }

    [Fact]
    public void Evaluate_MostPlayed_SortsByCountDescThenLastPlayedDescThenCanonicalAndTruncates()
    {
        var tracks = new List<Track>();
        var history = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase);

        // 30 tracks total: verify 25-item cap and multi-key tie breaking at the top
        tracks.Add(MakeTrack(@"D:\Music\top_tie_b.flac", artist: "ArtistB", album: "Alb", trackNumber: 1));
        history[@"D:\MUSIC\TOP_TIE_B.FLAC"] = new(10, NowUtc.AddDays(-1), NowUtc.AddDays(-30));

        tracks.Add(MakeTrack(@"D:\Music\top_tie_a.flac", artist: "ArtistA", album: "Alb", trackNumber: 1));
        history[@"D:\MUSIC\TOP_TIE_A.FLAC"] = new(10, NowUtc.AddDays(-1), NowUtc.AddDays(-30));

        tracks.Add(MakeTrack(@"D:\Music\top_older.flac", artist: "ArtistA", album: "Alb", trackNumber: 1));
        history[@"D:\MUSIC\TOP_OLDER.FLAC"] = new(10, NowUtc.AddDays(-3), NowUtc.AddDays(-30));

        tracks.Add(MakeTrack(@"D:\Music\top_null_date.flac", artist: "ArtistA", album: "Alb", trackNumber: 1));
        history[@"D:\MUSIC\TOP_NULL_DATE.FLAC"] = new(10, null, NowUtc.AddDays(-30));

        tracks.Add(MakeTrack(@"D:\Music\never.flac", artist: "ArtistA", album: "Alb", trackNumber: 1));
        history[@"D:\MUSIC\NEVER.FLAC"] = new(0, NowUtc, NowUtc);

        for (int i = 1; i <= 26; i++)
        {
            var path = $@"D:\Music\filler_{i:D2}.flac";
            tracks.Add(MakeTrack(path, artist: "Filler", album: "Alb", trackNumber: i));
            history[path.ToUpperInvariant()] = new(1, NowUtc.AddDays(-10), NowUtc.AddDays(-40));
        }

        var result = SmartPlaylistEvaluator.Evaluate(
            new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 25),
            tracks,
            history,
            NowUtc);

        Assert.Equal(25, result.Count);
        Assert.Equal(
            new[]
            {
                @"D:\Music\top_tie_a.flac",
                @"D:\Music\top_tie_b.flac",
                @"D:\Music\top_older.flac",
                @"D:\Music\top_null_date.flac",
                @"D:\Music\filler_01.flac",
            },
            result.Take(5).Select(t => t.FilePath));
        Assert.Equal(@"D:\Music\filler_21.flac", result[^1].FilePath);
        Assert.DoesNotContain(result, t => t.FilePath == @"D:\Music\never.flac");
    }

    [Fact]
    public void Evaluate_RecentlyAdded_IncludesExactBoundaryAndSortsByFirstSeenDescThenCanonical()
    {
        var cutoff30Days = NowUtc.AddDays(-30);
        var tracks = new[]
        {
            MakeTrack(@"D:\Music\added_today_b.flac", artist: "B", album: "Alb", trackNumber: 1),
            MakeTrack(@"D:\Music\added_today_a.flac", artist: "A", album: "Alb", trackNumber: 1),
            MakeTrack(@"D:\Music\added_boundary.flac", artist: "C", album: "Alb", trackNumber: 1),
            MakeTrack(@"D:\Music\added_too_old.flac", artist: "A", album: "Alb", trackNumber: 1),
            MakeTrack(@"D:\Music\null_first_seen.flac", artist: "A", album: "Alb", trackNumber: 1),
            MakeTrack(@"D:\Music\no_entry.flac", artist: "A", album: "Alb", trackNumber: 1),
        };

        var history = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\MUSIC\ADDED_TODAY_B.FLAC"] = new(0, null, NowUtc.AddHours(-2)),
            [@"D:\MUSIC\ADDED_TODAY_A.FLAC"] = new(0, null, NowUtc.AddHours(-2)),
            [@"D:\MUSIC\ADDED_BOUNDARY.FLAC"] = new(0, null, cutoff30Days),
            [@"D:\MUSIC\ADDED_TOO_OLD.FLAC"] = new(5, NowUtc, cutoff30Days.AddTicks(-1)),
            [@"D:\MUSIC\NULL_FIRST_SEEN.FLAC"] = new(3, NowUtc, null),
        };

        var result = SmartPlaylistEvaluator.Evaluate(
            new SmartPlaylistRule(SmartPlaylistPreset.RecentlyAdded, 30),
            tracks,
            history,
            NowUtc);

        Assert.Equal(
            new[]
            {
                @"D:\Music\added_today_a.flac",
                @"D:\Music\added_today_b.flac",
                @"D:\Music\added_boundary.flac",
            },
            result.Select(t => t.FilePath));
    }

    [Fact]
    public void Evaluate_NotPlayedFor_RequiresStrictlyBeforeCutoffAndPlayCountAtLeastOne_SortsOldestFirst()
    {
        var cutoff90Days = NowUtc.AddDays(-90);
        var tracks = new[]
        {
            MakeTrack(@"D:\Music\oldest_b.flac", artist: "B", album: "Alb", trackNumber: 1),
            MakeTrack(@"D:\Music\oldest_a.flac", artist: "A", album: "Alb", trackNumber: 1),
            MakeTrack(@"D:\Music\just_over_90d.flac", artist: "C", album: "Alb", trackNumber: 1),
            MakeTrack(@"D:\Music\exact_90d.flac", artist: "D", album: "Alb", trackNumber: 1),
            MakeTrack(@"D:\Music\recent.flac", artist: "E", album: "Alb", trackNumber: 1),
            MakeTrack(@"D:\Music\never_played.flac", artist: "F", album: "Alb", trackNumber: 1),
            MakeTrack(@"D:\Music\null_last_played.flac", artist: "G", album: "Alb", trackNumber: 1),
        };

        var history = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\MUSIC\OLDEST_B.FLAC"] = new(3, NowUtc.AddDays(-300), NowUtc.AddDays(-400)),
            [@"D:\MUSIC\OLDEST_A.FLAC"] = new(1, NowUtc.AddDays(-300), NowUtc.AddDays(-400)),
            [@"D:\MUSIC\JUST_OVER_90D.FLAC"] = new(2, cutoff90Days.AddTicks(-1), NowUtc.AddDays(-200)),
            [@"D:\MUSIC\EXACT_90D.FLAC"] = new(2, cutoff90Days, NowUtc.AddDays(-200)),
            [@"D:\MUSIC\RECENT.FLAC"] = new(4, NowUtc.AddDays(-10), NowUtc.AddDays(-200)),
            [@"D:\MUSIC\NEVER_PLAYED.FLAC"] = new(0, null, NowUtc.AddDays(-500)),
            [@"D:\MUSIC\NULL_LAST_PLAYED.FLAC"] = new(2, null, NowUtc.AddDays(-500)),
        };

        var result = SmartPlaylistEvaluator.Evaluate(
            new SmartPlaylistRule(SmartPlaylistPreset.NotPlayedFor, 90),
            tracks,
            history,
            NowUtc);

        Assert.Equal(
            new[]
            {
                @"D:\Music\oldest_a.flac",
                @"D:\Music\oldest_b.flac",
                @"D:\Music\just_over_90d.flac",
            },
            result.Select(t => t.FilePath));
    }

    [Fact]
    public void Evaluate_CueVirtualTrackAndSyntheticPath_MatchCaseInsensitivelyInOrdinalDictionary()
    {
        var tracks = new[]
        {
            MakeTrack(@"d:\music\Live.cue|03", artist: "Live Band", album: "Live", trackNumber: 3),
            MakeTrack(@"d:\music\Live.cue|9", artist: "Live Band", album: "Live", trackNumber: 9),
            MakeTrack(@"d:\music\Album\01.flac", artist: "Live Band", album: "Studio", trackNumber: 1),
            MakeTrack("synthetic::relative-track", artist: "Live Band", album: "Synthetic", trackNumber: 1),
        };

        // Simulates System.Text.Json deserialized Dictionary (Ordinal comparer with uppercase normalized keys)
        var ordinalHistory = new Dictionary<string, PlayHistoryEntry>(StringComparer.Ordinal)
        {
            [@"D:\MUSIC\LIVE.CUE|03"] = new(7, NowUtc.AddDays(-1), NowUtc.AddDays(-10)),
            [@"D:\MUSIC\LIVE.CUE|09"] = new(5, NowUtc.AddDays(-1), NowUtc.AddDays(-10)),
            [@"D:\MUSIC\ALBUM\01.FLAC"] = new(4, NowUtc.AddDays(-2), NowUtc.AddDays(-10)),
            ["synthetic::relative-track"] = new(2, NowUtc.AddDays(-3), NowUtc.AddDays(-10)),
        };

        var mostPlayed = SmartPlaylistEvaluator.Evaluate(
            new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 25),
            tracks,
            ordinalHistory,
            NowUtc);

        Assert.Equal(
            new[]
            {
                @"d:\music\Live.cue|03",
                @"d:\music\Live.cue|9",
                @"d:\music\Album\01.flac",
                "synthetic::relative-track",
            },
            mostPlayed.Select(t => t.FilePath));

        var neverPlayed = SmartPlaylistEvaluator.Evaluate(
            new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed),
            tracks,
            ordinalHistory,
            NowUtc);

        Assert.Empty(neverPlayed);
    }

    [Fact]
    public void Evaluate_And_NormalizeRule_ThrowOnNullArguments()
    {
        var emptyTracks = Array.Empty<Track>();
        var emptyHistory = new Dictionary<string, PlayHistoryEntry>();
        var rule = new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary);

        Assert.Throws<ArgumentNullException>(() => SmartPlaylistPresetCatalog.NormalizeRule(null!));
        Assert.Throws<ArgumentNullException>(() => SmartPlaylistEvaluator.Evaluate(null!, emptyTracks, emptyHistory, NowUtc));
        Assert.Throws<ArgumentNullException>(() => SmartPlaylistEvaluator.Evaluate(rule, null!, emptyHistory, NowUtc));
        Assert.Throws<ArgumentNullException>(() => SmartPlaylistEvaluator.Evaluate(rule, emptyTracks, null!, NowUtc));
    }

    private static void AssertDescriptor(
        SmartPlaylistPresetDescriptor actual,
        SmartPlaylistPreset expectedPreset,
        string expectedDisplayName,
        string? parameterLabel,
        int? defaultParameter,
        IReadOnlyList<(int? Value, string DisplayText)> expectedOptions)
    {
        Assert.Equal(expectedPreset, actual.Preset);
        Assert.Equal(expectedDisplayName, actual.DisplayName);
        Assert.Equal(parameterLabel, actual.ParameterLabel);
        Assert.Equal(defaultParameter, actual.DefaultParameter);
        Assert.Equal(
            expectedOptions,
            actual.ParameterOptions.Select(o => (o.Value, o.DisplayText)).ToArray());
    }

    [Fact]
    public void NormalizeRule_NormalizesSortColumnAndClearsInvalidColumn()
    {
        var valid = SmartPlaylistPresetCatalog.NormalizeRule(
            new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 50, "duration", true));
        Assert.Equal("Duration", valid.SortColumn);
        Assert.True(valid.SortDescending);

        var invalid = SmartPlaylistPresetCatalog.NormalizeRule(
            new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary, null, "NotAColumn", true));
        Assert.Null(invalid.SortColumn);
        Assert.False(invalid.SortDescending);

        var blank = SmartPlaylistPresetCatalog.NormalizeRule(
            new SmartPlaylistRule(SmartPlaylistPreset.Played, 30, "   ", true));
        Assert.Null(blank.SortColumn);
        Assert.False(blank.SortDescending);
    }

    [Fact]
    public void Evaluate_MostPlayed_WithSortColumn_TruncatesTopNFirstThenSortsByColumn()
    {
        // 26 首曲目中第 26 首播放次数最少但标题和时长都排最前：
        // 先截断 Top 25（排除 t26），再按 Title 升序或 Duration 降序排列。
        var twentySix = Enumerable.Range(1, 26)
            .Select(i => MakeTrack($@"D:\Music\t{i:D2}.flac") with
            {
                Title = i == 26 ? "000-LowestPlays" : $"Track-{26 - i:D2}",
                Duration = TimeSpan.FromSeconds(i == 26 ? 10 : 100 + i),
            })
            .ToArray();
        var manyHistory = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i <= 26; i++)
            manyHistory[$@"D:\MUSIC\T{i:D2}.FLAC"] = new(PlayCount: 100 - i, LastPlayedUtc: NowUtc.AddMinutes(-i), FirstSeenUtc: NowUtc.AddDays(-2));

        var ascRule = new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 25, SortColumn: "Title", SortDescending: false);
        var ascResult = SmartPlaylistEvaluator.Evaluate(ascRule, twentySix, manyHistory, NowUtc);

        Assert.Equal(25, ascResult.Count);
        Assert.DoesNotContain(ascResult, t => t.FilePath.EndsWith("t26.flac", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Track-01", ascResult[0].Title);
        Assert.Equal("Track-25", ascResult[^1].Title);

        var descRule = new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 25, SortColumn: "Duration", SortDescending: true);
        var descResult = SmartPlaylistEvaluator.Evaluate(descRule, twentySix, manyHistory, NowUtc);
        Assert.Equal(25, descResult.Count);
        Assert.DoesNotContain(descResult, t => t.FilePath.EndsWith("t26.flac", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(TimeSpan.FromSeconds(125), descResult[0].Duration);
        Assert.Equal(TimeSpan.FromSeconds(101), descResult[^1].Duration);
    }

    [Fact]
    public void Evaluate_MostPlayed_SortedByAlbum_OrdersMultiDiscTracksByDiscThenTrackNumber()
    {
        var tracks = new[]
        {
            MakeTrack(@"D:\Music\Gentou\16.flac", artist: "ヨルシカ", album: "Album B", discNumber: 2, trackNumber: 1) with { Title = "第一夜" },
            MakeTrack(@"D:\Music\Gentou\01.flac", artist: "ヨルシカ", album: "Album B", discNumber: 1, trackNumber: 1) with { Title = "夏の肖像" },
            MakeTrack(@"D:\Music\Gentou\17.flac", artist: "ヨルシカ", album: "Album B", discNumber: 2, trackNumber: 2) with { Title = "第二夜" },
            MakeTrack(@"D:\Music\Gentou\02.flac", artist: "ヨルシカ", album: "Album B", discNumber: 1, trackNumber: 2) with { Title = "都落ち" },
            MakeTrack(@"D:\Music\MultiFolder\Disk 2\01.flac", artist: "ArtistA", album: "Album A", discNumber: null, trackNumber: 1) with { Title = "A-D2T1" },
            MakeTrack(@"D:\Music\MultiFolder\Disk 1\02.flac", artist: "ArtistA", album: "Album A", discNumber: null, trackNumber: 2) with { Title = "A-D1T2" },
            MakeTrack(@"D:\Music\MultiFolder\Disk 1\01.flac", artist: "ArtistA", album: "Album A", discNumber: null, trackNumber: 1) with { Title = "A-D1T1" },
        };

        // 故意让 Disc 2 的播放次数高于 Disc 1，复现 MostPlayed 默认排序后再按专辑排序时的同碟交叉问题
        var history = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\MUSIC\GENTOU\16.FLAC"] = new(PlayCount: 20, LastPlayedUtc: NowUtc.AddMinutes(-1), FirstSeenUtc: NowUtc.AddDays(-5)),
            [@"D:\MUSIC\GENTOU\01.FLAC"] = new(PlayCount: 19, LastPlayedUtc: NowUtc.AddMinutes(-2), FirstSeenUtc: NowUtc.AddDays(-5)),
            [@"D:\MUSIC\GENTOU\17.FLAC"] = new(PlayCount: 18, LastPlayedUtc: NowUtc.AddMinutes(-3), FirstSeenUtc: NowUtc.AddDays(-5)),
            [@"D:\MUSIC\GENTOU\02.FLAC"] = new(PlayCount: 17, LastPlayedUtc: NowUtc.AddMinutes(-4), FirstSeenUtc: NowUtc.AddDays(-5)),
            [@"D:\MUSIC\MULTIFOLDER\DISK 2\01.FLAC"] = new(PlayCount: 16, LastPlayedUtc: NowUtc.AddMinutes(-5), FirstSeenUtc: NowUtc.AddDays(-5)),
            [@"D:\MUSIC\MULTIFOLDER\DISK 1\02.FLAC"] = new(PlayCount: 15, LastPlayedUtc: NowUtc.AddMinutes(-6), FirstSeenUtc: NowUtc.AddDays(-5)),
            [@"D:\MUSIC\MULTIFOLDER\DISK 1\01.FLAC"] = new(PlayCount: 14, LastPlayedUtc: NowUtc.AddMinutes(-7), FirstSeenUtc: NowUtc.AddDays(-5)),
        };

        var ascRule = new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 25, SortColumn: "Album", SortDescending: false);
        var ascResult = SmartPlaylistEvaluator.Evaluate(ascRule, tracks, history, NowUtc);
        Assert.Equal(
            new[] { "A-D1T1", "A-D1T2", "A-D2T1", "夏の肖像", "都落ち", "第一夜", "第二夜" },
            ascResult.Select(t => t.Title));

        var descRule = new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 25, SortColumn: "Album", SortDescending: true);
        var descResult = SmartPlaylistEvaluator.Evaluate(descRule, tracks, history, NowUtc);
        Assert.Equal(
            new[] { "夏の肖像", "都落ち", "第一夜", "第二夜", "A-D1T1", "A-D1T2", "A-D2T1" },
            descResult.Select(t => t.Title));
    }

    [Fact]
    public void Evaluate_WholeLibrary_CanonicalSort_RecognizesDiscSubfolderAndAlbumSuffix()
    {
        var tracks = new[]
        {
            MakeTrack(@"D:\Music\FolderAlbum\Disk 2\01.flac", artist: "ArtistA", album: "FolderAlbum", discNumber: null, trackNumber: 1) with { Title = "F-D2T1" },
            MakeTrack(@"D:\Music\FolderAlbum\Disk 1\01.flac", artist: "ArtistA", album: "FolderAlbum", discNumber: null, trackNumber: 1) with { Title = "F-D1T1" },
            MakeTrack(@"D:\Music\FolderAlbum\Disk 2\02.flac", artist: "ArtistA", album: "FolderAlbum", discNumber: null, trackNumber: 2) with { Title = "F-D2T2" },
            MakeTrack(@"D:\Music\FolderAlbum\Disk 1\02.flac", artist: "ArtistA", album: "FolderAlbum", discNumber: null, trackNumber: 2) with { Title = "F-D1T2" },
            MakeTrack(@"D:\Music\SuffixAlbum\02.flac", artist: "ArtistA", album: "SuffixAlbum [Disc 2]", discNumber: null, trackNumber: 1) with { Title = "S-D2T1" },
            MakeTrack(@"D:\Music\SuffixAlbum\01.flac", artist: "ArtistA", album: "SuffixAlbum [Disc 1]", discNumber: null, trackNumber: 1) with { Title = "S-D1T1" },
        };

        var result = SmartPlaylistEvaluator.Evaluate(
            new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary),
            tracks,
            new Dictionary<string, PlayHistoryEntry>(),
            NowUtc);

        Assert.Equal(
            new[] { "F-D1T1", "F-D1T2", "F-D2T1", "F-D2T2", "S-D1T1", "S-D2T1" },
            result.Select(t => t.Title));
    }

    private static Track MakeTrack(
        string filePath,
        string? artist = "Artist",
        string? album = "Album",
        int? discNumber = 1,
        int? trackNumber = 1) =>
        new(
            FilePath: filePath,
            Title: filePath,
            Artist: artist,
            Album: album,
            Genre: null,
            Year: 2026,
            SampleRate: 44100,
            AlbumArt: null,
            Duration: TimeSpan.FromMinutes(3),
            TrackNumber: trackNumber,
            DiscNumber: discNumber);
}
