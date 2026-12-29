using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlayHistory;
using DPlayer.Services.PlaylistFiles;
using DPlayer.Tests.TestSupport;
using DPlayer.ViewModels;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.ViewModels;

/// <summary>
/// Phase 43 Task 5 (Wave 2): 真实持久化 + PlayHistoryService + SmartPlaylistCoordinator + MainViewModel
/// 端到端集成测试，以及 WPF 视图 XAML 智能歌单绑定契约校验。
/// </summary>
public sealed class SmartPlaylistEndToEndIntegrationTests : IDisposable
{
    private static readonly TimeSpan TrackDuration = TimeSpan.FromSeconds(100);

    private readonly ManualTimeProvider _clock = new();
    private readonly string _tempRoot;
    private readonly string _dataDir;
    private readonly string _musicDir;
    private readonly DPlayerDataPaths _dataPaths;
    private readonly string _track1Path;
    private readonly string _track2Path;
    private readonly string _track3Path;
    private readonly IReadOnlyList<LibraryCacheEntry> _libraryEntries;

    public SmartPlaylistEndToEndIntegrationTests()
    {
        _clock.Advance(TimeSpan.FromDays(20100)); // ~2025-01-12 UTC

        _tempRoot = Path.Combine(Path.GetTempPath(), $"dplayer-p43-e2e-{Guid.NewGuid():N}");
        _dataDir = Path.Combine(_tempRoot, "data");
        _musicDir = Path.Combine(_tempRoot, "music");
        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(_musicDir);

        _dataPaths = new DPlayerDataPaths(_dataDir, string.Empty);
        _track1Path = Path.Combine(_musicDir, "01-track-one.flac");
        _track2Path = Path.Combine(_musicDir, "02-track-two.flac");
        _track3Path = Path.Combine(_musicDir, "03-track-three.flac");
        File.WriteAllBytes(_track1Path, [0x01]);
        File.WriteAllBytes(_track2Path, [0x02]);
        File.WriteAllBytes(_track3Path, [0x03]);

        _libraryEntries =
        [
            MakeCacheEntry(_track1Path, "Track One", "Artist Alpha", "Album Prime", trackNumber: 1),
            MakeCacheEntry(_track2Path, "Track Two", "Artist Alpha", "Album Prime", trackNumber: 2),
            MakeCacheEntry(_track3Path, "Track Three", "Artist Beta", "Album Second", trackNumber: 3),
        ];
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
            // 临时目录清理最佳努力
        }
    }

    [Fact]
    public async Task EndToEnd_ListeningLoopAndEmptyState_UpdatesPlayedMostPlayedAndNeverPlayedAfterDebounce()
    {
        await SeedLibrarySettingsAndCacheAsync();
        await using var session = CreateSession();
        await session.Main.InitializeAsync();

        var neverPlayed = session.Main.Playlists.CreateSmartPlaylist(
            "从未播放",
            new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed));
        var played = session.Main.Playlists.CreateSmartPlaylist(
            "听过的歌",
            new SmartPlaylistRule(SmartPlaylistPreset.Played));
        var mostPlayed = session.Main.Playlists.CreateSmartPlaylist(
            "最常播放",
            new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 25));

        Assert.Equal([_track1Path, _track2Path, _track3Path], neverPlayed.Queue.Select(t => t.FilePath));
        Assert.False(neverPlayed.ShowSmartEmptyState);

        Assert.Empty(played.Queue);
        Assert.True(played.ShowSmartEmptyState);
        Assert.Equal("完整听完歌曲后，这里会自动出现", played.SmartEmptyStateText);

        Assert.Empty(mostPlayed.Queue);
        Assert.True(mostPlayed.ShowSmartEmptyState);
        Assert.Equal("完整听完歌曲后，这里会自动出现", mostPlayed.SmartEmptyStateText);

        // 从音乐库隐藏播放队列起播 Track 1，走真实 PlayCompletionTracker 连续收听 ≥90% + TrackEnded
        var libraryTracks = session.Main.Library.GetTracksSnapshot()
            .OrderBy(t => t.TrackNumber)
            .ToArray();
        await session.Main.Playlists.PlayLibraryTracksAsync(libraryTracks, startIndex: 0, contextName: "全部曲目");

        Assert.True(session.Main.Playlists.IsLibraryPlaybackActive);
        Assert.Equal(_track1Path, session.PlayerService.CurrentTrack?.FilePath);
        Assert.Equal(PlayState.Playing, session.PlayerService.State);

        session.PlayerService.AdvanceContinuousProgressToSeconds(95);
        session.PlayerService.RaiseNaturalTrackEnded();

        var track1Key = session.HistoryStore.NormalizeKey(_track1Path);
        Assert.True(session.History.GetSnapshot().Entries.TryGetValue(track1Key, out var recorded));
        Assert.Equal(1, recorded.PlayCount);

        // 750ms 防抖前智能歌单尚未重排；推进满 750ms 后自动重算
        Assert.Empty(played.Queue);
        _clock.Advance(TimeSpan.FromMilliseconds(750));

        Assert.Equal([_track1Path], played.Queue.Select(t => t.FilePath));
        Assert.False(played.ShowSmartEmptyState);

        Assert.Equal([_track1Path], mostPlayed.Queue.Select(t => t.FilePath));
        Assert.False(mostPlayed.ShowSmartEmptyState);

        Assert.Equal([_track2Path, _track3Path], neverPlayed.Queue.Select(t => t.FilePath));
    }

    [Fact]
    public async Task EndToEnd_ActiveSmartPlaylistFreezeAndUnfreeze_FreezesDuringPlayAndPauseThenEvictsOnStopOrSwitch()
    {
        await SeedLibrarySettingsAndCacheAsync();
        await using var session = CreateSession();
        await session.Main.InitializeAsync();

        var neverPlayed = session.Main.Playlists.CreateSmartPlaylist(
            "从未播放",
            new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed));
        var played = session.Main.Playlists.CreateSmartPlaylist(
            "已播放",
            new SmartPlaylistRule(SmartPlaylistPreset.Played));

        Assert.Equal([_track1Path, _track2Path, _track3Path], neverPlayed.Queue.Select(t => t.FilePath));

        // 直接播放 NeverPlayed 第 2 首（Track 2），等待无缝下一曲（Track 3）预装完成
        await session.Main.Playlists.HandleDoubleClickPlay(neverPlayed, 1);
        await neverPlayed.PendingGaplessPreloadTask;
        Assert.Equal(PlayState.Playing, session.PlayerService.State);
        Assert.Equal(_track2Path, session.PlayerService.CurrentTrack?.FilePath);
        Assert.Equal(_track3Path, session.PlayerService.ArmedNextTrack?.FilePath);

        // Track 2 连续播放 ≥90% 并无缝切入 Track 3
        session.PlayerService.AdvanceContinuousProgressToSeconds(94);
        session.PlayerService.RaiseGaplessTransitionToArmedNext();
        await neverPlayed.PendingGaplessPreloadTask;

        // 推进时钟跨过 750ms UI 防抖与 2s 历史落盘防抖，并等待刷盘完成
        _clock.Advance(TimeSpan.FromSeconds(2.5));
        await session.History.FlushAsync(TestContext.Current.CancellationToken);

        var track2Key = session.HistoryStore.NormalizeKey(_track2Path);
        Assert.True(session.History.GetSnapshot().Entries.TryGetValue(track2Key, out var memEntry));
        Assert.Equal(1, memEntry.PlayCount);

        using (var verifierStore = new JsonPlayHistoryStore(_dataPaths))
        {
            var diskDoc = await verifierStore.LoadAsync(TestContext.Current.CancellationToken);
            Assert.True(diskDoc.Entries.TryGetValue(track2Key, out var diskEntry));
            Assert.Equal(1, diskEntry.PlayCount);
        }

        // 非活跃的 Played 已自动更新；活跃播放中的 NeverPlayed 在 Playing 与 Paused 期间均保持冻结
        Assert.Equal([_track2Path], played.Queue.Select(t => t.FilePath));
        Assert.Equal([_track1Path, _track2Path, _track3Path], neverPlayed.Queue.Select(t => t.FilePath));
        Assert.Equal(2, neverPlayed.CurrentIndex);

        session.PlayerService.Pause();
        Assert.Equal(PlayState.Paused, session.PlayerService.State);
        Assert.Equal([_track1Path, _track2Path, _track3Path], neverPlayed.Queue.Select(t => t.FilePath));

        // 一旦进入 Stopped，NeverPlayed 立即解冻并剔除已完播的 Track 2
        session.PlayerService.Stop();
        Assert.Equal(PlayState.Stopped, session.PlayerService.State);
        Assert.Equal([_track1Path, _track3Path], neverPlayed.Queue.Select(t => t.FilePath));
        Assert.Equal(-1, neverPlayed.CurrentIndex);

        // 再验证切换到其他歌单同样立即解冻：单曲循环下完播 Track 1，保持播放态冻结，切到 Played 即刻剔除 Track 1
        session.Main.Playlists.RepeatMode = RepeatMode.One;
        await session.Main.Playlists.HandleDoubleClickPlay(neverPlayed, 0);
        session.PlayerService.AdvanceContinuousProgressToSeconds(92);
        session.PlayerService.RaiseNaturalTrackEnded();
        _clock.Advance(TimeSpan.FromMilliseconds(750));

        Assert.Equal(PlayState.Playing, session.PlayerService.State);
        Assert.Equal([_track1Path, _track3Path], neverPlayed.Queue.Select(t => t.FilePath));

        await session.Main.Playlists.HandleDoubleClickPlay(played, 0);
        Assert.Equal([_track3Path], neverPlayed.Queue.Select(t => t.FilePath));
        Assert.Equal(-1, neverPlayed.CurrentIndex);
    }

    [Fact]
    public async Task EndToEnd_RestartPersistenceAndResumeStandbyFreeze_PreservesStandbyTrackAcrossRestartUntilPlayThenStop()
    {
        await SeedLibrarySettingsAndCacheAsync();

        string neverPlayedId;
        await using (var session1 = CreateSession())
        {
            await session1.Main.InitializeAsync();

            var neverPlayed1 = session1.Main.Playlists.CreateSmartPlaylist(
                "未听新歌",
                new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed));
            session1.Main.Playlists.CreateSmartPlaylist(
                "常听排行",
                new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 25));
            neverPlayedId = neverPlayed1.Id;

            // 单曲循环下在活跃 NeverPlayed 中完播一次 Track 1，使其 PlayCount=1 但因播放态冻结留在队列中
            session1.Main.Playlists.RepeatMode = RepeatMode.One;
            await session1.Main.Playlists.HandleDoubleClickPlay(neverPlayed1, 0);
            session1.PlayerService.AdvanceContinuousProgressToSeconds(95);
            session1.PlayerService.RaiseNaturalTrackEnded();

            // 断言单曲循环重播已回到 Track 1，随后跳转到 42s 并保存断点续播状态
            Assert.Equal(_track1Path, session1.PlayerService.CurrentTrack?.FilePath);
            Assert.Equal(PlayState.Playing, session1.PlayerService.State);
            session1.Main.Player.SeekTo(TimeSpan.FromSeconds(42));
            session1.Main.Player.SaveLastPlayedState();

            await session1.Main.CleanupAsync();
        }

        // 校验 queue.json（含 SmartRule）、play-history.json 与 settings.json 均已完整落盘
        var queueFilePath = Path.Combine(_dataDir, "queue.json");
        var historyFilePath = Path.Combine(_dataDir, "play-history.json");
        var settingsFilePath = Path.Combine(_dataDir, "settings.json");
        Assert.True(File.Exists(queueFilePath));
        Assert.True(File.Exists(historyFilePath));
        Assert.True(File.Exists(settingsFilePath));
        Assert.Contains("NeverPlayed", await File.ReadAllTextAsync(queueFilePath, TestContext.Current.CancellationToken));

        using (var checkHistory = new JsonPlayHistoryStore(_dataPaths))
        {
            var persistedHistory = await checkHistory.LoadAsync(TestContext.Current.CancellationToken);
            var key1 = checkHistory.NormalizeKey(_track1Path);
            Assert.True(persistedHistory.Entries.TryGetValue(key1, out var entry1));
            Assert.Equal(1, entry1.PlayCount);
        }

        // 在同一数据目录构造全新的 MainViewModel + PlayHistoryService，并挂起后台扫描以证明启动期元数据来自磁盘缓存
        var scanGate = new TaskCompletionSource<LibraryRootSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var session2 = CreateSession(customScanHandler: (_, _) => scanGate.Task);

        var restoreWarning = await session2.Main.InitializeAsync();
        Assert.Null(restoreWarning);

        var neverPlayed2 = session2.Main.Playlists.Playlists.Single(p => p.Id == neverPlayedId);
        var mostPlayed2 = session2.Main.Playlists.Playlists.Single(p => p.SmartRule?.Preset == SmartPlaylistPreset.MostPlayed);

        // 1) SmartRule 与磁盘库缓存元数据完整恢复
        Assert.Equal(new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed), neverPlayed2.SmartRule);
        Assert.Equal("Track One", neverPlayed2.Queue[0].Title);
        Assert.Equal("Artist Alpha", neverPlayed2.Queue[0].Artist);
        Assert.Equal("Album Prime", neverPlayed2.Queue[0].Album);

        // 非活跃的 MostPlayed 已按重启恢复的 play-history.json 求值出 Track 1
        Assert.Equal([_track1Path], mostPlayed2.Queue.Select(t => t.FilePath));

        // 2) Review Focus #2：断点续播待命态（State == Stopped, CurrentTrack != null）必须冻结，不剔除已播过的 Track 1
        Assert.Equal(PlayState.Stopped, session2.PlayerService.State);
        Assert.Equal(_track1Path, session2.PlayerService.CurrentTrack?.FilePath);
        Assert.Equal(TimeSpan.FromSeconds(42), session2.PlayerService.Position);
        Assert.Equal([_track1Path, _track2Path, _track3Path], neverPlayed2.Queue.Select(t => t.FilePath));
        Assert.Equal(0, neverPlayed2.CurrentIndex);

        // 放行后台库扫描，待命态冻结依旧稳固
        scanGate.TrySetResult(new LibraryRootSnapshot(
            _musicDir,
            _libraryEntries,
            IsUnavailable: false,
            CacheWriteFailed: false,
            Array.Empty<string>(),
            Array.Empty<string>()));

        // 3) 用户按播放继续收听期间保持冻结；真正按停止进入 Stopped 后挂起刷新立即执行并干净剔除 Track 1
        session2.Main.PlayFromTransport();
        Assert.Equal(PlayState.Playing, session2.PlayerService.State);
        Assert.Equal([_track1Path, _track2Path, _track3Path], neverPlayed2.Queue.Select(t => t.FilePath));

        session2.Main.StopFromTransport();
        Assert.Equal(PlayState.Stopped, session2.PlayerService.State);
        Assert.Equal([_track2Path, _track3Path], neverPlayed2.Queue.Select(t => t.FilePath));
        Assert.Equal(-1, neverPlayed2.CurrentIndex);
    }

    [Fact]
    public void PlaylistsSidebarView_XamlContract_WiresSmartPlaylistIconAndEditRuleContextMenu()
    {
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var doc = LoadViewXaml("Views/Controls/PlaylistsSidebarView.xaml");

        var musicNotePath = doc.Descendants(p + "Path")
            .Single(e => (string?)e.Attribute("Data") == "{StaticResource Icon.MusicNote}");
        Assert.Contains(
            musicNotePath.Descendants(p + "DataTrigger"),
            dt => (string?)dt.Attribute("Binding") == "{Binding IsSmartPlaylist}"
                && (string?)dt.Attribute("Value") == "True"
                && dt.Elements(p + "Setter").Any(s =>
                    (string?)s.Attribute("Property") == "Visibility" && (string?)s.Attribute("Value") == "Collapsed"));

        var smartIconPath = doc.Descendants(p + "Path")
            .SingleOrDefault(e => (string?)e.Attribute("Data") == "{StaticResource Icon.SmartPlaylist}");
        Assert.NotNull(smartIconPath);
        Assert.Equal("13", (string?)smartIconPath.Attribute("Width"));
        Assert.Equal("13", (string?)smartIconPath.Attribute("Height"));

        var smartTriggers = smartIconPath.Descendants(p + "DataTrigger").ToList();
        int visibleIdx = smartTriggers.FindIndex(dt =>
            (string?)dt.Attribute("Binding") == "{Binding IsSmartPlaylist}" && (string?)dt.Attribute("Value") == "True");
        int scanningIdx = smartTriggers.FindIndex(dt =>
            (string?)dt.Attribute("Binding") == "{Binding IsScanning}" && (string?)dt.Attribute("Value") == "True");
        Assert.True(visibleIdx >= 0, "Expected IsSmartPlaylist == True DataTrigger on Icon.SmartPlaylist.");
        Assert.True(scanningIdx > visibleIdx, "Expected IsScanning == True DataTrigger after IsSmartPlaylist trigger.");

        var listBox = doc.Descendants(p + "ListBox").Single();
        Assert.Equal("Extended", (string?)listBox.Attribute("SelectionMode"));
        Assert.Equal("PlaylistList_KeyDown", (string?)listBox.Attribute("KeyDown"));
        Assert.Contains(
            listBox.Descendants(p + "EventSetter"),
            es => (string?)es.Attribute("Event") == "PreviewMouseRightButtonDown"
                && (string?)es.Attribute("Handler") == "PlaylistItem_PreviewMouseRightButtonDown");

        var contextMenu = doc.Descendants(p + "ContextMenu").Single();
        Assert.Equal("PlaylistContextMenu_Opened", (string?)contextMenu.Attribute("Opened"));

        var menuItems = contextMenu.Elements(p + "MenuItem").ToList();
        Assert.Equal(4, menuItems.Count);
        Assert.Equal("EditSmartRule", (string?)menuItems[0].Attribute("Tag"));
        Assert.Equal("编辑智能规则…", (string?)menuItems[0].Attribute("Header"));
        Assert.Equal("EditSmartPlaylistRule_Click", (string?)menuItems[0].Attribute("Click"));
        Assert.Equal("ScanReplayGain", (string?)menuItems[1].Attribute("Tag"));
        Assert.Equal("扫描歌单响度", (string?)menuItems[1].Attribute("Header"));
        Assert.Equal("RevealFolder", (string?)menuItems[2].Attribute("Tag"));
        Assert.Equal("在资源管理器中显示", (string?)menuItems[2].Attribute("Header"));
        Assert.Equal("RevealPlaylistFolder_Click", (string?)menuItems[2].Attribute("Click"));
        Assert.Equal("Delete", (string?)menuItems[3].Attribute("Tag"));
        Assert.Equal("删除歌单", (string?)menuItems[3].Attribute("Header"));
        Assert.Equal("DeleteSelectedPlaylists_Click", (string?)menuItems[3].Attribute("Click"));
    }

    [Fact]
    public void PlaylistView_XamlContract_WiresToolbarReadOnlyControlsAndSmartEmptyStateOverlay()
    {
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var doc = LoadViewXaml("Views/Controls/PlaylistView.xaml");

        foreach (var buttonName in new[] { "AddTrackButton", "ImportFolderButton", "ImportListButton", "ClearQueueButton" })
        {
            var btn = doc.Descendants(p + "Button").Single(e => (string?)e.Attribute(x + "Name") == buttonName);
            bool hiddenByCanEditBinding = ((string?)btn.Attribute("Visibility"))?.Contains("CanEditTracks", StringComparison.Ordinal) == true;
            bool hiddenBySmartTrigger = btn.Descendants(p + "DataTrigger").Any(dt =>
                (string?)dt.Attribute("Binding") == "{Binding IsSmartPlaylist}" && (string?)dt.Attribute("Value") == "True");
            Assert.True(hiddenByCanEditBinding || hiddenBySmartTrigger, $"{buttonName} must hide when IsSmartPlaylist is True.");
        }

        var exportBtn = doc.Descendants(p + "Button").Single(e => (string?)e.Attribute(x + "Name") == "ExportListButton");
        Assert.Null(exportBtn.Attribute("Visibility"));

        var refreshSmart = doc.Descendants(p + "Button").SingleOrDefault(e => (string?)e.Attribute(x + "Name") == "RefreshSmartButton");
        Assert.NotNull(refreshSmart);
        Assert.Equal("刷新智能歌单", (string?)refreshSmart.Attribute("ToolTip"));
        Assert.Equal("刷新智能歌单", (string?)refreshSmart.Attribute("AutomationProperties.Name"));
        Assert.Equal("{Binding IsSmartPlaylist, Converter={StaticResource BoolToVisibility}}", (string?)refreshSmart.Attribute("Visibility"));

        var editSmart = doc.Descendants(p + "Button").SingleOrDefault(e => (string?)e.Attribute(x + "Name") == "EditSmartRuleButton");
        Assert.NotNull(editSmart);
        Assert.Equal("编辑智能规则", (string?)editSmart.Attribute("ToolTip"));
        Assert.Equal("编辑智能规则", (string?)editSmart.Attribute("AutomationProperties.Name"));
        Assert.Equal("{Binding IsSmartPlaylist, Converter={StaticResource BoolToVisibility}}", (string?)editSmart.Attribute("Visibility"));
        Assert.Equal("EditSmartRuleButton_Click", (string?)editSmart.Attribute("Click"));

        // 表头 5 列为整列可点 Border 容器（普通与智能歌单均支持点击排序），且各自包含 PART_SortIndicator 箭头
        var headerCells = doc.Descendants(p + "Border")
            .Where(b => (string?)b.Attribute("MouseLeftButtonDown") == "Header_Click")
            .ToList();
        Assert.Equal(5, headerCells.Count);
        Assert.Equal(
            ["TrackNumber", "Title", "Artist", "Album", "Duration"],
            headerCells.Select(b => (string?)b.Attribute("Tag")).ToArray());
        Assert.All(headerCells, cell =>
        {
            var col = (string?)cell.Attribute("Tag");
            Assert.Contains(cell.Descendants(p + "TextBlock"),
                tb => (string?)tb.Attribute(x + "Name") == $"PART_SortIndicator_{col}");
        });

        // 行删除 × 按钮在智能歌单下折叠且不可命中
        var removeBtn = doc.Descendants(p + "Button").Single(e => (string?)e.Attribute("Click") == "RemoveButton_Click");
        Assert.Contains(
            removeBtn.Descendants(p + "DataTrigger"),
            dt => ((string?)dt.Attribute("Binding"))?.Contains("DataContext.IsSmartPlaylist", StringComparison.Ordinal) == true
                && (string?)dt.Attribute("Value") == "True"
                && dt.Elements(p + "Setter").Any(s => (string?)s.Attribute("Property") == "Visibility" && (string?)s.Attribute("Value") == "Collapsed")
                && dt.Elements(p + "Setter").Any(s => (string?)s.Attribute("Property") == "IsHitTestVisible" && (string?)s.Attribute("Value") == "False"));

        // 空状态浮层位于 QueueListBorder 内
        var queueBorder = doc.Descendants(p + "Border").Single(e => (string?)e.Attribute(x + "Name") == "QueueListBorder");
        var overlay = queueBorder.Descendants(p + "TextBlock")
            .SingleOrDefault(tb => (string?)tb.Attribute("Text") == "{Binding SmartEmptyStateText}");
        Assert.NotNull(overlay);
        Assert.Equal("False", (string?)overlay.Attribute("IsHitTestVisible"));
        Assert.Equal("{Binding ShowSmartEmptyState, Converter={StaticResource BoolToVisibility}}", (string?)overlay.Attribute("Visibility"));
    }

    [Fact]
    public void AddToPlaylistDialog_XamlContract_DisablesSmartPlaylistRowsWithTooltipAndSubtitle()
    {
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var doc = LoadViewXaml("Views/Dialogs/AddToPlaylistDialog.xaml");

        const string expectedTooltip = "智能歌单由规则自动生成，不能手动加入";

        var itemContainerStyle = doc.Descendants(p + "ListBox.ItemContainerStyle").Single();
        var itemTrigger = itemContainerStyle.Descendants(p + "DataTrigger")
            .SingleOrDefault(dt => (string?)dt.Attribute("Binding") == "{Binding IsSmartPlaylist}" && (string?)dt.Attribute("Value") == "True");
        Assert.NotNull(itemTrigger);
        Assert.Contains(itemTrigger.Elements(p + "Setter"), s => (string?)s.Attribute("Property") == "IsEnabled" && (string?)s.Attribute("Value") == "False");
        Assert.Contains(itemTrigger.Elements(p + "Setter"), s => (string?)s.Attribute("Property") == "Opacity" && (string?)s.Attribute("Value") == "0.45");
        Assert.Contains(itemTrigger.Elements(p + "Setter"), s => (string?)s.Attribute("Property") == "ToolTip" && (string?)s.Attribute("Value") == expectedTooltip);
        Assert.Contains(itemTrigger.Elements(p + "Setter"), s => (string?)s.Attribute("Property") == "ToolTipService.ShowOnDisabled" && (string?)s.Attribute("Value") == "True");

        var nameBlock = doc.Descendants(p + "TextBlock")
            .Single(tb => (string?)tb.Attribute("Text") == "{Binding Name}");
        var nameTrigger = nameBlock.Descendants(p + "DataTrigger")
            .SingleOrDefault(dt => (string?)dt.Attribute("Binding") == "{Binding IsSmartPlaylist}" && (string?)dt.Attribute("Value") == "True");
        Assert.NotNull(nameTrigger);
        Assert.Contains(nameTrigger.Elements(p + "Setter"), s => (string?)s.Attribute("Property") == "ToolTip" && (string?)s.Attribute("Value") == expectedTooltip);
        Assert.Contains(nameTrigger.Elements(p + "Setter"), s => (string?)s.Attribute("Property") == "ToolTipService.ShowOnDisabled" && (string?)s.Attribute("Value") == "True");

        var subtitleBlock = doc.Descendants(p + "TextBlock")
            .SingleOrDefault(tb => (string?)tb.Attribute("Text") == "智能歌单 · 由规则自动生成");
        Assert.NotNull(subtitleBlock);
        Assert.Equal("11", (string?)subtitleBlock.Attribute("FontSize"));
        Assert.Contains(
            subtitleBlock.Descendants(p + "DataTrigger"),
            dt => (string?)dt.Attribute("Binding") == "{Binding IsSmartPlaylist}"
                && (string?)dt.Attribute("Value") == "True"
                && dt.Elements(p + "Setter").Any(s => (string?)s.Attribute("Property") == "Visibility" && (string?)s.Attribute("Value") == "Visible"));
    }

    [Fact]
    public async Task EndToEnd_SmartPlaylistHeaderSort_SurvivesRefreshAndRestart_AndThirdClickRestoresRuleDefault()
    {
        await SeedLibrarySettingsAndCacheAsync();
        await using var session1 = CreateSession();
        await session1.Main.InitializeAsync();

        // track3 播放 2 次，track1 播放 1 次 → MostPlayed 默认顺序为 [track3("Track Three"), track1("Track One")]
        session1.History.RecordCompletedPlay(_track3Path, _clock.GetUtcNow().UtcDateTime.AddMinutes(-2));
        session1.History.RecordCompletedPlay(_track3Path, _clock.GetUtcNow().UtcDateTime.AddMinutes(-1));
        session1.History.RecordCompletedPlay(_track1Path, _clock.GetUtcNow().UtcDateTime);

        var mostPlayed = session1.Main.Playlists.CreateSmartPlaylist(
            "最常播放",
            new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 25));
        Assert.Equal([_track3Path, _track1Path], mostPlayed.Queue.Select(t => t.FilePath));
        Assert.Null(mostPlayed.SortColumn);

        // 第 1 次点击 Title 表头 → 升序 ["Track One", "Track Three"]
        mostPlayed.SortBy("Title");
        Assert.Equal([_track1Path, _track3Path], mostPlayed.Queue.Select(t => t.FilePath));
        Assert.Equal("Title", mostPlayed.SortColumn);
        Assert.Equal(System.ComponentModel.ListSortDirection.Ascending, mostPlayed.SortDirection);

        // 手动刷新保持 Title 升序
        await session1.Main.Playlists.RefreshPlaylistCommand.ExecuteAsync(mostPlayed);
        Assert.Equal([_track1Path, _track3Path], mostPlayed.Queue.Select(t => t.FilePath));

        // 退出并重启后保留 Title 升序
        await session1.Main.CleanupAsync();

        await using var session2 = CreateSession();
        await session2.Main.InitializeAsync();
        var restored = session2.Main.Playlists.Playlists.Single(p => p.Name == "最常播放");
        Assert.Equal("Title", restored.SortColumn);
        Assert.Equal([_track1Path, _track3Path], restored.Queue.Select(t => t.FilePath));

        // 第 2 次点击 → 降序 ["Track Three", "Track One"]
        restored.SortBy("Title");
        Assert.Equal([_track3Path, _track1Path], restored.Queue.Select(t => t.FilePath));
        Assert.Equal(System.ComponentModel.ListSortDirection.Descending, restored.SortDirection);

        // 第 3 次点击 → 清除表头排序，恢复 MostPlayed 默认按播放次数降序 [track3, track1]
        restored.SortBy("Title");
        Assert.Null(restored.SortColumn);
        Assert.Null(restored.SmartRule!.SortColumn);
        Assert.Equal([_track3Path, _track1Path], restored.Queue.Select(t => t.FilePath));
    }

    private static XDocument LoadViewXaml(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "D-player.slnf")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        var fullPath = Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(fullPath), $"Expected XAML file does not exist: {relativePath}");
        return XDocument.Load(fullPath);
    }

    private async Task SeedLibrarySettingsAndCacheAsync()
    {
        using var settings = new JsonSettingsPersistence(_dataPaths);
        await settings.UpdateAsync(s => s with { LibraryFolders = [_musicDir] });

        using var cache = new JsonLibraryCache(_dataPaths);
        await cache.SaveAsync(_musicDir, _libraryEntries);
    }

    private HarnessSession CreateSession(
        Func<string, LibraryScanLease, Task<LibraryRootSnapshot>>? customScanHandler = null)
    {
        var playerService = new ControllablePlaybackService();
        var settings = new JsonSettingsPersistence(_dataPaths);
        var playlistService = new JsonPlaylistService(_dataPaths);
        var libraryCache = new JsonLibraryCache(_dataPaths);
        var historyStore = new JsonPlayHistoryStore(_dataPaths);
        var historyService = new PlayHistoryService(historyStore, playerService, _clock);

        var metadataReader = CreateMetadataReader();
        var fileDialog = Substitute.For<IFileDialogService>();
        var playlistFiles = new PlaylistFileService();
        var watcher = Substitute.For<ILibraryWatcher>();
        watcher.ReplaceRootsAsync(Arg.Any<long>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()));

        var rootScanner = Substitute.For<ILibraryRootScanner>();
        rootScanner.ScanAsync(Arg.Any<string>(), Arg.Any<LibraryScanLease>())
            .Returns(ci =>
            {
                var root = ci.ArgAt<string>(0);
                var lease = ci.ArgAt<LibraryScanLease>(1);
                if (customScanHandler is not null)
                    return customScanHandler(root, lease);

                return SaveAndReturnSnapshotAsync(libraryCache, root, _libraryEntries);
            });

        var playerVm = new PlayerViewModel(
            playerService,
            settings,
            Options.Create(new AppSettings { DefaultVolume = 0.5f }));
        var playlistsVm = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, playerService, fileDialog, metadataReader, playlistFiles),
            playerService,
            fileDialog,
            Substitute.For<ILibraryScannerService>(),
            libraryCache,
            metadataReader,
            playlistFiles,
            rootScanner);
        var libraryVm = new LibraryViewModel(
            settings,
            rootScanner,
            libraryCache,
            metadataReader,
            playlistsVm,
            watcher,
            _clock);
        var mainVm = new MainViewModel(
            playerVm,
            playlistsVm,
            libraryVm,
            playerService,
            playlistService,
            settings,
            playHistoryService: historyService,
            clock: _clock);

        return new HarnessSession(
            mainVm,
            playerService,
            historyService,
            historyStore,
            playlistService,
            libraryCache,
            settings);
    }

    private static async Task<LibraryRootSnapshot> SaveAndReturnSnapshotAsync(
        JsonLibraryCache cache,
        string root,
        IReadOnlyList<LibraryCacheEntry> entries)
    {
        await cache.SaveAsync(root, entries);
        return new LibraryRootSnapshot(
            root,
            entries,
            IsUnavailable: false,
            CacheWriteFailed: false,
            Array.Empty<string>(),
            Array.Empty<string>());
    }

    private ITrackMetadataReader CreateMetadataReader()
    {
        var byPath = _libraryEntries.ToDictionary(
            e => e.FilePath,
            e => new Track(
                e.FilePath,
                e.Title,
                e.Artist,
                e.Album,
                e.Genre,
                e.Year,
                e.SampleRate,
                AlbumArt: null,
                e.Duration,
                e.TrackNumber,
                e.DiscNumber),
            StringComparer.OrdinalIgnoreCase);

        var reader = Substitute.For<ITrackMetadataReader>();
        reader.CreateFallback(Arg.Any<string>())
            .Returns(ci =>
            {
                var path = ci.ArgAt<string>(0);
                return new Track(
                    path,
                    Path.GetFileNameWithoutExtension(path),
                    Artist: null,
                    Album: null,
                    Genre: null,
                    Year: null,
                    SampleRate: null,
                    AlbumArt: null,
                    Duration: TrackDuration,
                    TrackNumber: null);
            });
        reader.ReadAsync(Arg.Any<string>())
            .Returns(ci =>
            {
                var path = ci.ArgAt<string>(0);
                return Task.FromResult(byPath.TryGetValue(path, out var track)
                    ? track
                    : reader.CreateFallback(path));
            });
        return reader;
    }

    private static LibraryCacheEntry MakeCacheEntry(
        string path,
        string title,
        string artist,
        string album,
        int trackNumber) =>
        new(
            FilePath: path,
            Title: title,
            Artist: artist,
            Album: album,
            Genre: "Pop",
            Year: 2025,
            Duration: TrackDuration,
            SampleRate: 48000,
            TrackNumber: trackNumber,
            DiscNumber: 1,
            SourceStampTicks: 123456);

    private sealed class HarnessSession(
        MainViewModel main,
        ControllablePlaybackService playerService,
        PlayHistoryService history,
        JsonPlayHistoryStore historyStore,
        JsonPlaylistService playlistService,
        JsonLibraryCache libraryCache,
        JsonSettingsPersistence settings) : IAsyncDisposable
    {
        public MainViewModel Main { get; } = main;
        public ControllablePlaybackService PlayerService { get; } = playerService;
        public PlayHistoryService History { get; } = history;
        public JsonPlayHistoryStore HistoryStore { get; } = historyStore;

        public async ValueTask DisposeAsync()
        {
            await Main.CleanupAsync();
            History.Dispose();
            HistoryStore.Dispose();
            playlistService.Dispose();
            libraryCache.Dispose();
            settings.Dispose();
            PlayerService.Dispose();
        }
    }

    private sealed class ControllablePlaybackService : IPlaybackService
    {
        public PlayState State { get; private set; } = PlayState.Stopped;
        public Track? CurrentTrack { get; private set; }
        public Track? ArmedNextTrack { get; private set; }
        public TimeSpan Position { get; private set; }
        public TimeSpan Duration { get; private set; }
        public float Volume { get; set; } = 0.5f;
        public bool IsOutputUnavailable => false;
        public SpectrumConfig SpectrumConfig { get; set; } = new();
        public EqualizerConfig EqualizerConfig { get; set; } = EqualizerConfig.Create(false, 0f, null, null);

        public event Action<PlayState>? StateChanged;
        public event Action<TimeSpan>? PositionChanged;
        public event Action<TimeSpan>? DurationChanged;
        public event Action<Track?>? TrackChanged;
        public event Action<string>? PlaybackError { add { } remove { } }
        public event Action<string>? OutputDeviceError { add { } remove { } }
        public event Action? TrackEnded;
        public event Action<Track>? GaplessTransitioned;
        public event Action<float[]>? SpectrumDataAvailable { add { } remove { } }

        public Task LoadAsync(Track track, bool attachOutput = true)
        {
            ArgumentNullException.ThrowIfNull(track);
            ArmedNextTrack = null;
            CurrentTrack = track;
            Position = TimeSpan.Zero;
            Duration = track.Duration > TimeSpan.Zero ? track.Duration : TrackDuration;
            SetState(PlayState.Stopped);
            PositionChanged?.Invoke(TimeSpan.Zero);
            DurationChanged?.Invoke(Duration);
            TrackChanged?.Invoke(track);
            return Task.CompletedTask;
        }

        public Task SwitchOutputAsync(bool attachOutput = true) => Task.CompletedTask;

        public void Play()
        {
            if (CurrentTrack is not null)
                SetState(PlayState.Playing);
        }

        public void Pause()
        {
            if (State == PlayState.Playing)
                SetState(PlayState.Paused);
        }

        public void Stop()
        {
            Position = TimeSpan.Zero;
            SetState(PlayState.Stopped);
            PositionChanged?.Invoke(TimeSpan.Zero);
        }

        public void Unload()
        {
            ArmedNextTrack = null;
            CurrentTrack = null;
            Position = TimeSpan.Zero;
            Duration = TimeSpan.Zero;
            SetState(PlayState.Stopped);
            TrackChanged?.Invoke(null);
        }

        public void Seek(TimeSpan position)
        {
            Position = position;
            PositionChanged?.Invoke(position);
        }

        public Task SetNextTrackAsync(Track? track)
        {
            ArmedNextTrack = track;
            return Task.CompletedTask;
        }

        public void AdvanceContinuousProgressToSeconds(int targetSeconds)
        {
            int currentSec = (int)Math.Floor(Position.TotalSeconds);
            for (int sec = currentSec + 1; sec <= targetSeconds; sec++)
            {
                Position = TimeSpan.FromSeconds(sec);
                PositionChanged?.Invoke(Position);
            }
        }

        public void RaiseNaturalTrackEnded() => TrackEnded?.Invoke();

        public void RaiseGaplessTransitionToArmedNext()
        {
            var next = ArmedNextTrack ?? throw new InvalidOperationException("No armed next track for gapless transition.");
            ArmedNextTrack = null;
            CurrentTrack = next;
            Position = TimeSpan.Zero;
            Duration = next.Duration > TimeSpan.Zero ? next.Duration : TrackDuration;
            PositionChanged?.Invoke(TimeSpan.Zero);
            DurationChanged?.Invoke(Duration);
            TrackChanged?.Invoke(next);
            GaplessTransitioned?.Invoke(next);
        }

        public void Dispose()
        {
        }

        private void SetState(PlayState newState)
        {
            if (State == newState)
                return;
            State = newState;
            StateChanged?.Invoke(newState);
        }
    }
}
