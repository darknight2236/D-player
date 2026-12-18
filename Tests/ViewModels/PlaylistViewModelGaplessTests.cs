using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;
using DPlayer.ViewModels;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class PlaylistViewModelGaplessTests
{
    private readonly IPlaybackService _player = Substitute.For<IPlaybackService>();
    private readonly IFileDialogService _fileDialog = Substitute.For<IFileDialogService>();
    private readonly ITrackMetadataReader _metadataReader = Substitute.For<ITrackMetadataReader>();
    private readonly IPlaylistFileService _playlistFiles = Substitute.For<IPlaylistFileService>();
    private readonly ILibraryScannerService _scanner = Substitute.For<ILibraryScannerService>();
    private readonly ILibraryCache _cache = Substitute.For<ILibraryCache>();
    private readonly ILibraryRootScanner _rootScanner = Substitute.For<ILibraryRootScanner>();
    private readonly List<Track?> _setNextCalls = new();

    public PlaylistViewModelGaplessTests()
    {
        _metadataReader.CreateFallback(Arg.Any<string>())
            .Returns(ci => MakeTrack(ci.ArgAt<string>(0), ci.ArgAt<string>(0)));
        _metadataReader.ReadAsync(Arg.Any<string>())
            .Returns(ci => Task.FromResult(MakeTrack(ci.ArgAt<string>(0), ci.ArgAt<string>(0))));
        _player.SetNextTrackAsync(Arg.Any<Track?>())
            .Returns(ci =>
            {
                _setNextCalls.Add(ci.ArgAt<Track?>(0));
                return Task.CompletedTask;
            });
        _player.State.Returns(PlayState.Stopped);
        _player.When(p => p.Play()).Do(_ => _player.State.Returns(PlayState.Playing));
        _player.When(p => p.Pause()).Do(_ => _player.State.Returns(PlayState.Paused));
        _player.When(p => p.Stop()).Do(_ => _player.State.Returns(PlayState.Stopped));
        _player.When(p => p.Unload()).Do(_ => _player.State.Returns(PlayState.Stopped));
    }

    private static Track MakeTrack(string path, string title, byte[]? art = null, TimeSpan? duration = null) => new(
        FilePath: path,
        Title: title,
        Artist: "Artist",
        Album: "Album",
        Genre: null,
        Year: null,
        SampleRate: 48000,
        AlbumArt: art,
        Duration: duration ?? TimeSpan.FromSeconds(180),
        TrackNumber: null);

    private PlaylistsViewModel CreateContainer(out PlaylistViewModel primary, params PlaylistViewModel[] extra)
    {
        var all = new List<PlaylistViewModel>();
        primary = CreateVm("p1", "歌单 1");
        all.Add(primary);
        all.AddRange(extra);

        var container = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles),
            _player,
            _fileDialog,
            _scanner,
            _cache,
            _metadataReader,
            _playlistFiles,
            _rootScanner);

        var snapshot = new QueueState
        {
            Playlists = Array.Empty<Playlist>(),
            CurrentPlaylistId = string.Empty,
            ShuffleEnabled = false,
            RepeatMode = RepeatMode.Off
        };
        container.Hydrate(snapshot);

        foreach (var vm in all)
        {
            vm.Container = container;
            container.Playlists.Add(vm);
        }

        container.CurrentPlaylistId = primary.Id;
        container.ViewedPlaylist = primary;
        return container;
    }

    private PlaylistViewModel CreateVm(string id = "p1", string name = "Test")
    {
        var seed = new Playlist(
            Id: id,
            Name: name,
            Items: Array.Empty<string>(),
            CurrentIndex: -1,
            ShuffleEnabled: false,
            RepeatMode: RepeatMode.Off);
        return new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles);
    }

    [Fact]
    public async Task SequentialAndRepeatList_ArmsNextTrackOnPlay_AndChainsGaplessTransitionsWithPreloadedAlbumArt()
    {
        var artB = new byte[] { 1, 2, 3, 4 };
        var artC = new byte[] { 5, 6, 7, 8 };
        var artA = new byte[] { 9, 10, 11, 12 };

        var trackA = MakeTrack(@"C:\a.flac", "A");
        var trackB = MakeTrack(@"C:\b.flac", "B");
        var trackC = MakeTrack(@"C:\c.flac", "C");

        var fullA = trackA with { AlbumArt = artA };
        var fullB = trackB with { AlbumArt = artB };
        var fullC = trackC with { AlbumArt = artC };

        _metadataReader.ReadAsync(trackA.FilePath).Returns(Task.FromResult(fullA));
        _metadataReader.ReadAsync(trackB.FilePath).Returns(Task.FromResult(fullB));
        _metadataReader.ReadAsync(trackC.FilePath).Returns(Task.FromResult(fullC));

        var container = CreateContainer(out var vm);
        vm.Queue.Add(trackA);
        vm.Queue.Add(trackB);
        vm.Queue.Add(trackC);
        container.RepeatMode = RepeatMode.List;
        _setNextCalls.Clear();

        await vm.PlayTrackAtCommand.ExecuteAsync(0);
        await vm.PendingGaplessPreloadTask;

        // 入口撤销一次(null)，起播后预装带封面的 B
        Assert.Contains(_setNextCalls, t => t?.FilePath == trackB.FilePath && t.AlbumArt is { Length: 4 });
        var armedB = _setNextCalls.Last();
        Assert.NotNull(armedB);
        Assert.Equal(artB, armedB!.AlbumArt);

        // 模拟 A → B 无缝切入
        _setNextCalls.Clear();
        _player.GaplessTransitioned += Raise.Event<Action<Track>>(armedB with { Duration = TimeSpan.FromSeconds(200) });
        await vm.PendingGaplessPreloadTask;

        Assert.Equal(1, vm.CurrentIndex);
        Assert.Equal(artB, vm.Queue[1].AlbumArt);
        var armedC = Assert.Single(_setNextCalls);
        Assert.Equal(trackC.FilePath, armedC?.FilePath);
        Assert.Equal(artC, armedC?.AlbumArt);

        // 模拟 B → C 无缝切入，应因 RepeatMode.List 回环预装 A
        _setNextCalls.Clear();
        _player.GaplessTransitioned += Raise.Event<Action<Track>>(armedC!);
        await vm.PendingGaplessPreloadTask;

        Assert.Equal(2, vm.CurrentIndex);
        var armedA = Assert.Single(_setNextCalls);
        Assert.Equal(trackA.FilePath, armedA?.FilePath);
        Assert.Equal(artA, armedA?.AlbumArt);

        // 模拟 C → A 回环无缝切入
        _player.GaplessTransitioned += Raise.Event<Action<Track>>(armedA!);
        await vm.PendingGaplessPreloadTask;

        Assert.Equal(0, vm.CurrentIndex);
    }

    [Fact]
    public async Task RepeatOne_ArmsCurrentTrackAndLoopsGaplesslyWithoutChangingIndex()
    {
        var trackA = MakeTrack(@"C:\a.flac", "A");
        var trackB = MakeTrack(@"C:\b.flac", "B");
        var container = CreateContainer(out var vm);
        vm.Queue.Add(trackA);
        vm.Queue.Add(trackB);
        container.RepeatMode = RepeatMode.One;
        _setNextCalls.Clear();

        await vm.PlayTrackAtCommand.ExecuteAsync(0);
        await vm.PendingGaplessPreloadTask;

        Assert.Equal(trackA.FilePath, _setNextCalls.Last()?.FilePath);

        _setNextCalls.Clear();
        _player.GaplessTransitioned += Raise.Event<Action<Track>>(trackA);
        await vm.PendingGaplessPreloadTask;

        Assert.Equal(0, vm.CurrentIndex);
        var rearmed = Assert.Single(_setNextCalls);
        Assert.Equal(trackA.FilePath, rearmed?.FilePath);
    }

    [Fact]
    public async Task ShuffleMode_PreDrawsCandidateWithoutPollutingHistory_AndReEvaluatesOnShuffleOrRepeatToggle()
    {
        var otherPlaylist = CreateVm("p2", "其他歌单");
        var container = CreateContainer(out var vm, otherPlaylist);
        for (int i = 0; i < 4; i++)
            vm.Queue.Add(MakeTrack($@"C:\t{i}.flac", $"T{i}"));

        // 先顺序走到队尾索引 3（RepeatOff）：此时 _shuffleHistory = {0,1,2,3} 已全满，且队尾无下一曲
        await vm.PlayTrackAtCommand.ExecuteAsync(0);
        await vm.NextTrackCommand.ExecuteAsync(null);
        await vm.NextTrackCommand.ExecuteAsync(null);
        await vm.NextTrackCommand.ExecuteAsync(null);
        await vm.PendingGaplessPreloadTask;
        Assert.Equal(3, vm.CurrentIndex);

        // 切到查看其他歌单（模拟浏览非当前歌单/库视图），再切换 ToggleShuffle 与 CycleRepeat，
        // 正在出声的 CurrentPlaylist(vm) 必须同步清理历史并刷新预装
        container.ViewedPlaylist = otherPlaylist;

        // 开随机：若未同步清理 CurrentPlaylist 历史，_shuffleHistory 已满会导致无法抽签；
        // 清理后从 {0,1,2} 必然抽出一首非当前曲（0% 路径碰撞）
        _setNextCalls.Clear();
        container.ToggleShuffleCommand.Execute(null);
        await vm.PendingGaplessPreloadTask;

        Assert.True(container.ShuffleEnabled);
        var randomCandidate = Assert.Single(_setNextCalls);
        Assert.NotNull(randomCandidate);
        Assert.NotEqual(vm.Queue[3].FilePath, randomCandidate!.FilePath);

        // 关随机：索引 3 在顺序 + RepeatOff 下无下一曲，必然立刻清空为 null（0% 路径碰撞）
        _setNextCalls.Clear();
        container.ToggleShuffleCommand.Execute(null);
        await vm.PendingGaplessPreloadTask;

        Assert.False(container.ShuffleEnabled);
        Assert.Null(Assert.Single(_setNextCalls));

        // CycleRepeat: Off → List，在索引 3 下必然回环预装索引 0
        _setNextCalls.Clear();
        container.CycleRepeatCommand.Execute(null);
        await vm.PendingGaplessPreloadTask;

        Assert.Equal(RepeatMode.List, container.RepeatMode);
        Assert.Equal(vm.Queue[0].FilePath, Assert.Single(_setNextCalls)?.FilePath);

        // CycleRepeat: List → One，必然改挂当前曲索引 3
        _setNextCalls.Clear();
        container.CycleRepeatCommand.Execute(null);
        await vm.PendingGaplessPreloadTask;

        Assert.Equal(RepeatMode.One, container.RepeatMode);
        Assert.Equal(vm.Queue[3].FilePath, Assert.Single(_setNextCalls)?.FilePath);
    }

    [Fact]
    public async Task RemoveTrack_BeforeCurrent_KeepsArmedDecoderWithoutReload_AndAdvancesOnGaplessTransition()
    {
        var trackA = MakeTrack(@"C:\a.flac", "A");
        var trackB = MakeTrack(@"C:\b.flac", "B");
        var trackC = MakeTrack(@"C:\c.flac", "C");
        _ = CreateContainer(out var vm);
        vm.Queue.Add(trackA);
        vm.Queue.Add(trackB);
        vm.Queue.Add(trackC);

        await vm.PlayTrackAtCommand.ExecuteAsync(1);
        await vm.PendingGaplessPreloadTask;

        Assert.Equal(trackC.FilePath, _setNextCalls.Last()?.FilePath);
        _setNextCalls.Clear();

        // 删除当前曲 B 之前的 A：CurrentIndex 1→0，_playToken 递增，但下一曲仍是 C，不应重开解码器
        vm.RemoveTrackCommand.Execute(0);
        await vm.PendingGaplessPreloadTask;

        Assert.Equal(0, vm.CurrentIndex);
        Assert.Empty(_setNextCalls);

        // 随后 C 无缝切入：独立 _gaplessSessionToken 未受 _playToken 影响，正确推进至新索引 1
        _player.GaplessTransitioned += Raise.Event<Action<Track>>(trackC);
        await vm.PendingGaplessPreloadTask;

        Assert.Equal(1, vm.CurrentIndex);
    }

    [Fact]
    public async Task RemoveTrack_ArmedNextTrack_RebindsToSubsequentTrackOrClears()
    {
        var trackA = MakeTrack(@"C:\a.flac", "A");
        var trackB = MakeTrack(@"C:\b.flac", "B");
        var trackC = MakeTrack(@"C:\c.flac", "C");
        _ = CreateContainer(out var vm);
        vm.Queue.Add(trackA);
        vm.Queue.Add(trackB);
        vm.Queue.Add(trackC);

        await vm.PlayTrackAtCommand.ExecuteAsync(0);
        await vm.PendingGaplessPreloadTask;
        Assert.Equal(trackB.FilePath, _setNextCalls.Last()?.FilePath);

        // 删除已预装的 B → 立即换绑 C
        _setNextCalls.Clear();
        vm.RemoveTrackCommand.Execute(1);
        await vm.PendingGaplessPreloadTask;

        var boundC = Assert.Single(_setNextCalls);
        Assert.Equal(trackC.FilePath, boundC?.FilePath);

        // 再删除 C → 已到队尾，立即清空预装槽为 null
        _setNextCalls.Clear();
        vm.RemoveTrackCommand.Execute(1);
        await vm.PendingGaplessPreloadTask;

        var cleared = Assert.Single(_setNextCalls);
        Assert.Null(cleared);
    }

    [Fact]
    public async Task MoveTracks_AndSortBy_CoalesceBatchAndUpdateArmedNextTrackOnce()
    {
        var trackA = MakeTrack(@"C:\a.flac", "Alpha");
        var trackB = MakeTrack(@"C:\b.flac", "Charlie");
        var trackC = MakeTrack(@"C:\c.flac", "Bravo");
        var trackD = MakeTrack(@"C:\d.flac", "Delta");
        _metadataReader.ReadAsync(trackA.FilePath).Returns(Task.FromResult(trackA));
        _metadataReader.ReadAsync(trackB.FilePath).Returns(Task.FromResult(trackB));
        _metadataReader.ReadAsync(trackC.FilePath).Returns(Task.FromResult(trackC));
        _metadataReader.ReadAsync(trackD.FilePath).Returns(Task.FromResult(trackD));

        _ = CreateContainer(out var vm);
        vm.Queue.Add(trackA);
        vm.Queue.Add(trackB);
        vm.Queue.Add(trackC);
        vm.Queue.Add(trackD);

        await vm.PlayTrackAtCommand.ExecuteAsync(0);
        await vm.PendingGaplessPreloadTask;
        Assert.Equal(trackB.FilePath, _setNextCalls.Last()?.FilePath);

        // 将 D 移到 A 之后（索引 1）：整批仅刷新一次为 D
        _setNextCalls.Clear();
        vm.MoveTracksCommand.Execute(new MoveTracksArgs([3], 1));
        await vm.PendingGaplessPreloadTask;

        var afterMove = Assert.Single(_setNextCalls);
        Assert.Equal(trackD.FilePath, afterMove?.FilePath);

        // 按标题升序排序：[Alpha(A), Bravo(C), Charlie(B), Delta(D)]，整批仅刷新一次为 C
        _setNextCalls.Clear();
        vm.SortBy("Title");
        await vm.PendingGaplessPreloadTask;

        var afterSort = Assert.Single(_setNextCalls);
        Assert.Equal(trackC.FilePath, afterSort?.FilePath);
    }

    [Fact]
    public async Task StartupHeadlessResume_WhenPlayerEntersPlaying_ArmsNextTrackAutomatically()
    {
        var trackA = MakeTrack(@"C:\a.flac", "A");
        var trackB = MakeTrack(@"C:\b.flac", "B");
        var vm = CreateVm();
        vm.Queue.Add(trackA);
        vm.Queue.Add(trackB);
        vm.CurrentIndex = 0;
        vm.IsActivePlaylist = true;
        _setNextCalls.Clear();

        // 模拟启动断点续播后首次按 ▶：未经过 PlayTrackAtAsync，直接收到 StateChanged(Playing)
        _player.State.Returns(PlayState.Playing);
        _player.StateChanged += Raise.Event<Action<PlayState>>(PlayState.Playing);
        await vm.PendingGaplessPreloadTask;

        var armed = Assert.Single(_setNextCalls);
        Assert.Equal(trackB.FilePath, armed?.FilePath);
    }

    [Fact]
    public async Task ManualPlayTrackAtAsync_DuringMetadataReadWindow_IgnoresStaleGaplessTransitionedFromPreviousSession()
    {
        var trackA = MakeTrack(@"C:\a.flac", "A");
        var trackB = MakeTrack(@"C:\b.flac", "B");
        var trackC = MakeTrack(@"C:\c.flac", "C");
        var trackD = MakeTrack(@"C:\d.flac", "D");

        var readCGate = new TaskCompletionSource<Track>(TaskCreationOptions.RunContinuationsAsynchronously);
        _metadataReader.ReadAsync(trackC.FilePath).Returns(readCGate.Task);

        _ = CreateContainer(out var vm);
        vm.Queue.Add(trackA);
        vm.Queue.Add(trackB);
        vm.Queue.Add(trackC);
        vm.Queue.Add(trackD);

        await vm.PlayTrackAtCommand.ExecuteAsync(0);
        await vm.PendingGaplessPreloadTask;
        Assert.Equal(trackB.FilePath, _setNextCalls.Last()?.FilePath);

        // 发起手动切歌至 C，挂起在 ReadAsync(C) 窗口内
        _setNextCalls.Clear();
        var playCTask = vm.PlayTrackAtCommand.ExecuteAsync(2);

        // 入口必须已立即调用 SetNextTrackAsync(null) 撤回旧计划
        Assert.Contains(_setNextCalls, t => t is null);

        // 模拟旧链在 ReadAsync(C) 窗口内迟到的过期 GaplessTransitioned(B)
        _player.GaplessTransitioned += Raise.Event<Action<Track>>(trackB);
        Assert.Equal(2, vm.CurrentIndex);

        readCGate.SetResult(trackC);
        await playCTask;
        await vm.PendingGaplessPreloadTask;

        Assert.Equal(2, vm.CurrentIndex);
        Assert.Equal(trackD.FilePath, _setNextCalls.Last()?.FilePath);
    }

    [Fact]
    public async Task FallbackTrackEnded_WhenGaplessNotArmed_AdvancesNormallyAndConsumesPlannedShuffle()
    {
        // 子场景 1：顺序模式回退 TrackEnded → 正常 LoadAsync + Play 下一曲
        {
            var trackA = MakeTrack(@"C:\a.flac", "A");
            var trackB = MakeTrack(@"C:\b.flac", "B");
            _ = CreateContainer(out var vm);
            vm.Queue.Add(trackA);
            vm.Queue.Add(trackB);

            await vm.PlayTrackAtCommand.ExecuteAsync(0);
            await vm.PendingGaplessPreloadTask;

            _player.ClearReceivedCalls();
            _player.TrackEnded += Raise.Event<Action>();
            await vm.PendingGaplessPreloadTask;

            Assert.Equal(1, vm.CurrentIndex);
            await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == trackB.FilePath));
            _player.Received(1).Play();
        }

        // 子场景 2：随机模式回退 TrackEnded → 优先消费已规划的 _plannedShuffleTrack
        {
            var container = CreateContainer(out var vm);
            for (int i = 0; i < 5; i++)
                vm.Queue.Add(MakeTrack($@"C:\s{i}.flac", $"S{i}"));

            container.ShuffleEnabled = true;
            _setNextCalls.Clear();

            await vm.PlayTrackAtCommand.ExecuteAsync(0);
            await vm.PendingGaplessPreloadTask;

            var planned = _setNextCalls.Last();
            Assert.NotNull(planned);
            int expectedIndex = vm.Queue.ToList().FindIndex(t => t.FilePath == planned!.FilePath);
            Assert.InRange(expectedIndex, 1, 4);

            _player.ClearReceivedCalls();
            _player.TrackEnded += Raise.Event<Action>();
            await vm.PendingGaplessPreloadTask;

            Assert.Equal(expectedIndex, vm.CurrentIndex);
            await _player.Received(1).LoadAsync(Arg.Is<Track>(t => t.FilePath == planned!.FilePath));
            _player.Received(1).Play();
        }
    }

    [Fact]
    public async Task StartupLibraryResume_ApplyCachedMetadataBeforeRestoreAndPlay_StillArmsSecondTrack()
    {
        var tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"DPlayerGaplessLib_{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(tempDir);
        try
        {
            var path0 = System.IO.Path.Combine(tempDir, "01.flac");
            var path1 = System.IO.Path.Combine(tempDir, "02.flac");
            System.IO.File.WriteAllBytes(path0, [0]);
            System.IO.File.WriteAllBytes(path1, [0]);

            var container = new PlaylistsViewModel(
                seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles),
                _player,
                _fileDialog,
                _scanner,
                _cache,
                _metadataReader,
                _playlistFiles,
                _rootScanner);

            var libPlaylist = new Playlist(
                Id: PlaylistsViewModel.LibraryPlaybackId,
                Name: "Album",
                Items: [path0, path1],
                CurrentIndex: 0,
                ShuffleEnabled: false,
                RepeatMode: RepeatMode.Off);

            container.Hydrate(new QueueState
            {
                Playlists = Array.Empty<Playlist>(),
                CurrentPlaylistId = PlaylistsViewModel.LibraryPlaybackId,
                LibraryPlayback = libPlaylist
            });

            _metadataReader.ClearReceivedCalls();
            _setNextCalls.Clear();

            var entries = new Dictionary<string, LibraryCacheEntry>(StringComparer.OrdinalIgnoreCase)
            {
                [path0] = new(path0, "Song 1", "Artist", "Album", null, null, TimeSpan.FromSeconds(180), 48000, 1),
                [path1] = new(path1, "Song 2", "Artist", "Album", null, null, TimeSpan.FromSeconds(190), 48000, 2)
            };

            // 启动水化后用库缓存回填：此时播放器仍为 Stopped，不得提前读盘或写入过期 _armedQueueTrack
            container.ApplyCachedMetadataToLibraryPlayback(entries);
            await container.LibraryPlayback!.PendingGaplessPreloadTask;

            Assert.Empty(_setNextCalls);
            await _metadataReader.DidNotReceive().ReadAsync(path1);

            // 模拟 RestoreLastPlayedAsync 无输出待命加载后，用户首次按 ▶ 进入 Playing
            _player.State.Returns(PlayState.Playing);
            _player.StateChanged += Raise.Event<Action<PlayState>>(PlayState.Playing);
            await container.LibraryPlayback.PendingGaplessPreloadTask;

            var armed = Assert.Single(_setNextCalls);
            Assert.Equal(path1, armed?.FilePath);
        }
        finally
        {
            try { System.IO.Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task StopPreemptingGaplessTransition_StateChangedStoppedBeforeGaplessTransitioned_StillAdvancesIndexWithoutSpuriousPreload()
    {
        var trackA = MakeTrack(@"C:\a.flac", "A");
        var trackB = MakeTrack(@"C:\b.flac", "B");
        var trackC = MakeTrack(@"C:\c.flac", "C");
        _ = CreateContainer(out var vm);
        vm.Queue.Add(trackA);
        vm.Queue.Add(trackB);
        vm.Queue.Add(trackC);

        await vm.PlayTrackAtCommand.ExecuteAsync(0);
        await vm.PendingGaplessPreloadTask;
        Assert.Equal(trackB.FilePath, _setNextCalls.Last()?.FilePath);

        // 模拟抢占窗口：Stop() 的 StateChanged(Stopped) 先于在途的 GaplessTransitioned(B) 到达 UI
        _setNextCalls.Clear();
        _player.State.Returns(PlayState.Stopped);
        _player.StateChanged += Raise.Event<Action<PlayState>>(PlayState.Stopped);
        _player.GaplessTransitioned += Raise.Event<Action<Track>>(trackB);
        await vm.PendingGaplessPreloadTask;

        // CurrentIndex 必须对齐到 B，且停机状态下不得误预装 C
        Assert.Equal(1, vm.CurrentIndex);
        Assert.Empty(_setNextCalls);

        // 用户在 B 上重新按 ▶ 后，必须正常预装 C
        _player.State.Returns(PlayState.Playing);
        _player.StateChanged += Raise.Event<Action<PlayState>>(PlayState.Playing);
        await vm.PendingGaplessPreloadTask;

        var armedC = Assert.Single(_setNextCalls);
        Assert.Equal(trackC.FilePath, armedC?.FilePath);
    }

    [Fact]
    public async Task Stop_ThenQueueEditAndPlay_ArmsUpdatedNextTrackWithoutStaleSkip()
    {
        var trackA = MakeTrack(@"C:\a.flac", "A");
        var trackB = MakeTrack(@"C:\b.flac", "B");
        var trackC = MakeTrack(@"C:\c.flac", "C");
        _ = CreateContainer(out var vm);
        vm.Queue.Add(trackA);
        vm.Queue.Add(trackB);
        vm.Queue.Add(trackC);

        await vm.PlayTrackAtCommand.ExecuteAsync(0);
        await vm.PendingGaplessPreloadTask;

        // 用户 Stop() 后停机期间删掉下一曲 B
        _setNextCalls.Clear();
        _player.State.Returns(PlayState.Stopped);
        _player.StateChanged += Raise.Event<Action<PlayState>>(PlayState.Stopped);
        vm.RemoveTrackCommand.Execute(1);
        await vm.PendingGaplessPreloadTask;

        Assert.Empty(_setNextCalls);

        // 重新按 ▶，必须为最新队列预装 C（不能被停机期脏标记跳过）
        _player.State.Returns(PlayState.Playing);
        _player.StateChanged += Raise.Event<Action<PlayState>>(PlayState.Playing);
        await vm.PendingGaplessPreloadTask;

        var armedC = Assert.Single(_setNextCalls);
        Assert.Equal(trackC.FilePath, armedC?.FilePath);
    }

    [Fact]
    public async Task PlayLibraryTracksAsync_AndCrossPlaylistSwitch_DoNotSpuriouslyPreloadStaleCurrentIndex()
    {
        var p2 = CreateVm("p2", "歌单 2");
        p2.Queue.Add(MakeTrack(@"C:\p2-0.flac", "P2-0"));
        p2.Queue.Add(MakeTrack(@"C:\p2-1.flac", "P2-1"));
        p2.CurrentIndex = 0;

        var container = CreateContainer(out var p1, p2);
        p1.Queue.Add(MakeTrack(@"C:\p1-0.flac", "P1-0"));
        p1.Queue.Add(MakeTrack(@"C:\p1-1.flac", "P1-1"));

        await p1.PlayTrackAtCommand.ExecuteAsync(0);
        await p1.PendingGaplessPreloadTask;

        // 1) 正在播 P1 时切 CurrentPlaylistId 到保留旧 CurrentIndex=0 的 P2，不得为旧索引误预装 P2-1
        _setNextCalls.Clear();
        container.CurrentPlaylistId = p2.Id;
        await p2.PendingGaplessPreloadTask;
        Assert.Empty(_setNextCalls);

        // 2) 库播放队列已在播专辑 A，切播专辑 B 时，在 B1 读标签挂起窗口内不得为旧索引误预装 B2
        var a1 = MakeTrack(@"C:\a1.flac", "A1");
        var a2 = MakeTrack(@"C:\a2.flac", "A2");
        var b1 = MakeTrack(@"C:\b1.flac", "B1");
        var b2 = MakeTrack(@"C:\b2.flac", "B2");
        await container.PlayLibraryTracksAsync([a1, a2], 0, "Album A");
        await container.LibraryPlayback!.PendingGaplessPreloadTask;

        var b1Gate = new TaskCompletionSource<Track>(TaskCreationOptions.RunContinuationsAsynchronously);
        _metadataReader.ReadAsync(b1.FilePath).Returns(b1Gate.Task);
        _setNextCalls.Clear();

        var switchTask = container.PlayLibraryTracksAsync([b1, b2], 0, "Album B");
        Assert.DoesNotContain(_setNextCalls, t => t?.FilePath == b2.FilePath);

        b1Gate.SetResult(b1);
        await switchTask;
        await container.LibraryPlayback.PendingGaplessPreloadTask;

        Assert.Equal(b2.FilePath, _setNextCalls.Last()?.FilePath);
    }
}
