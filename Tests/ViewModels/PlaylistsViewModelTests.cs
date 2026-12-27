using System;
using System.IO;
using System.Threading.Tasks;
using NSubstitute;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;
using DPlayer.ViewModels;
using Xunit;

namespace DPlayer.Tests.ViewModels;

/// <summary>
/// PlaylistsViewModel 单元测试。
/// 覆盖：HandleDoubleClickPlay、RemovePlaylist 边界、StateChanged 节流。
/// </summary>
public class PlaylistsViewModelTests
{
    private readonly IPlaybackService _player = Substitute.For<IPlaybackService>();
    private readonly IFileDialogService _fileDialog = Substitute.For<IFileDialogService>();
    private readonly ITrackMetadataReader _metadataReader = Substitute.For<ITrackMetadataReader>();
    private readonly ILibraryScannerService _scanner = Substitute.For<ILibraryScannerService>();
    private readonly ILibraryCache _cache = Substitute.For<ILibraryCache>();
    private readonly IPlaylistFileService _playlistFiles = Substitute.For<IPlaylistFileService>();
    private readonly ILibraryRootScanner _rootScanner = Substitute.For<ILibraryRootScanner>();

    private PlaylistViewModel CreatePlaylistVm(string? id = null, string name = "Test")
    {
        id ??= Guid.NewGuid().ToString();
        var seed = new Playlist(
            Id: id,
            Name: name,
            Items: Array.Empty<string>(),
            CurrentIndex: -1,
            ShuffleEnabled: false,
            RepeatMode: RepeatMode.Off);

        _metadataReader.CreateFallback(Arg.Any<string>())
            .Returns(ci => new Track(ci.ArgAt<string>(0), ci.ArgAt<string>(0), null, null, null, null, null, null, TimeSpan.Zero, null));

        return new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles);
    }

    private PlaylistsViewModel CreateContainerVm()
        => CreateContainerVmWithMocks();

    /// <summary>Phase 18 导入用例专用：走公共 ctor，scanner / playlistFiles 可 mock。</summary>
    private PlaylistsViewModel CreateContainerVmWithMocks()
    {
        return new PlaylistsViewModel(
            seed => CreatePlaylistVm(seed.Id, seed.Name),
            _player, _fileDialog, _scanner, _cache, _metadataReader, _playlistFiles,
            _rootScanner);
    }

    private PlaylistsViewModel CreateContainerVmPreservingSeeds()
        => new(
            seed => new PlaylistViewModel(
                seed, _player, _fileDialog, _metadataReader, _playlistFiles),
            _player,
            _fileDialog,
            _scanner,
            _cache,
            _metadataReader,
            _playlistFiles,
            _rootScanner);

    private static PlaylistImportResult ImportResult(
        string name, string[] accepted, int missing = 0, int unsupported = 0)
        => new(name, accepted, accepted.Length + missing + unsupported, missing, unsupported);

    private static Track FallbackTrack(string path) =>
        new(path, System.IO.Path.GetFileName(path), null, null, null, null, null, null, TimeSpan.Zero, null);

    private static Track TrackWith(string path) =>
        new(path, System.IO.Path.GetFileName(path), null, null, null, null, null, null, TimeSpan.Zero, null);

    // —— Hydrate / BuildSnapshot ——

    [Fact]
    public void Hydrate_CreatesPlaylistsFromSnapshot()
    {
        var container = CreateContainerVm();
        var snapshot = new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        };

        container.Hydrate(snapshot);

        Assert.Equal(2, container.Playlists.Count);
        Assert.Equal("A", container.Playlists[0].Name);
        Assert.Equal("B", container.Playlists[1].Name);
    }

    [Fact]
    public void Hydrate_SetsCurrentPlaylistId()
    {
        var container = CreateContainerVm();
        var snapshot = new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id2"
        };

        container.Hydrate(snapshot);

        Assert.Equal("id2", container.CurrentPlaylistId);
    }

    [Fact]
    public void Hydrate_SetsViewedPlaylist_AlignedToCurrent()
    {
        var container = CreateContainerVm();
        var snapshot = new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id2"
        };

        container.Hydrate(snapshot);

        Assert.Equal("id2", container.ViewedPlaylist?.Id);
    }

    [Fact]
    public void BuildSnapshot_PreservesCurrentPlaylistId()
    {
        var container = CreateContainerVm();
        var snapshot = new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        };
        container.Hydrate(snapshot);

        var result = container.BuildSnapshot();

        Assert.Equal("id1", result.CurrentPlaylistId);
    }

    // —— AddPlaylist ——

    [Fact]
    public void AddPlaylist_AddsToCollection()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[] { new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off) },
            CurrentPlaylistId = "id1"
        });

        container.AddPlaylistCommand.Execute("New Playlist");

        Assert.Equal(2, container.Playlists.Count);
        Assert.Equal("New Playlist", container.Playlists[1].Name);
    }

    [Fact]
    public void AddPlaylist_DefaultsToNewPlaylist_WhenNameEmpty()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[] { new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off) },
            CurrentPlaylistId = "id1"
        });

        container.AddPlaylistCommand.Execute("");

        Assert.Equal("新歌单", container.Playlists[1].Name);
    }

    // —— Phase 26: 库 → 歌单追加 / 新建并加入 ——

    [Fact]
    public void AppendTracks_NormalPlaylist_AppendsInOrder()
    {
        var container = CreateContainerVmPreservingSeeds();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });
        var target = container.Playlists[0];
        var tracks = new[] { FallbackTrack("a.mp3"), FallbackTrack("b.mp3") };

        var appended = container.AppendTracks(target, tracks);

        Assert.True(appended);
        Assert.Equal(new[] { "a.mp3", "b.mp3" },
            target.Queue.Select(t => t.FilePath));
    }

    [Fact]
    public void AppendTracks_FolderBoundPlaylist_IsRejected()
    {
        var container = CreateContainerVmPreservingSeeds();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "Folder", Array.Empty<string>(), -1, false,
                    RepeatMode.Off, @"C:\music"),
            },
            CurrentPlaylistId = "id1"
        });
        var target = container.Playlists[0];

        var appended = container.AppendTracks(target, new[] { FallbackTrack("a.mp3") });

        Assert.False(appended);
        Assert.Empty(target.Queue);
    }

    [Fact]
    public void AppendTracks_TargetNotInContainer_IsRejected()
    {
        var container = CreateContainerVm();
        var orphan = CreatePlaylistVm("orphan", "Orphan");

        var appended = container.AppendTracks(orphan, new[] { FallbackTrack("a.mp3") });

        Assert.False(appended);
        Assert.Empty(orphan.Queue);
    }

    [Fact]
    public void AppendTracks_EmptyList_IsRejected()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });

        Assert.False(container.AppendTracks(
            container.Playlists[0], Array.Empty<Track>()));
    }

    [Fact]
    public void AppendTracks_DuplicatePaths_AreKeptAndPlaybackUntouched()
    {
        var container = CreateContainerVmWithMocks();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });
        var target = container.Playlists[0];
        var viewed = container.ViewedPlaylist;
        var current = container.CurrentPlaylistId;
        var track = FallbackTrack("a.mp3");

        Assert.True(container.AppendTracks(target, new[] { track, track }));

        Assert.Equal(2, target.Queue.Count);
        Assert.Equal(-1, target.CurrentIndex);
        Assert.Same(viewed, container.ViewedPlaylist);
        Assert.Equal(current, container.CurrentPlaylistId);
        _player.DidNotReceive().Play();
        _player.DidNotReceive().Stop();
        _player.DidNotReceive().Unload();
    }

    [Fact]
    public void AppendTracks_RaisesStateChanged_AndSnapshotKeepsPaths()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });
        var raised = 0;
        container.StateChanged += (_, _) => raised++;

        container.AppendTracks(container.Playlists[0],
            new[] { FallbackTrack("a.mp3"), FallbackTrack("b.mp3") });

        Assert.True(raised > 0);
        var snapshot = container.BuildSnapshot();
        Assert.Equal(new[] { "a.mp3", "b.mp3" },
            snapshot.Playlists[0].Items);
    }

    [Fact]
    public void CreatePlaylistWithTracks_AddsPlaylistAndTracks_WithoutSelecting()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });
        var viewed = container.ViewedPlaylist;
        var current = container.CurrentPlaylistId;

        var created = container.CreatePlaylistWithTracks(
            "From Library", new[] { FallbackTrack("a.mp3") });

        Assert.NotNull(created);
        Assert.Equal("From Library", created!.Name);
        Assert.Equal(new[] { "a.mp3" }, created.Queue.Select(t => t.FilePath));
        Assert.Equal(2, container.Playlists.Count);
        Assert.Same(viewed, container.ViewedPlaylist);
        Assert.Equal(current, container.CurrentPlaylistId);
    }

    [Fact]
    public void CreatePlaylistWithTracks_BlankName_UsesDefault()
    {
        var container = CreateContainerVm();

        var created = container.CreatePlaylistWithTracks(
            "   ", new[] { FallbackTrack("a.mp3") });

        Assert.NotNull(created);
        Assert.Equal("新歌单", created!.Name);
    }

    [Fact]
    public void CreatePlaylistWithTracks_EmptyTracks_ReturnsNullAndAddsNothing()
    {
        var container = CreateContainerVm();
        var before = container.Playlists.Count;

        var created = container.CreatePlaylistWithTracks("X", Array.Empty<Track>());

        Assert.Null(created);
        Assert.Equal(before, container.Playlists.Count);
    }

    // —— RemovePlaylist ——

    [Fact]
    public void RemovePlaylist_RemovesFromCollection()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });

        container.RemovePlaylistCommand.Execute(container.Playlists[1]);

        Assert.Single(container.Playlists);
        Assert.Equal("A", container.Playlists[0].Name);
    }

    [Fact]
    public void RemovePlaylist_LastPlaylist_AutoRecreatesDefault()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[] { new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off) },
            CurrentPlaylistId = "id1"
        });

        container.RemovePlaylistCommand.Execute(container.Playlists[0]);

        Assert.Single(container.Playlists);
        Assert.Equal("默认歌单", container.Playlists[0].Name);
    }

    [Fact]
    public void RemovePlaylist_RemovedCurrent_FallsBackToAdjacent()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id3", "C", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id2"
        });

        container.RemovePlaylistCommand.Execute(container.Playlists[1]); // 删 B

        // 删的是当前播放歌单 → 停止播放并清空指针
        Assert.Equal("", container.CurrentPlaylistId);
    }

    // —— RemovePlaylists / MovePlaylists（侧栏多选批量删除与多选重排） ——

    [Fact]
    public void RemovePlaylists_BatchRemovesTargetsAtomically_AndRaisesStateChangedOnce()
    {
        var container = CreateContainerVmWithMocks();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id3", "C", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id4", "D", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id5", "E", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });
        container.ViewedPlaylist = container.Playlists[2]; // 正在查看 C

        var targets = new[] { container.Playlists[1], container.Playlists[2], container.Playlists[1], container.Playlists[4] };
        var stateChangedCount = 0;
        container.StateChanged += (_, _) => stateChangedCount++;

        container.RemovePlaylistsCommand.Execute(targets);

        Assert.Equal(new[] { "A", "D" }, container.Playlists.Select(p => p.Name));
        Assert.Equal("D", container.ViewedPlaylist?.Name);
        Assert.Equal("id1", container.CurrentPlaylistId);
        Assert.Equal(1, stateChangedCount);
        _player.DidNotReceive().Stop();
        _player.DidNotReceive().Unload();
    }

    [Fact]
    public void RemovePlaylists_WhenActiveIncluded_StopsPlaybackOnceAndClearsCurrentPlaylistId()
    {
        var container = CreateContainerVmWithMocks();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id3", "C", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id2"
        });
        container.ViewedPlaylist = container.Playlists[0]; // 查看 A，删除活跃 B 与 C

        var stateChangedCount = 0;
        container.StateChanged += (_, _) => stateChangedCount++;

        container.RemovePlaylistsCommand.Execute(new[] { container.Playlists[1], container.Playlists[2] });

        Assert.Equal(new[] { "A" }, container.Playlists.Select(p => p.Name));
        Assert.Equal("A", container.ViewedPlaylist?.Name);
        Assert.Equal("", container.CurrentPlaylistId);
        Assert.Equal(1, stateChangedCount);
        _player.Received(1).Unload();
    }

    [Fact]
    public void RemovePlaylists_WhenAllRemoved_RecreatesSingleDefaultPlaylistAndRaisesStateChangedOnce()
    {
        var container = CreateContainerVmWithMocks();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id3", "C", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id2"
        });
        var stateChangedCount = 0;
        container.StateChanged += (_, _) => stateChangedCount++;

        container.RemovePlaylistsCommand.Execute(container.Playlists.ToArray());

        var rebuilt = Assert.Single(container.Playlists);
        Assert.Equal("默认歌单", rebuilt.Name);
        Assert.Same(rebuilt, container.ViewedPlaylist);
        Assert.Equal(rebuilt.Id, container.CurrentPlaylistId);
        Assert.Equal(1, stateChangedCount);
    }

    [Fact]
    public void RemovePlaylists_EmptyOrForeignOnly_IsNoOp()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[] { new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off) },
            CurrentPlaylistId = "id1"
        });
        var orphan = CreatePlaylistVm("orphan", "Orphan");
        var stateChangedCount = 0;
        container.StateChanged += (_, _) => stateChangedCount++;

        container.RemovePlaylistsCommand.Execute(Array.Empty<PlaylistViewModel>());
        container.RemovePlaylistsCommand.Execute(new[] { orphan });

        Assert.Equal(new[] { "A" }, container.Playlists.Select(p => p.Name));
        Assert.Equal(0, stateChangedCount);
    }

    [Fact]
    public void MovePlaylists_MovesMultipleSelectedPlaylistsTogether_AndIgnoresNoOp()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id3", "C", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id4", "D", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id5", "E", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });
        var stateChangedCount = 0;
        container.StateChanged += (_, _) => stateChangedCount++;

        // 把 B(1)、D(3) 一起拖到末尾(5) → A, C, E, B, D
        container.MovePlaylistsCommand.Execute((new[] { 3, 1 }, 5));
        Assert.Equal(new[] { "A", "C", "E", "B", "D" }, container.Playlists.Select(p => p.Name));
        Assert.Equal(1, stateChangedCount);

        // 把 E(2)、D(4) 一起拖到开头(0) → E, D, A, C, B
        container.MovePlaylistsCommand.Execute((new[] { 2, 4 }, 0));
        Assert.Equal(new[] { "E", "D", "A", "C", "B" }, container.Playlists.Select(p => p.Name));
        Assert.Equal(2, stateChangedCount);

        // 原位落点（把 [0, 1] 拖到 0 / 1 / 2）均应为空操作，不额外触发 StateChanged
        container.MovePlaylistsCommand.Execute((new[] { 0, 1 }, 0));
        container.MovePlaylistsCommand.Execute((new[] { 0, 1 }, 1));
        container.MovePlaylistsCommand.Execute((new[] { 0, 1 }, 2));
        Assert.Equal(new[] { "E", "D", "A", "C", "B" }, container.Playlists.Select(p => p.Name));
        Assert.Equal(2, stateChangedCount);
    }

    // —— RenamePlaylist ——

    [Fact]
    public void RenamePlaylist_ChangesName()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[] { new Playlist("id1", "Old Name", Array.Empty<string>(), -1, false, RepeatMode.Off) },
            CurrentPlaylistId = "id1"
        });

        container.RenamePlaylistCommand.Execute((container.Playlists[0], "New Name"));

        Assert.Equal("New Name", container.Playlists[0].Name);
    }

    [Fact]
    public void RenamePlaylist_SameName_IsNoOp()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[] { new Playlist("id1", "Name", Array.Empty<string>(), -1, false, RepeatMode.Off) },
            CurrentPlaylistId = "id1"
        });
        var stateChangedCount = 0;
        container.StateChanged += (_, _) => stateChangedCount++;

        container.RenamePlaylistCommand.Execute((container.Playlists[0], "Name"));

        Assert.Equal(0, stateChangedCount);
    }

    // —— HandleDoubleClickPlay ——
    // Phase 20: 这条是**两个壳共用**的双击入口（WPF: Views/Controls/PlaylistView.xaml.cs；
    // WinUI: MainWindow.TrackList_DoubleTapped），所以它的语义必须由测试钉住，
    // 而不是让每个壳各自拼一半（那正是两壳漂移的来源）。

    [Fact]
    public async Task HandleDoubleClickPlay_SamePlaylist_DoesNotChangeCurrentPlaylistId()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[] { new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off) },
            CurrentPlaylistId = "id1"
        });
        // 加一个 Track 让 PlayTrackAt 不越界
        container.Playlists[0].Queue.Add(new Track("a.mp3", "T", null, null, null, null, null, null, TimeSpan.Zero, null));
        _metadataReader.ReadAsync("a.mp3").Returns(Task.FromResult(new Track("a.mp3", "T", null, null, null, null, null, null, TimeSpan.Zero, null)));

        await container.HandleDoubleClickPlay(container.Playlists[0], 0);

        Assert.Equal("id1", container.CurrentPlaylistId);
        // 有效索引必须真的派出一次播放（load + play），否则"双击出声"这条什么都没测到
        await _player.Received(1).LoadAsync(Arg.Any<Track>());
        _player.Received(1).Play();
        Assert.Equal(0, container.Playlists[0].CurrentIndex);
    }

    [Fact]
    public async Task HandleDoubleClickPlay_DifferentPlaylist_SwitchesCurrentPlaylistId()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });
        container.Playlists[1].Queue.Add(new Track("b.mp3", "T", null, null, null, null, null, null, TimeSpan.Zero, null));
        _metadataReader.ReadAsync("b.mp3").Returns(Task.FromResult(new Track("b.mp3", "T", null, null, null, null, null, null, TimeSpan.Zero, null)));

        await container.HandleDoubleClickPlay(container.Playlists[1], 0);

        Assert.Equal("id2", container.CurrentPlaylistId);
        _player.Received(1).Play();
    }

    /// <summary>
    /// 判别式测试：越界索引必须"什么都不做"。
    /// 只断言 DidNotReceive().Play() 不够 —— PlayTrackAtAsync 自己也有越界分支，
    /// 守卫被删掉时同样不会 Play，那条断言没有鉴别力。删掉 HandleDoubleClickPlay 的范围守卫后，
    /// 调用会落进 PlayTrackAt → PlayTrackAtAsync(99)，其越界分支执行 _player.Stop()
    /// 并把 CurrentIndex 打回 -1 —— 这里钉的就是这两个痕迹。
    /// 判别力实测：把本事实的调用临时换成"守卫已删"的等价调用
    /// <c>target.PlayTrackAtCommand.ExecuteAsync(99)</c> → 该事实变红
    /// （"DidNotReceive(s) Stop() / Actually received 1 matching call: Stop()"），随后已还原。
    /// </summary>
    [Fact]
    public async Task HandleDoubleClickPlay_OutOfRangeIndex_TouchesNothing()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[] { new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off) },
            CurrentPlaylistId = "id1"
        });
        var target = container.Playlists[0];
        target.Queue.Add(new Track("a.mp3", "T", null, null, null, null, null, null, TimeSpan.Zero, null));
        target.CurrentIndex = 0;   // 留一个可见痕迹：落进越界分支会被打回 -1

        await container.HandleDoubleClickPlay(target, 99);

        _player.DidNotReceive().Play();
        _player.DidNotReceive().Stop();
        await _player.DidNotReceive().LoadAsync(Arg.Any<Track>());
        Assert.Equal(0, target.CurrentIndex);
    }

    // —— IsActivePlaylist ——

    [Fact]
    public void IsActivePlaylist_SetOnHydrate()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });

        Assert.True(container.Playlists[0].IsActivePlaylist);
        Assert.False(container.Playlists[1].IsActivePlaylist);
    }

    [Fact]
    public void IsActivePlaylist_UpdatesOnCurrentPlaylistIdChange()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });

        container.CurrentPlaylistId = "id2";

        Assert.False(container.Playlists[0].IsActivePlaylist);
        Assert.True(container.Playlists[1].IsActivePlaylist);
    }

    // —— CurrentPlaylist（传输按钮的目标，不跟随查看项） ——

    [Fact]
    public void CurrentPlaylist_FollowsCurrentPlaylistId_NotViewedPlaylist()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });
        container.ViewedPlaylist = container.Playlists[1];

        Assert.Equal("id1", container.CurrentPlaylist?.Id);

        container.CurrentPlaylistId = "id2";

        Assert.Equal("id2", container.CurrentPlaylist?.Id);
    }

    /// <summary>WPF 的 Prev/Next Command 绑定在 CurrentPlaylist 上，指针变化必须发通知才会重新求值。</summary>
    [Fact]
    public void CurrentPlaylist_RaisesPropertyChanged_WhenCurrentPlaylistIdChanges()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });
        var changed = new List<string?>();
        container.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        container.CurrentPlaylistId = "id2";

        Assert.Contains(nameof(PlaylistsViewModel.CurrentPlaylist), changed);
    }

    // —— TrackEnded 归属守卫（Phase 22 冒烟发现的抢播竞态） ——

    /// <summary>
    /// RepeatOne 是最容易被非活跃歌单抢播的路径：它不需要计算下一首，直接重播自己的 CurrentIndex。
    /// 自然播完时只有当前播放歌单可以重播。
    /// </summary>
    [Fact]
    public async Task TrackEnded_RepeatOne_WhenPlaylistIsInactive_DoesNotReplay()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });
        container.RepeatMode = RepeatMode.One;
        var active = container.Playlists[0];
        var inactive = container.Playlists[1];
        active.Queue.Add(new Track("a.mp3", "A", null, null, null, null, null, null, TimeSpan.Zero, null));
        inactive.Queue.Add(new Track("b.mp3", "B", null, null, null, null, null, null, TimeSpan.Zero, null));
        active.CurrentIndex = 0;
        inactive.CurrentIndex = 0;
        _metadataReader.ReadAsync(Arg.Any<string>())
            .Returns(ci => new Track(ci.ArgAt<string>(0), "T", null, null, null, null, null, null, TimeSpan.Zero, null));

        _player.TrackEnded += Raise.Event<Action>();

        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == "a.mp3"));
        await _player.DidNotReceive().LoadAsync(Arg.Is<Track>(t => t.FilePath == "b.mp3"));
        _player.Received(1).Play();
        Assert.Equal(0, inactive.CurrentIndex);
    }

    /// <summary>
    /// 播放控制条绑定 ViewedPlaylist，用户可能在查看 B 时按上一首/下一首/首播。
    /// 真正开始播放的歌单必须同时成为 CurrentPlaylistId —— 否则 ▶ 标记停留在 A，
    /// 下一次 TrackEnded 会推进 A 而不是实际出声的 B。
    /// </summary>
    [Fact]
    public async Task PlayTrackAt_FromViewedNonPlayingPlaylist_ClaimsCurrentPlaylistId()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });
        var target = container.Playlists[1];
        container.ViewedPlaylist = target;
        target.Queue.Add(new Track("b.mp3", "B", null, null, null, null, null, null, TimeSpan.Zero, null));
        _metadataReader.ReadAsync("b.mp3")
            .Returns(Task.FromResult(new Track("b.mp3", "B", null, null, null, null, null, null, TimeSpan.Zero, null)));

        await target.PlayTrackAtCommand.ExecuteAsync(0);

        Assert.Equal("id2", container.CurrentPlaylistId);
        Assert.False(container.Playlists[0].IsActivePlaylist);
        Assert.True(target.IsActivePlaylist);
        _player.Received(1).Play();
    }

    // —— MovePlaylist ——

    [Fact]
    public void MovePlaylist_ReordersCollection()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id3", "C", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });

        container.MovePlaylistCommand.Execute((0, 2)); // A 移到 B 后面

        Assert.Equal("B", container.Playlists[0].Name);
        Assert.Equal("A", container.Playlists[1].Name);
        Assert.Equal("C", container.Playlists[2].Name);
    }

    [Fact]
    public void MovePlaylist_SamePosition_IsNoOp()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });
        var stateChangedCount = 0;
        container.StateChanged += (_, _) => stateChangedCount++;

        container.MovePlaylistCommand.Execute((0, 0)); // 原位

        Assert.Equal(0, stateChangedCount);
    }

    [Fact]
    public void MovePlaylist_AdjacentPosition_IsNoOp()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });

        container.MovePlaylistCommand.Execute((0, 1)); // A 移到 B 前面 = 原位

        Assert.Equal("A", container.Playlists[0].Name);
        Assert.Equal("B", container.Playlists[1].Name);
    }

    [Fact]
    public void MovePlaylist_UpdatesViewedPlaylist()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });
        container.ViewedPlaylist = container.Playlists[0]; // 选中 A

        container.MovePlaylistCommand.Execute((0, 2)); // A 移到末尾

        Assert.Equal("id1", container.ViewedPlaylist?.Id); // 跟随对象身份
    }

    // —— StateChanged ——

    [Fact]
    public void StateChanged_FiredOnAddPlaylist()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[] { new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off) },
            CurrentPlaylistId = "id1"
        });
        var fired = false;
        container.StateChanged += (_, _) => fired = true;

        container.AddPlaylistCommand.Execute("New");

        Assert.True(fired);
    }

    [Fact]
    public void StateChanged_NotFiredOnIsActivePlaylistChange()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist("id2", "B", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1"
        });
        var stateChangedCount = 0;
        container.StateChanged += (_, _) => stateChangedCount++;

        // 切 CurrentPlaylistId 会触发 StateChanged（因为 CurrentPlaylistId 本身变了）
        // 但 IsActivePlaylist 的批量设置不应额外触发
        var countBefore = stateChangedCount;
        container.CurrentPlaylistId = "id2";

        // StateChanged 应只触发一次（CurrentPlaylistId 变化），而不是三次（id + 两个 IsActivePlaylist）
        Assert.Equal(countBefore + 1, stateChangedCount);
    }

    // —— Phase 18: 播放列表文件导入（容器级 = 新建歌单） ——

    [Fact]
    public async Task ImportPlaylistFileAsync_CreatesNewPlaylistAndViewIt()
    {
        _fileDialog.OpenFilesAsync(Arg.Any<string>(), Arg.Any<bool>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(new[] { @"D:\lists\rock.m3u8" }));
        _playlistFiles.ImportAsync(@"D:\lists\rock.m3u8")
            .Returns(ImportResult("rock", new[] { @"D:\m\a.mp3", @"D:\m\b.flac" }));
        _scanner.ReadMetadataBatchAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(new[] { FallbackTrack(@"D:\m\a.mp3"), FallbackTrack(@"D:\m\b.flac") });
        var container = CreateContainerVmWithMocks();
        int stateChanged = 0;
        container.StateChanged += (_, _) => stateChanged++;

        var report = await container.ImportPlaylistFileAsync();

        Assert.NotNull(report);
        Assert.True(report!.CreatedNewPlaylist);
        Assert.Equal(2, report.Imported);
        Assert.Equal("rock", report.PlaylistName);
        Assert.Single(container.Playlists);
        Assert.Equal("rock", container.Playlists[0].Name);
        Assert.Same(container.Playlists[0], container.ViewedPlaylist);
        Assert.Null(container.Playlists[0].SourceFolder);      // 普通歌单，不走 library cache
        Assert.Equal(2, container.Playlists[0].Queue.Count);
        Assert.True(stateChanged > 0);                          // 触发 debounce 存盘
    }

    [Fact]
    public async Task ImportPlaylistFileAsync_AllEntriesSkipped_DoesNotCreatePlaylist()
    {
        _fileDialog.OpenFilesAsync(Arg.Any<string>(), Arg.Any<bool>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(new[] { @"D:\lists\old.pls" }));
        _playlistFiles.ImportAsync(@"D:\lists\old.pls")
            .Returns(ImportResult("old", Array.Empty<string>(), missing: 3, unsupported: 2));
        var container = CreateContainerVmWithMocks();

        var report = await container.ImportPlaylistFileAsync();

        Assert.Equal(0, report!.Imported);
        Assert.Null(report.PlaylistName);
        Assert.False(report.CreatedNewPlaylist);
        Assert.Empty(container.Playlists);
    }

    [Fact]
    public async Task ImportPlaylistFileAsync_NoTracksFromMetadataBatch_DoesNotCreatePlaylist()
    {
        _fileDialog.OpenFilesAsync(Arg.Any<string>(), Arg.Any<bool>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(new[] { @"D:\lists\x.m3u" }));
        _playlistFiles.ImportAsync(@"D:\lists\x.m3u").Returns(ImportResult("x", new[] { @"D:\m\a.mp3" }));
        _scanner.ReadMetadataBatchAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<Track>());
        var container = CreateContainerVmWithMocks();

        var report = await container.ImportPlaylistFileAsync();

        Assert.Equal(0, report!.Imported);
        Assert.Empty(container.Playlists);
    }

    [Fact]
    public async Task ImportPlaylistFileAsync_UserCancels_ReturnsNull()
    {
        _fileDialog.OpenFilesAsync(Arg.Any<string>(), Arg.Any<bool>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()));
        var container = CreateContainerVmWithMocks();

        var report = await container.ImportPlaylistFileAsync();

        Assert.Null(report);
        await _playlistFiles.DidNotReceive().ImportAsync(Arg.Any<string>());
        Assert.Empty(container.Playlists);
    }

    [Fact]
    public async Task ImportPlaylistFileAsync_PresetPath_SkipsFileDialog()
    {
        _playlistFiles.ImportAsync(@"D:\drop\y.m3u8").Returns(ImportResult("y", new[] { @"D:\m\a.mp3" }));
        _scanner.ReadMetadataBatchAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(new[] { FallbackTrack(@"D:\m\a.mp3") });
        var container = CreateContainerVmWithMocks();

        var report = await container.ImportPlaylistFileAsync(@"D:\drop\y.m3u8");

        Assert.Equal(1, report!.Imported);
        Assert.Equal("y", container.Playlists[0].Name);
        await _fileDialog.DidNotReceive().OpenFilesAsync(Arg.Any<string>(), Arg.Any<bool>());
    }

    // —— Phase 25: 文件夹歌单成员差分 ——

    [Fact]
    public async Task RefreshPlaylist_UsesQueueMembership_NotCachedDiffMembership()
    {
        var rootScanner = Substitute.For<ILibraryRootScanner>();
        var vm = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles),
            _player, _fileDialog, _scanner, _cache, _metadataReader, _playlistFiles, rootScanner);
        var bound = new PlaylistViewModel(
            new Playlist("bound", "Bound", Array.Empty<string>(), -1, false,
                RepeatMode.Off, SourceFolder: @"C:\Library"),
            _player, _fileDialog, _metadataReader, _playlistFiles);
        var entry = new LibraryCacheEntry(@"C:\Library\new.flac", "New", "A", "B",
            null, null, TimeSpan.FromMinutes(3), 44100, 1);
        rootScanner.ScanAsync(Arg.Any<string>(), Arg.Any<LibraryScanLease>())
            .Returns(Task.FromResult(new LibraryRootSnapshot(@"C:\Library", new[] { entry },
                false, false, Array.Empty<string>(), Array.Empty<string>())));

        await vm.RefreshPlaylistCommand.ExecuteAsync(bound);

        Assert.Equal(entry.FilePath, Assert.Single(bound.Queue).FilePath);
        await vm.CleanupAsync();
        bound.Cleanup();
    }

    [Fact]
    public async Task RefreshPlaylist_RemovesMissing_UpdatesMetadataAndPreservesIndexAndArt()
    {
        var rootScanner = Substitute.For<ILibraryRootScanner>();
        var container = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles),
            _player, _fileDialog, _scanner, _cache, _metadataReader, _playlistFiles, rootScanner);
        var bound = new PlaylistViewModel(
            new Playlist("bound", "Bound", Array.Empty<string>(), 1, false,
                RepeatMode.Off, SourceFolder: @"C:\Library"),
            _player, _fileDialog, _metadataReader, _playlistFiles);
        var art = new byte[] { 1, 2, 3 };
        var keep = new Track(@"C:\Library\keep.flac", "Old", "A", "B", null, null, 44100,
            art, TimeSpan.FromMinutes(2), 1);
        var keepEntry = new LibraryCacheEntry(@"C:\Library\keep.flac", "New", "A", "B",
            null, null, TimeSpan.FromMinutes(2), 44100, 1);
        var addedEntry = new LibraryCacheEntry(@"C:\Library\added.flac", "Added", "A", "B",
            null, null, TimeSpan.FromMinutes(3), 44100, 2);
        bound.Queue.Clear();
        bound.Queue.Add(TrackWith(@"C:\Library\gone.flac"));
        bound.Queue.Add(keep);
        bound.CurrentIndex = 1;
        rootScanner.ScanAsync(Arg.Any<string>(), Arg.Any<LibraryScanLease>())
            .Returns(Task.FromResult(new LibraryRootSnapshot(@"C:\Library",
                new[] { addedEntry, keepEntry }, false, false,
                Array.Empty<string>(), Array.Empty<string>())));

        await container.RefreshPlaylistCommand.ExecuteAsync(bound);

        Assert.Equal(2, bound.Queue.Count);
        Assert.Equal(keep.FilePath, bound.Queue[0].FilePath);
        Assert.Equal("New", bound.Queue[0].Title);
        Assert.Same(art, bound.Queue[0].AlbumArt);
        Assert.Equal(addedEntry.FilePath, bound.Queue[1].FilePath);
        Assert.Equal(0, bound.CurrentIndex);
        _player.DidNotReceive().Play();
        _player.DidNotReceive().Stop();
        _scanner.DidNotReceive().ComputeDiff(
            Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyList<LibraryCacheEntry>>());
        await _cache.DidNotReceive().LoadAsync(Arg.Any<string>());
        await _cache.DidNotReceive().SaveAsync(Arg.Any<string>(),
            Arg.Any<IReadOnlyList<LibraryCacheEntry>>());
        await container.CleanupAsync();
        bound.Cleanup();
    }

    [Fact]
    public async Task RefreshPlaylist_PreservesDiscNumber_WithoutSpuriousReplaceOrStateChanged()
    {
        var tempDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), $"dplayer-disc-refresh-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(tempDir);
        try
        {
            var keepPath = System.IO.Path.Combine(tempDir, "disc2-01.flac");
            var addedPath = System.IO.Path.Combine(tempDir, "disc3-01.flac");
            System.IO.File.WriteAllBytes(keepPath, Array.Empty<byte>());
            System.IO.File.WriteAllBytes(addedPath, Array.Empty<byte>());

            var rootScanner = Substitute.For<ILibraryRootScanner>();
            _metadataReader.CreateFallback(Arg.Any<string>())
                .Returns(ci => new Track(ci.ArgAt<string>(0), ci.ArgAt<string>(0),
                    null, null, null, null, null, null, TimeSpan.Zero, null));
            var container = new PlaylistsViewModel(
                seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles),
                _player, _fileDialog, _scanner, _cache, _metadataReader, _playlistFiles, rootScanner);
            var keepEntry = new LibraryCacheEntry(keepPath, "D2T1", "A", "Album",
                null, 2024, TimeSpan.FromMinutes(3), 44100, 1, DiscNumber: 2);
            var addedEntry = new LibraryCacheEntry(addedPath, "D3T1", "A", "Album",
                null, 2024, TimeSpan.FromMinutes(4), 44100, 1, DiscNumber: 3);

            _cache.LoadAsync(Arg.Any<string>())
                .Returns(Task.FromResult<IReadOnlyList<LibraryCacheEntry>>(new[] { keepEntry }));

            container.Hydrate(new QueueState
            {
                Playlists = new[]
                {
                    new Playlist("bound", "Bound", new[] { keepPath }, 0, false,
                        RepeatMode.Off, SourceFolder: tempDir),
                },
                CurrentPlaylistId = "bound",
            });

            var bound = Assert.Single(container.Playlists);
            var initialTrack = Assert.Single(bound.Queue);
            Assert.Equal(2, initialTrack.DiscNumber);

            var collectionChanges = 0;
            bound.Queue.CollectionChanged += (_, _) => collectionChanges++;

            rootScanner.ScanAsync(Arg.Any<string>(), Arg.Any<LibraryScanLease>())
                .Returns(Task.FromResult(new LibraryRootSnapshot(tempDir,
                    new[] { keepEntry }, false, false,
                    Array.Empty<string>(), Array.Empty<string>())));

            await container.RefreshPlaylistCommand.ExecuteAsync(bound);

            Assert.Same(initialTrack, Assert.Single(bound.Queue));
            Assert.Equal(2, bound.Queue[0].DiscNumber);
            Assert.Equal(0, collectionChanges);

            rootScanner.ScanAsync(Arg.Any<string>(), Arg.Any<LibraryScanLease>())
                .Returns(Task.FromResult(new LibraryRootSnapshot(tempDir,
                    new[] { keepEntry, addedEntry }, false, false,
                    Array.Empty<string>(), Array.Empty<string>())));

            await container.RefreshPlaylistCommand.ExecuteAsync(bound);

            Assert.Equal(2, bound.Queue.Count);
            Assert.Equal(3, bound.Queue[1].DiscNumber);
            await container.CleanupAsync();
        }
        finally
        {
            try { System.IO.Directory.Delete(tempDir, recursive: true); }
            catch { /* best effort */ }
        }
    }

    [Fact]
    public async Task RefreshPlaylist_UnavailableRoot_KeepsQueueAndMarksError()
    {
        var rootScanner = Substitute.For<ILibraryRootScanner>();
        var container = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles),
            _player, _fileDialog, _scanner, _cache, _metadataReader, _playlistFiles, rootScanner);
        var bound = new PlaylistViewModel(
            new Playlist("bound", "Bound", Array.Empty<string>(), 0, false,
                RepeatMode.Off, SourceFolder: @"C:\Library"),
            _player, _fileDialog, _metadataReader, _playlistFiles);
        var track = TrackWith(@"C:\Library\keep.flac");
        bound.Queue.Add(track);
        rootScanner.ScanAsync(Arg.Any<string>(), Arg.Any<LibraryScanLease>())
            .Returns(Task.FromResult(new LibraryRootSnapshot(@"C:\Library",
                Array.Empty<LibraryCacheEntry>(), true, false,
                Array.Empty<string>(), Array.Empty<string>())));

        await container.RefreshPlaylistCommand.ExecuteAsync(bound);

        Assert.Same(track, Assert.Single(bound.Queue));
        Assert.True(bound.HasScanError);
        Assert.False(bound.IsScanning);
        await container.CleanupAsync();
        bound.Cleanup();
    }

    [Fact]
    public async Task CleanupAsync_ReturnsSameTask_AndSkipsLateSnapshot()
    {
        var rootScanner = Substitute.For<ILibraryRootScanner>();
        var container = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles),
            _player, _fileDialog, _scanner, _cache, _metadataReader, _playlistFiles, rootScanner);
        var bound = new PlaylistViewModel(
            new Playlist("bound", "Bound", Array.Empty<string>(), 0, false,
                RepeatMode.Off, SourceFolder: @"C:\Library"),
            _player, _fileDialog, _metadataReader, _playlistFiles);
        var track = TrackWith(@"C:\Library\keep.flac");
        bound.Queue.Add(track);
        var scan = new TaskCompletionSource<LibraryRootSnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        rootScanner.ScanAsync(Arg.Any<string>(), Arg.Any<LibraryScanLease>())
            .Returns(scan.Task);

        var refresh = container.RefreshPlaylistCommand.ExecuteAsync(bound);
        var first = container.CleanupAsync();
        var second = container.CleanupAsync();

        Assert.Same(first, second);
        scan.TrySetResult(new LibraryRootSnapshot(@"C:\Library",
            new[] { new LibraryCacheEntry(@"C:\Library\late.flac", "Late", "A", "B",
                null, null, TimeSpan.FromMinutes(3), 44100, 1) },
            false, false, Array.Empty<string>(), Array.Empty<string>()));
        await first.WaitAsync(TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Same(track, Assert.Single(bound.Queue));
        await refresh.WaitAsync(TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        bound.Cleanup();
    }

    [Fact]
    public async Task ImportFolderAsync_UsesRootScanner_AndAllowsEmptyRoot()
    {
        var root = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), $"dplayer-import-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(root);
        try
        {
            _fileDialog.OpenFolderAsync().Returns(Task.FromResult<string?>(root));
            _rootScanner.ScanAsync(Arg.Any<string>(), Arg.Any<LibraryScanLease>())
                .Returns(Task.FromResult(new LibraryRootSnapshot(root,
                    Array.Empty<LibraryCacheEntry>(), false, false,
                    Array.Empty<string>(), Array.Empty<string>())));
            var container = new PlaylistsViewModel(
                seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles),
                _player, _fileDialog, _scanner, _cache, _metadataReader, _playlistFiles,
                _rootScanner);

            await container.ImportFolderCommand.ExecuteAsync(null);

            var playlist = Assert.Single(container.Playlists);
            Assert.Empty(playlist.Queue);
            Assert.Equal(root, playlist.SourceFolder);
            await _rootScanner.Received(1).ScanAsync(
                Arg.Any<string>(), Arg.Any<LibraryScanLease>());
            await _cache.DidNotReceive().SaveAsync(Arg.Any<string>(),
                Arg.Any<IReadOnlyList<LibraryCacheEntry>>());
            await container.CleanupAsync();
        }
        finally
        {
            System.IO.Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ImportFolderAsync_UnavailableRoot_DoesNotCreatePlaylist()
    {
        var root = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), $"dplayer-import-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(root);
        try
        {
            _fileDialog.OpenFolderAsync().Returns(Task.FromResult<string?>(root));
            _rootScanner.ScanAsync(Arg.Any<string>(), Arg.Any<LibraryScanLease>())
                .Returns(Task.FromResult(new LibraryRootSnapshot(root,
                    Array.Empty<LibraryCacheEntry>(), true, false,
                    Array.Empty<string>(), Array.Empty<string>())));
            var container = new PlaylistsViewModel(
                seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles),
                _player, _fileDialog, _scanner, _cache, _metadataReader, _playlistFiles,
                _rootScanner);

            await container.ImportFolderCommand.ExecuteAsync(null);

            Assert.Empty(container.Playlists);
            await _cache.DidNotReceive().SaveAsync(Arg.Any<string>(),
                Arg.Any<IReadOnlyList<LibraryCacheEntry>>());
            await container.CleanupAsync();
        }
        finally
        {
            System.IO.Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task FolderPlaylistRefresh_SeesMembershipAfterSharedRootCacheUpdate()
    {
        var root = Path.Combine(Path.GetTempPath(),
            $"dplayer-shared-root-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(Path.GetTempPath(),
            $"dplayer-shared-data-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var file1 = Path.Combine(root, "a.mp3");
        var file2 = Path.Combine(root, "b.flac");
        File.WriteAllBytes(file1, Array.Empty<byte>());
        File.WriteAllBytes(file2, Array.Empty<byte>());
        try
        {
            var metadata = Substitute.For<ITrackMetadataReader>();
            metadata.ReadAsync(Arg.Any<string>()).Returns(ci => Task.FromResult(
                new Track(ci.ArgAt<string>(0), Path.GetFileName(ci.ArgAt<string>(0)),
                    "Artist", "Album", null, null, 44100, null,
                    TimeSpan.FromMinutes(3), 1)));
            var scanner = new LibraryScannerService(metadata);
            var cache = new JsonLibraryCache(new DPlayerDataPaths(dataRoot, string.Empty));
            var rootScanner = new LibraryRootScanner(scanner, cache, metadata);
            using (var lease = new LibraryScanLease(CancellationToken.None))
                await rootScanner.ScanAsync(root, lease);

            var playlists = new PlaylistsViewModel(
                seed => new PlaylistViewModel(
                    seed, _player, _fileDialog, metadata, _playlistFiles),
                _player, _fileDialog, scanner, cache, metadata, _playlistFiles,
                rootScanner);
            var bound = new PlaylistViewModel(
                new Playlist("bound", "Bound", Array.Empty<string>(), -1, false,
                    RepeatMode.Off, SourceFolder: root),
                _player, _fileDialog, metadata, _playlistFiles);

            await playlists.RefreshPlaylistCommand.ExecuteAsync(bound);

            Assert.Equal(2, bound.Queue.Count);
            Assert.Contains(bound.Queue, track => track.FilePath == file1);
            Assert.Contains(bound.Queue, track => track.FilePath == file2);
            await playlists.CleanupAsync();
            bound.Cleanup();
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch { }
            try { Directory.Delete(dataRoot, recursive: true); }
            catch { }
        }
    }

    // —— Phase 24: 库播放队列 ——

    [Fact]
    public async Task PlayLibraryTracksAsync_CreatesHiddenQueue_AndSetsCurrent()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1",
        });
        var viewed = container.ViewedPlaylist;
        _metadataReader.ReadAsync(Arg.Any<string>())
            .Returns(ci => Task.FromResult(TrackWith(ci.ArgAt<string>(0))));

        var tracks = new[] { TrackWith("lib1.mp3"), TrackWith("lib2.mp3") };
        await container.PlayLibraryTracksAsync(tracks, 1, "Album X");

        Assert.Single(container.Playlists); // 库队列不在可见歌单集合里
        Assert.NotNull(container.LibraryPlayback);
        Assert.Equal(PlaylistsViewModel.LibraryPlaybackId, container.LibraryPlayback!.Id);
        Assert.Equal("Album X", container.LibraryPlayback.Name);
        Assert.Same(container.LibraryPlayback, container.CurrentPlaylist);
        Assert.Equal(PlaylistsViewModel.LibraryPlaybackId, container.CurrentPlaylistId);
        Assert.True(container.LibraryPlayback.IsActivePlaylist);
        Assert.True(container.IsLibraryPlaybackActive);
        Assert.Same(viewed, container.ViewedPlaylist);
        await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == "lib2.mp3"));
        _player.Received(1).Play();
    }

    [Fact]
    public void Hydrate_RestoresLibraryPlayback_WithoutReadingTags()
    {
        var temp = System.IO.Path.GetTempFileName();
        try
        {
            // 工厂必须保留 seed.Items：否则两个队列都是空的，Hydrate 的元数据循环无事可做，
            // DidNotReceive 就无法发现"库队列也去读标签"这类回归。
            // 同时必须注入测试的 _metadataReader 替身，否则真实读调用不可观测。
            _metadataReader.CreateFallback(Arg.Any<string>())
                .Returns(ci => TrackWith(ci.ArgAt<string>(0)));
            var container = new PlaylistsViewModel(
                seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles),
                _player, _fileDialog, _scanner, _cache, _metadataReader, _playlistFiles,
                _rootScanner);

            // 可见歌单为空队列：它的普通元数据加载本来就读不到东西。
            // 库队列含 1 个真实存在的临时文件：元数据循环若有会被调用，必然读到这里。
            var libraryPlayback = new Playlist(
                PlaylistsViewModel.LibraryPlaybackId, "音乐库播放",
                new[] { temp }, 0, false, RepeatMode.Off);

            container.Hydrate(new QueueState
            {
                Playlists = new[]
                {
                    new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
                },
                CurrentPlaylistId = libraryPlayback.Id,
                LibraryPlayback = libraryPlayback,
            });

            Assert.NotNull(container.LibraryPlayback);
            // 队列真的有 1 项 —— 证明元数据循环"有东西可迭代"，本测试才有判别力。
            var restored = Assert.Single(container.LibraryPlayback!.Queue);
            Assert.Equal(temp, restored.FilePath);
            Assert.Equal(libraryPlayback.Id, container.CurrentPlaylistId);
            Assert.Same(container.LibraryPlayback, container.CurrentPlaylist);
            Assert.Equal("id1", container.ViewedPlaylist?.Id);
            Assert.DoesNotContain(container.LibraryPlayback!, container.Playlists);
            _metadataReader.DidNotReceive().ReadAsync(Arg.Any<string>());
        }
        finally
        {
            System.IO.File.Delete(temp);
        }
    }

    [Fact]
    public void BuildSnapshot_IncludesLibraryPlayback()
    {
        var container = CreateContainerVm();
        var libraryPlayback = new Playlist(
            PlaylistsViewModel.LibraryPlaybackId, "音乐库播放",
            Array.Empty<string>(), -1, false, RepeatMode.Off);
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1",
            LibraryPlayback = libraryPlayback,
        });

        var snapshot = container.BuildSnapshot();

        Assert.NotNull(snapshot.LibraryPlayback);
        Assert.Equal(PlaylistsViewModel.LibraryPlaybackId, snapshot.LibraryPlayback!.Id);
    }

    [Fact]
    public void FindPlaylistTrackByPath_FindsLibraryPlaybackTrack()
    {
        var container = CreateContainerVm();
        var libraryPlayback = new Playlist(
            PlaylistsViewModel.LibraryPlaybackId, "音乐库播放",
            Array.Empty<string>(), -1, false, RepeatMode.Off);
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1",
            LibraryPlayback = libraryPlayback,
        });
        container.LibraryPlayback!.Queue.Add(TrackWith("lib.mp3"));

        var found = container.FindPlaylistTrackByPath("lib.mp3");

        Assert.NotNull(found);
        Assert.Same(container.LibraryPlayback, found.Value.Playlist);
    }

    /// <summary>设计 §5.2：当前上下文优先，库会话续播不被含同一文件的可见歌单抢走。</summary>
    [Fact]
    public void FindPlaylistTrackByPath_PrefersLibraryPlayback_WhenLibraryQueueIsCurrent()
    {
        const string shared = "shared.mp3";
        var container = CreateContainerVm();
        var libraryPlayback = new Playlist(
            PlaylistsViewModel.LibraryPlaybackId, "音乐库播放",
            Array.Empty<string>(), -1, false, RepeatMode.Off);

        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = libraryPlayback.Id,
            LibraryPlayback = libraryPlayback,
        });

        // 两个队列都含同一路径，且当前上下文是库队列
        container.Playlists[0].Queue.Add(TrackWith(shared));
        container.LibraryPlayback!.Queue.Add(TrackWith(shared));
        Assert.Same(container.LibraryPlayback, container.CurrentPlaylist);

        var found = container.FindPlaylistTrackByPath(shared);

        Assert.NotNull(found);
        Assert.Same(container.LibraryPlayback, found.Value.Playlist);
    }

    [Fact]
    public void ApplyCachedMetadataToLibraryPlayback_ReplacesFallbackTracks()
    {
        var container = CreateContainerVm();
        var libraryPlayback = new Playlist(
            PlaylistsViewModel.LibraryPlaybackId, "音乐库播放",
            Array.Empty<string>(), -1, false, RepeatMode.Off);
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = "id1",
            LibraryPlayback = libraryPlayback,
        });
        container.LibraryPlayback!.Queue.Add(TrackWith("lib.mp3"));
        container.LibraryPlayback.CurrentIndex = 0;
        var entries = new Dictionary<string, LibraryCacheEntry>(StringComparer.OrdinalIgnoreCase)
        {
            ["lib.mp3"] = new("lib.mp3", "Real Title", "Artist", "Album", null,
                2020, TimeSpan.FromMinutes(3), 44100, 1),
        };

        container.ApplyCachedMetadataToLibraryPlayback(entries);

        var track = Assert.Single(container.LibraryPlayback.Queue);
        Assert.Equal("Real Title", track.Title);
        Assert.Equal("Artist", track.Artist);
        Assert.Equal(1, track.TrackNumber);
        Assert.Equal(0, container.LibraryPlayback.CurrentIndex);
    }

    [Fact]
    public void RemoveLastPlaylist_WhenLibraryPlaybackIsCurrent_KeepsLibraryPointer()
    {
        var container = CreateContainerVm();
        var libraryPlayback = new Playlist(
            PlaylistsViewModel.LibraryPlaybackId, "音乐库播放",
            Array.Empty<string>(), -1, false, RepeatMode.Off);
        container.Hydrate(new QueueState
        {
            Playlists = new[]
            {
                new Playlist("id1", "A", Array.Empty<string>(), -1, false, RepeatMode.Off),
            },
            CurrentPlaylistId = libraryPlayback.Id,
            LibraryPlayback = libraryPlayback,
        });

        container.RemovePlaylistCommand.Execute(container.Playlists[0]);

        Assert.Single(container.Playlists);
        Assert.Equal("默认歌单", container.Playlists[0].Name);
        Assert.Equal(PlaylistsViewModel.LibraryPlaybackId, container.CurrentPlaylistId);
        Assert.True(container.IsLibraryPlaybackActive);
        Assert.Equal("默认歌单", container.ViewedPlaylist?.Name);
    }
}
