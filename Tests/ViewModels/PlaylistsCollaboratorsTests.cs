using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;
using DPlayer.ViewModels;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class PlaylistsCollaboratorsTests
{
    private static Track MakeTrack(
        string path,
        string? title = null,
        string? artist = "Artist",
        string? album = "Album",
        byte[]? art = null,
        TimeSpan? duration = null,
        int? trackNumber = 1,
        int? discNumber = 1) => new(
        FilePath: path,
        Title: title ?? System.IO.Path.GetFileNameWithoutExtension(path),
        Artist: artist,
        Album: album,
        Genre: null,
        Year: 2025,
        SampleRate: 48000,
        AlbumArt: art,
        Duration: duration ?? TimeSpan.FromSeconds(180),
        TrackNumber: trackNumber,
        DiscNumber: discNumber);

    private sealed class FakeIsolatedGaplessHost : IIsolatedGaplessHost
    {
        public PlaylistViewModel? CurrentPlaylist { get; set; }
        public bool IsPlayingUpNext => ActiveUpNextTrack is not null;
        public Track? ActiveUpNextTrack { get; set; }
        public RepeatMode RepeatMode { get; set; } = RepeatMode.Off;
        public ObservableCollection<Track> UpNextQueue { get; } = new();
        IReadOnlyList<Track> IIsolatedGaplessHost.UpNextTracks => UpNextQueue;

        public Track? PopUpNextAtQuietly(int index)
        {
            if (index < 0 || index >= UpNextQueue.Count)
                return null;
            var item = UpNextQueue[index];
            UpNextQueue.RemoveAt(index);
            return item;
        }
    }

    private sealed class FakeUpNextHost : IUpNextPlaybackHost
    {
        public PlaylistViewModel? CurrentPlaylist { get; set; }
        public RepeatMode RepeatMode { get; set; } = RepeatMode.Off;
        public bool IsHydrating { get; set; }
        public int StateChangedCount { get; private set; }
        public int ActiveTrackChangedCount { get; private set; }
        public int CollectionDerivedChangedCount { get; private set; }
        public int CommandStatesRefreshedCount { get; private set; }

        public void RaiseStateChanged() => StateChangedCount++;
        public void OnActiveUpNextTrackChanged() => ActiveTrackChangedCount++;
        public void OnUpNextCollectionDerivedChanged() => CollectionDerivedChangedCount++;
        public void RefreshCommandStates() => CommandStatesRefreshedCount++;
    }

    [Fact]
    public async Task UpNextPlaybackCoordinator_PlayUpNext_AcquiresEpochBeforeAwait_BlockingStalePlaylistGaplessTransition()
    {
        var player = Substitute.For<IPlaybackService>();
        var fileDialog = Substitute.For<IFileDialogService>();
        var metadataReader = Substitute.For<ITrackMetadataReader>();
        var playlistFiles = Substitute.For<IPlaylistFileService>();

        var tempDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), $"dplayer-upnext-collab-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(tempDir);
        try
        {
            var pathA = System.IO.Path.Combine(tempDir, "a.flac");
            var pathB = System.IO.Path.Combine(tempDir, "b.flac");
            var pathU1 = System.IO.Path.Combine(tempDir, "u1.flac");
            System.IO.File.WriteAllBytes(pathA, Array.Empty<byte>());
            System.IO.File.WriteAllBytes(pathB, Array.Empty<byte>());
            System.IO.File.WriteAllBytes(pathU1, Array.Empty<byte>());

            var setNextCalls = new List<Track?>();
            player.State.Returns(PlayState.Playing);
            player.SetNextTrackAsync(Arg.Any<Track?>()).Returns(ci =>
            {
                setNextCalls.Add(ci.ArgAt<Track?>(0));
                return Task.CompletedTask;
            });
            metadataReader.CreateFallback(Arg.Any<string>())
                .Returns(ci => MakeTrack(ci.ArgAt<string>(0)));
            metadataReader.ReadAsync(pathA).Returns(Task.FromResult(MakeTrack(pathA, "A")));
            metadataReader.ReadAsync(pathB).Returns(Task.FromResult(MakeTrack(pathB, "B")));

            var seed = new Playlist("p1", "P1", new[] { pathA, pathB }, 0, false, RepeatMode.Off);
            var playlist = new PlaylistViewModel(seed, player, fileDialog, metadataReader, playlistFiles)
            {
                IsActivePlaylist = true,
            };

            // 起播 a 并预装 b
            await playlist.PlayTrackAtCommand.ExecuteAsync(0);
            await playlist.PendingGaplessPreloadTask;
            Assert.Equal(0, playlist.CurrentIndex);
            Assert.Equal(pathB, setNextCalls[^1]?.FilePath);

            var upNextHost = new FakeUpNextHost { CurrentPlaylist = playlist };
            var isolatedHost = new FakeIsolatedGaplessHost { CurrentPlaylist = playlist };
            var isolated = new IsolatedGaplessCoordinator(isolatedHost, player, metadataReader, replayGainService: null);
            var coordinator = new UpNextPlaybackCoordinator(upNextHost, isolated, player, metadataReader, replayGainService: null);
            coordinator.Initialize();

            // 挂起 u1 的 ReadAsync，制造 await 窗口
            var u1ReadGate = new TaskCompletionSource<Track>(TaskCreationOptions.RunContinuationsAsynchronously);
            metadataReader.ReadAsync(pathU1).Returns(u1ReadGate.Task);

            coordinator.EnqueueLast(new[] { MakeTrack(pathU1, "U1") });
            int epochBefore = coordinator.CurrentPlaybackEpoch;
            setNextCalls.Clear();

            var playTask = coordinator.PlayUpNextAtAsync(0);

            // await ReadAsync 返回之前，必须已完成 epoch 递增与旧预装撤回
            Assert.False(playTask.IsCompleted);
            Assert.True(coordinator.CurrentPlaybackEpoch > epochBefore);
            Assert.False(coordinator.IsPlaybackEpochCurrent(epochBefore));
            Assert.Contains(setNextCalls, t => t is null);

            // 在 ReadAsync 挂起窗口内触发旧歌单迟到的 GaplessTransitioned(b)，绝不能篡改 CurrentIndex
            player.GaplessTransitioned += Raise.Event<Action<Track>>(MakeTrack(pathB, "B"));
            Assert.Equal(0, playlist.CurrentIndex);

            u1ReadGate.SetResult(MakeTrack(pathU1, "U1 Resolved"));
            await playTask;

            Assert.Equal(0, playlist.CurrentIndex);
            Assert.Equal(pathU1, coordinator.ActiveUpNextTrack?.FilePath);
            Assert.Equal("U1 Resolved", coordinator.ActiveUpNextTrack?.Title);
            await player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == pathU1));

            coordinator.Cleanup();
            playlist.Cleanup();
        }
        finally
        {
            try { System.IO.Directory.Delete(tempDir, recursive: true); }
            catch { /* best effort */ }
        }
    }

    [Fact]
    public async Task FolderPlaylistSyncCoordinator_CleanupAsync_DrainsInFlightFolderScansBeforeDisposingCts()
    {
        var fileDialog = Substitute.For<IFileDialogService>();
        var scanner = Substitute.For<ILibraryScannerService>();
        var cache = Substitute.For<ILibraryCache>();
        var metadataReader = Substitute.For<ITrackMetadataReader>();
        var playlistFiles = Substitute.For<IPlaylistFileService>();
        var rootScanner = Substitute.For<ILibraryRootScanner>();
        var coordinator = new FolderPlaylistSyncCoordinator(
            fileDialog, scanner, cache, metadataReader, playlistFiles, rootScanner, new SynchronizationContext());

        var scanStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool canceledObserved = false;
        bool accessedTokenAfterCancelWithoutDisposed = false;
        bool finishedBeforeCleanup = false;
        bool beforeDisposeCalled = false;

        var inFlight = coordinator.TrackFolderTaskAsync(async ct =>
        {
            scanStarted.SetResult();
            try
            {
                await allowFinish.Task.WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                canceledObserved = ct.IsCancellationRequested;
                // 若 CleanupAsync 提前释放 CTS，这里访问 WaitHandle 会抛 ObjectDisposedException
                _ = ct.WaitHandle.WaitOne(0);
                accessedTokenAfterCancelWithoutDisposed = true;
                await Task.Delay(30);
                finishedBeforeCleanup = true;
                throw;
            }
        });

        await scanStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        var cleanupFirst = coordinator.CleanupAsync(() => beforeDisposeCalled = true);
        var cleanupSecond = coordinator.CleanupAsync();
        Assert.Same(cleanupFirst, cleanupSecond);

        // 清理启动后新提交的任务必须直接返回已完成任务且不执行
        bool lateTaskRan = false;
        var lateTask = coordinator.TrackFolderTaskAsync(_ =>
        {
            lateTaskRan = true;
            return Task.CompletedTask;
        });
        Assert.True(lateTask.IsCompleted);
        Assert.False(lateTaskRan);

        await cleanupFirst.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(canceledObserved);
        Assert.True(accessedTokenAfterCancelWithoutDisposed);
        Assert.True(finishedBeforeCleanup);
        Assert.True(beforeDisposeCalled);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => inFlight);
    }

    [Fact]
    public async Task IsolatedGaplessCoordinator_ArmsNextUpNextOrResumeTrack_AndTransitionsCleanly()
    {
        var player = Substitute.For<IPlaybackService>();
        var metadataReader = Substitute.For<ITrackMetadataReader>();
        var setNextCalls = new List<Track?>();

        player.State.Returns(PlayState.Playing);
        player.SetNextTrackAsync(Arg.Any<Track?>()).Returns(ci =>
        {
            setNextCalls.Add(ci.ArgAt<Track?>(0));
            return Task.CompletedTask;
        });

        var host = new FakeIsolatedGaplessHost();
        var coordinator = new IsolatedGaplessCoordinator(host, player, metadataReader, replayGainService: null);

        var u1Art = new byte[] { 1, 2 };
        var u2Art = new byte[] { 3, 4 };
        var u1 = MakeTrack(@"C:\m\u1.flac", "U1", art: u1Art);
        var u2 = MakeTrack(@"C:\m\u2.flac", "u2", artist: null, art: u2Art);
        var u3 = MakeTrack(@"C:\m\u3.flac", "U3");

        metadataReader.ReadAsync(u2.FilePath)
            .Returns(Task.FromResult(MakeTrack(u2.FilePath, "Real U2", artist: "Artist 2", art: null)));
        metadataReader.ReadAsync(u3.FilePath)
            .Returns(Task.FromResult(MakeTrack(u3.FilePath, "Real U3", artist: "Artist 3", art: null)));

        host.ActiveUpNextTrack = u1;
        host.UpNextQueue.Add(u2);
        host.UpNextQueue.Add(u3);

        // 1) 孤立态预装 u2，经 GaplessTrackMetadataHelper 补齐标题/艺人且保留 u2 已有封面
        coordinator.RefreshActiveNextTrack();
        await coordinator.PendingPreloadTask;

        var armedU2 = Assert.Single(setNextCalls);
        Assert.Equal(u2.FilePath, armedU2?.FilePath);
        Assert.Equal("Real U2", armedU2?.Title);
        Assert.Equal("Artist 2", armedU2?.Artist);
        Assert.Same(u2Art, armedU2?.AlbumArt);

        // 2) 无缝切到 u2（actualTrack 缺封面）：弹出 u2，保留既有封面，并继续预装 u3
        setNextCalls.Clear();
        coordinator.HandleGaplessTransitioned(MakeTrack(u2.FilePath, "Real U2", artist: "Artist 2", art: null));
        await coordinator.PendingPreloadTask;

        Assert.Equal(u2.FilePath, host.ActiveUpNextTrack?.FilePath);
        Assert.Same(u2Art, host.ActiveUpNextTrack?.AlbumArt);
        Assert.Single(host.UpNextQueue);
        Assert.Equal(u3.FilePath, host.UpNextQueue[0].FilePath);
        Assert.Equal(u3.FilePath, Assert.Single(setNextCalls)?.FilePath);

        // 3) RepeatMode.One 时预装当前插队曲自身，无缝过渡不弹出队列
        host.RepeatMode = RepeatMode.One;
        setNextCalls.Clear();
        metadataReader.ReadAsync(u2.FilePath)
            .Returns(Task.FromResult(MakeTrack(u2.FilePath, "Real U2", artist: "Artist 2", art: null)));

        coordinator.RefreshActiveNextTrack();
        await coordinator.PendingPreloadTask;
        Assert.Equal(u2.FilePath, Assert.Single(setNextCalls)?.FilePath);

        coordinator.HandleGaplessTransitioned(MakeTrack(u2.FilePath, "Real U2", artist: "Artist 2", art: null));
        await coordinator.PendingPreloadTask;
        Assert.Same(u2Art, host.ActiveUpNextTrack?.AlbumArt);
        Assert.Single(host.UpNextQueue);

        // 4) Stop 态保留 armed 标记并在重回 Playing 后重装
        setNextCalls.Clear();
        player.State.Returns(PlayState.Stopped);
        coordinator.HandleStateChanged(PlayState.Stopped);
        Assert.True(coordinator.NeedsRearmOnPlay);
        Assert.NotNull(coordinator.ArmedTrack);

        player.State.Returns(PlayState.Playing);
        coordinator.HandleStateChanged(PlayState.Playing);
        await coordinator.PendingPreloadTask;
        Assert.False(coordinator.NeedsRearmOnPlay);
        Assert.Equal(u2.FilePath, Assert.Single(setNextCalls)?.FilePath);
    }
}
