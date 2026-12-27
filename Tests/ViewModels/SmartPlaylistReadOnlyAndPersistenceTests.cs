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

/// <summary>
/// Phase 43 Task 3: 智能歌单状态标志、空态文案、持久化往返与只读守卫单元测试。
/// </summary>
public sealed class SmartPlaylistReadOnlyAndPersistenceTests : IDisposable
{
    private readonly IPlaybackService _player = Substitute.For<IPlaybackService>();
    private readonly IFileDialogService _fileDialog = Substitute.For<IFileDialogService>();
    private readonly ITrackMetadataReader _metadataReader = Substitute.For<ITrackMetadataReader>();
    private readonly IPlaylistFileService _playlistFiles = Substitute.For<IPlaylistFileService>();
    private readonly ILibraryScannerService _scanner = Substitute.For<ILibraryScannerService>();
    private readonly ILibraryCache _cache = Substitute.For<ILibraryCache>();
    private readonly ILibraryRootScanner _rootScanner = Substitute.For<ILibraryRootScanner>();

    private readonly string _tempTrack1 = Path.Combine(Path.GetTempPath(), $"dplayer-smart-ro-1-{Guid.NewGuid():N}.mp3");
    private readonly string _tempTrack2 = Path.Combine(Path.GetTempPath(), $"dplayer-smart-ro-2-{Guid.NewGuid():N}.mp3");

    public SmartPlaylistReadOnlyAndPersistenceTests()
    {
        File.WriteAllBytes(_tempTrack1, [0]);
        File.WriteAllBytes(_tempTrack2, [0]);

        _metadataReader.CreateFallback(Arg.Any<string>())
            .Returns(ci => new Track(
                ci.ArgAt<string>(0),
                Path.GetFileName(ci.ArgAt<string>(0)),
                null,
                null,
                null,
                null,
                null,
                null,
                TimeSpan.Zero,
                null));
    }

    public void Dispose()
    {
        if (File.Exists(_tempTrack1)) File.Delete(_tempTrack1);
        if (File.Exists(_tempTrack2)) File.Delete(_tempTrack2);
    }

    private PlaylistViewModel CreatePlaylistVm(
        string id = "p1",
        string name = "Test",
        string[]? items = null,
        string? sourceFolder = null,
        SmartPlaylistRule? smartRule = null)
    {
        var seed = new Playlist(
            Id: id,
            Name: name,
            Items: items ?? Array.Empty<string>(),
            CurrentIndex: -1,
            ShuffleEnabled: false,
            RepeatMode: RepeatMode.Off,
            SourceFolder: sourceFolder,
            SmartRule: smartRule);

        return new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles);
    }

    private PlaylistsViewModel CreateContainerVm(ITrackMetadataReader? containerMetadataReader = null)
    {
        var reader = containerMetadataReader ?? _metadataReader;
        return new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, reader, _playlistFiles),
            _player,
            _fileDialog,
            _scanner,
            _cache,
            reader,
            _playlistFiles,
            _rootScanner);
    }

    private static Track MakeTrack(string path, string title = "T", int durationSeconds = 120) =>
        new(path, title, "Artist", "Album", null, 2024, 44100, null, TimeSpan.FromSeconds(durationSeconds), 1, 1);

    // —— 构造归一化与派生布尔属性 ——

    [Fact]
    public void Constructor_NormalizesSmartRule_AndExposesCapabilities()
    {
        var normal = CreatePlaylistVm(id: "normal");
        Assert.Null(normal.SmartRule);
        Assert.False(normal.IsSmartPlaylist);
        Assert.True(normal.CanManualAppend);
        Assert.True(normal.CanEditTracks);
        Assert.False(normal.ShowSmartEmptyState);
        Assert.Equal(string.Empty, normal.SmartEmptyStateText);

        var folder = CreatePlaylistVm(id: "folder", sourceFolder: @"C:\Music");
        Assert.Null(folder.SmartRule);
        Assert.False(folder.IsSmartPlaylist);
        Assert.True(folder.HasSourceFolder);
        Assert.False(folder.CanManualAppend);
        Assert.True(folder.CanEditTracks);

        var smart = CreatePlaylistVm(
            id: "smart",
            smartRule: new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 999));
        Assert.Equal(new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 100), smart.SmartRule);
        Assert.True(smart.IsSmartPlaylist);
        Assert.False(smart.CanManualAppend);
        Assert.False(smart.CanEditTracks);
        Assert.True(smart.ShowSmartEmptyState);
    }

    [Fact]
    public void SmartRuleSetter_NotifiesDependentPropertiesAndCommands()
    {
        var vm = CreatePlaylistVm();
        var changedProps = new List<string>();
        int addCanExecuteChanges = 0;
        int importFolderCanExecuteChanges = 0;

        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not null)
                changedProps.Add(e.PropertyName);
        };
        vm.AddToQueueCommand.CanExecuteChanged += (_, _) => addCanExecuteChanges++;
        vm.ImportFolderToCurrentCommand.CanExecuteChanged += (_, _) => importFolderCanExecuteChanges++;

        vm.SmartRule = new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary, 123);

        Assert.Equal(new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary, null), vm.SmartRule);
        Assert.Contains(nameof(PlaylistViewModel.SmartRule), changedProps);
        Assert.Contains(nameof(PlaylistViewModel.IsSmartPlaylist), changedProps);
        Assert.Contains(nameof(PlaylistViewModel.CanManualAppend), changedProps);
        Assert.Contains(nameof(PlaylistViewModel.CanEditTracks), changedProps);
        Assert.Contains(nameof(PlaylistViewModel.ShowSmartEmptyState), changedProps);
        Assert.Contains(nameof(PlaylistViewModel.SmartEmptyStateText), changedProps);
        Assert.Equal(1, addCanExecuteChanges);
        Assert.Equal(1, importFolderCanExecuteChanges);
    }

    // —— 空状态显隐与文案矩阵 ——

    [Fact]
    public void ShowSmartEmptyState_TracksQueueCountChanges()
    {
        var vm = CreatePlaylistVm(smartRule: new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary));
        var changedProps = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not null)
                changedProps.Add(e.PropertyName);
        };

        Assert.True(vm.ShowSmartEmptyState);

        vm.ReplaceQueue([MakeTrack(_tempTrack1)]);
        Assert.False(vm.ShowSmartEmptyState);
        Assert.Contains(nameof(PlaylistViewModel.ShowSmartEmptyState), changedProps);

        changedProps.Clear();
        vm.ReplaceQueue(Array.Empty<Track>());
        Assert.True(vm.ShowSmartEmptyState);
        Assert.Contains(nameof(PlaylistViewModel.ShowSmartEmptyState), changedProps);
    }

    [Theory]
    [InlineData(SmartPlaylistPreset.MostPlayed, "完整听完歌曲后，这里会自动出现")]
    [InlineData(SmartPlaylistPreset.Played, "完整听完歌曲后，这里会自动出现")]
    [InlineData(SmartPlaylistPreset.NotPlayedFor, "完整听完歌曲后，这里会自动出现")]
    [InlineData(SmartPlaylistPreset.WholeLibrary, "暂时没有符合条件的歌曲")]
    [InlineData(SmartPlaylistPreset.NeverPlayed, "暂时没有符合条件的歌曲")]
    [InlineData(SmartPlaylistPreset.RecentlyAdded, "暂时没有符合条件的歌曲")]
    public void SmartEmptyStateText_FollowsPresetAndLibraryRootsMatrix(
        SmartPlaylistPreset preset,
        string expectedWhenHasRoots)
    {
        var vm = CreatePlaylistVm(smartRule: SmartPlaylistPresetCatalog.CreateDefaultRule(preset));
        Assert.True(vm.LibraryHasRoots);
        Assert.Equal(expectedWhenHasRoots, vm.SmartEmptyStateText);

        var notified = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not null)
                notified.Add(e.PropertyName);
        };

        vm.LibraryHasRoots = false;
        Assert.Equal("先在设置中添加音乐库目录", vm.SmartEmptyStateText);
        Assert.Contains(nameof(PlaylistViewModel.SmartEmptyStateText), notified);
    }

    // —— ToRecord / Hydrate / 缓存回填 ——

    [Fact]
    public void ToRecord_AndBuildSnapshot_PreserveSmartRule()
    {
        var rule = new SmartPlaylistRule(SmartPlaylistPreset.RecentlyAdded, 14);
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists =
            [
                new Playlist("s1", "最近两周", [_tempTrack1], 0, false, RepeatMode.Off, SmartRule: rule),
            ],
            CurrentPlaylistId = "s1",
        });

        var record = container.Playlists[0].ToRecord();
        Assert.Equal(rule, record.SmartRule);
        Assert.Equal([_tempTrack1], record.Items);

        var snapshot = container.BuildSnapshot();
        Assert.Equal(rule, Assert.Single(snapshot.Playlists).SmartRule);
    }

    [Fact]
    public void Hydrate_SmartPlaylist_SkipsSynchronousTagRead_AndSyncsControllerFlags()
    {
        var reader = Substitute.For<ITrackMetadataReader>();
        reader.CreateFallback(Arg.Any<string>())
            .Returns(ci => MakeTrack(ci.ArgAt<string>(0), "Fallback"));
        reader.ReadAsync(Arg.Any<string>())
            .Returns(ci => Task.FromResult(MakeTrack(ci.ArgAt<string>(0), "DiskRead")));

        var controller = new FakeSmartPlaylistController();
        var container = CreateContainerVm(reader);
        container.SmartPlaylistController = controller;

        container.Hydrate(new QueueState
        {
            Playlists =
            [
                new Playlist(
                    "smart-1",
                    "Smart",
                    [_tempTrack1],
                    0,
                    false,
                    RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary)),
                new Playlist(
                    "normal-1",
                    "Normal",
                    [_tempTrack2],
                    -1,
                    false,
                    RepeatMode.Off),
            ],
            CurrentPlaylistId = "smart-1",
        });

        // 智能歌单绝不在 Hydrate 期间逐首同步读标签；普通歌单保持原有同步加载行为
        reader.DidNotReceive().ReadAsync(_tempTrack1);
        reader.Received(1).ReadAsync(_tempTrack2);
        var synced = Assert.Single(controller.SyncedPlaylists);
        Assert.Equal("smart-1", synced.Id);
    }

    [Fact]
    public void ApplyCachedMetadataToSmartPlaylists_UpdatesOnlySmartPlaylists()
    {
        var container = CreateContainerVm();
        container.Hydrate(new QueueState
        {
            Playlists =
            [
                new Playlist(
                    "smart-1",
                    "Smart",
                    [_tempTrack1],
                    0,
                    false,
                    RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary)),
                new Playlist(
                    "normal-1",
                    "Normal",
                    [_tempTrack1],
                    -1,
                    false,
                    RepeatMode.Off),
            ],
            CurrentPlaylistId = "smart-1",
        });

        var entries = new Dictionary<string, LibraryCacheEntry>(StringComparer.OrdinalIgnoreCase)
        {
            [_tempTrack1] = new(
                FilePath: _tempTrack1,
                Title: "Cached Smart Title",
                Artist: "Cached Artist",
                Album: "Cached Album",
                Genre: "Rock",
                Year: 2025,
                Duration: TimeSpan.FromSeconds(245),
                SampleRate: 48000,
                TrackNumber: 3,
                DiscNumber: 1,
                SourceStampTicks: 100),
        };

        container.ApplyCachedMetadataToSmartPlaylists(entries);

        Assert.Equal("Cached Smart Title", container.Playlists[0].Queue[0].Title);
        Assert.Equal("Cached Artist", container.Playlists[0].Queue[0].Artist);
        Assert.NotEqual("Cached Smart Title", container.Playlists[1].Queue[0].Title);
    }

    // —— 智能歌单只读守卫（不影响文件夹绑定歌单既有行为） ——

    [Fact]
    public async Task SmartPlaylist_BlocksAllManualQueueMutations_WhilePreservingExportAndFolderPlaylistBehavior()
    {
        var smart = CreatePlaylistVm(
            id: "smart",
            smartRule: new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary));
        var t1 = MakeTrack("track1.mp3", "One", durationSeconds: 300);
        var t2 = MakeTrack("track2.mp3", "Two", durationSeconds: 100);
        smart.ReplaceQueue([t1, t2]);
        smart.CurrentIndex = 0;
        smart.IsActivePlaylist = true;

        // 1. AddToQueue & ImportFolderToCurrent CanExecute 为 false 且执行无副作用
        Assert.False(smart.AddToQueueCommand.CanExecute(null));
        Assert.False(smart.ImportFolderToCurrentCommand.CanExecute(null));
        await smart.AddToQueueCommand.ExecuteAsync(null);
        await smart.ImportFolderToCurrentCommand.ExecuteAsync(null);
        await _fileDialog.DidNotReceive().OpenFilesAsync(Arg.Any<string>());
        await _fileDialog.DidNotReceive().OpenFolderAsync();

        // 2. DropExternalFiles 无副作用
        await smart.DropExternalFilesCommand.ExecuteAsync([_tempTrack1]);
        Assert.Equal(2, smart.Queue.Count);

        // 3. MoveTracks 无副作用
        smart.MoveTracksCommand.Execute(new MoveTracksArgs([0], 2));
        Assert.Equal(["track1.mp3", "track2.mp3"], smart.Queue.Select(t => t.FilePath));
        Assert.Equal(0, smart.CurrentIndex);

        // 4. RemoveTrack 无副作用
        smart.RemoveTrackCommand.Execute(0);
        Assert.Equal(2, smart.Queue.Count);
        Assert.Equal(0, smart.CurrentIndex);

        // 5. ClearQueue 无副作用且不卸载播放器
        smart.ClearQueueCommand.Execute(null);
        Assert.Equal(2, smart.Queue.Count);
        Assert.Equal(0, smart.CurrentIndex);
        _player.DidNotReceive().Unload();

        // 6. SortBy 在智能歌单中支持三态表头排序（升序 -> 降序 -> 恢复规则默认）
        smart.SortBy("Duration");
        Assert.Equal(["track2.mp3", "track1.mp3"], smart.Queue.Select(t => t.FilePath));
        Assert.Equal("Duration", smart.SortColumn);
        Assert.Equal(System.ComponentModel.ListSortDirection.Ascending, smart.SortDirection);
        Assert.Equal("Duration", smart.SmartRule!.SortColumn);
        Assert.False(smart.SmartRule.SortDescending);
        Assert.Equal(1, smart.CurrentIndex); // 原索引 0 的 track1 移动到了索引 1

        smart.SortBy("Duration");
        Assert.Equal(["track1.mp3", "track2.mp3"], smart.Queue.Select(t => t.FilePath));
        Assert.Equal("Duration", smart.SortColumn);
        Assert.Equal(System.ComponentModel.ListSortDirection.Descending, smart.SortDirection);
        Assert.True(smart.SmartRule.SortDescending);
        Assert.Equal(0, smart.CurrentIndex);

        smart.SortBy("Duration");
        Assert.Null(smart.SortColumn);
        Assert.Null(smart.SmartRule.SortColumn);
        Assert.False(smart.SmartRule.SortDescending);

        // 7. ImportPlaylistFileAsync 返回 null 且不读播放列表文件
        var importReport = await smart.ImportPlaylistFileAsync(@"C:\test.m3u8");
        Assert.Null(importReport);
        await _playlistFiles.DidNotReceive().ImportAsync(Arg.Any<string>());

        // 8. ExportPlaylistFileAsync 仍允许导出
        _fileDialog.SaveFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(Task.FromResult<string?>(@"C:\out.m3u8"));
        var exportError = await smart.ExportPlaylistFileAsync();
        Assert.Null(exportError);
        await _playlistFiles.Received(1).ExportAsync(@"C:\out.m3u8", Arg.Any<IReadOnlyList<Track>>());

        // 9. 文件夹绑定歌单保持既有行为（CanEditTracks == true，SortBy 与工具栏命令仍可用，仅 CanManualAppend 为 false）
        var folder = CreatePlaylistVm(id: "folder", sourceFolder: @"C:\Music");
        folder.ReplaceQueue([t1, t2]);
        Assert.False(folder.CanManualAppend);
        Assert.True(folder.CanEditTracks);
        Assert.True(folder.AddToQueueCommand.CanExecute(null));
        folder.SortBy("Duration");
        Assert.Equal(["track2.mp3", "track1.mp3"], folder.Queue.Select(t => t.FilePath));
    }

    [Fact]
    public void SmartPlaylist_SortBy_ThirdClick_InvokesControllerToRestoreRuleDefault_AndNormalPlaylistClearsSortOnManualMove()
    {
        var controller = new FakeSmartPlaylistController();
        var container = CreateContainerVm();
        container.SmartPlaylistController = controller;
        container.Hydrate(new QueueState());

        var smart = container.CreateSmartPlaylist("常听", new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 100));
        var t1 = MakeTrack("a.mp3", title: "B", durationSeconds: 120);
        var t2 = MakeTrack("b.mp3", title: "A", durationSeconds: 60);
        smart.ReplaceQueue([t1, t2]);
        controller.Clear();

        smart.SortBy("Title");
        Assert.Equal("Title", smart.SortColumn);
        Assert.Equal(["b.mp3", "a.mp3"], smart.Queue.Select(t => t.FilePath));
        Assert.Empty(controller.EvaluateCalls);

        smart.SortBy("Title");
        Assert.Equal("Title", smart.SortColumn);
        Assert.Equal(System.ComponentModel.ListSortDirection.Descending, smart.SortDirection);
        Assert.Equal(["a.mp3", "b.mp3"], smart.Queue.Select(t => t.FilePath));
        Assert.Empty(controller.EvaluateCalls);

        // 第三次点击同一列 → 清除排序并请协调器按规则默认重算（保留当前曲）
        smart.SortBy("Title");
        Assert.Null(smart.SortColumn);
        Assert.Null(smart.SmartRule!.SortColumn);
        var restoreCall = Assert.Single(controller.EvaluateCalls);
        Assert.Same(smart, restoreCall.Playlist);
        Assert.True(restoreCall.KeepCurrentTrack);

        // 同预设改参数保留表头排序；切换预设重置表头排序
        smart.SortBy("Duration");
        Assert.Equal("Duration", smart.SmartRule.SortColumn);
        container.UpdateSmartPlaylist(smart, "常听 200", new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 200));
        Assert.Equal("Duration", smart.SmartRule.SortColumn);
        container.UpdateSmartPlaylist(smart, "最近添加", new SmartPlaylistRule(SmartPlaylistPreset.RecentlyAdded, 30));
        Assert.Null(smart.SmartRule.SortColumn);
        Assert.Null(smart.SortColumn);

        // 普通歌单：SortBy 暴露 SortColumn/SortDirection，手动拖拽重排后清除指示
        var normal = CreatePlaylistVm(id: "normal");
        normal.ReplaceQueue([t1, t2]);
        normal.SortBy("Title");
        Assert.Equal("Title", normal.SortColumn);
        Assert.Equal(System.ComponentModel.ListSortDirection.Ascending, normal.SortDirection);
        normal.MoveTracksCommand.Execute(new MoveTracksArgs([0], 2));
        Assert.Null(normal.SortColumn);
    }

    [Fact]
    public void SmartPlaylist_SortByAlbum_MatchesEvaluatedMultiDiscOrder()
    {
        var controller = new FakeSmartPlaylistController();
        var container = CreateContainerVm();
        container.SmartPlaylistController = controller;
        container.Hydrate(new QueueState());

        var smart = container.CreateSmartPlaylist("最常播放", new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 25));
        var d2t1 = new Track(@"D:\Music\Gentou\16.flac", "第一夜", "ヨルシカ", "幻燈", null, 2023, 44100, null, TimeSpan.FromMinutes(4), 1, DiscNumber: 2);
        var d1t1 = new Track(@"D:\Music\Gentou\01.flac", "夏の肖像", "ヨルシカ", "幻燈", null, 2023, 44100, null, TimeSpan.FromMinutes(5), 1, DiscNumber: 1);
        var d2t2 = new Track(@"D:\Music\Gentou\17.flac", "第二夜", "ヨルシカ", "幻燈", null, 2023, 44100, null, TimeSpan.FromMinutes(4), 2, DiscNumber: 2);
        var d1t2 = new Track(@"D:\Music\Gentou\02.flac", "都落ち", "ヨルシカ", "幻燈", null, 2023, 44100, null, TimeSpan.FromMinutes(4), 2, DiscNumber: 1);
        var initial = new[] { d2t1, d1t1, d2t2, d1t2 };
        smart.ReplaceQueue(initial);

        var now = new DateTime(2026, 12, 27, 8, 0, 0, DateTimeKind.Utc);
        var history = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase)
        {
            [TrackLocator.NormalizeUpperKey(d2t1.FilePath)] = new(20, now.AddMinutes(-1), now.AddDays(-5)),
            [TrackLocator.NormalizeUpperKey(d1t1.FilePath)] = new(19, now.AddMinutes(-2), now.AddDays(-5)),
            [TrackLocator.NormalizeUpperKey(d2t2.FilePath)] = new(18, now.AddMinutes(-3), now.AddDays(-5)),
            [TrackLocator.NormalizeUpperKey(d1t2.FilePath)] = new(17, now.AddMinutes(-4), now.AddDays(-5)),
        };

        smart.SortBy("Album"); // 升序
        var evaluatedAsc = DPlayer.Services.SmartPlaylists.SmartPlaylistEvaluator.Evaluate(
            smart.SmartRule!, initial, history, now);
        Assert.Equal(["夏の肖像", "都落ち", "第一夜", "第二夜"], smart.Queue.Select(t => t.Title));
        Assert.Equal(evaluatedAsc.Select(t => t.FilePath), smart.Queue.Select(t => t.FilePath));

        smart.SortBy("Album"); // 降序：从 Disc 2 最后一首倒排到 Disc 1 第一首
        var evaluatedDesc = DPlayer.Services.SmartPlaylists.SmartPlaylistEvaluator.Evaluate(
            smart.SmartRule!, initial, history, now);
        Assert.Equal(["第二夜", "第一夜", "都落ち", "夏の肖像"], smart.Queue.Select(t => t.Title));
        Assert.Equal(evaluatedDesc.Select(t => t.FilePath), smart.Queue.Select(t => t.FilePath));
    }

    [Fact]
    public void AppendTracks_SmartPlaylist_IsRejected()
    {
        var container = CreateContainerVm();
        var smart = container.CreateSmartPlaylist("智能", new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary));

        bool appended = container.AppendTracks(smart, [MakeTrack(_tempTrack1)]);

        Assert.False(appended);
        Assert.Empty(smart.Queue);
    }

    // —— PlaylistsViewModel 创建 / 编辑 / 刷新委托 ——

    [Fact]
    public void CreateSmartPlaylist_NormalizesRule_FallsBackSuggestedName_ViewsPlaylist_AndRaisesStateChangedOnce()
    {
        var controller = new FakeSmartPlaylistController();
        var container = CreateContainerVm();
        container.SmartPlaylistController = controller;
        container.Hydrate(new QueueState());

        int stateChangedCount = 0;
        container.StateChanged += (_, _) => stateChangedCount++;

        var created = container.CreateSmartPlaylist(
            "   ",
            new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 999));

        Assert.Equal("最常播放的歌 · 前 100 首", created.Name);
        Assert.Equal(new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 100), created.SmartRule);
        Assert.Contains(created, container.Playlists);
        Assert.Same(created, container.ViewedPlaylist);
        Assert.Equal(1, stateChangedCount);
        Assert.Same(created, Assert.Single(controller.SyncedPlaylists));
        Assert.Equal((created, false), Assert.Single(controller.EvaluateCalls));
    }

    [Fact]
    public void UpdateSmartPlaylist_ValidatesTarget_UpdatesNameAndRule_EvaluatesKeepingCurrent_AndRaisesStateChangedOnce()
    {
        var controller = new FakeSmartPlaylistController();
        var container = CreateContainerVm();
        container.SmartPlaylistController = controller;
        container.Hydrate(new QueueState
        {
            Playlists =
            [
                new Playlist("normal-1", "普通歌单", Array.Empty<string>(), -1, false, RepeatMode.Off),
            ],
            CurrentPlaylistId = "normal-1",
        });

        var smart = container.CreateSmartPlaylist("我的歌单", new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary));
        controller.Clear();

        int stateChangedCount = 0;
        container.StateChanged += (_, _) => stateChangedCount++;

        // 普通歌单与不在容器中的孤立智能歌单均应忽略
        container.UpdateSmartPlaylist(
            container.Playlists[0],
            "不应生效",
            new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed));
        var orphanSmart = CreatePlaylistVm("orphan", smartRule: new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary));
        container.UpdateSmartPlaylist(orphanSmart, "孤立", new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed));

        Assert.Equal("普通歌单", container.Playlists[0].Name);
        Assert.False(container.Playlists[0].IsSmartPlaylist);
        Assert.Equal(0, stateChangedCount);
        Assert.Empty(controller.EvaluateCalls);

        // 合法智能歌单更新：空白名称回退到新规则建议名称，规则参数归一化
        container.UpdateSmartPlaylist(
            smart,
            "  ",
            new SmartPlaylistRule(SmartPlaylistPreset.NotPlayedFor, 999));

        Assert.Equal("很久没听的歌 · 90 天", smart.Name);
        Assert.Equal(new SmartPlaylistRule(SmartPlaylistPreset.NotPlayedFor, 90), smart.SmartRule);
        Assert.Equal(1, stateChangedCount);
        Assert.Equal((smart, true), Assert.Single(controller.EvaluateCalls));
    }

    [Fact]
    public async Task RefreshPlaylistCommand_OnSmartPlaylist_DelegatesToSmartController_WithoutFolderScan()
    {
        var controller = new FakeSmartPlaylistController();
        var container = CreateContainerVm();
        container.SmartPlaylistController = controller;
        container.Hydrate(new QueueState());

        var smart = container.CreateSmartPlaylist("智能", new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed));
        controller.Clear();

        await container.RefreshPlaylistCommand.ExecuteAsync(smart);

        Assert.Equal((smart, true), Assert.Single(controller.EvaluateCalls));
        await _rootScanner.DidNotReceiveWithAnyArgs().ScanAsync(default!, default!);
    }

    private sealed class FakeSmartPlaylistController : ISmartPlaylistController
    {
        public List<PlaylistViewModel> SyncedPlaylists { get; } = new();
        public List<(PlaylistViewModel Playlist, bool KeepCurrentTrack)> EvaluateCalls { get; } = new();

        public void SyncSmartPlaylistFlags(PlaylistViewModel playlist) => SyncedPlaylists.Add(playlist);

        public void EvaluateImmediate(PlaylistViewModel playlist, bool keepCurrentTrack) =>
            EvaluateCalls.Add((playlist, keepCurrentTrack));

        public void Clear()
        {
            SyncedPlaylists.Clear();
            EvaluateCalls.Clear();
        }
    }
}
