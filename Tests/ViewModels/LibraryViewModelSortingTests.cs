using DPlayer.Configuration;
using DPlayer.Extensions;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlayHistory;
using DPlayer.Services.PlaylistFiles;
using DPlayer.Tests.TestSupport;
using DPlayer.ViewModels;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class LibraryViewModelSortingTests : IAsyncDisposable
{
    private readonly ISettingsPersistence _settings = Substitute.For<ISettingsPersistence>();
    private readonly ILibraryRootScanner _rootScanner = Substitute.For<ILibraryRootScanner>();
    private readonly ILibraryCache _cache = Substitute.For<ILibraryCache>();
    private readonly ITrackMetadataReader _metadata = Substitute.For<ITrackMetadataReader>();
    private readonly IPlaybackService _player = Substitute.For<IPlaybackService>();
    private readonly IFileDialogService _fileDialog = Substitute.For<IFileDialogService>();
    private readonly IPlaylistFileService _playlistFiles = Substitute.For<IPlaylistFileService>();
    private readonly ILibraryWatcher _watcher = Substitute.For<ILibraryWatcher>();
    private readonly ManualTimeProvider _clock = new();
    private readonly List<LibraryViewModel> _vms = [];
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"dplayer-libsort-{Guid.NewGuid():N}");

    private AppSettings _currentSettings = new();

    public LibraryViewModelSortingTests()
    {
        Directory.CreateDirectory(_root);
        _currentSettings = new AppSettings { LibraryFolders = [_root] };

        _settings.LoadAsync().Returns(_ => Task.FromResult(_currentSettings));
        _settings.UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>())
            .Returns(ci =>
            {
                var mutator = ci.ArgAt<Func<AppSettings, AppSettings>>(0);
                _currentSettings = mutator(_currentSettings);
                return Task.CompletedTask;
            });

        _watcher.ReplaceRootsAsync(
                Arg.Any<long>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>([]));
        _metadata.CreateFallback(Arg.Any<string>())
            .Returns(ci => MakeTrack(ci.ArgAt<string>(0), Path.GetFileNameWithoutExtension(ci.ArgAt<string>(0))));
        _metadata.ReadAsync(Arg.Any<string>())
            .Returns(ci => Task.FromResult(MakeTrack(ci.ArgAt<string>(0), Path.GetFileNameWithoutExtension(ci.ArgAt<string>(0)))));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var vm in _vms)
            await vm.CleanupAsync();
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // best-effort temp cleanup
        }
    }

    [Fact]
    public void SortArtists_AllDimensions_AscDesc_UnknownPinnedLastAndTieBreakers()
    {
        var t1 = MakeTrack(Path.Combine(_root, "1.flac"), "T1", "Alpha", "A1");
        var t2 = MakeTrack(Path.Combine(_root, "2.flac"), "T2", "Alpha", "A2");
        var t3 = MakeTrack(Path.Combine(_root, "3.flac"), "T3", "Beta", "B1");
        var t4 = MakeTrack(Path.Combine(_root, "4.flac"), "T4", "Beta", "B2");
        var t5 = MakeTrack(Path.Combine(_root, "5.flac"), "T5", "Beta", "B3");
        var t6 = MakeTrack(Path.Combine(_root, "6.flac"), "T6", "Gamma", "G1");
        var t7 = MakeTrack(Path.Combine(_root, "7.flac"), "T7", "Gamma", "G2");
        var t8 = MakeTrack(Path.Combine(_root, "8.flac"), "T8", "Delta", "D1");
        var t9 = MakeTrack(Path.Combine(_root, "9.flac"), "T9", "Delta", "D2");
        var t10 = MakeTrack(Path.Combine(_root, "10.flac"), "T10", "Delta", "D3");
        var tu = MakeTrack(Path.Combine(_root, "u.flac"), "TU", null, "U1");

        var alpha = new LibraryArtist("Alpha", false, [MakeAlbum("A1", "Alpha", false, 2001, t1), MakeAlbum("A2", "Alpha", false, 2002, t2)], [t1, t2]);
        var beta = new LibraryArtist("Beta", false, [MakeAlbum("B1", "Beta", false, 2001, t3), MakeAlbum("B2", "Beta", false, 2002, t4)], [t3, t4, t5]);
        var gamma = new LibraryArtist("Gamma", false, [MakeAlbum("G1", "Gamma", false, 2001, t6)], [t6, t7]);
        var delta = new LibraryArtist("Delta", false, [MakeAlbum("D1", "Delta", false, 2001, t8), MakeAlbum("D2", "Delta", false, 2002, t9)], [t8, t9, t10]);
        var unknown = new LibraryArtist(LibraryGrouping.UnknownArtist, true, [MakeAlbum("U1", LibraryGrouping.UnknownArtist, false, 2025, tu)], [tu, tu, tu, tu, tu]);

        var input = new[] { unknown, gamma, delta, beta, alpha };

        Assert.Equal(["Alpha", "Beta", "Delta", "Gamma", LibraryGrouping.UnknownArtist],
            LibrarySorter.SortArtists(input, LibraryArtistSortBy.Name, ascending: true).Select(a => a.Name));
        Assert.Equal(["Gamma", "Delta", "Beta", "Alpha", LibraryGrouping.UnknownArtist],
            LibrarySorter.SortArtists(input, LibraryArtistSortBy.Name, ascending: false).Select(a => a.Name));

        // AlbumCount: Beta(2,3), Delta(2,3), Alpha(2,2), Gamma(1,2) -> Unknown always last
        Assert.Equal(["Gamma", "Beta", "Delta", "Alpha", LibraryGrouping.UnknownArtist],
            LibrarySorter.SortArtists(input, LibraryArtistSortBy.AlbumCount, ascending: true).Select(a => a.Name));
        Assert.Equal(["Beta", "Delta", "Alpha", "Gamma", LibraryGrouping.UnknownArtist],
            LibrarySorter.SortArtists(input, LibraryArtistSortBy.AlbumCount, ascending: false).Select(a => a.Name));

        // TrackCount: Beta(2,3), Delta(2,3), Alpha(2,2), Gamma(1,2) -> Unknown always last
        Assert.Equal(["Alpha", "Gamma", "Beta", "Delta", LibraryGrouping.UnknownArtist],
            LibrarySorter.SortArtists(input, LibraryArtistSortBy.TrackCount, ascending: true).Select(a => a.Name));
        Assert.Equal(["Beta", "Delta", "Alpha", "Gamma", LibraryGrouping.UnknownArtist],
            LibrarySorter.SortArtists(input, LibraryArtistSortBy.TrackCount, ascending: false).Select(a => a.Name));
    }

    [Fact]
    public void SortAlbums_And_SortArtistAlbums_MissingAndUnknownPinnedLastInBothDirections()
    {
        var unknownAlbum = MakeAlbum(LibraryGrouping.UnknownAlbum, "Zed", true, 2024, MakeTrack(Path.Combine(_root, "u.flac"), "U"));
        var noArtist = MakeAlbum("Orphan", LibraryGrouping.UnknownArtist, false, 2023, MakeTrack(Path.Combine(_root, "o.flac"), "O"));
        var aNoYear = MakeAlbum("A-NoYear", "ArtistA", false, null, MakeTrack(Path.Combine(_root, "a0.flac"), "A0"));
        var aZeroYear = MakeAlbum("B-ZeroYear", "ArtistA", false, 0, MakeTrack(Path.Combine(_root, "az.flac"), "AZ"));
        var a2020 = MakeAlbum("C-2020", "ArtistA", false, 2020, MakeTrack(Path.Combine(_root, "a20.flac"), "A20"));
        var a1995 = MakeAlbum("D-1995", "ArtistA", false, 1995, MakeTrack(Path.Combine(_root, "a95.flac"), "A95"));
        var b2020 = MakeAlbum("C-2020", "ArtistB", false, 2020, MakeTrack(Path.Combine(_root, "b20.flac"), "B20"));

        var input = new[] { unknownAlbum, noArtist, aNoYear, aZeroYear, b2020, a2020, a1995 };

        var added = new Dictionary<LibraryAlbum, DateTime?>
        {
            [unknownAlbum] = new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc),
            [noArtist] = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
            [aNoYear] = null,
            [aZeroYear] = null,
            [a2020] = new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc),
            [a1995] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            [b2020] = new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc),
        };

        // Title: isUnknown always last in both directions; tie-break Artist asc
        Assert.Equal([aNoYear, aZeroYear, a2020, b2020, a1995, noArtist, unknownAlbum],
            LibrarySorter.SortAlbums(input, LibraryAlbumSortBy.Title, ascending: true));
        Assert.Equal([noArtist, a1995, a2020, b2020, aZeroYear, aNoYear, unknownAlbum],
            LibrarySorter.SortAlbums(input, LibraryAlbumSortBy.Title, ascending: false));

        // Artist: UnknownArtist always last in both directions; valid Year asc then missing Year, then Title asc
        Assert.Equal([a1995, a2020, aNoYear, aZeroYear, b2020, unknownAlbum, noArtist],
            LibrarySorter.SortAlbums(input, LibraryAlbumSortBy.Artist, ascending: true));
        Assert.Equal([unknownAlbum, b2020, a1995, a2020, aNoYear, aZeroYear, noArtist],
            LibrarySorter.SortAlbums(input, LibraryAlbumSortBy.Artist, ascending: false));

        // Year: null or <= 0 ALWAYS last in BOTH asc and desc; tie-break Title asc then Artist asc
        Assert.Equal([a1995, a2020, b2020, noArtist, unknownAlbum, aNoYear, aZeroYear],
            LibrarySorter.SortAlbums(input, LibraryAlbumSortBy.Year, ascending: true));
        Assert.Equal([unknownAlbum, noArtist, a2020, b2020, a1995, aNoYear, aZeroYear],
            LibrarySorter.SortAlbums(input, LibraryAlbumSortBy.Year, ascending: false));

        // RecentlyAdded: null ALWAYS last in BOTH asc and desc; tie-break Title asc then Artist asc
        Assert.Equal([a1995, noArtist, a2020, b2020, unknownAlbum, aNoYear, aZeroYear],
            LibrarySorter.SortAlbums(input, LibraryAlbumSortBy.RecentlyAdded, ascending: true, added));
        Assert.Equal([unknownAlbum, a2020, b2020, noArtist, a1995, aNoYear, aZeroYear],
            LibrarySorter.SortAlbums(input, LibraryAlbumSortBy.RecentlyAdded, ascending: false, added));

        // SortArtistAlbums mirrors Title, Year, RecentlyAdded
        Assert.Equal(
            LibrarySorter.SortAlbums(input, LibraryAlbumSortBy.Title, ascending: false),
            LibrarySorter.SortArtistAlbums(input, LibraryArtistDetailSortBy.Title, ascending: false));
        Assert.Equal(
            LibrarySorter.SortAlbums(input, LibraryAlbumSortBy.Year, ascending: false),
            LibrarySorter.SortArtistAlbums(input, LibraryArtistDetailSortBy.Year, ascending: false));
        Assert.Equal(
            LibrarySorter.SortAlbums(input, LibraryAlbumSortBy.RecentlyAdded, ascending: false, added),
            LibrarySorter.SortArtistAlbums(input, LibraryArtistDetailSortBy.RecentlyAdded, ascending: false, added));
    }

    [Fact]
    public void BuildAlbumAddedTimestamps_TakesMaxFirstSeenUtcUsingNormalizedUpperKey()
    {
        var path1 = Path.Combine(_root, "sub", "..", "track1.flac");
        var path2 = Path.Combine(_root, "Track2.flac");
        var path3 = Path.Combine(_root, "missing.flac");

        var album1 = MakeAlbum("One", "Artist", false, 2020,
            MakeTrack(path1, "T1"),
            MakeTrack(path2, "T2"));
        var album2 = MakeAlbum("Two", "Artist", false, 2021, MakeTrack(path3, "T3"));

        var older = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var newer = new DateTime(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc);

        var history = new PlayHistoryDocument
        {
            Entries = new Dictionary<string, PlayHistoryEntry>(StringComparer.Ordinal)
            {
                [TrackLocator.NormalizeUpperKey(path1)] = new(1, null, older),
                [TrackLocator.NormalizeUpperKey(path2)] = new(0, null, newer),
            },
        };

        var map = LibrarySorter.BuildAlbumAddedTimestamps([album1, album2], history);

        Assert.Equal(newer, map[album1]);
        Assert.Null(map[album2]);
    }

    [Fact]
    public async Task InitializeAsync_HydratesPreferencesAndEnsuresPlayHistoryBeforeCacheGrouping()
    {
        var pOld = Path.Combine(_root, "old.flac");
        var pNew = Path.Combine(_root, "new.flac");
        var pUnseen = Path.Combine(_root, "unseen.flac");

        _currentSettings = new AppSettings
        {
            LibraryFolders = [_root],
            LibraryArtistSortBy = "TrackCount",
            LibraryArtistSortAscending = false,
            LibraryAlbumSortBy = "RecentlyAdded",
            LibraryAlbumSortAscending = false,
            LibraryArtistDetailSortBy = "Year",
            LibraryArtistDetailSortAscending = true,
        };

        var order = new List<string>();
        var history = new FakePlayHistoryService(
            new PlayHistoryDocument
            {
                Entries = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase)
                {
                    [TrackLocator.NormalizeUpperKey(pOld)] = new(0, null, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
                    [TrackLocator.NormalizeUpperKey(pNew)] = new(0, null, new DateTime(2026, 1, 20, 0, 0, 0, DateTimeKind.Utc)),
                },
            },
            onEnsureInitialized: () => order.Add("history"));

        _cache.LoadAsync(_root).Returns(_ =>
        {
            order.Add("cache");
            return Task.FromResult<IReadOnlyList<LibraryCacheEntry>>(
            [
                Entry(pOld, "OldTrack", "Artist1", "OldAlbum", 2020),
                Entry(pNew, "NewTrack", "Artist2", "NewAlbum", 2018),
                Entry(pUnseen, "UnseenTrack", "Artist2", "UnseenAlbum", 2024),
            ]);
        });

        var vm = CreateVm(history);
        await vm.InitializeAsync();

        Assert.Equal(["history", "cache"], order);
        Assert.Equal(LibraryArtistSortBy.TrackCount, vm.ArtistSortBy);
        Assert.False(vm.ArtistSortAscending);
        Assert.Equal(LibraryAlbumSortBy.RecentlyAdded, vm.AlbumSortBy);
        Assert.False(vm.AlbumSortAscending);
        Assert.Equal(LibraryArtistDetailSortBy.Year, vm.ArtistDetailSortBy);
        Assert.True(vm.ArtistDetailSortAscending);

        // Cold-start Albums already sorted by RecentlyAdded desc, unseen pinned last!
        Assert.Equal(["NewAlbum", "OldAlbum", "UnseenAlbum"], vm.Albums.Select(a => a.Title));
        // Artists sorted by TrackCount desc: Artist2 (2 tracks), Artist1 (1 track)
        Assert.Equal(["Artist2", "Artist1"], vm.Artists.Select(a => a.Name));
    }

    [Fact]
    public async Task InitializeAsync_PreservesUserSortOverridesMadeBeforeInitialPublishGrouping()
    {
        var pOldYear = Path.Combine(_root, "old-year.flac");
        var pNewYear = Path.Combine(_root, "new-year.flac");
        var pSecondByTwo = Path.Combine(_root, "second-by-two.flac");

        _currentSettings = new AppSettings
        {
            LibraryFolders = [_root],
            LibraryArtistSortBy = "TrackCount",
            LibraryArtistSortAscending = false,
            LibraryAlbumSortBy = "RecentlyAdded",
            LibraryAlbumSortAscending = false,
            LibraryArtistDetailSortBy = "Year",
            LibraryArtistDetailSortAscending = true,
        };

        var history = new FakePlayHistoryService(new PlayHistoryDocument
        {
            Entries = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase)
            {
                [TrackLocator.NormalizeUpperKey(pOldYear)] = new(0, null, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc)),
                [TrackLocator.NormalizeUpperKey(pNewYear)] = new(0, null, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
            },
        });

        var cacheEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowCacheFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _cache.LoadAsync(_root).Returns(async _ =>
        {
            cacheEntered.TrySetResult();
            await allowCacheFinish.Task.ConfigureAwait(false);
            return (IReadOnlyList<LibraryCacheEntry>)
            [
                Entry(pOldYear, "T1", "SoloArtist", "Z-OldYear", 2000),
                Entry(pNewYear, "T2", "BusyArtist", "A-NewYear", 2024),
                Entry(pSecondByTwo, "T3", "BusyArtist", "M-MidYear", 2012),
            ];
        });

        var vm = CreateVm(history);
        var initTask = vm.InitializeAsync();

        // At this point HydrateSortPreferencesAsync has already staged _pendingHydratedSort,
        // while PublishGrouping has not executed yet.
        await cacheEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        vm.SetAlbumSort(LibraryAlbumSortBy.Year);
        vm.ToggleAlbumSortDirection();
        vm.ToggleArtistDetailSortDirection();

        allowCacheFinish.TrySetResult();
        await initTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // User-modified pages retain explicit selections instead of reverting to hydrated snapshot.
        Assert.Equal(LibraryAlbumSortBy.Year, vm.AlbumSortBy);
        Assert.True(vm.AlbumSortAscending);
        Assert.Equal(["Z-OldYear", "M-MidYear", "A-NewYear"], vm.Albums.Select(a => a.Title));

        Assert.Equal(LibraryArtistDetailSortBy.Title, vm.ArtistDetailSortBy);
        Assert.False(vm.ArtistDetailSortAscending);

        // Untouched page still hydrates from persisted settings snapshot.
        Assert.Equal(LibraryArtistSortBy.TrackCount, vm.ArtistSortBy);
        Assert.False(vm.ArtistSortAscending);
        Assert.Equal(["BusyArtist", "SoloArtist"], vm.Artists.Select(a => a.Name));
    }

    [Fact]
    public async Task InitializeAsync_InvalidKeysOrSettingsLoadFailure_FallBackToDefaults()
    {
        _currentSettings = new AppSettings
        {
            LibraryFolders = [_root],
            LibraryArtistSortBy = "InvalidArtistSort",
            LibraryAlbumSortBy = "InvalidAlbumSort",
            LibraryArtistDetailSortBy = "InvalidDetailSort",
        };
        var vm1 = CreateVm(new FakePlayHistoryService());
        await vm1.InitializeAsync();

        Assert.Equal(LibraryArtistSortBy.Name, vm1.ArtistSortBy);
        Assert.Equal(LibraryAlbumSortBy.Title, vm1.AlbumSortBy);
        Assert.Equal(LibraryArtistDetailSortBy.Title, vm1.ArtistDetailSortBy);

        _settings.LoadAsync().Returns<Task<AppSettings>>(_ => Task.FromException<AppSettings>(new IOException("boom")));
        var vm2 = CreateVm(new FakePlayHistoryService());
        await vm2.InitializeAsync();

        Assert.Equal(LibraryArtistSortBy.Name, vm2.ArtistSortBy);
        Assert.True(vm2.ArtistSortAscending);
        Assert.Equal(LibraryAlbumSortBy.Title, vm2.AlbumSortBy);
        Assert.True(vm2.AlbumSortAscending);
        Assert.Equal(LibraryArtistDetailSortBy.Title, vm2.ArtistDetailSortBy);
        Assert.True(vm2.ArtistDetailSortAscending);
    }

    [Fact]
    public async Task SetSortAndToggleDirection_PersistResortInMemoryAndPreserveCovers()
    {
        var p1 = Path.Combine(_root, "a.flac");
        var p2 = Path.Combine(_root, "b.flac");
        _cache.LoadAsync(_root).Returns(Task.FromResult<IReadOnlyList<LibraryCacheEntry>>(
        [
            Entry(p1, "T1", "Alpha", "Beta", 2022),
            Entry(p2, "T2", "Beta", "Alpha", 2018),
        ]));

        var vm = CreateVm(new FakePlayHistoryService());
        await vm.InitializeAsync();

        var coverBytes = new byte[] { 1, 2, 3 };
        var targetAlbum = vm.Albums.Single(a => a.Title == "Alpha");
        targetAlbum.CoverArt = coverBytes;

        _cache.ClearReceivedCalls();
        _rootScanner.ClearReceivedCalls();

        Assert.True(vm.ShowTopBarSortControls);
        Assert.Equal("艺术家名称", vm.ActiveTopBarSortDisplayText);
        Assert.True(vm.ActiveTopBarSortAscending);

        vm.SetArtistSort(LibraryArtistSortBy.AlbumCount);
        Assert.Equal(LibraryArtistSortBy.AlbumCount, vm.ArtistSortBy);
        Assert.False(vm.ArtistSortAscending); // catalog default for AlbumCount
        Assert.Equal("专辑数量", vm.ArtistSortDisplayText);
        Assert.Equal("当前降序（多 → 少），点击切换升序", vm.ArtistSortDirectionToolTip);

        vm.ToggleArtistSortDirection();
        Assert.True(vm.ArtistSortAscending);
        Assert.Equal("当前升序（少 → 多），点击切换降序", vm.ArtistSortDirectionToolTip);

        vm.ShowAlbums();
        Assert.True(vm.ShowTopBarSortControls);
        Assert.Equal("专辑名称", vm.ActiveTopBarSortDisplayText);

        vm.SetAlbumSort(LibraryAlbumSortBy.Year);
        Assert.Equal(LibraryAlbumSortBy.Year, vm.AlbumSortBy);
        Assert.False(vm.AlbumSortAscending); // catalog default for Year
        Assert.Equal(["Beta", "Alpha"], vm.Albums.Select(a => a.Title));
        Assert.Same(coverBytes, vm.Albums.Single(a => a.Title == "Alpha").CoverArt);

        vm.ToggleAlbumSortDirection();
        Assert.True(vm.AlbumSortAscending);
        Assert.Equal(["Alpha", "Beta"], vm.Albums.Select(a => a.Title));

        vm.OpenArtist(vm.Artists[0]);
        Assert.False(vm.ShowTopBarSortControls);

        vm.SetArtistDetailSort(LibraryArtistDetailSortBy.Year);
        Assert.False(vm.ArtistDetailSortAscending);
        vm.ToggleArtistDetailSortDirection();
        Assert.True(vm.ArtistDetailSortAscending);

        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal("AlbumCount", _currentSettings.LibraryArtistSortBy);
        Assert.True(_currentSettings.LibraryArtistSortAscending);
        Assert.Equal("Year", _currentSettings.LibraryAlbumSortBy);
        Assert.True(_currentSettings.LibraryAlbumSortAscending);
        Assert.Equal("Year", _currentSettings.LibraryArtistDetailSortBy);
        Assert.True(_currentSettings.LibraryArtistDetailSortAscending);

        await _cache.DidNotReceive().LoadAsync(Arg.Any<string>());
        await _rootScanner.DidNotReceive().ScanAsync(Arg.Any<string>(), Arg.Any<LibraryScanLease>());
    }

    [Fact]
    public async Task HistoryChanged_ReSortsLiveWhenRecentlyAddedActive_AndUnsubscribesOnCleanup()
    {
        var p1 = Path.Combine(_root, "a.flac");
        var p2 = Path.Combine(_root, "b.flac");
        _cache.LoadAsync(_root).Returns(Task.FromResult<IReadOnlyList<LibraryCacheEntry>>(
        [
            Entry(p1, "T1", "Solo", "AlbumOne", 2020),
            Entry(p2, "T2", "Solo", "AlbumTwo", 2021),
        ]));

        var history = new FakePlayHistoryService(new PlayHistoryDocument
        {
            Entries = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase)
            {
                [TrackLocator.NormalizeUpperKey(p1)] = new(0, null, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
                [TrackLocator.NormalizeUpperKey(p2)] = new(0, null, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc)),
            },
        });

        var vm = CreateVm(history);
        await vm.InitializeAsync();
        vm.SetAlbumSort(LibraryAlbumSortBy.RecentlyAdded);
        vm.OpenArtist(vm.Artists.Single());
        vm.SetArtistDetailSort(LibraryArtistDetailSortBy.RecentlyAdded);

        Assert.Equal(["AlbumTwo", "AlbumOne"], vm.Albums.Select(a => a.Title));
        Assert.Equal(["AlbumTwo", "AlbumOne"], vm.SelectedArtistAlbums.Select(a => a.Title));

        history.SetDocument(new PlayHistoryDocument
        {
            Entries = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase)
            {
                [TrackLocator.NormalizeUpperKey(p1)] = new(0, null, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc)),
                [TrackLocator.NormalizeUpperKey(p2)] = new(0, null, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc)),
            },
        });
        history.RaiseChanged();

        await WaitUntilAsync(() =>
            vm.Albums.Select(a => a.Title).SequenceEqual(["AlbumOne", "AlbumTwo"]) &&
            vm.SelectedArtistAlbums.Select(a => a.Title).SequenceEqual(["AlbumOne", "AlbumTwo"]));

        Assert.True(history.SubscriberCount > 0);
        await vm.CleanupAsync();
        Assert.Equal(0, history.SubscriberCount);

        history.SetDocument(new PlayHistoryDocument());
        history.RaiseChanged();
        await Task.Delay(30, TestContext.Current.CancellationToken);
        Assert.Equal(["AlbumOne", "AlbumTwo"], vm.Albums.Select(a => a.Title));
    }

    [Fact]
    public async Task PlayArtistAsync_WhenSelectedArtist_PlaysInDisplayedAlbumSortOrderWithDeduplication()
    {
        var pSharedUpper = Path.Combine(_root, "shared.flac");
        var pSharedDiffCase = Path.Combine(_root, "SHARED.FLAC");
        var pOld = Path.Combine(_root, "old.flac");
        var pNew = Path.Combine(_root, "new.flac");

        var albumOld = MakeAlbum("Z-OldAlbum", "Solo", false, 2005,
            MakeTrack(pOld, "OldSong", "Solo", "Z-OldAlbum", 2005),
            MakeTrack(pSharedUpper, "SharedSong", "Solo", "Z-OldAlbum", 2005));
        var albumNew = MakeAlbum("A-NewAlbum", "Solo", false, 2024,
            MakeTrack(pSharedDiffCase, "SharedSong", "Solo", "A-NewAlbum", 2024),
            MakeTrack(pNew, "NewSong", "Solo", "A-NewAlbum", 2024));
        var artist = new LibraryArtist("Solo", false, [albumNew, albumOld],
            [albumOld.Tracks[0], albumOld.Tracks[1], albumNew.Tracks[1]]);

        var loaded = new List<Track>();
        _player.LoadAsync(Arg.Do<Track>(t => loaded.Add(t))).Returns(Task.CompletedTask);

        var vm = CreateVm(new FakePlayHistoryService());
        vm.OpenArtist(artist);

        // Title asc: A-NewAlbum (SHARED.FLAC, new.flac), Z-OldAlbum (old.flac, shared.flac deduped)
        vm.SetArtistDetailSort(LibraryArtistDetailSortBy.Title);
        await vm.PlayArtistAsync(artist);
        Assert.Equal(pSharedDiffCase, loaded.Last().FilePath);

        // Verify the queue order via a second check: Year desc -> Z-OldAlbum vs A-NewAlbum
        vm.SetArtistDetailSort(LibraryArtistDetailSortBy.Year); // default desc: A-NewAlbum (2024), Z-OldAlbum (2005)
        Assert.Equal(["A-NewAlbum", "Z-OldAlbum"], vm.SelectedArtistAlbums.Select(a => a.Title));

        vm.ToggleArtistDetailSortDirection(); // asc: Z-OldAlbum (2005), A-NewAlbum (2024)
        Assert.Equal(["Z-OldAlbum", "A-NewAlbum"], vm.SelectedArtistAlbums.Select(a => a.Title));

        await vm.PlayArtistAsync(artist);
        Assert.Equal(pOld, loaded.Last().FilePath);

        // Inspect actual queue created in PlaylistsViewModel
        Assert.Equal([pOld, pSharedUpper, pNew], GetPlayedQueuePaths(vm));
    }

    [Fact]
    public async Task AddDPlayerCore_InjectsPlayHistoryServiceIntoLibraryViewModel()
    {
        var tempData = Path.Combine(_root, "appdata");
        Directory.CreateDirectory(tempData);
        var spyHistory = new FakePlayHistoryService();

        var services = new ServiceCollection();
        var config = new ConfigurationBuilder().Build();
        services.AddDPlayerCore(config, new DPlayerDataPaths(tempData, string.Empty));
        services.AddSingleton(Substitute.For<IFileDialogService>());
        services.AddSingleton<IPlayHistoryService>(spyHistory);

        await using var provider = services.BuildServiceProvider();
        var vm = provider.GetRequiredService<LibraryViewModel>();
        _vms.Add(vm);

        await vm.InitializeAsync();
        Assert.Equal(1, spyHistory.EnsureInitializedCalls);
        Assert.Equal(1, spyHistory.SubscriberCount);

        await vm.CleanupAsync();
        Assert.Equal(0, spyHistory.SubscriberCount);
    }

    private PlaylistsViewModel? _lastPlaylists;

    private IReadOnlyList<string> GetPlayedQueuePaths(LibraryViewModel vm)
    {
        Assert.NotNull(_lastPlaylists?.LibraryPlayback);
        return _lastPlaylists!.LibraryPlayback!.Queue.Select(t => t.FilePath).ToArray();
    }

    private LibraryViewModel CreateVm(IPlayHistoryService? playHistory)
    {
        var playlists = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadata, _playlistFiles),
            _player, _fileDialog, Substitute.For<ILibraryScannerService>(),
            Substitute.For<ILibraryCache>(), _metadata, _playlistFiles,
            Substitute.For<ILibraryRootScanner>());
        _lastPlaylists = playlists;

        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        try
        {
            var vm = new LibraryViewModel(
                _settings, _rootScanner, _cache, _metadata, playlists,
                _watcher, _clock, playHistory);
            _vms.Add(vm);
            return vm;
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static Track MakeTrack(
        string path, string title, string? artist = "Artist", string? album = "Album", int? year = 2020)
        => new(path, title, artist, album, null, year, 44100, null, TimeSpan.FromMinutes(3), 1);

    private static LibraryAlbum MakeAlbum(
        string title, string artist, bool isUnknown, int? year, params Track[] tracks)
        => new(title, artist, isUnknown, year, tracks);

    private static LibraryCacheEntry Entry(
        string path, string title, string? artist, string? album, int? year)
        => new(path, title, artist, album, null, year, TimeSpan.FromMinutes(3), 44100, 1);

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 2000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!predicate())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("Condition was not met in time.");
            await Task.Delay(10);
        }
    }

    private sealed class FakePlayHistoryService(
        PlayHistoryDocument? initialDocument = null,
        Action? onEnsureInitialized = null) : IPlayHistoryService
    {
        private PlayHistoryDocument _document = initialDocument ?? new PlayHistoryDocument();
        private event Action? Changed;

        public int EnsureInitializedCalls { get; private set; }
        public int SubscriberCount => Changed?.GetInvocationList().Length ?? 0;

        public event Action? HistoryChanged
        {
            add => Changed += value;
            remove => Changed -= value;
        }

        public void SetDocument(PlayHistoryDocument document) => _document = document;
        public void RaiseChanged() => Changed?.Invoke();

        public Task EnsureInitializedAsync(CancellationToken ct = default)
        {
            EnsureInitializedCalls++;
            onEnsureInitialized?.Invoke();
            return Task.CompletedTask;
        }

        public PlayHistoryDocument GetSnapshot() => _document;
        public void RecordCompletedPlay(string filePath, DateTime completedAtUtc) { }
        public Task<bool> RecordLibrarySnapshotAsync(IReadOnlyList<Track> libraryTracks, bool completeBackfillIfPending, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task FlushAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task CleanupAsync() => Task.CompletedTask;
        public void Dispose() { }
    }
}
