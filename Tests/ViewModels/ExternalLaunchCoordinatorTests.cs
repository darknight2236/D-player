using System.IO;
using System.Text;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;
using DPlayer.Tests.TestSupport;
using DPlayer.ViewModels;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class ExternalLaunchCoordinatorTests : IDisposable
{
    private readonly IPlaybackService _player = Substitute.For<IPlaybackService>();
    private readonly ISettingsPersistence _settings = Substitute.For<ISettingsPersistence>();
    private readonly IPlaylistService _playlistService = Substitute.For<IPlaylistService>();
    private readonly IFileDialogService _fileDialog = Substitute.For<IFileDialogService>();
    private readonly ILibraryScannerService _scanner = Substitute.For<ILibraryScannerService>();
    private readonly ITrackMetadataReader _metadataReader = Substitute.For<ITrackMetadataReader>();
    private readonly IPlaylistFileService _playlistFiles = Substitute.For<IPlaylistFileService>();
    private readonly ILibraryRootScanner _rootScanner = Substitute.For<ILibraryRootScanner>();
    private readonly ILibraryCache _cache = Substitute.For<ILibraryCache>();
    private readonly ILibraryWatcher _watcher = Substitute.For<ILibraryWatcher>();
    private readonly ManualTimeProvider _clock = new();

    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        $"dplayer-phase49-task2-{Guid.NewGuid():N}");

    public ExternalLaunchCoordinatorTests()
    {
        Directory.CreateDirectory(_tempRoot);

        _settings.LoadAsync().Returns(Task.FromResult(new AppSettings()));
        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            SchemaVersion = 3,
            Playlists = [new Playlist("p1", "用户歌单", [], -1, false, RepeatMode.Off)],
            CurrentPlaylistId = "p1",
        }));

        _metadataReader.CreateFallback(Arg.Any<string>())
            .Returns(ci => CreateTrack(ci.ArgAt<string>(0)));
        _metadataReader.ReadAsync(Arg.Any<string>())
            .Returns(ci => Task.FromResult(CreateTrack(ci.ArgAt<string>(0))));

        _scanner.ReadMetadataBatchAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var paths = ci.ArgAt<IReadOnlyList<string>>(0);
                IReadOnlyList<Track> tracks = paths.Select(CreateTrack).ToArray();
                return Task.FromResult(tracks);
            });

        _rootScanner.ScanAsync(Arg.Any<string>(), Arg.Any<LibraryScanLease>())
            .Returns(ci => Task.FromResult(new LibraryRootSnapshot(
                ci.ArgAt<string>(0), Array.Empty<LibraryCacheEntry>(),
                IsUnavailable: true, CacheWriteFailed: false,
                Array.Empty<string>(), Array.Empty<string>())));
        _watcher.ReplaceRootsAsync(Arg.Any<long>(),
                Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup failure
        }
    }

    private MainViewModel CreateMainVm(bool includeScanner = true)
    {
        var playerVm = new PlayerViewModel(_player, _settings, Options.Create(new AppSettings()));
        var playlists = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles),
            _player, _fileDialog, _scanner, _cache, _metadataReader, _playlistFiles, _rootScanner);
        var library = new LibraryViewModel(
            _settings, _rootScanner, _cache, _metadataReader, playlists, _watcher, _clock);
        return includeScanner
            ? new MainViewModel(
                playerVm, playlists, library, _player, _playlistService, _settings,
                clock: _clock, scanner: _scanner)
            : new MainViewModel(
                playerVm, playlists, library, _player, _playlistService, _settings,
                clock: _clock);
    }

    private string CreateDummyFile(string name)
    {
        var path = Path.Combine(_tempRoot, name);
        File.WriteAllBytes(path, [0x01, 0x02]);
        return Path.GetFullPath(path);
    }

    private static Track CreateTrack(string path)
        => new(path, Path.GetFileNameWithoutExtension(path), "Artist", "Album", null, 2024, 44100, null, TimeSpan.FromMinutes(3), 1);

    [Fact]
    public async Task SubmitExternalLaunchArguments_EmptyArgs_RaisesRestoreMainWindowInZeroMsWithoutWaiting150Ms()
    {
        await using var vm = CreateMainVm();
        await vm.InitializeAsync();

        var wakeActions = new List<ExternalLaunchWakeAction>();
        vm.ExternalLaunchWakeRequested += wakeActions.Add;

        vm.SubmitExternalLaunchArguments([]);

        // Raised synchronously in 0ms without advancing clock.
        Assert.Equal([ExternalLaunchWakeAction.RestoreMainWindow], wakeActions);
        await _player.DidNotReceive().LoadAsync(Arg.Any<Track>(), Arg.Any<bool>());

        // Advancing past coalesce window must not emit a duplicate wake.
        _clock.Advance(TimeSpan.FromMilliseconds(600));
        await vm.PendingExternalLaunchTask;
        Assert.Single(wakeActions);
    }

    [Fact]
    public async Task SubmitArguments_CoalescesStaggeredBurstWithin600MsCapIntoSinglePlaybackBatch()
    {
        var userTrack = CreateDummyFile("user-existing.mp3");
        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            SchemaVersion = 3,
            Playlists = [new Playlist("p1", "用户歌单", [userTrack], -1, false, RepeatMode.Off)],
            CurrentPlaylistId = "p1",
        }));

        var batchCalls = new List<string[]>();
        _scanner.ReadMetadataBatchAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var paths = ci.ArgAt<IReadOnlyList<string>>(0).ToArray();
                batchCalls.Add(paths);
                IReadOnlyList<Track> tracks = paths.Select(CreateTrack).ToArray();
                return Task.FromResult(tracks);
            });

        await using var vm = CreateMainVm();
        await vm.InitializeAsync();

        var burstFiles = Enumerable.Range(1, 8)
            .Select(i => CreateDummyFile($"burst-{i:D2}.flac"))
            .ToArray();

        // 8 single-track submissions spaced 80ms apart: t = 0, 80, 160, 240, 320, 400, 480, 560.
        for (int i = 0; i < burstFiles.Length; i++)
        {
            vm.SubmitExternalLaunchArguments([burstFiles[i]]);

            if (i < burstFiles.Length - 1)
            {
                _clock.Advance(TimeSpan.FromMilliseconds(80));
                // At 160ms (past 150ms sliding window) and 400ms, the burst must still be coalescing.
                Assert.Empty(batchCalls);
                await _player.DidNotReceive().LoadAsync(Arg.Any<Track>(), Arg.Any<bool>());
            }
        }

        // At t = 560ms, still waiting for the 600ms cap.
        Assert.Empty(batchCalls);

        // Advance remaining 40ms -> hits exact 600ms burst cap and fires ONE playback batch.
        _clock.Advance(TimeSpan.FromMilliseconds(40));
        await vm.PendingExternalLaunchTask;

        Assert.Single(batchCalls);
        Assert.Equal(burstFiles, batchCalls[0]);

        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == burstFiles[0]), Arg.Any<bool>());
        _player.Received(1).Play();

        Assert.True(vm.Playlists.IsLibraryPlaybackActive);
        Assert.NotNull(vm.Playlists.LibraryPlayback);
        Assert.Equal("外部打开", vm.Playlists.LibraryPlayback!.Name);
        Assert.Equal(burstFiles, vm.Playlists.LibraryPlayback.Queue.Select(t => t.FilePath).ToArray());

        // Option A invariant: user's playlists must remain 100% untouched.
        Assert.Single(vm.Playlists.Playlists);
        Assert.Equal("用户歌单", vm.Playlists.Playlists[0].Name);
        Assert.Equal([userTrack], vm.Playlists.Playlists[0].Queue.Select(t => t.FilePath).ToArray());
    }

    [Fact]
    public async Task OptionAWakePolicy_AudioBatchRespectsMiniPlayer_PlaylistBatchAlwaysRestoresMainWindow()
    {
        var audio1 = CreateDummyFile("audio1.flac");
        var audio2 = CreateDummyFile("audio2.flac");
        var m3u8Path = CreateDummyFile("external-mix.m3u8");
        File.WriteAllText(m3u8Path, $"{audio1}\r\n{audio2}\r\n", Encoding.UTF8);

        _playlistFiles.ImportAsync(m3u8Path)
            .Returns(Task.FromResult(new PlaylistImportResult(
                SuggestedName: "external-mix",
                AcceptedPaths: [audio1, audio2],
                SkippedMissing: 0,
                SkippedUnsupported: 0,
                TotalEntries: 2)));

        await using var vm = CreateMainVm();
        await vm.InitializeAsync();

        var wakeActions = new List<ExternalLaunchWakeAction>();
        vm.ExternalLaunchWakeRequested += wakeActions.Add;

        // 1. Audio batch while MiniPlayer is open -> KeepMiniPlayer
        vm.EnterMiniPlayer();
        Assert.True(vm.MiniPlayer.IsOpen);

        vm.SubmitExternalLaunchArguments([audio1]);
        _clock.Advance(TimeSpan.FromMilliseconds(150));
        await vm.PendingExternalLaunchTask;

        Assert.Equal([ExternalLaunchWakeAction.KeepMiniPlayer], wakeActions);
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == audio1), Arg.Any<bool>());

        // 2. Audio batch while MiniPlayer is closed -> RestoreMainWindow
        vm.DismissMiniPlayer();
        Assert.False(vm.MiniPlayer.IsOpen);
        wakeActions.Clear();

        vm.SubmitExternalLaunchArguments([audio2]);
        _clock.Advance(TimeSpan.FromMilliseconds(150));
        await vm.PendingExternalLaunchTask;

        Assert.Equal([ExternalLaunchWakeAction.RestoreMainWindow], wakeActions);
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == audio2), Arg.Any<bool>());

        // 3. .m3u8 batch while MiniPlayer is open AND Library view active ->
        //    imports new normal playlist, switches IsLibraryViewActive = false, auto-plays track 0, raises RestoreMainWindow
        vm.ShowLibrary(LibraryPage.Albums);
        Assert.True(vm.IsLibraryViewActive);
        vm.EnterMiniPlayer();
        Assert.True(vm.MiniPlayer.IsOpen);
        wakeActions.Clear();
        _player.ClearReceivedCalls();

        vm.SubmitExternalLaunchArguments([m3u8Path]);
        _clock.Advance(TimeSpan.FromMilliseconds(150));
        await vm.PendingExternalLaunchTask;

        Assert.False(vm.IsLibraryViewActive);
        Assert.Equal(2, vm.Playlists.Playlists.Count);
        var imported = vm.Playlists.Playlists[1];
        Assert.Equal("external-mix", imported.Name);
        Assert.Null(imported.SourceFolder);
        Assert.Same(imported, vm.Playlists.ViewedPlaylist);
        Assert.Equal(imported.Id, vm.Playlists.CurrentPlaylistId);
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == audio1), Arg.Any<bool>());
        _player.Received(1).Play();
        Assert.Equal([ExternalLaunchWakeAction.RestoreMainWindow], wakeActions);
    }

    [Fact]
    public async Task InitializeAsync_WhenColdStartHasValidExternalAudio_SkipsLastPlayedAndSuppressesMissingWarning()
    {
        var missingYesterday = Path.Combine(_tempRoot, "deleted-yesterday.flac");
        var externalTrack = CreateDummyFile("cold-open.flac");

        _settings.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            LastPlayedPath = missingYesterday,
            LastPlayedPositionSeconds = 95,
        }));

        await using var vm = CreateMainVm();
        var wakeActions = new List<ExternalLaunchWakeAction>();
        vm.ExternalLaunchWakeRequested += wakeActions.Add;

        vm.SubmitExternalLaunchArguments([externalTrack]);
        Assert.True(vm.HasPendingExternalOpenTargets);

        var restoreWarning = await vm.InitializeAsync();
        await vm.PendingExternalLaunchTask;

        Assert.Null(restoreWarning);
        Assert.True(vm.IsInitialized);
        await _player.DidNotReceive().LoadAsync(Arg.Is<Track>(t => t.FilePath == missingYesterday), Arg.Any<bool>());
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == externalTrack), Arg.Any<bool>());
        _player.Received(1).Play();
        Assert.Equal("外部打开", vm.Playlists.LibraryPlayback?.Name);
        Assert.Equal([ExternalLaunchWakeAction.RestoreMainWindow], wakeActions);
    }

    [Fact]
    public async Task InitializeAsync_WhenColdStartArgsContainNoValidTargets_PreservesNormalLastPlayedResume()
    {
        var yesterdayTrack = CreateDummyFile("yesterday.mp3");
        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            SchemaVersion = 3,
            Playlists = [new Playlist("p1", "用户歌单", [yesterdayTrack], 0, false, RepeatMode.Off)],
            CurrentPlaylistId = "p1",
        }));
        _settings.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            LastPlayedPath = yesterdayTrack,
            LastPlayedPositionSeconds = 42,
        }));

        await using var vm = CreateMainVm();
        var wakeActions = new List<ExternalLaunchWakeAction>();
        vm.ExternalLaunchWakeRequested += wakeActions.Add;

        vm.SubmitExternalLaunchArguments(["--unknown-flag", Path.Combine(_tempRoot, "missing.flac")]);
        Assert.False(vm.HasPendingExternalOpenTargets);

        var restoreWarning = await vm.InitializeAsync();
        await vm.PendingExternalLaunchTask;

        Assert.Null(restoreWarning);
        await _player.Received(1).LoadAsync(
            Arg.Is<Track>(t => t.FilePath == yesterdayTrack),
            attachOutput: false);
        _player.Received(1).Seek(TimeSpan.FromSeconds(42));
        _player.DidNotReceive().Play();
        Assert.Empty(wakeActions);
    }

    [Fact]
    public async Task SubmitExternalLaunchArguments_FallsBackToPlaylistsMetadataReaderWhenScannerIsNull()
    {
        var externalTrack = CreateDummyFile("legacy-ctor-track.mp3");

        await using var vm = CreateMainVm(includeScanner: false);
        await vm.InitializeAsync();

        vm.SubmitExternalLaunchArguments([externalTrack]);
        _clock.Advance(TimeSpan.FromMilliseconds(150));
        await vm.PendingExternalLaunchTask;

        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == externalTrack), Arg.Any<bool>());
        _player.Received(1).Play();
        Assert.Equal("外部打开", vm.Playlists.LibraryPlayback?.Name);
    }

    [Fact]
    public async Task InitializeAsync_WhenColdStartHasValidExternalAudio_SkipsExistingLastPlayedToo()
    {
        var existingYesterday = CreateDummyFile("existing-yesterday.mp3");
        var externalTrack = CreateDummyFile("cold-open-existing.flac");

        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            SchemaVersion = 3,
            Playlists = [new Playlist("p1", "用户歌单", [existingYesterday], 0, false, RepeatMode.Off)],
            CurrentPlaylistId = "p1",
        }));
        _settings.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            LastPlayedPath = existingYesterday,
            LastPlayedPositionSeconds = 55,
        }));

        await using var vm = CreateMainVm();
        vm.SubmitExternalLaunchArguments([externalTrack]);
        Assert.True(vm.HasPendingExternalOpenTargets);

        var restoreWarning = await vm.InitializeAsync();
        await vm.PendingExternalLaunchTask;

        Assert.Null(restoreWarning);
        await _player.DidNotReceive().LoadAsync(Arg.Is<Track>(t => t.FilePath == existingYesterday), Arg.Any<bool>());
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == externalTrack), Arg.Any<bool>());
        _player.Received(1).Play();
    }

    [Fact]
    public async Task CleanupAsync_CancelsPendingExternalBurstWithoutFiringAfterDispose()
    {
        var track = CreateDummyFile("cancelled-burst.mp3");
        var vm = CreateMainVm();
        await vm.InitializeAsync();

        var wakeActions = new List<ExternalLaunchWakeAction>();
        vm.ExternalLaunchWakeRequested += wakeActions.Add;

        vm.SubmitExternalLaunchArguments([track]);
        await vm.CleanupAsync();

        _clock.Advance(TimeSpan.FromMilliseconds(600));
        await vm.PendingExternalLaunchTask;

        await _player.DidNotReceive().LoadAsync(Arg.Any<Track>(), Arg.Any<bool>());
        Assert.Empty(wakeActions);
    }

    [Fact]
    public async Task ConsecutiveBursts_ExecuteSeriallyInDeterministicOrder()
    {
        var track1 = CreateDummyFile("burst-a.flac");
        var track2 = CreateDummyFile("burst-b.flac");

        var firstBatchGate = new TaskCompletionSource<IReadOnlyList<Track>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var executionOrder = new List<string>();
        int callCount = 0;

        _scanner.ReadMetadataBatchAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var paths = ci.ArgAt<IReadOnlyList<string>>(0).ToArray();
                int current = Interlocked.Increment(ref callCount);
                executionOrder.Add($"start:{Path.GetFileName(paths[0])}");
                if (current == 1)
                    return firstBatchGate.Task;

                IReadOnlyList<Track> tracks = paths.Select(CreateTrack).ToArray();
                return Task.FromResult(tracks);
            });

        await using var vm = CreateMainVm();
        await vm.InitializeAsync();

        // Burst 1 fires at 150ms and pauses inside ReadMetadataBatchAsync.
        vm.SubmitExternalLaunchArguments([track1]);
        _clock.Advance(TimeSpan.FromMilliseconds(150));
        Assert.Equal(["start:burst-a.flac"], executionOrder);

        // Burst 2 fires at 350ms while Burst 1 is still in flight -> must wait until Burst 1 completes.
        _clock.Advance(TimeSpan.FromMilliseconds(50));
        vm.SubmitExternalLaunchArguments([track2]);
        _clock.Advance(TimeSpan.FromMilliseconds(150));
        Assert.Equal(["start:burst-a.flac"], executionOrder);

        firstBatchGate.SetResult([CreateTrack(track1)]);
        await vm.PendingExternalLaunchTask;

        Assert.Equal(["start:burst-a.flac", "start:burst-b.flac"], executionOrder);
        Assert.NotNull(vm.Playlists.LibraryPlayback);
        Assert.Equal([track2], vm.Playlists.LibraryPlayback!.Queue.Select(t => t.FilePath).ToArray());
    }

    [Fact]
    public async Task CapturedSyncContext_SkipsUiPostForEmptyResolvedBatchAndAppliesValidBatchesOnUiContext()
    {
        var track = CreateDummyFile("off-ui-resolve.flac");
        var previousCtx = SynchronizationContext.Current;
        var trackingCtx = new TrackingSynchronizationContext();

        MainViewModel vm;
        SynchronizationContext.SetSynchronizationContext(trackingCtx);
        try
        {
            vm = CreateMainVm();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousCtx);
        }

        await using (vm)
        {
            await vm.InitializeAsync();
            trackingCtx.ResetPostCount();

            var wakeContexts = new List<SynchronizationContext?>();
            vm.ExternalLaunchWakeRequested += _ => wakeContexts.Add(SynchronizationContext.Current);

            // 1. Hot invalid args triggered from background thread -> resolves off UI thread, skips Post to UI context.
            var ct = TestContext.Current.CancellationToken;
            vm.SubmitExternalLaunchArguments(["--unknown-flag", Path.Combine(_tempRoot, "missing.mp3")]);
            await Task.Run(() => _clock.Advance(TimeSpan.FromMilliseconds(150)), ct);
            await vm.PendingExternalLaunchTask;

            Assert.Equal(0, trackingCtx.PostCount);
            Assert.Empty(wakeContexts);

            // 2. Hot valid args triggered from background thread -> resolves off UI thread, then posts apply onto UI context.
            vm.SubmitExternalLaunchArguments([track]);
            await Task.Run(() => _clock.Advance(TimeSpan.FromMilliseconds(150)), ct);
            await vm.PendingExternalLaunchTask;

            Assert.True(trackingCtx.PostCount >= 1);
            Assert.Single(wakeContexts);
            Assert.Same(trackingCtx, wakeContexts[0]);
            await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == track), Arg.Any<bool>());
        }

        // 3. Cold-start flush invoked directly ON the captured UI SynchronizationContext ->
        //    offloads path resolution via Task.Run and posts playback/wake back onto trackingCtx.
        var coldTrack = CreateDummyFile("cold-off-ui-resolve.flac");
        var coldTrackingCtx = new TrackingSynchronizationContext();
        var coldWakeContexts = new List<SynchronizationContext?>();
        _player.ClearReceivedCalls();

        MainViewModel coldVm;
        SynchronizationContext.SetSynchronizationContext(coldTrackingCtx);
        try
        {
            coldVm = CreateMainVm();
            coldVm.ExternalLaunchWakeRequested += _ => coldWakeContexts.Add(SynchronizationContext.Current);
            coldVm.SubmitExternalLaunchArguments([coldTrack]);
            coldTrackingCtx.ResetPostCount();

            await coldVm.InitializeAsync();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousCtx);
        }

        await using (coldVm)
        {
            Assert.True(coldTrackingCtx.PostCount >= 1);
            Assert.Single(coldWakeContexts);
            Assert.Same(coldTrackingCtx, coldWakeContexts[0]);
            await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == coldTrack), Arg.Any<bool>());
        }
    }

    private sealed class TrackingSynchronizationContext : SynchronizationContext
    {
        private int _postCount;
        public int PostCount => Volatile.Read(ref _postCount);

        public void ResetPostCount() => Interlocked.Exchange(ref _postCount, 0);

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref _postCount);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var prev = Current;
                SetSynchronizationContext(this);
                try { d(state); }
                finally { SetSynchronizationContext(prev); }
            });
        }
    }
}
