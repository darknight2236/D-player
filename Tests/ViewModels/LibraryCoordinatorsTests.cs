using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Tests.TestSupport;
using DPlayer.ViewModels;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class LibraryCoordinatorsTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"dplayer-lib-coord-{Guid.NewGuid():N}");

    public LibraryCoordinatorsTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // best-effort cleanup
        }
    }

    private static Track MakeTrack(string path, string title, string artist, string album, int? trackNo = null) =>
        new(path, title, artist, album, null, null, 44100, null, TimeSpan.FromMinutes(3), trackNo);

    private static LibraryCacheEntry MakeEntry(string path, string title, string artist, string album, int? trackNo = null) =>
        new(path, title, artist, album, null, null, TimeSpan.FromMinutes(3), 44100, trackNo);

    [Fact]
    public async Task LibrarySearchCoordinator_DebouncesWithTimeProvider_AndCancelsStaleQuery()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider();
        using var sync = new QueuedSynchronizationContext();
        using var lifetime = new CancellationTokenSource();

        var trackA = MakeTrack(Path.Combine(_root, "a.flac"), "Song A", "Artist A", "Album A");
        var trackB = MakeTrack(Path.Combine(_root, "b.flac"), "Song B", "Artist B", "Album B");
        var albumA = new LibraryAlbum("Album A", "Artist A", false, null, new[] { trackA });
        var albumB = new LibraryAlbum("Album B", "Artist B", false, null, new[] { trackB });
        var artistA = new LibraryArtist("Artist A", false, new[] { albumA }, new[] { trackA });
        var artistB = new LibraryArtist("Artist B", false, new[] { albumB }, new[] { trackB });
        var snapshot = new LibrarySearchSnapshot(
            1, new[] { artistA, artistB }, new[] { albumA, albumB }, new[] { trackA, trackB });

        var notifications = new List<string>();
        var coordinator = new LibrarySearchCoordinator(
            clock,
            sync,
            lifetime.Token,
            () => snapshot,
            () => 1,
            () => true,
            notifications.Add);

        var first = coordinator.UpdateQueryAsync("Artist A");
        Assert.Equal("Artist A", coordinator.SearchQuery);
        Assert.Empty(coordinator.SearchResults.Artists);

        // 199ms 内尚未触发防抖匹配，此时新查询应取消旧查询。
        clock.Advance(TimeSpan.FromMilliseconds(199));
        Assert.False(first.IsCompleted);

        var second = coordinator.UpdateQueryAsync("Artist B");
        Assert.Equal("Artist B", coordinator.SearchQuery);

        clock.Advance(TimeSpan.FromMilliseconds(200));
        await sync.WaitForPendingAsync(1, ct);
        await sync.RunNextAsync(ct);

        await first.WaitAsync(TimeSpan.FromSeconds(5), ct);
        await second.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal("Artist B", coordinator.SearchQuery);
        Assert.Equal("Artist B", Assert.Single(coordinator.SearchResults.Artists).Name);
        Assert.Contains(nameof(LibraryViewModel.SearchResults), notifications);

        coordinator.BeginCleanup();
        await coordinator.DrainAndDisposeAsync();
    }

    [Fact]
    public void LibraryNavigationState_CapturesAndRestoresArtistAlbumAndSearchReturn()
    {
        var trackA = MakeTrack(Path.Combine(_root, "A", "01.flac"), "Track A", "Artist A", "Album A", 1);
        var trackB = MakeTrack(Path.Combine(_root, "B", "01.flac"), "Track B", "Artist B", "Album B", 1);
        var albumA = new LibraryAlbum("Album A", "Artist A", false, 2020, new[] { trackA });
        var albumB = new LibraryAlbum("Album B", "Artist B", false, 2021, new[] { trackB });
        var artistA = new LibraryArtist("Artist A", false, new[] { albumA }, new[] { trackA });
        var artistB = new LibraryArtist("Artist B", false, new[] { albumB }, new[] { trackB });
        var artists = new[] { artistA, artistB };
        var albums = new[] { albumA, albumB };

        var changed = new List<string>();
        var nav = new LibraryNavigationState(changed.Add);

        nav.OpenArtist(artistA);
        Assert.Equal(LibraryPage.ArtistDetail, nav.Page);
        nav.OpenAlbum(albumA, fromArtist: true);
        Assert.Equal(LibraryPage.AlbumDetail, nav.Page);
        Assert.True(nav.AlbumOpenedFromArtist);

        nav.EnterSearch();
        Assert.Equal(LibraryPage.Search, nav.Page);

        var captured = nav.CaptureNavigation(artists, albums);
        if (captured is not AlbumDetailNavigation detail)
        {
            Assert.Fail($"Expected AlbumDetailNavigation, got {captured}");
            return;
        }
        Assert.Equal("Artist A", detail.ArtistName);
        Assert.True(detail.OpenedFromArtist);
        Assert.Equal(trackA.FilePath, detail.AlbumTrackPath);

        var restoredAlbum = nav.RestoreSearchReturn(artists, albums);
        Assert.Same(albumA, restoredAlbum);
        Assert.Equal(LibraryPage.AlbumDetail, nav.Page);
        Assert.Same(artistA, nav.SelectedArtist);
        Assert.True(nav.AlbumOpenedFromArtist);

        nav.NavigateBack();
        Assert.Equal(LibraryPage.ArtistDetail, nav.Page);
        nav.NavigateBack();
        Assert.Equal(LibraryPage.Artists, nav.Page);

        // 若搜索返回目标专辑已不在库中，则回退到 Albums 页。
        nav.OpenAlbum(albumB, fromArtist: false);
        nav.EnterSearch();
        var fallbackAlbum = nav.RestoreSearchReturn(new[] { artistA }, new[] { albumA });
        Assert.Null(fallbackAlbum);
        Assert.Equal(LibraryPage.Albums, nav.Page);
        Assert.Null(nav.SelectedAlbum);
        Assert.Contains(nameof(LibraryViewModel.Page), changed);
    }

    [Fact]
    public async Task LibraryCoverLoader_DeduplicatesConcurrentRequests_AndDrainsOnCleanup()
    {
        var ct = TestContext.Current.CancellationToken;
        var path = Path.Combine(_root, "cover.flac");
        var art = new byte[] { 10, 20, 30 };
        var album = new LibraryAlbum("Album", "Artist", false, null,
            new[] { MakeTrack(path, "Cover", "Artist", "Album") });

        var metadata = Substitute.For<ITrackMetadataReader>();
        var readEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        metadata.ReadAsync(path).Returns(async _ =>
        {
            readEntered.TrySetResult();
            await releaseRead.Task.ConfigureAwait(false);
            return new Track(path, "Cover", "Artist", "Album", null, null, 44100, art, TimeSpan.FromMinutes(3), 1);
        });

        var sentCount = 0;
        var sync = new ImmediateSendSyncContext(() => Interlocked.Increment(ref sentCount));
        var loader = new LibraryCoverLoader(metadata, sync);

        var first = loader.EnsureCoverAsync(album, () => 1, _ => true);
        var second = loader.EnsureCoverAsync(album, () => 1, _ => true);
        await readEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        await metadata.Received(1).ReadAsync(path);
        Assert.False(first.IsCompleted);
        Assert.False(second.IsCompleted);

        releaseRead.TrySetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Same(art, album.CoverArt);
        Assert.Equal(1, sentCount);

        // 验证清理时会等待在途封面任务完成。
        var path2 = Path.Combine(_root, "cover2.flac");
        var album2 = new LibraryAlbum("Album 2", "Artist", false, null,
            new[] { MakeTrack(path2, "Cover 2", "Artist", "Album 2") });
        var secondReadEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecondRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        metadata.ReadAsync(path2).Returns(async _ =>
        {
            secondReadEntered.TrySetResult();
            await releaseSecondRead.Task.ConfigureAwait(false);
            return new Track(path2, "Cover 2", "Artist", "Album 2", null, null, 44100, art, TimeSpan.FromMinutes(3), 1);
        });

        var inFlight = loader.EnsureCoverAsync(album2, () => 1, _ => true);
        await secondReadEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        var cleanup = loader.DrainAndDisposeAsync();
        Assert.False(cleanup.IsCompleted);

        releaseSecondRead.TrySetResult();
        await cleanup.WaitAsync(TimeSpan.FromSeconds(5), ct);
        await inFlight.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Null(album2.CoverArt);
    }

    [Fact]
    public async Task LibraryIndexCoordinator_MergesRoots_TracksUnavailableRoots_AndReturnsCopiedCacheSnapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        var rootA = Path.Combine(_root, "A");
        var rootB = Path.Combine(_root, "B");
        Directory.CreateDirectory(rootA);
        Directory.CreateDirectory(rootB);

        var shared = Path.Combine(rootA, "shared.flac");
        var onlyB = Path.Combine(rootB, "only-b.flac");

        var settings = Substitute.For<ISettingsPersistence>();
        settings.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            LibraryFolders = new[] { rootA, rootB },
        }));

        var cache = Substitute.For<ILibraryCache>();
        cache.LoadAsync(rootA).Returns(Task.FromResult<IReadOnlyList<LibraryCacheEntry>>(
            new[] { MakeEntry(shared, "Shared", "Artist", "Album", 1) }));
        cache.LoadAsync(rootB).Returns(Task.FromResult<IReadOnlyList<LibraryCacheEntry>>(
            new[]
            {
                MakeEntry(shared, "Shared Dup", "Artist", "Album", 1),
                MakeEntry(onlyB, "Only B", "Artist", "Album", 2),
            }));

        var scanner = Substitute.For<ILibraryRootScanner>();
        scanner.ScanAsync(rootA, Arg.Any<LibraryScanLease>())
            .Returns(Task.FromResult(new LibraryRootSnapshot(
                rootA, Array.Empty<LibraryCacheEntry>(), IsUnavailable: true, CacheWriteFailed: false,
                Array.Empty<string>(), Array.Empty<string>())));
        scanner.ScanAsync(rootB, Arg.Any<LibraryScanLease>())
            .Returns(Task.FromResult(new LibraryRootSnapshot(
                rootB, new[] { MakeEntry(onlyB, "Only B", "Artist", "Album", 2) },
                IsUnavailable: false, CacheWriteFailed: true,
                Array.Empty<string>(), Array.Empty<string>())));

        var watcher = Substitute.For<ILibraryWatcher>();
        watcher.ReplaceRootsAsync(Arg.Any<long>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()));

        var clock = new ManualTimeProvider();
        var updates = new List<LibraryIndexUpdate>();
        var scanningStates = new List<bool>();
        var coordinator = new LibraryIndexCoordinator(
            settings,
            scanner,
            cache,
            watcher,
            clock,
            new SynchronizationContext(),
            scanningStates.Add,
            updates.Add);

        await coordinator.InitializeFromCacheAsync().WaitAsync(TimeSpan.FromSeconds(5), ct);
        var initialSnapshot = coordinator.CreateCachedEntriesSnapshot();
        Assert.Equal(2, initialSnapshot.Count);
        Assert.Equal("Shared", initialSnapshot[Path.GetFullPath(shared)].Title);
        Assert.NotSame(initialSnapshot, coordinator.CreateCachedEntriesSnapshot());

        await coordinator.ScanInBackgroundAsync().WaitAsync(TimeSpan.FromSeconds(5), ct);
        var metrics = coordinator.GetStatusMetrics();
        Assert.Equal(2, metrics.TrackCount);
        Assert.Equal(1, metrics.UnavailableRootCount);
        Assert.Equal(1, metrics.CacheWriteFailedCount);
        Assert.Equal(0, metrics.WatchUnavailableCount);
        Assert.Equal(0, metrics.RefreshErrorCount);
        Assert.Equal("Shared", initialSnapshot[Path.GetFullPath(shared)].Title);
        Assert.Contains(true, scanningStates);
        Assert.Contains(false, scanningStates);

        await coordinator.CleanupAsync().WaitAsync(TimeSpan.FromSeconds(5), ct);
    }

    private sealed class ImmediateSendSyncContext(Action onSend) : SynchronizationContext
    {
        public override void Send(SendOrPostCallback d, object? state)
        {
            onSend();
            d(state);
        }

        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }
}
