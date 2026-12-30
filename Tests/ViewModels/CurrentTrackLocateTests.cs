using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using NSubstitute;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;
using DPlayer.Tests.TestSupport;
using DPlayer.ViewModels;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class CurrentTrackLocateTests : IAsyncDisposable
{
    private readonly IPlaybackService _player = Substitute.For<IPlaybackService>();
    private readonly ISettingsPersistence _settings = Substitute.For<ISettingsPersistence>();
    private readonly IPlaylistService _playlistService = Substitute.For<IPlaylistService>();
    private readonly IFileDialogService _fileDialog = Substitute.For<IFileDialogService>();
    private readonly ITrackMetadataReader _metadataReader = Substitute.For<ITrackMetadataReader>();
    private readonly IPlaylistFileService _playlistFiles = Substitute.For<IPlaylistFileService>();
    private readonly ILibraryRootScanner _rootScanner = Substitute.For<ILibraryRootScanner>();
    private readonly ILibraryCache _cache = Substitute.For<ILibraryCache>();
    private readonly ILibraryWatcher _watcher = Substitute.For<ILibraryWatcher>();
    private readonly ManualTimeProvider _clock = new();
    private readonly List<MainViewModel> _vms = new();

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"dplayer-locate-{Guid.NewGuid():N}");

    private readonly string _track1;
    private readonly string _track2;
    private readonly string _track3;
    private readonly string _disc1Track1;
    private readonly string _disc2Track1;
    private readonly string _disc2Track2;
    private readonly string _orphanTrack;

    public CurrentTrackLocateTests()
    {
        Directory.CreateDirectory(_root);
        var multiDiscDir = Path.Combine(_root, "The Wall");
        Directory.CreateDirectory(multiDiscDir);

        _track1 = CreateStubFile(Path.Combine(_root, "track1.flac"));
        _track2 = CreateStubFile(Path.Combine(_root, "track2.flac"));
        _track3 = CreateStubFile(Path.Combine(_root, "track3.flac"));
        _disc1Track1 = CreateStubFile(Path.Combine(multiDiscDir, "d1t1.flac"));
        _disc2Track1 = CreateStubFile(Path.Combine(multiDiscDir, "d2t1.flac"));
        _disc2Track2 = CreateStubFile(Path.Combine(multiDiscDir, "d2t2.flac"));
        _orphanTrack = CreateStubFile(Path.Combine(_root, "orphan.flac"));

        _settings.LoadAsync().Returns(Task.FromResult(new AppSettings()));
        _metadataReader.CreateFallback(Arg.Any<string>())
            .Returns(ci => MakeTrack(ci.ArgAt<string>(0), Path.GetFileNameWithoutExtension(ci.ArgAt<string>(0)), "Artist", "Album"));
        _metadataReader.ReadAsync(Arg.Any<string>())
            .Returns(ci => Task.FromResult(MakeTrack(ci.ArgAt<string>(0), Path.GetFileNameWithoutExtension(ci.ArgAt<string>(0)), "Artist", "Album")));
        _rootScanner.ScanAsync(Arg.Any<string>(), Arg.Any<LibraryScanLease>())
            .Returns(ci => Task.FromResult(new LibraryRootSnapshot(
                ci.ArgAt<string>(0), Array.Empty<LibraryCacheEntry>(),
                IsUnavailable: false, CacheWriteFailed: false,
                Array.Empty<string>(), Array.Empty<string>())));
        _watcher.ReplaceRootsAsync(Arg.Any<long>(),
                Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()));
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

    private static string CreateStubFile(string path)
    {
        File.WriteAllBytes(path, [0]);
        return path;
    }

    private static Track MakeTrack(
        string path,
        string title,
        string? artist = "Artist",
        string? album = "Album",
        int? trackNumber = 1,
        int? discNumber = null)
        => new(path, title, artist, album, null, 2024, 44100, null, TimeSpan.FromMinutes(3), trackNumber, DiscNumber: discNumber);

    private MainViewModel CreateMainVm(params string[] libraryRoots)
    {
        _settings.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            LibraryFolders = libraryRoots,
        }));

        var playerVm = new PlayerViewModel(_player, _settings, Options.Create(new AppSettings()));
        var playlists = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles),
            _player, _fileDialog, Substitute.For<ILibraryScannerService>(),
            Substitute.For<ILibraryCache>(), _metadataReader, _playlistFiles,
            Substitute.For<ILibraryRootScanner>());
        var library = new LibraryViewModel(
            _settings, _rootScanner, _cache, _metadataReader, playlists,
            _watcher, _clock);
        var main = new MainViewModel(playerVm, playlists, library, _player, _playlistService, _settings);
        _vms.Add(main);
        return main;
    }

    private void RaiseCurrentTrack(Track? track)
    {
        _player.CurrentTrack.Returns(track);
        _player.TrackChanged += Raise.Event<Action<Track?>>(track);
    }

    private void ConfigureMetadataMap(params Track[] tracks)
    {
        var byPath = tracks.ToDictionary(t => TrackLocator.NormalizeKey(t.FilePath), StringComparer.OrdinalIgnoreCase);
        _metadataReader.CreateFallback(Arg.Any<string>())
            .Returns(ci => byPath.TryGetValue(TrackLocator.NormalizeKey(ci.ArgAt<string>(0)), out var found)
                ? found
                : MakeTrack(ci.ArgAt<string>(0), Path.GetFileNameWithoutExtension(ci.ArgAt<string>(0))));
        _metadataReader.ReadAsync(Arg.Any<string>())
            .Returns(ci => Task.FromResult(
                byPath.TryGetValue(TrackLocator.NormalizeKey(ci.ArgAt<string>(0)), out var found)
                    ? found
                    : MakeTrack(ci.ArgAt<string>(0), Path.GetFileNameWithoutExtension(ci.ArgAt<string>(0)))));
    }

    private async Task HydrateLibraryWithMultiDiscAlbumAsync(MainViewModel vm)
    {
        var entries = new[]
        {
            new LibraryCacheEntry(_disc1Track1, "In the Flesh?", "Pink Floyd", "The Wall", null, 1979, TimeSpan.FromMinutes(3), 44100, 1, DiscNumber: 1),
            new LibraryCacheEntry(_disc2Track1, "Hey You", "Pink Floyd", "The Wall", null, 1979, TimeSpan.FromMinutes(4), 44100, 1, DiscNumber: 2),
            new LibraryCacheEntry(_disc2Track2, "Comfortably Numb", "Pink Floyd", "The Wall", null, 1979, TimeSpan.FromMinutes(6), 44100, 2, DiscNumber: 2),
        };
        _cache.LoadAsync(_root).Returns(Task.FromResult<IReadOnlyList<LibraryCacheEntry>>(entries));
        await vm.Library.InitializeAsync();
    }

    [Fact]
    public async Task IdleState_IsNoOp_AndCanLocateCurrentTrackTracksHasCurrentTrackTransitions()
    {
        var vm = CreateMainVm();
        var notifications = new List<string?>();
        vm.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);

        var locateEvents = new List<CurrentTrackLocateResult>();
        vm.LocateExecuted += r => locateEvents.Add(r);

        vm.ShowLibrary(LibraryPage.Albums);
        vm.OpenNowPlayingManual();
        vm.IsPlayQueueOpen = false;

        Assert.False(vm.CanLocateCurrentTrack);

        var idleResult = vm.LocateCurrentTrack();
        Assert.Equal(CurrentTrackLocateKind.None, idleResult.Kind);
        Assert.True(vm.IsLibraryViewActive);
        Assert.True(vm.IsNowPlayingOpen);
        Assert.False(vm.IsPlayQueueOpen);
        Assert.Empty(locateEvents);

        // null -> track1: fires once
        RaiseCurrentTrack(MakeTrack(_track1, "Song 1"));
        Assert.True(vm.CanLocateCurrentTrack);
        Assert.Single(notifications, n => n == nameof(MainViewModel.CanLocateCurrentTrack));

        // track1 -> track2: stays true, no redundant notification
        RaiseCurrentTrack(MakeTrack(_track2, "Song 2"));
        Assert.True(vm.CanLocateCurrentTrack);
        Assert.Single(notifications, n => n == nameof(MainViewModel.CanLocateCurrentTrack));

        // track2 -> null: fires again
        RaiseCurrentTrack(null);
        Assert.False(vm.CanLocateCurrentTrack);
        Assert.Equal(2, notifications.Count(n => n == nameof(MainViewModel.CanLocateCurrentTrack)));

        // After CleanupAsync, player events must no longer notify CanLocateCurrentTrack
        await vm.CleanupAsync();
        RaiseCurrentTrack(MakeTrack(_track1, "Song 1"));
        Assert.Equal(2, notifications.Count(n => n == nameof(MainViewModel.CanLocateCurrentTrack)));
    }

    [Fact]
    public void Planner_VisiblePlaylistWithoutActiveIndex_ReturnsNone()
    {
        var playlists = CreateMainVm().Playlists;
        playlists.Hydrate(new QueueState
        {
            SchemaVersion = 3,
            Playlists = [new Playlist("p1", "P1", [_track1, _track2], -1, false, RepeatMode.Off)],
            CurrentPlaylistId = "p1",
        });
        playlists.CurrentPlaylist!.CurrentIndex = -1;

        var result = CurrentTrackLocatePlanner.Plan(
            MakeTrack(_track1, "Song 1"),
            isPlayingUpNext: false,
            activeUpNextTrack: null,
            isLibraryPlaybackActive: false,
            currentPlaylist: playlists.CurrentPlaylist,
            libraryAlbums: Array.Empty<LibraryAlbum>());

        Assert.Equal(CurrentTrackLocateKind.None, result.Kind);
    }

    [Fact]
    public void LocateCurrentTrack_FromLibrarySearchAndOtherPlaylist_JumpsToCurrentPlaylistAndClosesOverlays()
    {
        var t1 = MakeTrack(_track1, "Alpha");
        var t2 = MakeTrack(_track2, "Target Beta");
        var t3 = MakeTrack(_track3, "Gamma");
        ConfigureMetadataMap(t1, t2, t3);

        var vm = CreateMainVm();
        vm.Playlists.Hydrate(new QueueState
        {
            SchemaVersion = 3,
            Playlists =
            [
                new Playlist("p1", "Playlist One", [_track1, _track2], 1, false, RepeatMode.Off),
                new Playlist("p2", "Playlist Two", [_track3], 0, false, RepeatMode.Off),
            ],
            CurrentPlaylistId = "p1",
        });

        var p1 = vm.Playlists.Playlists[0];
        var p2 = vm.Playlists.Playlists[1];
        vm.Playlists.ViewedPlaylist = p2;
        vm.ShowLibrary(LibraryPage.Albums);
        _ = vm.Library.UpdateSearchAsync("Beta");
        vm.OpenNowPlayingManual();
        vm.IsPlayQueueOpen = true;
        RaiseCurrentTrack(t2);

        CurrentTrackLocateResult? raised = null;
        vm.LocateExecuted += r => raised = r;

        vm.LocateCurrentTrackCommand.Execute(null);

        Assert.NotNull(raised);
        Assert.Equal(CurrentTrackLocateKind.PlaylistTrack, raised.Kind);
        Assert.Same(p1, raised.Playlist);
        Assert.Equal(1, raised.TrackIndex);
        Assert.False(vm.IsPlayQueueOpen);
        Assert.False(vm.IsNowPlayingOpen);
        Assert.False(vm.IsLibraryViewActive);
        Assert.False(vm.Library.IsSearchPage);
        Assert.Same(p1, vm.Playlists.ViewedPlaylist);
    }

    [Fact]
    public void LocateCurrentTrack_ClearsObscuringFilter_AndPreservesNonObscuringFilter()
    {
        var t1 = MakeTrack(_track1, "Morning Rain");
        var t2 = MakeTrack(_track2, "Midnight Target");
        ConfigureMetadataMap(t1, t2);

        var vm = CreateMainVm();
        vm.Playlists.Hydrate(new QueueState
        {
            SchemaVersion = 3,
            Playlists = [new Playlist("p1", "P1", [_track1, _track2], 1, false, RepeatMode.Off)],
            CurrentPlaylistId = "p1",
        });

        var p1 = vm.Playlists.CurrentPlaylist!;
        RaiseCurrentTrack(t2);

        // Case A: filter hides CurrentIndex (1) -> must clear and collapse filter
        p1.FilterQuery = "Morning";
        Assert.True(p1.IsFilterActive);
        Assert.True(p1.MapQueueIndexToDisplayIndex(1) < 0);

        var obscuringResult = vm.LocateCurrentTrack();
        Assert.Equal(CurrentTrackLocateKind.PlaylistTrack, obscuringResult.Kind);
        Assert.Equal(1, obscuringResult.TrackIndex);
        Assert.False(p1.IsFilterActive);
        Assert.False(p1.IsFilterBoxExpanded);
        Assert.Equal(string.Empty, p1.FilterQuery);

        // Case B: filter keeps CurrentIndex (1) visible -> must preserve user's filter
        p1.FilterQuery = "Target";
        Assert.True(p1.IsFilterActive);
        Assert.True(p1.MapQueueIndexToDisplayIndex(1) >= 0);

        var visibleResult = vm.LocateCurrentTrack();
        Assert.Equal(CurrentTrackLocateKind.PlaylistTrack, visibleResult.Kind);
        Assert.True(p1.IsFilterActive);
        Assert.True(p1.IsFilterBoxExpanded);
        Assert.Equal("Target", p1.FilterQuery);
    }

    [Fact]
    public async Task LocateCurrentTrack_LibraryPlaybackMultiDiscTrack_ExitsSearchAndOpensAlbumDetail()
    {
        var vm = CreateMainVm(_root);
        await HydrateLibraryWithMultiDiscAlbumAsync(vm);

        var album = Assert.Single(vm.Library.Albums);
        Assert.True(album.IsMultiDisc);
        Assert.Equal(3, album.Tracks.Count);

        await vm.Playlists.PlayLibraryTracksAsync(album.Tracks, startIndex: 2, album.Title);
        Assert.True(vm.Playlists.IsLibraryPlaybackActive);
        RaiseCurrentTrack(album.Tracks[2]);

        var searchTask = vm.Library.UpdateSearchAsync("Comfortably");
        _clock.Advance(TimeSpan.FromMilliseconds(250));
        await searchTask;
        Assert.True(vm.Library.IsSearchPage);
        vm.OpenNowPlayingManual();
        vm.IsPlayQueueOpen = true;

        CurrentTrackLocateResult? raised = null;
        vm.LocateExecuted += r => raised = r;

        var result = vm.LocateCurrentTrack();

        Assert.Equal(CurrentTrackLocateKind.LibraryAlbumTrack, result.Kind);
        Assert.Same(album, result.Album);
        Assert.Equal(2, result.TrackIndex);
        Assert.Equal(result, raised);
        Assert.False(vm.IsPlayQueueOpen);
        Assert.False(vm.IsNowPlayingOpen);
        Assert.False(vm.Library.IsSearchPage);
        Assert.Equal(string.Empty, vm.Library.SearchQuery);
        Assert.True(vm.IsLibraryViewActive);
        Assert.True(vm.Library.IsAlbumDetailPage);
        Assert.Same(album, vm.Library.SelectedAlbum);
    }

    [Fact]
    public async Task LocateCurrentTrack_LibraryPlaybackFromSearch_DoesNotRestoreOrLoadCoverForPreviousAlbum()
    {
        var entries = new[]
        {
            new LibraryCacheEntry(_track1, "Alpha Song", "Artist A", "Album A", null, 2020, TimeSpan.FromMinutes(3), 44100, 1),
            new LibraryCacheEntry(_track2, "Beta Song", "Artist B", "Album B", null, 2021, TimeSpan.FromMinutes(4), 44100, 1),
        };
        _cache.LoadAsync(_root).Returns(Task.FromResult<IReadOnlyList<LibraryCacheEntry>>(entries));

        var vm = CreateMainVm(_root);
        await vm.Library.InitializeAsync();

        var albumA = vm.Library.Albums.Single(a => a.Title == "Album A");
        var albumB = vm.Library.Albums.Single(a => a.Title == "Album B");

        vm.Library.OpenAlbum(albumA, fromArtist: false);
        await vm.Library.EnsureCoverAsync(albumA);
        Assert.Same(albumA, vm.Library.SelectedAlbum);

        var searchTask = vm.Library.UpdateSearchAsync("Beta");
        _clock.Advance(TimeSpan.FromMilliseconds(250));
        await searchTask;
        Assert.True(vm.Library.IsSearchPage);

        await vm.Playlists.PlayLibraryTracksAsync(albumB.Tracks, startIndex: 0, albumB.Title);
        RaiseCurrentTrack(albumB.Tracks[0]);

        // Reset Album A's cover attempt flag and clear mock history so any wasted cover load from ClearSearch() is caught.
        albumA.CoverAttempted = false;
        _metadataReader.ClearReceivedCalls();

        var observedSelectedAlbums = new List<LibraryAlbum?>();
        vm.Library.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LibraryViewModel.SelectedAlbum))
                observedSelectedAlbums.Add(vm.Library.SelectedAlbum);
        };

        var result = vm.LocateCurrentTrack();

        Assert.Equal(CurrentTrackLocateKind.LibraryAlbumTrack, result.Kind);
        Assert.Same(albumB, result.Album);
        Assert.False(vm.Library.IsSearchPage);
        Assert.True(vm.IsLibraryViewActive);
        Assert.True(vm.Library.IsAlbumDetailPage);
        Assert.Same(albumB, vm.Library.SelectedAlbum);
        Assert.DoesNotContain(albumA, observedSelectedAlbums);
        await _metadataReader.DidNotReceive().ReadAsync(albumA.Tracks[0].FilePath);
    }

    [Fact]
    public void Planner_LibraryPlayback_FallsBackToNormalizedPathScanAcrossAlbums()
    {
        var albumTrack = MakeTrack(_disc2Track2, "Comfortably Numb", "Pink Floyd", "The Wall", trackNumber: 2, discNumber: 2);
        var album = new LibraryAlbum("The Wall", "Pink Floyd", isUnknown: false, year: 1979, tracks: [albumTrack]);

        // Deliberately stale album title + uppercase path + relative segment to exercise fallback normalized key lookup
        var stalePath = Path.Combine(_root, "The Wall", "..", "The Wall", "D2T2.FLAC");
        var staleCurrentTrack = MakeTrack(stalePath, "Comfortably Numb", "Pink Floyd", "Different Album Name");

        var result = CurrentTrackLocatePlanner.Plan(
            staleCurrentTrack,
            isPlayingUpNext: false,
            activeUpNextTrack: null,
            isLibraryPlaybackActive: true,
            currentPlaylist: null,
            libraryAlbums: [album]);

        Assert.Equal(CurrentTrackLocateKind.LibraryAlbumTrack, result.Kind);
        Assert.Same(album, result.Album);
        Assert.Equal(0, result.TrackIndex);
    }

    [Fact]
    public async Task LocateCurrentTrack_LibraryPlaybackDeletedFromLibrary_OpensPlayQueueFallback()
    {
        var vm = CreateMainVm(_root);
        await HydrateLibraryWithMultiDiscAlbumAsync(vm);

        var removedTrack = MakeTrack(_orphanTrack, "Removed Track", "Ghost", "Missing Album");
        await vm.Playlists.PlayLibraryTracksAsync([removedTrack], startIndex: 0, "Missing Album");
        RaiseCurrentTrack(removedTrack);

        vm.ShowLibrary(LibraryPage.Albums);
        vm.OpenNowPlayingManual();
        vm.IsPlayQueueOpen = false;

        CurrentTrackLocateResult? raised = null;
        vm.LocateExecuted += r => raised = r;

        var result = vm.LocateCurrentTrack();

        Assert.Equal(CurrentTrackLocateKind.OpenPlayQueueFallback, result.Kind);
        Assert.Equal(result, raised);
        Assert.False(vm.IsNowPlayingOpen);
        Assert.True(vm.IsPlayQueueOpen);
    }

    [Fact]
    public async Task LocateCurrentTrack_UpNextThreeTierFallback_ChecksLibraryThenVisiblePlaylistThenPlayQueue()
    {
        var disc2Track = MakeTrack(_disc2Track1, "Hey You", "Pink Floyd", "The Wall", trackNumber: 1, discNumber: 2);
        var playlistOnlyTrack = MakeTrack(_track2, "Playlist Only");
        var externalTrack = MakeTrack(_orphanTrack, "External UpNext");
        ConfigureMetadataMap(disc2Track, playlistOnlyTrack, externalTrack);

        var vm = CreateMainVm(_root);
        await HydrateLibraryWithMultiDiscAlbumAsync(vm);
        var album = Assert.Single(vm.Library.Albums);

        vm.Playlists.Hydrate(new QueueState
        {
            SchemaVersion = 3,
            Playlists = [new Playlist("p1", "P1", [_track1, _track2, _disc2Track1], 0, false, RepeatMode.Off)],
            CurrentPlaylistId = "p1",
        });
        var p1 = vm.Playlists.CurrentPlaylist!;

        // Tier 1: UpNext track exists in both library album and current playlist -> LibraryAlbumTrack wins
        vm.Playlists.ActiveUpNextTrack = disc2Track;
        RaiseCurrentTrack(disc2Track);
        vm.ShowPlaylist();
        var tier1 = vm.LocateCurrentTrack();
        Assert.Equal(CurrentTrackLocateKind.LibraryAlbumTrack, tier1.Kind);
        Assert.Same(album, tier1.Album);
        Assert.Equal(1, tier1.TrackIndex);
        Assert.True(vm.IsLibraryViewActive);
        Assert.True(vm.Library.IsAlbumDetailPage);

        // Tier 2: UpNext track not in library, present in visible CurrentPlaylist -> PlaylistTrack
        vm.Playlists.ActiveUpNextTrack = playlistOnlyTrack;
        RaiseCurrentTrack(playlistOnlyTrack);
        vm.ShowLibrary(LibraryPage.Albums);
        var tier2 = vm.LocateCurrentTrack();
        Assert.Equal(CurrentTrackLocateKind.PlaylistTrack, tier2.Kind);
        Assert.Same(p1, tier2.Playlist);
        Assert.Equal(1, tier2.TrackIndex);
        Assert.False(vm.IsLibraryViewActive);
        Assert.Same(p1, vm.Playlists.ViewedPlaylist);

        // Tier 3: UpNext track in neither library nor visible playlist -> OpenPlayQueueFallback
        vm.Playlists.ActiveUpNextTrack = externalTrack;
        RaiseCurrentTrack(externalTrack);
        vm.OpenNowPlayingManual();
        vm.IsPlayQueueOpen = false;
        var tier3 = vm.LocateCurrentTrack();
        Assert.Equal(CurrentTrackLocateKind.OpenPlayQueueFallback, tier3.Kind);
        Assert.False(vm.IsNowPlayingOpen);
        Assert.True(vm.IsPlayQueueOpen);

        // Tier 2 exclusion: when CurrentPlaylist is hidden LibraryPlayback, must skip Tier 2 and return fallback
        await vm.Playlists.PlayLibraryTracksAsync([externalTrack], startIndex: 0, "Temp Library Queue");
        Assert.True(vm.Playlists.IsLibraryPlaybackActive);
        var hiddenQueueResult = CurrentTrackLocatePlanner.Plan(
            externalTrack,
            isPlayingUpNext: true,
            activeUpNextTrack: externalTrack,
            isLibraryPlaybackActive: true,
            currentPlaylist: vm.Playlists.CurrentPlaylist,
            libraryAlbums: vm.Library.Albums);
        Assert.Equal(CurrentTrackLocateKind.OpenPlayQueueFallback, hiddenQueueResult.Kind);

        // activeUpNextTrack == null while isPlayingUpNext == true falls back to currentTrack
        var nullActiveResult = CurrentTrackLocatePlanner.Plan(
            disc2Track,
            isPlayingUpNext: true,
            activeUpNextTrack: null,
            isLibraryPlaybackActive: false,
            currentPlaylist: p1,
            libraryAlbums: vm.Library.Albums);
        Assert.Equal(CurrentTrackLocateKind.LibraryAlbumTrack, nullActiveResult.Kind);
        Assert.Equal(1, nullActiveResult.TrackIndex);
    }
}
