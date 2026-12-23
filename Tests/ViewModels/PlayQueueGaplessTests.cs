using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;
using DPlayer.ViewModels;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class PlayQueueGaplessTests : IDisposable
{
    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), $"dplayer-qgapless-{Guid.NewGuid():N}");

    private readonly IPlaybackService _player = Substitute.For<IPlaybackService>();
    private readonly IFileDialogService _fileDialog = Substitute.For<IFileDialogService>();
    private readonly ITrackMetadataReader _metadataReader = Substitute.For<ITrackMetadataReader>();
    private readonly ILibraryScannerService _scanner = Substitute.For<ILibraryScannerService>();
    private readonly ILibraryCache _cache = Substitute.For<ILibraryCache>();
    private readonly IPlaylistFileService _playlistFiles = Substitute.For<IPlaylistFileService>();
    private readonly ILibraryRootScanner _rootScanner = Substitute.For<ILibraryRootScanner>();
    private readonly List<Track?> _setNextCalls = new();

    public PlayQueueGaplessTests()
    {
        Directory.CreateDirectory(_tempDir);
        _player.State.Returns(PlayState.Playing);
        _player.LoadAsync(Arg.Any<Track>(), Arg.Any<bool>()).Returns(Task.CompletedTask);
        _player.SetNextTrackAsync(Arg.Do<Track?>(t => _setNextCalls.Add(t)))
            .Returns(Task.CompletedTask);
        _metadataReader.CreateFallback(Arg.Any<string>())
            .Returns(ci => MakeTrack(ci.ArgAt<string>(0)));
        _metadataReader.ReadAsync(Arg.Any<string>())
            .Returns(ci => Task.FromResult(MakeTrack(ci.ArgAt<string>(0))));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch { /* best-effort cleanup */ }
    }

    private string CreateFile(string name)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllBytes(path, new byte[] { 0x01 });
        return path;
    }

    private static Track MakeTrack(string path, string? title = null) =>
        new(path, title ?? Path.GetFileNameWithoutExtension(path), "Artist", "Album",
            null, 2026, 44100, null, TimeSpan.FromMinutes(3), 1);

    private PlaylistsViewModel CreateContainer(out PlaylistViewModel p1, params string[] p1Paths)
    {
        var container = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles),
            _player, _fileDialog, _scanner, _cache, _metadataReader, _playlistFiles, _rootScanner);
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("p1", "歌单1", p1Paths, p1Paths.Length > 0 ? 0 : -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "p1",
        });
        p1 = container.Playlists[0];
        return container;
    }

    [Fact]
    public async Task EnqueueNext_ImmediatelyReplacesArmedGaplessTrack_AndTransitionConsumesUpNextWithoutMovingAnchor()
    {
        var a = CreateFile("a.flac");
        var b = CreateFile("b.flac");
        var u1Path = CreateFile("u1.flac");
        var container = CreateContainer(out var p1, a, b);

        await p1.PlayTrackAtCommand.ExecuteAsync(0);
        await p1.PendingGaplessPreloadTask;
        Assert.Equal(b, _setNextCalls.Last()?.FilePath);

        _setNextCalls.Clear();
        var u1 = MakeTrack(u1Path, "U1");
        container.EnqueueNext(new[] { u1 });
        await p1.PendingGaplessPreloadTask;

        Assert.Equal(u1Path, Assert.Single(_setNextCalls)?.FilePath);

        // 模拟无缝切到 u1：必须弹出 UpNext[0]，设 ActiveUpNextTrack，不动 CurrentIndex，并预装原歌单下一首 b
        _setNextCalls.Clear();
        _player.GaplessTransitioned += Raise.Event<Action<Track>>(u1);
        await p1.PendingGaplessPreloadTask;

        Assert.True(container.IsPlayingUpNext);
        Assert.Equal(u1Path, container.ActiveUpNextTrack?.FilePath);
        Assert.Empty(container.UpNextTracks);
        Assert.Equal(0, p1.CurrentIndex);
        Assert.Equal(b, Assert.Single(_setNextCalls)?.FilePath);
    }

    [Fact]
    public async Task Gapless_SamePathInUpNextAndPlaylistNext_StillConsumesUpNextWithoutAdvancingCurrentIndex()
    {
        var a = CreateFile("a.flac");
        var b = CreateFile("b.flac");
        var container = CreateContainer(out var p1, a, b);

        await p1.PlayTrackAtCommand.ExecuteAsync(0);
        await p1.PendingGaplessPreloadTask;
        Assert.Equal(b, _setNextCalls.Last()?.FilePath);

        // 把与原歌单下一首完全相同路径的 b 插队到 UpNext[0]
        _setNextCalls.Clear();
        var upNextB = MakeTrack(b, "UpNext B");
        container.EnqueueNext(new[] { upNextB });
        await p1.PendingGaplessPreloadTask;

        // 来源类型变了（原歌单 -> UpNext），必须重新预装而非被同路径去重误跳过
        Assert.Equal(b, Assert.Single(_setNextCalls)?.FilePath);

        // 触发无缝切歌：必须消费 UpNext[0] 且原歌单 CurrentIndex 保持 0
        _setNextCalls.Clear();
        _player.GaplessTransitioned += Raise.Event<Action<Track>>(upNextB);
        await p1.PendingGaplessPreloadTask;

        Assert.True(container.IsPlayingUpNext);
        Assert.Empty(container.UpNextTracks);
        Assert.Equal(0, p1.CurrentIndex);
        // 随后再次预装原歌单的 b（来源改为原歌单）
        Assert.Equal(b, Assert.Single(_setNextCalls)?.FilePath);
    }

    [Fact]
    public async Task Gapless_AfterUpNextExhausted_TransitionsBackToPlaylistNextTrackAndClearsActiveUpNext()
    {
        var a = CreateFile("a.flac");
        var b = CreateFile("b.flac");
        var c = CreateFile("c.flac");
        var u1Path = CreateFile("u1.flac");
        var container = CreateContainer(out var p1, a, b, c);

        await p1.PlayTrackAtCommand.ExecuteAsync(0);
        container.EnqueueNext(new[] { MakeTrack(u1Path) });
        await container.PlayUpNextAtCommand.ExecuteAsync(0);
        await p1.PendingGaplessPreloadTask;

        Assert.True(container.IsPlayingUpNext);
        Assert.Equal(b, _setNextCalls.Last()?.FilePath);

        // 无缝回落到原歌单 b
        _setNextCalls.Clear();
        _player.GaplessTransitioned += Raise.Event<Action<Track>>(MakeTrack(b));
        await p1.PendingGaplessPreloadTask;

        Assert.False(container.IsPlayingUpNext);
        Assert.Null(container.ActiveUpNextTrack);
        Assert.Equal(1, p1.CurrentIndex);
        Assert.True(p1.IsCurrentTrackHighlighted);
        Assert.Equal(c, Assert.Single(_setNextCalls)?.FilePath);
    }

    [Fact]
    public async Task Gapless_AfterAnchorRemovedDuringUpNext_PreloadsQueueIndexZero()
    {
        var a = CreateFile("a.flac");
        var b = CreateFile("b.flac");
        var u1Path = CreateFile("u1.flac");
        var container = CreateContainer(out var p1, a, b);

        await p1.PlayTrackAtCommand.ExecuteAsync(0);
        container.EnqueueNext(new[] { MakeTrack(u1Path) });
        await container.PlayUpNextAtCommand.ExecuteAsync(0);
        await p1.PendingGaplessPreloadTask;

        // 删掉原锚点 a -> CurrentIndex = -1，b 移到 Queue[0]
        _setNextCalls.Clear();
        p1.RemoveTrackCommand.Execute(0);
        await p1.PendingGaplessPreloadTask;

        Assert.Equal(-1, p1.CurrentIndex);
        Assert.True(container.IsPlayingUpNext);

        // 模拟 b 是接下来被预装或已就位的下一首：触发无缝过渡应回到 index 0
        _player.GaplessTransitioned += Raise.Event<Action<Track>>(MakeTrack(b));
        await p1.PendingGaplessPreloadTask;

        Assert.False(container.IsPlayingUpNext);
        Assert.Equal(0, p1.CurrentIndex);
        Assert.Equal(b, p1.Queue[p1.CurrentIndex].FilePath);
    }

    [Fact]
    public async Task Gapless_RepeatOneDuringActiveUpNext_PreloadsAndLoopsActiveUpNextWithoutConsumingQueue()
    {
        var a = CreateFile("a.flac");
        var b = CreateFile("b.flac");
        var u1Path = CreateFile("u1.flac");
        var u2Path = CreateFile("u2.flac");
        var container = CreateContainer(out var p1, a, b);

        await p1.PlayTrackAtCommand.ExecuteAsync(0);
        container.EnqueueLast(new[] { MakeTrack(u1Path), MakeTrack(u2Path) });
        await container.PlayUpNextAtCommand.ExecuteAsync(0);
        await p1.PendingGaplessPreloadTask;

        _setNextCalls.Clear();
        container.RepeatMode = RepeatMode.One;
        await p1.PendingGaplessPreloadTask;

        Assert.Equal(u1Path, Assert.Single(_setNextCalls)?.FilePath);

        // 无缝循环到 u1 自身：不消费 u2，不动 CurrentIndex，并重新预装 u1
        _setNextCalls.Clear();
        _player.GaplessTransitioned += Raise.Event<Action<Track>>(MakeTrack(u1Path, "U1 Reloaded"));
        await p1.PendingGaplessPreloadTask;

        Assert.True(container.IsPlayingUpNext);
        Assert.Equal("U1 Reloaded", container.ActiveUpNextTrack?.Title);
        Assert.Single(container.UpNextTracks);
        Assert.Equal(u2Path, container.UpNextTracks[0].FilePath);
        Assert.Equal(0, p1.CurrentIndex);
        Assert.Equal(u1Path, Assert.Single(_setNextCalls)?.FilePath);
    }

    [Fact]
    public async Task PlayLibraryTracks_WhilePlayingUpNext_DoesNotFireSpuriousGaplessPreloadBeforeNewTrack()
    {
        var a1 = MakeTrack(CreateFile("a1.flac"), "A1");
        var a2 = MakeTrack(CreateFile("a2.flac"), "A2");
        var b1 = MakeTrack(CreateFile("b1.flac"), "B1");
        var b2 = MakeTrack(CreateFile("b2.flac"), "B2");
        var u1 = MakeTrack(CreateFile("u1.flac"), "U1");

        var container = CreateContainer(out _, CreateFile("seed.flac"));
        await container.PlayLibraryTracksAsync(new[] { a1, a2 }, 0, "Album A");
        await container.LibraryPlayback!.PendingGaplessPreloadTask;

        container.EnqueueNext(new[] { u1 });
        await container.PlayUpNextAtCommand.ExecuteAsync(0);
        await container.LibraryPlayback.PendingGaplessPreloadTask;
        Assert.True(container.IsPlayingUpNext);

        var b1Gate = new TaskCompletionSource<Track>(TaskCreationOptions.RunContinuationsAsynchronously);
        _metadataReader.ReadAsync(b1.FilePath).Returns(b1Gate.Task);
        _setNextCalls.Clear();

        var switchTask = container.PlayLibraryTracksAsync(new[] { b1, b2 }, 0, "Album B");
        Assert.DoesNotContain(_setNextCalls, t => t?.FilePath == b2.FilePath);

        b1Gate.SetResult(b1);
        await switchTask;
        await container.LibraryPlayback.PendingGaplessPreloadTask;

        Assert.False(container.IsPlayingUpNext);
        Assert.Equal(b2.FilePath, _setNextCalls.Last()?.FilePath);
    }

    [Fact]
    public async Task PlayUpNext_BeforeReadAsyncCompletes_InvalidatesStaleGaplessTransitionFromOldPlaylist()
    {
        var a = CreateFile("a.flac");
        var b = CreateFile("b.flac");
        var u1Path = CreateFile("u1.flac");
        var container = CreateContainer(out var p1, a, b);

        await p1.PlayTrackAtCommand.ExecuteAsync(0);
        await p1.PendingGaplessPreloadTask;
        Assert.Equal(b, _setNextCalls.Last()?.FilePath);

        var u1Gate = new TaskCompletionSource<Track>(TaskCreationOptions.RunContinuationsAsynchronously);
        _metadataReader.ReadAsync(u1Path).Returns(u1Gate.Task);
        container.EnqueueNext(new[] { MakeTrack(u1Path) });

        var playUpNextTask = container.PlayUpNextAtCommand.ExecuteAsync(0);

        // 读标签挂起窗口内，旧歌单迟到的 GaplessTransitioned(b) 绝不能篡改 p1.CurrentIndex
        _player.GaplessTransitioned += Raise.Event<Action<Track>>(MakeTrack(b));
        Assert.Equal(0, p1.CurrentIndex);

        u1Gate.SetResult(MakeTrack(u1Path, "U1"));
        await playUpNextTask;
        Assert.Equal(0, p1.CurrentIndex);
        Assert.Equal(u1Path, container.ActiveUpNextTrack?.FilePath);
    }

    [Fact]
    public async Task IsolatedUpNext_WithoutCurrentPlaylist_PreloadsAndTransitionsGaplesslyBetweenUpNextTracks()
    {
        var u1Path = CreateFile("u1.flac");
        var u2Path = CreateFile("u2.flac");
        var u3Path = CreateFile("u3.flac");

        var container = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles),
            _player, _fileDialog, _scanner, _cache, _metadataReader, _playlistFiles, _rootScanner);

        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("p1", "P1", new[] { CreateFile("x.flac") }, 0, false, RepeatMode.Off),
                new Playlist("p2", "P2", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "p1",
        });

        container.EnqueueLast(new[] { MakeTrack(u1Path), MakeTrack(u2Path), MakeTrack(u3Path) });
        container.RemovePlaylistCommand.Execute(container.Playlists[0]); // 进入 CurrentPlaylist == null 孤立态
        Assert.Null(container.CurrentPlaylist);

        _setNextCalls.Clear();
        await container.PlayUpNextAtCommand.ExecuteAsync(0); // 播 u1，预装 u2
        await container.PendingIsolatedGaplessPreloadTask;

        Assert.Equal(u1Path, container.ActiveUpNextTrack?.FilePath);
        Assert.Equal(u2Path, _setNextCalls.Last()?.FilePath);

        // 无缝切到 u2 -> 自动弹出 u2 并预装 u3
        _setNextCalls.Clear();
        _player.GaplessTransitioned += Raise.Event<Action<Track>>(MakeTrack(u2Path, "U2"));
        await container.PendingIsolatedGaplessPreloadTask;

        Assert.Equal(u2Path, container.ActiveUpNextTrack?.FilePath);
        Assert.Single(container.UpNextTracks);
        Assert.Equal(u3Path, container.UpNextTracks[0].FilePath);
        Assert.Equal(u3Path, Assert.Single(_setNextCalls)?.FilePath);
    }

    [Fact]
    public async Task RemoveActivePlaylist_WhileGaplessPreloadInFlight_CancelsRemovedPlaylistPreloadBeforeIsolatedUpNext()
    {
        var a = CreateFile("a.flac");
        var b = CreateFile("b.flac");
        var u1Path = CreateFile("u1.flac");
        var u2Path = CreateFile("u2.flac");

        var container = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles),
            _player, _fileDialog, _scanner, _cache, _metadataReader, _playlistFiles, _rootScanner);
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("p1", "P1", new[] { a, b }, 0, false, RepeatMode.Off),
                new Playlist("p2", "P2", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "p1",
        });
        var p1 = container.Playlists[0];

        // p1 起播 a 后，预装下一首 b 卡在 ReadAsync
        var bPreloadGate = new TaskCompletionSource<Track>(TaskCreationOptions.RunContinuationsAsynchronously);
        _metadataReader.ReadAsync(b).Returns(bPreloadGate.Task);

        await p1.PlayTrackAtCommand.ExecuteAsync(0);
        var inFlightOldPreload = p1.PendingGaplessPreloadTask;
        Assert.False(inFlightOldPreload.IsCompleted);

        // 删除活跃歌单 p1，进入孤立插队态并播 u1（预装 u2）
        container.EnqueueLast(new[] { MakeTrack(u1Path), MakeTrack(u2Path) });
        container.RemovePlaylistCommand.Execute(p1);
        Assert.False(p1.IsActivePlaylist);

        _setNextCalls.Clear();
        await container.PlayUpNextAtCommand.ExecuteAsync(0);
        await container.PendingIsolatedGaplessPreloadTask;
        Assert.Equal(u2Path, _setNextCalls.Last()?.FilePath);

        // 放行已删除歌单 p1 的旧预读：醒来后必须静默放弃，不得覆写孤立插队预装 u2
        _setNextCalls.Clear();
        bPreloadGate.SetResult(MakeTrack(b, "Stale B"));
        await inFlightOldPreload;

        Assert.Empty(_setNextCalls);
    }
}
