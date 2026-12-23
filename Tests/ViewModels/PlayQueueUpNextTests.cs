using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;
using DPlayer.ViewModels;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class PlayQueueUpNextTests : IDisposable
{
    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), $"dplayer-upnext-{Guid.NewGuid():N}");

    private readonly IPlaybackService _player = Substitute.For<IPlaybackService>();
    private readonly IFileDialogService _fileDialog = Substitute.For<IFileDialogService>();
    private readonly ITrackMetadataReader _metadataReader = Substitute.For<ITrackMetadataReader>();
    private readonly ILibraryScannerService _scanner = Substitute.For<ILibraryScannerService>();
    private readonly ILibraryCache _cache = Substitute.For<ILibraryCache>();
    private readonly IPlaylistFileService _playlistFiles = Substitute.For<IPlaylistFileService>();
    private readonly ILibraryRootScanner _rootScanner = Substitute.For<ILibraryRootScanner>();

    public PlayQueueUpNextTests()
    {
        Directory.CreateDirectory(_tempDir);
        _metadataReader.CreateFallback(Arg.Any<string>())
            .Returns(ci => MakeTrack(ci.ArgAt<string>(0)));
        _metadataReader.ReadAsync(Arg.Any<string>())
            .Returns(ci => Task.FromResult(MakeTrack(ci.ArgAt<string>(0))));
        _player.LoadAsync(Arg.Any<Track>(), Arg.Any<bool>()).Returns(Task.CompletedTask);
        _player.SetNextTrackAsync(Arg.Any<Track?>()).Returns(Task.CompletedTask);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch { /* best-effort cleanup */ }
    }

    private string CreateDummyFile(string name)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllBytes(path, new byte[] { 0x01, 0x02 });
        return path;
    }

    private static Track MakeTrack(string path, string? title = null, string? artist = "Artist") =>
        new(path, title ?? Path.GetFileNameWithoutExtension(path), artist, "Album", null, 2026,
            44100, null, TimeSpan.FromMinutes(3), 1);

    private PlaylistsViewModel CreateContainer()
        => new(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles),
            _player, _fileDialog, _scanner, _cache, _metadataReader, _playlistFiles, _rootScanner);

    private static PlaylistViewModel HydrateSinglePlaylist(
        PlaylistsViewModel container, string id, string name, params string[] paths)
    {
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist(id, name, paths, paths.Length > 0 ? 0 : -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = id,
        });
        return container.Playlists[0];
    }

    [Fact]
    public void EnqueueNext_And_EnqueueLast_PreserveOrder_AndFormatBadgeText()
    {
        var container = CreateContainer();
        var p1 = HydrateSinglePlaylist(container, "p1", "歌单A", CreateDummyFile("t1.flac"));
        var a = MakeTrack(CreateDummyFile("a.flac"));
        var b = MakeTrack(CreateDummyFile("b.flac"));
        var c = MakeTrack(CreateDummyFile("c.flac"));
        var d = MakeTrack(CreateDummyFile("d.flac"));

        Assert.Equal(string.Empty, container.UpNextBadgeText);
        Assert.False(container.HasUpNextTracks);

        container.EnqueueNext(new[] { a, b });
        Assert.Equal(new[] { a.FilePath, b.FilePath }, container.UpNextTracks.Select(t => t.FilePath));

        container.EnqueueNext(new[] { c });
        Assert.Equal(new[] { c.FilePath, a.FilePath, b.FilePath }, container.UpNextTracks.Select(t => t.FilePath));

        container.EnqueueLast(new[] { d });
        Assert.Equal(new[] { c.FilePath, a.FilePath, b.FilePath, d.FilePath },
            container.UpNextTracks.Select(t => t.FilePath));
        Assert.Equal("4", container.UpNextBadgeText);
        Assert.True(container.HasUpNextTracks);

        // LibraryViewModel 转发一致性校验
        var libVm = new LibraryViewModel(
            Substitute.For<ISettingsPersistence>(), _rootScanner, _cache, _metadataReader,
            container, Substitute.For<ILibraryWatcher>(), TimeProvider.System);
        var e = MakeTrack(CreateDummyFile("e.flac"));
        var f = MakeTrack(CreateDummyFile("f.flac"));
        libVm.EnqueueNext(new[] { e });
        libVm.EnqueueLast(new[] { f });
        Assert.Equal(e.FilePath, container.UpNextTracks[0].FilePath);
        Assert.Equal(f.FilePath, container.UpNextTracks[^1].FilePath);

        // 验证 99 与 99+ 徽标格式
        while (container.UpNextTracks.Count < 99)
            container.EnqueueLast(new[] { d });
        Assert.Equal("99", container.UpNextBadgeText);

        container.EnqueueLast(new[] { d });
        Assert.Equal(100, container.UpNextCount);
        Assert.Equal("99+", container.UpNextBadgeText);

        // 原歌单零改动
        Assert.Single(p1.Queue);
    }

    [Fact]
    public void MoveUpNextTracks_RemoveUpNextTrack_And_ClearUpNext_DoNotInterruptActivePlayback()
    {
        var container = CreateContainer();
        HydrateSinglePlaylist(container, "p1", "歌单A", CreateDummyFile("t1.flac"));
        var a = MakeTrack(CreateDummyFile("a.flac"));
        var b = MakeTrack(CreateDummyFile("b.flac"));
        var c = MakeTrack(CreateDummyFile("c.flac"));
        var d = MakeTrack(CreateDummyFile("d.flac"));
        container.EnqueueLast(new[] { a, b, c, d });

        // 多选 [0, 2] 移到末尾 (target=4) -> [b, d, a, c]
        container.MoveUpNextTracksCommand.Execute(new MoveTracksArgs(new[] { 0, 2 }, 4));
        Assert.Equal(new[] { b.FilePath, d.FilePath, a.FilePath, c.FilePath },
            container.UpNextTracks.Select(t => t.FilePath));

        // 单选 [3] 移到头部 (target=0) -> [c, b, d, a]
        container.MoveUpNextTracksCommand.Execute(new MoveTracksArgs(new[] { 3 }, 0));
        Assert.Equal(new[] { c.FilePath, b.FilePath, d.FilePath, a.FilePath },
            container.UpNextTracks.Select(t => t.FilePath));

        // 原位拖放 no-op
        container.MoveUpNextTracksCommand.Execute(new MoveTracksArgs(new[] { 1 }, 1));
        Assert.Equal(new[] { c.FilePath, b.FilePath, d.FilePath, a.FilePath },
            container.UpNextTracks.Select(t => t.FilePath));

        // 移除索引 1 (b) -> [c, d, a]
        container.RemoveUpNextTrackCommand.Execute(1);
        Assert.Equal(new[] { c.FilePath, d.FilePath, a.FilePath },
            container.UpNextTracks.Select(t => t.FilePath));

        // 越界防御 + 清空
        container.RemoveUpNextTrackCommand.Execute(-1);
        container.RemoveUpNextTrackCommand.Execute(99);
        Assert.Equal(3, container.UpNextTracks.Count);

        container.ClearUpNextCommand.Execute(null);
        Assert.Empty(container.UpNextTracks);

        _player.DidNotReceive().Stop();
        _player.DidNotReceive().Unload();
    }

    [Fact]
    public async Task PlayUpNextAt_GentleMode_PopsOnlyTargetAndPreservesPrecedingItems()
    {
        var container = CreateContainer();
        var t0 = CreateDummyFile("t0.flac");
        var p1 = HydrateSinglePlaylist(container, "p1", "歌单A", t0, CreateDummyFile("t1.flac"));
        await p1.PlayTrackAtCommand.ExecuteAsync(0);
        Assert.True(p1.IsCurrentTrackHighlighted);

        var a = MakeTrack(CreateDummyFile("a.flac"));
        var b = MakeTrack(CreateDummyFile("b.flac"));
        var c = MakeTrack(CreateDummyFile("c.flac"));
        container.EnqueueLast(new[] { a, b, c });

        await container.PlayUpNextAtCommand.ExecuteAsync(1);

        Assert.True(container.IsPlayingUpNext);
        Assert.Equal(b.FilePath, container.ActiveUpNextTrack?.FilePath);
        Assert.Equal(new[] { a.FilePath, c.FilePath }, container.UpNextTracks.Select(t => t.FilePath));
        Assert.Equal(0, p1.CurrentIndex);
        Assert.False(p1.IsCurrentTrackHighlighted);
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == b.FilePath), Arg.Any<bool>());
    }

    [Fact]
    public async Task TrackEnded_And_ManualNext_FollowUpNextTruthTable_AcrossRepeatAndShuffle()
    {
        var container = CreateContainer();
        var t0 = CreateDummyFile("t0.flac");
        var t1 = CreateDummyFile("t1.flac");
        var p1 = HydrateSinglePlaylist(container, "p1", "歌单A", t0, t1);
        var u1 = MakeTrack(CreateDummyFile("u1.flac"));
        var u2 = MakeTrack(CreateDummyFile("u2.flac"));

        await p1.PlayTrackAtCommand.ExecuteAsync(0);
        container.EnqueueLast(new[] { u1, u2 });

        // 1. RepeatOne + 自动播完：重播当前歌单曲，不消耗 UpNext
        container.RepeatMode = RepeatMode.One;
        _player.ClearReceivedCalls();
        _player.TrackEnded += Raise.Event<Action>();
        await Task.Delay(30, TestContext.Current.CancellationToken);
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == t0), Arg.Any<bool>());
        Assert.Equal(2, container.UpNextCount);
        Assert.False(container.IsPlayingUpNext);

        // 2. RepeatOne + 手动 Next：弹出 u1 播放
        _player.ClearReceivedCalls();
        await container.NextTrackCommand.ExecuteAsync(null);
        Assert.True(container.IsPlayingUpNext);
        Assert.Equal(u1.FilePath, container.ActiveUpNextTrack?.FilePath);
        Assert.Single(container.UpNextTracks);
        Assert.Equal(0, p1.CurrentIndex);

        // 3. RepeatOne + 播插队曲时自动播完：重播 u1，不消耗 u2
        _player.ClearReceivedCalls();
        _player.TrackEnded += Raise.Event<Action>();
        await Task.Delay(30, TestContext.Current.CancellationToken);
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == u1.FilePath), Arg.Any<bool>());
        Assert.Single(container.UpNextTracks);
        Assert.Equal(u1.FilePath, container.ActiveUpNextTrack?.FilePath);

        // 4. RepeatOff + Shuffle=true + 自动播完：严格按顺序弹出 u2，不打乱
        container.RepeatMode = RepeatMode.Off;
        container.ShuffleEnabled = true;
        _player.ClearReceivedCalls();
        _player.TrackEnded += Raise.Event<Action>();
        await Task.Delay(30, TestContext.Current.CancellationToken);
        Assert.Equal(u2.FilePath, container.ActiveUpNextTrack?.FilePath);
        Assert.Empty(container.UpNextTracks);
        Assert.Equal(0, p1.CurrentIndex);

        // 5. UpNext 耗尽后自动播完：清插队态，回落原歌单下一首 t1
        _player.ClearReceivedCalls();
        _player.TrackEnded += Raise.Event<Action>();
        await Task.Delay(30, TestContext.Current.CancellationToken);
        Assert.False(container.IsPlayingUpNext);
        Assert.Equal(1, p1.CurrentIndex);
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == t1), Arg.Any<bool>());

        // 6. RepeatOff 在最后一首 t1 时：若有新 UpNext，TrackEnded 仍消费 UpNext，播完后自然停止
        container.ShuffleEnabled = false;
        var u3 = MakeTrack(CreateDummyFile("u3.flac"));
        container.EnqueueLast(new[] { u3 });
        _player.ClearReceivedCalls();
        _player.TrackEnded += Raise.Event<Action>();
        await Task.Delay(30, TestContext.Current.CancellationToken);
        Assert.Equal(u3.FilePath, container.ActiveUpNextTrack?.FilePath);

        _player.ClearReceivedCalls();
        _player.TrackEnded += Raise.Event<Action>();
        await Task.Delay(30, TestContext.Current.CancellationToken);
        Assert.False(container.IsPlayingUpNext);
        Assert.Null(container.ActiveUpNextTrack);
        await _player.DidNotReceive().LoadAsync(Arg.Any<Track>(), Arg.Any<bool>());
    }

    [Fact]
    public async Task PrevTrack_WhilePlayingUpNext_ReturnsToPlaylistAnchor_OrReplaysWhenNoAnchor()
    {
        var container = CreateContainer();
        var t0 = CreateDummyFile("t0.flac");
        var t1 = CreateDummyFile("t1.flac");
        var p1 = HydrateSinglePlaylist(container, "p1", "歌单A", t0, t1);
        await p1.PlayTrackAtCommand.ExecuteAsync(1);

        var u1 = MakeTrack(CreateDummyFile("u1.flac"));
        container.EnqueueNext(new[] { u1 });
        await container.PlayUpNextAtCommand.ExecuteAsync(0);
        Assert.True(container.IsPlayingUpNext);

        // 有锚点：Prev 返回锚点 t1
        _player.ClearReceivedCalls();
        await container.PrevTrackCommand.ExecuteAsync(null);
        Assert.False(container.IsPlayingUpNext);
        Assert.Equal(1, p1.CurrentIndex);
        Assert.True(p1.IsCurrentTrackHighlighted);
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == t1), Arg.Any<bool>());

        // 无锚点（锚点被删成 -1）：Prev 重播当前插队曲
        var u2 = MakeTrack(CreateDummyFile("u2.flac"));
        container.EnqueueNext(new[] { u2 });
        await container.PlayUpNextAtCommand.ExecuteAsync(0);
        p1.ClearQueueCommand.Execute(null);
        Assert.Equal(-1, p1.CurrentIndex);
        Assert.True(container.IsPlayingUpNext);

        _player.ClearReceivedCalls();
        await container.PrevTrackCommand.ExecuteAsync(null);
        Assert.True(container.IsPlayingUpNext);
        Assert.Equal(u2.FilePath, container.ActiveUpNextTrack?.FilePath);
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == u2.FilePath), Arg.Any<bool>());
    }

    [Fact]
    public async Task CanNextTrack_And_CanPreviousTrack_FollowUnifiedContract()
    {
        var container = CreateContainer();
        var emptyDefault = HydrateSinglePlaylist(container, "p1", "默认歌单");
        Assert.False(container.CanNextTrack);
        Assert.False(container.CanPreviousTrack);

        // 空闲 + 空默认歌单 + UpNext 非空 -> CanNextTrack = true
        var u1 = MakeTrack(CreateDummyFile("u1.flac"));
        container.EnqueueLast(new[] { u1 });
        Assert.True(container.CanNextTrack);
        Assert.True(emptyDefault.NextTrackCommand.CanExecute(null));
        Assert.False(container.CanPreviousTrack);

        // 执行 Next 弹出并播 u1；播完后无锚点且无 UpNext -> CanNextTrack = false, CanPreviousTrack = true
        await container.NextTrackCommand.ExecuteAsync(null);
        Assert.True(container.IsPlayingUpNext);
        Assert.False(container.CanNextTrack);
        Assert.True(container.CanPreviousTrack);
        Assert.False(emptyDefault.NextTrackCommand.CanExecute(null));
        Assert.True(emptyDefault.PrevTrackCommand.CanExecute(null));

        // 播插队曲期间锚点为 -1 但原歌单 Queue 非空 -> CanNextTrack = true 并顺接 Queue[0]
        var t0 = MakeTrack(CreateDummyFile("t0.flac"));
        emptyDefault.Queue.Add(t0);
        Assert.Equal(-1, emptyDefault.CurrentIndex);
        Assert.True(container.CanNextTrack);
        await container.NextTrackCommand.ExecuteAsync(null);
        Assert.False(container.IsPlayingUpNext);
        Assert.Equal(0, emptyDefault.CurrentIndex);
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == t0.FilePath), Arg.Any<bool>());
    }

    [Fact]
    public async Task DualTokenIsolation_EditingOtherPlaylistOrAnchor_DoesNotCancelInFlightUpNext_WhileNewPlayPreemptsOld()
    {
        var container = CreateContainer();
        var a0 = CreateDummyFile("a0.flac");
        var a1 = CreateDummyFile("a1.flac");
        var b0 = CreateDummyFile("b0.flac");
        var b1 = CreateDummyFile("b1.flac");
        var u1Path = CreateDummyFile("u1.flac");

        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("p1", "歌单A", new[] { a0, a1 }, 0, false, RepeatMode.Off),
                new Playlist("p2", "歌单B", new[] { b0, b1 }, -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "p1",
        });
        var p1 = container.Playlists[0];
        var p2 = container.Playlists[1];
        await p1.PlayTrackAtCommand.ExecuteAsync(0);

        // 1. PlayUpNextAt 卡在 ReadAsync 期间，编辑非活跃歌单 B 与删除活跃歌单 A 的锚点行都不打断 u1
        var u1ReadTcs = new TaskCompletionSource<Track>(TaskCreationOptions.RunContinuationsAsynchronously);
        _metadataReader.ReadAsync(u1Path).Returns(u1ReadTcs.Task);
        container.EnqueueNext(new[] { MakeTrack(u1Path) });
        _player.ClearReceivedCalls();

        var upNextTask = container.PlayUpNextAtCommand.ExecuteAsync(0);
        p2.MoveTracksCommand.Execute(new MoveTracksArgs(new[] { 1 }, 0));
        p2.RemoveTrackCommand.Execute(0);
        p1.RemoveTrackCommand.Execute(0); // 删除锚点行 a0 -> CurrentIndex 退为 -1，不卸载播放器

        Assert.Equal(-1, p1.CurrentIndex);
        _player.DidNotReceive().Unload();

        u1ReadTcs.SetResult(MakeTrack(u1Path, "U1 Full"));
        await upNextTask;

        Assert.True(container.IsPlayingUpNext);
        Assert.Equal("U1 Full", container.ActiveUpNextTrack?.Title);
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == u1Path), Arg.Any<bool>());
        _player.Received(1).Play();

        // 2. 在途 PlayTrackAtAsync 期间发起 PlayUpNextAtCommand -> 旧 PlayTrackAtAsync 醒来后必须被全局 epoch 丢弃
        var a1ReadTcs = new TaskCompletionSource<Track>(TaskCreationOptions.RunContinuationsAsynchronously);
        _metadataReader.ReadAsync(a1).Returns(a1ReadTcs.Task);
        var u2Path = CreateDummyFile("u2.flac");
        _metadataReader.ReadAsync(u2Path).Returns(Task.FromResult(MakeTrack(u2Path)));
        container.EnqueueNext(new[] { MakeTrack(u2Path) });

        _player.ClearReceivedCalls();
        var oldPlaylistTask = p1.PlayTrackAtCommand.ExecuteAsync(0); // a1 现位于 index 0
        await container.PlayUpNextAtCommand.ExecuteAsync(0); // 抢占播 u2
        a1ReadTcs.SetResult(MakeTrack(a1));
        await oldPlaylistTask;

        Assert.Equal(u2Path, container.ActiveUpNextTrack?.FilePath);
        await _player.DidNotReceive().LoadAsync(Arg.Is<Track>(t => t.FilePath == a1), Arg.Any<bool>());
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == u2Path), Arg.Any<bool>());
    }

    [Fact]
    public async Task RemovePlaylist_BothLastAndNonLast_StopsPlayerAndClearsActiveUpNext_KeepingUpNextQueue()
    {
        // 场景 A：多个歌单，删当前活跃歌单
        var container = CreateContainer();
        var u1 = MakeTrack(CreateDummyFile("u1.flac"));
        var u2 = MakeTrack(CreateDummyFile("u2.flac"));
        var u3 = MakeTrack(CreateDummyFile("u3.flac"));
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("p1", "P1", new[] { CreateDummyFile("a.flac") }, 0, false, RepeatMode.Off),
                new Playlist("p2", "P2", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "p1",
        });
        container.EnqueueLast(new[] { u1, u2, u3 });
        await container.PlayUpNextAtCommand.ExecuteAsync(0); // 正在播 u1，UpNext 剩 [u2, u3]

        _player.ClearReceivedCalls();
        container.RemovePlaylistCommand.Execute(container.Playlists[0]);

        _player.Received(1).Stop();
        _player.Received(1).Unload();
        Assert.Equal(string.Empty, container.CurrentPlaylistId);
        Assert.Null(container.CurrentPlaylist);
        Assert.False(container.IsPlayingUpNext);
        Assert.Equal(new[] { u2.FilePath, u3.FilePath }, container.UpNextTracks.Select(t => t.FilePath));

        // 孤立态双击播放 u2，并在 TrackEnded 后自动推进 u3
        _player.ClearReceivedCalls();
        await container.PlayUpNextAtCommand.ExecuteAsync(0);
        Assert.Equal(u2.FilePath, container.ActiveUpNextTrack?.FilePath);

        _player.TrackEnded += Raise.Event<Action>();
        await Task.Delay(30, TestContext.Current.CancellationToken);
        Assert.Equal(u3.FilePath, container.ActiveUpNextTrack?.FilePath);
        Assert.Empty(container.UpNextTracks);

        // 场景 B：仅剩 1 个歌单，删活跃歌单 -> 同样停播并清 ActiveUpNext，但保留重建默认歌单契约 + 保留 UpNext
        var single = CreateContainer();
        HydrateSinglePlaylist(single, "only", "唯一歌单", CreateDummyFile("x.flac"));
        single.EnqueueLast(new[] { u1, u2 });
        await single.PlayUpNextAtCommand.ExecuteAsync(0);

        _player.ClearReceivedCalls();
        single.RemovePlaylistCommand.Execute(single.Playlists[0]);

        _player.Received(1).Stop();
        _player.Received(1).Unload();
        Assert.False(single.IsPlayingUpNext);
        Assert.Single(single.Playlists);
        Assert.Equal("默认歌单", single.Playlists[0].Name);
        Assert.Equal(single.Playlists[0].Id, single.CurrentPlaylistId);
        Assert.Equal(new[] { u2.FilePath }, single.UpNextTracks.Select(t => t.FilePath));
    }

    [Fact]
    public async Task PlayUpNext_ConsecutiveFailures_StopsAtThreeAndFallsBackToPlaylist()
    {
        var container = CreateContainer();
        var t0 = CreateDummyFile("t0.flac");
        var t1 = CreateDummyFile("t1.flac");
        var bad1 = CreateDummyFile("bad1.flac");
        var bad2 = CreateDummyFile("bad2.flac");
        var bad3 = CreateDummyFile("bad3.flac");
        var good4 = CreateDummyFile("good4.flac");

        var p1 = HydrateSinglePlaylist(container, "p1", "歌单A", t0, t1);
        await p1.PlayTrackAtCommand.ExecuteAsync(0);

        _player.LoadAsync(Arg.Is<Track>(t => Path.GetFileName(t.FilePath).StartsWith("bad")), Arg.Any<bool>())
            .Returns(Task.FromException(new InvalidOperationException("corrupt")));

        // 连续 3 首损坏插队曲 -> 在第 3 次失败后停止，不触及第 4 首
        container.EnqueueLast(new[] { MakeTrack(bad1), MakeTrack(bad2), MakeTrack(bad3), MakeTrack(good4) });
        _player.ClearReceivedCalls();
        await container.PlayUpNextAtCommand.ExecuteAsync(0);

        _player.Received(1).Stop();
        Assert.False(container.IsPlayingUpNext);
        await _player.DidNotReceive().LoadAsync(Arg.Is<Track>(t => t.FilePath == good4), Arg.Any<bool>());

        // 仅 1 首损坏插队曲且 UpNext 耗尽 -> 自动回落播放原歌单下一首 t1
        container.ClearUpNextCommand.Execute(null);
        container.EnqueueNext(new[] { MakeTrack(bad1) });
        _player.ClearReceivedCalls();
        await container.PlayUpNextAtCommand.ExecuteAsync(0);

        Assert.False(container.IsPlayingUpNext);
        Assert.Equal(1, p1.CurrentIndex);
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == t1), Arg.Any<bool>());
    }

    [Fact]
    public async Task Hydrate_BuildSnapshot_And_HydrateUpNextMetadata_RoundTripAndFilterMissing()
    {
        var container = CreateContainer();
        var u1 = CreateDummyFile("u1.flac");
        var u2 = CreateDummyFile("u2.flac");
        var active = CreateDummyFile("active.flac");
        var missing = Path.Combine(_tempDir, "missing.flac");

        _metadataReader.ReadAsync(u2)
            .Returns(Task.FromResult(MakeTrack(u2, "Reader Title", "Reader Artist")));

        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("p1", "普通歌单", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = string.Empty,
            UpNextItems = new[] { u1, missing, u2 },
            ActiveUpNextPath = active,
        });

        // 孤立插队态保留 CurrentPlaylistId == ""，过滤缺失文件
        Assert.Equal(string.Empty, container.CurrentPlaylistId);
        Assert.Equal(active, container.PendingActiveUpNextPath);
        Assert.Equal(new[] { u1, u2 }, container.UpNextTracks.Select(t => t.FilePath));
        Assert.False(container.IsCurrentPlaylistEditableInDrawer);
        Assert.Equal(string.Empty, container.CurrentPlaylistDisplayName);

        // 缓存优先回填 u1，元数据读取器兜底 u2
        var cacheDict = new Dictionary<string, LibraryCacheEntry>(StringComparer.OrdinalIgnoreCase)
        {
            [u1] = new LibraryCacheEntry(u1, "Cached U1", "Cached Artist", "Cached Album",
                null, 2026, TimeSpan.FromMinutes(4), 96000, 1),
        };
        container.HydrateUpNextMetadata(cacheDict);
        Assert.Equal("Cached U1", container.UpNextTracks[0].Title);
        Assert.Equal("Reader Title", container.UpNextTracks[1].Title);

        // RestoreActiveUpNextTrack + BuildSnapshot 往返
        var activeTrack = MakeTrack(active, "Active UpNext");
        container.RestoreActiveUpNextTrack(activeTrack);
        var snap = container.BuildSnapshot();
        Assert.Equal(new[] { u1, u2 }, snap.UpNextItems);
        Assert.Equal(active, snap.ActiveUpNextPath);

        // IsCurrentPlaylistEditableInDrawer 仅对 LibraryPlayback 为 true
        container.CurrentPlaylistId = "p1";
        Assert.False(container.IsCurrentPlaylistEditableInDrawer);
        Assert.Equal("普通歌单", container.CurrentPlaylistDisplayName);

        await container.PlayLibraryTracksAsync(new[] { MakeTrack(u1) }, 0, "专辑X");
        Assert.True(container.IsCurrentPlaylistEditableInDrawer);
        Assert.Equal("专辑X", container.CurrentPlaylistDisplayName);
        Assert.False(container.IsPlayingUpNext);
    }
}
