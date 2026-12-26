using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
/// Phase 43 Task 3: SmartPlaylistCoordinator 生命周期、冻结/解冻、防抖刷新、回填钩子与活跃曲目淘汰无缝衔接测试。
/// </summary>
public sealed class SmartPlaylistCoordinatorTests : IDisposable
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
    private readonly FakePlayHistoryService _playHistory = new();
    private readonly List<Track?> _setNextCalls = new();

    private readonly string _rootDir;
    private readonly string _trackAPath;
    private readonly string _trackBPath;
    private readonly string _trackCPath;

    private PlayState _currentState = PlayState.Stopped;
    private Track? _currentTrack;
    private AppSettings _currentSettings = new();
    private IReadOnlyList<LibraryCacheEntry> _cachedEntries = Array.Empty<LibraryCacheEntry>();
    private Func<string, LibraryScanLease, Task<LibraryRootSnapshot>> _scanHandler = static (root, _) =>
        Task.FromResult(new LibraryRootSnapshot(
            root,
            Array.Empty<LibraryCacheEntry>(),
            IsUnavailable: false,
            CacheWriteFailed: false,
            Array.Empty<string>(),
            Array.Empty<string>()));

    public SmartPlaylistCoordinatorTests()
    {
        _clock.Advance(TimeSpan.FromDays(20000)); // ~2024-10-04 UTC

        _rootDir = Path.Combine(Path.GetTempPath(), $"dplayer-smart-coord-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_rootDir);
        _trackAPath = Path.Combine(_rootDir, "a.flac");
        _trackBPath = Path.Combine(_rootDir, "b.flac");
        _trackCPath = Path.Combine(_rootDir, "c.flac");
        File.WriteAllBytes(_trackAPath, [0]);
        File.WriteAllBytes(_trackBPath, [0]);
        File.WriteAllBytes(_trackCPath, [0]);

        _player.State.Returns(_ => _currentState);
        _player.CurrentTrack.Returns(_ => _currentTrack);
        _player.LoadAsync(Arg.Any<Track>(), Arg.Any<bool>())
            .Returns(ci =>
            {
                _currentTrack = ci.ArgAt<Track>(0);
                SetPlayerState(PlayState.Stopped);
                return Task.CompletedTask;
            });
        _player.When(p => p.Play()).Do(_ => SetPlayerState(PlayState.Playing));
        _player.When(p => p.Pause()).Do(_ => SetPlayerState(PlayState.Paused));
        _player.When(p => p.Stop()).Do(_ => SetPlayerState(PlayState.Stopped));
        _player.When(p => p.Unload()).Do(_ =>
        {
            _currentTrack = null;
            SetPlayerState(PlayState.Stopped);
            _player.TrackChanged += Raise.Event<Action<Track?>>((Track?)null);
        });
        _player.SetNextTrackAsync(Arg.Any<Track?>())
            .Returns(ci =>
            {
                _setNextCalls.Add(ci.ArgAt<Track?>(0));
                return Task.CompletedTask;
            });

        _settings.LoadAsync().Returns(_ => Task.FromResult(_currentSettings));
        _settings.UpdateAsync(Arg.Do<Func<AppSettings, AppSettings>>(f => _currentSettings = f(_currentSettings)))
            .Returns(Task.CompletedTask);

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
        _metadataReader.ReadAsync(Arg.Any<string>())
            .Returns(ci => Task.FromResult(MakeTrack(ci.ArgAt<string>(0), Path.GetFileNameWithoutExtension(ci.ArgAt<string>(0)))));

        _cache.LoadAsync(Arg.Any<string>())
            .Returns(_ => Task.FromResult<IReadOnlyList<LibraryCacheEntry>>(_cachedEntries));
        _rootScanner.ScanAsync(Arg.Any<string>(), Arg.Any<LibraryScanLease>())
            .Returns(ci => _scanHandler(ci.ArgAt<string>(0), ci.ArgAt<LibraryScanLease>(1)));
        _watcher.ReplaceRootsAsync(Arg.Any<long>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()));

        _currentSettings = new AppSettings { LibraryFolders = [_rootDir] };
        _cachedEntries =
        [
            MakeCacheEntry(_trackAPath, "Alpha", "Artist 1", trackNo: 1),
            MakeCacheEntry(_trackBPath, "Beta", "Artist 1", trackNo: 2),
            MakeCacheEntry(_trackCPath, "Gamma", "Artist 1", trackNo: 3),
        ];
        _scanHandler = (root, _) => Task.FromResult(new LibraryRootSnapshot(
            root,
            _cachedEntries,
            IsUnavailable: false,
            CacheWriteFailed: false,
            Array.Empty<string>(),
            Array.Empty<string>()));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_rootDir))
                Directory.Delete(_rootDir, recursive: true);
        }
        catch
        {
            // 测试临时目录清理最佳努力
        }
    }

    private void SetPlayerState(PlayState newState)
    {
        if (_currentState == newState)
            return;
        _currentState = newState;
        _player.StateChanged += Raise.Event<Action<PlayState>>(newState);
    }

    private static Track MakeTrack(string path, string title, byte[]? art = null, int trackNo = 1) =>
        new(path, title, "Artist 1", "Album 1", null, 2024, 48000, art, TimeSpan.FromSeconds(180), trackNo, 1);

    private static LibraryCacheEntry MakeCacheEntry(string path, string title, string artist = "Artist 1", int trackNo = 1) =>
        new(
            FilePath: path,
            Title: title,
            Artist: artist,
            Album: "Album 1",
            Genre: null,
            Year: 2024,
            Duration: TimeSpan.FromSeconds(180),
            SampleRate: 48000,
            TrackNumber: trackNo,
            DiscNumber: 1,
            SourceStampTicks: 100);

    private MainViewModel CreateMainVm(
        IPlayHistoryService? playHistory = null,
        bool useDefaultFakeHistory = true,
        ITrackMetadataReader? containerMetadataReader = null)
    {
        var reader = containerMetadataReader ?? _metadataReader;
        var playlists = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, reader, _playlistFiles),
            _player,
            _fileDialog,
            Substitute.For<ILibraryScannerService>(),
            _cache,
            reader,
            _playlistFiles,
            _rootScanner);
        var library = new LibraryViewModel(
            _settings,
            _rootScanner,
            _cache,
            _metadataReader,
            playlists,
            _watcher,
            _clock);
        var playerVm = new PlayerViewModel(
            _player,
            _settings,
            Options.Create(new AppSettings { DefaultVolume = 0.5f }));

        return new MainViewModel(
            playerVm,
            playlists,
            library,
            _player,
            _playlistService,
            _settings,
            playHistoryService: useDefaultFakeHistory ? (playHistory ?? _playHistory) : null,
            clock: _clock);
    }

    // —— 1. 空 IPlayHistoryService 容错 ——

    [Fact]
    public async Task NullPlayHistoryService_EvaluatesAgainstEmptyHistoryWithoutThrowing()
    {
        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            Playlists =
            [
                new Playlist(
                    "s1",
                    "全部曲库",
                    Array.Empty<string>(),
                    -1,
                    false,
                    RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary)),
            ],
            CurrentPlaylistId = "s1",
        }));

        var main = CreateMainVm(useDefaultFakeHistory: false);
        await main.InitializeAsync();

        var smart = Assert.Single(main.Playlists.Playlists);
        Assert.Equal([_trackAPath, _trackBPath, _trackCPath], smart.Queue.Select(t => t.FilePath));
        await main.CleanupAsync();
    }

    // —— 2. 启动顺序与断点续播待命冻结（Review Focus #2） ——

    [Fact]
    public async Task Startup_ResumedStandbySmartPlaylist_StaysFrozenUntilPlayThenStop_WhileInactiveSmartPlaylistRefreshesImmediately()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        // trackA 已播放过 3 次，不再满足 NeverPlayed；但上次退出时正在 NeverPlayed 歌单里播 trackA！
        _playHistory.SetEntry(_trackAPath, new PlayHistoryEntry(3, now.AddMinutes(-10), now.AddDays(-5)));
        _playHistory.SetEntry(_trackCPath, new PlayHistoryEntry(5, now.AddMinutes(-5), now.AddDays(-5)));

        // 控制后台扫描挂起，验证仅靠 InitializeAsync 阶段即可完成缓存回填、续播就位与非活跃歌单求值
        var scanTcs = new TaskCompletionSource<LibraryRootSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        _scanHandler = (_, _) => scanTcs.Task;

        _currentSettings = new AppSettings
        {
            LibraryFolders = [_rootDir],
            LastPlayedPath = _trackAPath,
            LastPlayedPositionSeconds = 48,
        };

        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            Playlists =
            [
                new Playlist(
                    "smart-active",
                    "未播歌单",
                    [_trackAPath, _trackBPath],
                    0,
                    false,
                    RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed)),
                new Playlist(
                    "smart-inactive",
                    "最常播放",
                    Array.Empty<string>(),
                    -1,
                    false,
                    RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 25)),
            ],
            CurrentPlaylistId = "smart-active",
        }));

        var containerReader = Substitute.For<ITrackMetadataReader>();
        containerReader.CreateFallback(Arg.Any<string>())
            .Returns(ci => _metadataReader.CreateFallback(ci.ArgAt<string>(0)));
        containerReader.ReadAsync(Arg.Any<string>())
            .Returns(ci => _metadataReader.ReadAsync(ci.ArgAt<string>(0)));

        var main = CreateMainVm(containerMetadataReader: containerReader);
        var warning = await main.InitializeAsync();

        Assert.Null(warning);
        Assert.Equal(1, _playHistory.EnsureInitializedCalls);
        Assert.Contains(_playHistory.SnapshotCalls, c => c.CompleteBackfill == false && c.TrackCount == 3);

        var activeSmart = main.Playlists.Playlists[0];
        var inactiveSmart = main.Playlists.Playlists[1];

        // 1) 活跃待命续播歌单必须冻结：保留原保存队列 [A, B] 与 CurrentIndex == 0，且已用缓存回填标题
        Assert.Equal([_trackAPath, _trackBPath], activeSmart.Queue.Select(t => t.FilePath));
        Assert.Equal(0, activeSmart.CurrentIndex);
        Assert.Equal("Alpha", activeSmart.Queue[0].Title);
        Assert.Equal(_trackAPath, _player.CurrentTrack?.FilePath);
        Assert.Equal(PlayState.Stopped, _player.State);

        // 2) 非活跃智能歌单在启动时立即按最新历史求值：[C(5次), A(3次)]
        Assert.Equal([_trackCPath, _trackAPath], inactiveSmart.Queue.Select(t => t.FilePath));

        // 3) 用户按下 Play：脱离待命态无缝转入播放态冻结，队列仍不得跳变
        _player.Play();
        Assert.Equal(PlayState.Playing, _player.State);
        Assert.Equal([_trackAPath, _trackBPath], activeSmart.Queue.Select(t => t.FilePath));
        Assert.Equal(0, activeSmart.CurrentIndex);

        // 4) 用户按下 Stop：冻结解除，挂起刷新立即落地为仅含未播放的 [B]，CurrentIndex 置 -1
        _player.Stop();
        Assert.Equal([_trackBPath], activeSmart.Queue.Select(t => t.FilePath));
        Assert.Equal(-1, activeSmart.CurrentIndex);

        scanTcs.TrySetResult(new LibraryRootSnapshot(
            _rootDir, _cachedEntries, false, false, Array.Empty<string>(), Array.Empty<string>()));
        await main.CleanupAsync();
    }

    [Fact]
    public async Task Startup_ResumedStandbySmartPlaylist_UnfreezesWhenSwitchedToAnotherPlaylistOrTrackCleared()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        _playHistory.SetEntry(_trackAPath, new PlayHistoryEntry(2, now, now));

        _currentSettings = new AppSettings
        {
            LibraryFolders = [_rootDir],
            LastPlayedPath = _trackAPath,
            LastPlayedPositionSeconds = 12,
        };

        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            Playlists =
            [
                new Playlist(
                    "smart-active",
                    "未播歌单",
                    [_trackAPath, _trackBPath],
                    0,
                    false,
                    RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed)),
                new Playlist(
                    "other",
                    "普通歌单",
                    [_trackCPath],
                    -1,
                    false,
                    RepeatMode.Off),
            ],
            CurrentPlaylistId = "smart-active",
        }));

        var main = CreateMainVm();
        await main.InitializeAsync();

        var activeSmart = main.Playlists.Playlists[0];
        Assert.Equal([_trackAPath, _trackBPath], activeSmart.Queue.Select(t => t.FilePath));

        // 切换到另一歌单后，原待命智能歌单立即解冻并补刷为 [B, C]
        main.Playlists.CurrentPlaylistId = "other";

        Assert.Equal([_trackBPath, _trackCPath], activeSmart.Queue.Select(t => t.FilePath));
        Assert.Equal(-1, activeSmart.CurrentIndex);

        await main.CleanupAsync();
    }

    [Fact]
    public async Task Startup_ResumedStandbySmartPlaylist_UnfreezesWhenTrackChangedFiresNullWithoutStateChange()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        _playHistory.SetEntry(_trackAPath, new PlayHistoryEntry(2, now, now));

        _currentSettings = new AppSettings
        {
            LibraryFolders = [_rootDir],
            LastPlayedPath = _trackAPath,
            LastPlayedPositionSeconds = 12,
        };

        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            Playlists =
            [
                new Playlist(
                    "smart-active",
                    "未播歌单",
                    [_trackAPath, _trackBPath],
                    0,
                    false,
                    RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed)),
            ],
            CurrentPlaylistId = "smart-active",
        }));

        var main = CreateMainVm();
        await main.InitializeAsync();

        var activeSmart = main.Playlists.Playlists[0];
        Assert.Equal([_trackAPath, _trackBPath], activeSmart.Queue.Select(t => t.FilePath));
        Assert.Equal(PlayState.Stopped, _player.State);

        // 待命态下 State 本就是 Stopped，Unload 不会再次触发 StateChanged，仅触发 TrackChanged(null)
        _player.Unload();

        Assert.Equal([_trackBPath, _trackCPath], activeSmart.Queue.Select(t => t.FilePath));
        Assert.Equal(-1, activeSmart.CurrentIndex);

        await main.CleanupAsync();
    }

    [Fact]
    public async Task TrackTransition_AsyncLoadTransientStopped_DoesNotPrematurelyUnfreezeActiveSmartPlaylist()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            Playlists =
            [
                new Playlist(
                    "smart-1",
                    "未播",
                    Array.Empty<string>(),
                    -1,
                    false,
                    RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed)),
            ],
            CurrentPlaylistId = "smart-1",
        }));

        var main = CreateMainVm();
        await main.InitializeAsync();
        var smart = main.Playlists.Playlists[0];

        await smart.PlayTrackAtCommand.ExecuteAsync(0);
        Assert.Equal(PlayState.Playing, _player.State);

        // 播放期间产生挂起刷新（A 被标记为已播）
        _playHistory.SetEntry(_trackAPath, new PlayHistoryEntry(1, now, now), raiseChanged: true);
        _clock.Advance(TimeSpan.FromMilliseconds(750));
        Assert.Equal([_trackAPath, _trackBPath, _trackCPath], smart.Queue.Select(t => t.FilePath));

        // 模拟切到下一首 B 时 LoadAsync 异步挂起且先把播放器置为 Stopped
        var finishLoad = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _player.LoadAsync(Arg.Is<Track>(t => t.FilePath == _trackBPath), Arg.Any<bool>())
            .Returns(async ci =>
            {
                _currentTrack = ci.ArgAt<Track>(0);
                SetPlayerState(PlayState.Stopped);
                await finishLoad.Task;
            });

        var switchTask = smart.PlayTrackAtCommand.ExecuteAsync(1);
        Assert.Equal(PlayState.Stopped, _player.State);
        // 切歌异步窗口内绝不能提前解冻冲掉队列或 CurrentIndex！
        Assert.Equal([_trackAPath, _trackBPath, _trackCPath], smart.Queue.Select(t => t.FilePath));
        Assert.Equal(1, smart.CurrentIndex);

        finishLoad.TrySetResult();
        await switchTask;

        Assert.Equal(PlayState.Playing, _player.State);
        Assert.Equal(1, smart.CurrentIndex);
        Assert.Equal(_trackBPath, _player.CurrentTrack?.FilePath);

        await main.CleanupAsync();
    }

    [Fact]
    public async Task EmptyLibraryScanCompletion_DoesNotCompleteBackfillPrematurely()
    {
        _cachedEntries = Array.Empty<LibraryCacheEntry>();
        _scanHandler = (root, _) => Task.FromResult(new LibraryRootSnapshot(
            root,
            Array.Empty<LibraryCacheEntry>(),
            IsUnavailable: false,
            CacheWriteFailed: false,
            Array.Empty<string>(),
            Array.Empty<string>()));

        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState()));
        var main = CreateMainVm();
        await main.InitializeAsync();
        await main.Library.RefreshAsync();

        Assert.NotEmpty(_playHistory.SnapshotCalls);
        Assert.DoesNotContain(_playHistory.SnapshotCalls, c => c.CompleteBackfill);

        await main.CleanupAsync();
    }

    // —— 3. 自动触发器：750ms 防抖、冻结延迟、无变化免抖动与后台扫描回填 ——

    [Fact]
    public async Task HistoryChanged_DebouncesAt750ms_SkipsUnchangedChurn_AndDefersFrozenActivePlaylistUntilUnfrozen()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            Playlists =
            [
                new Playlist(
                    "smart-1",
                    "未播",
                    Array.Empty<string>(),
                    -1,
                    false,
                    RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed)),
                new Playlist(
                    "smart-2",
                    "已播",
                    Array.Empty<string>(),
                    -1,
                    false,
                    RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.Played)),
            ],
            CurrentPlaylistId = "smart-1",
        }));

        var main = CreateMainVm();
        await main.InitializeAsync();

        var neverPlayed = main.Playlists.Playlists[0];
        var played = main.Playlists.Playlists[1];
        Assert.Equal([_trackAPath, _trackBPath, _trackCPath], neverPlayed.Queue.Select(t => t.FilePath));
        Assert.Empty(played.Queue);

        // 启动播放 smart-1 的第 0 首（Alpha），使 smart-1 进入活跃播放冻结态，而 smart-2 处于非活跃态
        await neverPlayed.PlayTrackAtCommand.ExecuteAsync(0);
        Assert.Equal(PlayState.Playing, _player.State);
        Assert.Equal(0, neverPlayed.CurrentIndex);

        // 记录一次播放历史变更，验证 750ms 尾部防抖重置
        _playHistory.SetEntry(_trackAPath, new PlayHistoryEntry(1, _clock.GetUtcNow().UtcDateTime, now), raiseChanged: true);
        _clock.Advance(TimeSpan.FromMilliseconds(500));
        Assert.Empty(played.Queue); // 500ms 尚未触发

        // 500ms 时再次触发 HistoryChanged，窗口重新从 0 计 750ms
        _playHistory.SetEntry(_trackBPath, new PlayHistoryEntry(2, _clock.GetUtcNow().UtcDateTime, now), raiseChanged: true);
        _clock.Advance(TimeSpan.FromMilliseconds(500));
        Assert.Empty(played.Queue); // 距第二次变更仅 500ms，仍未触发

        _clock.Advance(TimeSpan.FromMilliseconds(250));
        // 满 750ms：非活跃 smart-2 立即更新（Played 按最近播放时间倒序：B 晚于 A 500ms）；活跃播放中的 smart-1 保持冻结不变！
        Assert.Equal([_trackBPath, _trackAPath], played.Queue.Select(t => t.FilePath));
        Assert.Equal([_trackAPath, _trackBPath, _trackCPath], neverPlayed.Queue.Select(t => t.FilePath));
        Assert.Equal(0, neverPlayed.CurrentIndex);

        // 暂停态同样保持冻结
        _player.Pause();
        _playHistory.RaiseChanged();
        _clock.Advance(TimeSpan.FromMilliseconds(750));
        Assert.Equal([_trackAPath, _trackBPath, _trackCPath], neverPlayed.Queue.Select(t => t.FilePath));

        // 无变化免抖动验证：历史未变时再次触发 HistoryChanged，不应触发 smart-2 的 CollectionChanged
        int playedCollectionChanges = 0;
        played.Queue.CollectionChanged += (_, _) => playedCollectionChanges++;
        _playHistory.RaiseChanged();
        _clock.Advance(TimeSpan.FromMilliseconds(750));
        Assert.Equal(0, playedCollectionChanges);

        // 停止播放：smart-1 解冻并立即补刷挂起更新，仅剩未播放的 Gamma
        _player.Stop();
        Assert.Equal([_trackCPath], neverPlayed.Queue.Select(t => t.FilePath));
        Assert.Equal(-1, neverPlayed.CurrentIndex);

        await main.CleanupAsync();
    }

    [Fact]
    public async Task LibraryScanCompletion_TransitionsTrueToFalse_CompletesBackfillWhenTracksNonEmpty_AndSyncsLibraryHasRoots()
    {
        var scanStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowScanFinish = new TaskCompletionSource<LibraryRootSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        _scanHandler = (root, _) =>
        {
            scanStarted.TrySetResult();
            return allowScanFinish.Task;
        };

        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            Playlists =
            [
                new Playlist(
                    "smart-1",
                    "最近添加",
                    Array.Empty<string>(),
                    -1,
                    false,
                    RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.RecentlyAdded, 30)),
            ],
            CurrentPlaylistId = "smart-1",
        }));

        var main = CreateMainVm();
        await main.InitializeAsync();
        await scanStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // 扫描完成前：只有 completeBackfillIfPending == false 的快照记录
        Assert.DoesNotContain(_playHistory.SnapshotCalls, c => c.CompleteBackfill);

        allowScanFinish.TrySetResult(new LibraryRootSnapshot(
            _rootDir,
            _cachedEntries,
            IsUnavailable: false,
            CacheWriteFailed: false,
            Array.Empty<string>(),
            Array.Empty<string>()));

        await _playHistory.WaitForCompletedBackfillCallAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Contains(_playHistory.SnapshotCalls, c => c.CompleteBackfill && c.TrackCount == 3);
        Assert.True(main.Playlists.Playlists[0].LibraryHasRoots);

        // 当用户移除全部音乐库目录时，LibraryHasRoots 同步更新为 false，空态文案切换为引导添加目录
        _currentSettings = new AppSettings { LibraryFolders = Array.Empty<string>() };
        await main.Library.RefreshIfRootsChangedAsync();

        var smart = main.Playlists.Playlists[0];
        Assert.False(smart.LibraryHasRoots);
        Assert.Empty(smart.Queue);
        Assert.Equal("先在设置中添加音乐库目录", smart.SmartEmptyStateText);

        await main.CleanupAsync();
    }

    // —— 4. 活跃智能歌单手动刷新 / 编辑规则与当前曲淘汰无缝衔接（Review Focus #3） ——

    [Fact]
    public async Task ImmediateRefresh_WhileFrozen_RetainedTrack_RemapsCurrentIndex_PreservesAlbumArt_AndUpdatesGaplessPreload()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        _playHistory.SetEntry(_trackAPath, new PlayHistoryEntry(1, now.AddMinutes(-30), now));
        _playHistory.SetEntry(_trackBPath, new PlayHistoryEntry(5, now.AddMinutes(-20), now));
        _playHistory.SetEntry(_trackCPath, new PlayHistoryEntry(10, now.AddMinutes(-10), now));

        var artA = new byte[] { 0xAA, 0xBB, 0xCC };
        _metadataReader.ReadAsync(_trackAPath)
            .Returns(Task.FromResult(MakeTrack(_trackAPath, "Alpha", art: artA, trackNo: 1)));

        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            Playlists =
            [
                new Playlist(
                    "smart-1",
                    "全部曲库",
                    Array.Empty<string>(),
                    -1,
                    false,
                    RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary)),
            ],
            CurrentPlaylistId = "smart-1",
        }));

        var main = CreateMainVm();
        await main.InitializeAsync();
        var smart = main.Playlists.Playlists[0];

        // WholeLibrary 顺序为 [A, B, C]；起播 index 0 (A)，无缝预装应为 B
        await smart.PlayTrackAtCommand.ExecuteAsync(0);
        await smart.PendingGaplessPreloadTask;
        Assert.Equal(0, smart.CurrentIndex);
        Assert.Equal(artA, smart.Queue[0].AlbumArt);
        Assert.Equal(_trackBPath, _setNextCalls.Last()?.FilePath);

        _player.ClearReceivedCalls();
        _setNextCalls.Clear();

        // 用户在播放中将规则改为 MostPlayed（顺序变为 [C(10), B(5), A(1)]，A 移到末尾 index 2），且开启列表循环
        main.Playlists.RepeatMode = RepeatMode.List;
        _setNextCalls.Clear();
        main.Playlists.UpdateSmartPlaylist(
            smart,
            "常听",
            new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 25));
        await smart.PendingGaplessPreloadTask;

        // 播放器绝不中断或重载；CurrentIndex 精确重映射到 2；A 的封面字节保留；无缝预装重算为列表循环首曲 C！
        _player.DidNotReceive().Stop();
        _player.DidNotReceive().Unload();
        await _player.DidNotReceive().LoadAsync(Arg.Any<Track>(), Arg.Any<bool>());
        Assert.Equal([_trackCPath, _trackBPath, _trackAPath], smart.Queue.Select(t => t.FilePath));
        Assert.Equal(2, smart.CurrentIndex);
        Assert.Equal(artA, smart.Queue[2].AlbumArt);
        Assert.Equal(_trackCPath, _setNextCalls.Last()?.FilePath);

        await main.CleanupAsync();
    }

    [Theory]
    [InlineData(RepeatMode.Off)]
    [InlineData(RepeatMode.One)]
    public async Task ImmediateRefresh_WhileFrozen_EvictedActiveTrack_KeepsPlaying_ArmsNewFirstTrack_AndSupportsGaplessAndTrackEndedAndNext(
        RepeatMode repeatMode)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        // A 与 B 均已播过（旧预装是 B），C 从未播放：切换 NeverPlayed 后当前曲 A 与旧预装 B 同时被淘汰，新首曲变为 C！
        _playHistory.SetEntry(_trackAPath, new PlayHistoryEntry(3, now.AddMinutes(-5), now));
        _playHistory.SetEntry(_trackBPath, new PlayHistoryEntry(1, now.AddMinutes(-2), now));

        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            Playlists =
            [
                new Playlist(
                    "smart-1",
                    "全部",
                    Array.Empty<string>(),
                    -1,
                    false,
                    RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary)),
            ],
            CurrentPlaylistId = "smart-1",
        }));

        var main = CreateMainVm();
        await main.InitializeAsync();
        var smart = main.Playlists.Playlists[0];
        main.Playlists.RepeatMode = repeatMode;

        // 起播 index 0 (A)
        await smart.PlayTrackAtCommand.ExecuteAsync(0);
        await smart.PendingGaplessPreloadTask;
        Assert.Equal(_trackAPath, _player.CurrentTrack?.FilePath);

        _player.ClearReceivedCalls();
        _setNextCalls.Clear();

        // 用户将活跃歌单改为 NeverPlayed：新结果 [C] 不包含正在播放的 A，也不包含旧预装 B！
        main.Playlists.UpdateSmartPlaylist(
            smart,
            "未播",
            new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed));
        await smart.PendingGaplessPreloadTask;

        // 1) A 继续无中断播放，CurrentIndex 置 -1
        _player.DidNotReceive().Stop();
        _player.DidNotReceive().Unload();
        Assert.Equal(_trackAPath, _player.CurrentTrack?.FilePath);
        Assert.Equal(PlayState.Playing, _player.State);
        Assert.Equal([_trackCPath], smart.Queue.Select(t => t.FilePath));
        Assert.Equal(-1, smart.CurrentIndex);

        // 2) NextTrack 仍然可用，且无缝预装已显式重装为新列表第 0 首 C（即便在 RepeatMode.One 下也推进到新列表首曲）
        Assert.True(main.Playlists.CanNextTrack);
        Assert.True(smart.NextTrackCommand.CanExecute(null));
        Assert.Equal(_trackCPath, _setNextCalls.Last()?.FilePath);

        // 3) 模拟 TrackEnded 自然播完（覆盖非无缝回退路径）：推进加载并播放新列表第 0 首 C
        _player.TrackEnded += Raise.Event<Action>();
        await smart.PendingGaplessPreloadTask;

        Assert.Equal(0, smart.CurrentIndex);
        Assert.Equal(_trackCPath, _player.CurrentTrack?.FilePath);
        Assert.Equal(PlayState.Playing, _player.State);

        await main.CleanupAsync();
    }

    [Fact]
    public async Task ImmediateRefresh_WhileFrozen_EvictedActiveTrack_SupportsGaplessTransitionAndEmptyListPreloadClear()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var trackDPath = Path.Combine(_rootDir, "d.flac");
        File.WriteAllBytes(trackDPath, [0]);
        _cachedEntries =
        [
            MakeCacheEntry(_trackAPath, "Alpha", "Artist 1", trackNo: 1),
            MakeCacheEntry(_trackBPath, "Beta", "Artist 1", trackNo: 2),
            MakeCacheEntry(_trackCPath, "Gamma", "Artist 1", trackNo: 3),
            MakeCacheEntry(trackDPath, "Delta", "Artist 1", trackNo: 4),
        ];

        // A 与 B 已播过，C 与 D 未播放
        _playHistory.SetEntry(_trackAPath, new PlayHistoryEntry(3, now.AddMinutes(-5), now));
        _playHistory.SetEntry(_trackBPath, new PlayHistoryEntry(1, now.AddMinutes(-2), now));

        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            Playlists =
            [
                new Playlist(
                    "smart-1",
                    "全部",
                    Array.Empty<string>(),
                    -1,
                    false,
                    RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary)),
            ],
            CurrentPlaylistId = "smart-1",
        }));

        var main = CreateMainVm();
        await main.InitializeAsync();
        var smart = main.Playlists.Playlists[0];

        await smart.PlayTrackAtCommand.ExecuteAsync(0);
        await smart.PendingGaplessPreloadTask;

        // 改为 NeverPlayed -> A 与旧预装 B 均被淘汰，新列表 [C, D]，无缝预装立即重装为新首曲 C
        _setNextCalls.Clear();
        main.Playlists.UpdateSmartPlaylist(
            smart,
            "未播",
            new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed));
        await smart.PendingGaplessPreloadTask;

        var armedC = _setNextCalls.Last();
        Assert.Equal(_trackCPath, armedC?.FilePath);
        Assert.Equal(-1, smart.CurrentIndex);

        // 无缝切入 C -> CurrentIndex 变为 0，预装下一首 D
        _setNextCalls.Clear();
        _currentTrack = armedC;
        _player.GaplessTransitioned += Raise.Event<Action<Track>>(armedC!);
        await smart.PendingGaplessPreloadTask;

        Assert.Equal(0, smart.CurrentIndex);
        Assert.Equal(trackDPath, _setNextCalls.Last()?.FilePath);

        // 再次编辑为 NotPlayedFor(90天) -> 结果为空列表 []：B 继续播完，但旧预装必须被清空(null)，CanNextTrack 变 false
        _setNextCalls.Clear();
        main.Playlists.UpdateSmartPlaylist(
            smart,
            "超久未听",
            new SmartPlaylistRule(SmartPlaylistPreset.NotPlayedFor, 90));
        await smart.PendingGaplessPreloadTask;

        Assert.Empty(smart.Queue);
        Assert.Equal(-1, smart.CurrentIndex);
        Assert.True(smart.ShowSmartEmptyState);
        Assert.False(main.Playlists.CanNextTrack);
        Assert.Contains(_setNextCalls, t => t is null);
        Assert.Null(_setNextCalls.Last());

        await main.CleanupAsync();
    }

    [Fact]
    public async Task ImmediateRefresh_WhileFrozen_EvictedActiveTrack_InShuffleMode_ArmsCandidateAndManualNextAdvances()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        _playHistory.SetEntry(_trackAPath, new PlayHistoryEntry(3, now.AddMinutes(-5), now));

        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            Playlists =
            [
                new Playlist(
                    "smart-1",
                    "全部",
                    Array.Empty<string>(),
                    -1,
                    false,
                    RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.WholeLibrary)),
            ],
            CurrentPlaylistId = "smart-1",
            ShuffleEnabled = true,
            RepeatMode = RepeatMode.One,
        }));

        var main = CreateMainVm();
        await main.InitializeAsync();
        var smart = main.Playlists.Playlists[0];

        await smart.PlayTrackAtCommand.ExecuteAsync(0);
        await smart.PendingGaplessPreloadTask;

        _setNextCalls.Clear();
        await main.Playlists.RefreshPlaylistCommand.ExecuteAsync(smart);
        main.Playlists.UpdateSmartPlaylist(
            smart,
            "未播",
            new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed));
        await smart.PendingGaplessPreloadTask;

        Assert.Equal(-1, smart.CurrentIndex);
        Assert.True(main.Playlists.CanNextTrack);
        var armed = _setNextCalls.Last();
        Assert.NotNull(armed);
        Assert.Contains(armed!.FilePath, new[] { _trackBPath, _trackCPath });

        // 用户手动点击“下一首”，应直接切入预抽签的新候选曲目
        await main.Playlists.NextTrackCommand.ExecuteAsync(null);
        await smart.PendingGaplessPreloadTask;

        Assert.True(smart.CurrentIndex is 0 or 1);
        Assert.Equal(armed.FilePath, _player.CurrentTrack?.FilePath);

        await main.CleanupAsync();
    }

    [Fact]
    public async Task SwitchingViewedPlaylist_ToSmartPlaylist_EvaluatesWithoutWaitingForDebounce()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            Playlists =
            [
                new Playlist("normal-1", "普通", Array.Empty<string>(), -1, false, RepeatMode.Off),
                new Playlist(
                    "smart-1",
                    "已播",
                    Array.Empty<string>(),
                    -1,
                    false,
                    RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.Played)),
            ],
            CurrentPlaylistId = "normal-1",
        }));

        var main = CreateMainVm();
        await main.InitializeAsync();

        var smart = main.Playlists.Playlists[1];
        Assert.Empty(smart.Queue);

        // 播放历史静默写入（尚未过 750ms 防抖），但用户切到该智能歌单查看时应立即求值显示最新结果
        _playHistory.SetEntry(_trackBPath, new PlayHistoryEntry(1, now, now), raiseChanged: false);
        main.Playlists.ViewedPlaylist = smart;

        Assert.Equal([_trackBPath], smart.Queue.Select(t => t.FilePath));

        await main.CleanupAsync();
    }

    // —— 5. 关闭清理 ——

    [Fact]
    public async Task CleanupAsync_FlushesPlayHistoryAndStopsDebounceTimer()
    {
        _playlistService.LoadAsync().Returns(Task.FromResult(new QueueState
        {
            Playlists =
            [
                new Playlist(
                    "smart-1",
                    "已播",
                    Array.Empty<string>(),
                    -1,
                    false,
                    RepeatMode.Off,
                    SmartRule: new SmartPlaylistRule(SmartPlaylistPreset.Played)),
            ],
            CurrentPlaylistId = "smart-1",
        }));

        var main = CreateMainVm();
        await main.InitializeAsync();
        var smart = main.Playlists.Playlists[0];
        Assert.Empty(smart.Queue);

        // 触发一次尚未到期的防抖变更后立即关闭
        var now = _clock.GetUtcNow().UtcDateTime;
        _playHistory.SetEntry(_trackAPath, new PlayHistoryEntry(1, now, now), raiseChanged: true);

        await main.CleanupAsync();
        Assert.Equal(1, _playHistory.CleanupCalls);

        // 关闭后推进时钟不得再触发队列刷新
        _clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Empty(smart.Queue);
    }

    private sealed class FakePlayHistoryService : IPlayHistoryService
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, PlayHistoryEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
        private readonly TaskCompletionSource _completedBackfillTcs =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _backfillCompleted;

        public event Action? HistoryChanged;

        public int EnsureInitializedCalls { get; private set; }
        public int CleanupCalls { get; private set; }
        public List<(int TrackCount, bool CompleteBackfill)> SnapshotCalls { get; } = new();

        public void SetEntry(string path, PlayHistoryEntry entry, bool raiseChanged = false)
        {
            lock (_gate)
                _entries[TrackLocator.NormalizeUpperKey(path)] = entry;

            if (raiseChanged)
                HistoryChanged?.Invoke();
        }

        public void RaiseChanged() => HistoryChanged?.Invoke();

        public Task EnsureInitializedAsync(CancellationToken ct = default)
        {
            EnsureInitializedCalls++;
            return Task.CompletedTask;
        }

        public PlayHistoryDocument GetSnapshot()
        {
            lock (_gate)
            {
                return new PlayHistoryDocument
                {
                    BackfillCompleted = _backfillCompleted,
                    Entries = new Dictionary<string, PlayHistoryEntry>(_entries, StringComparer.OrdinalIgnoreCase),
                };
            }
        }

        public void RecordCompletedPlay(string filePath, DateTime completedAtUtc)
        {
            lock (_gate)
            {
                var key = TrackLocator.NormalizeUpperKey(filePath);
                _entries.TryGetValue(key, out var old);
                _entries[key] = new PlayHistoryEntry(
                    (old?.PlayCount ?? 0) + 1,
                    completedAtUtc,
                    old?.FirstSeenUtc ?? completedAtUtc);
            }
            HistoryChanged?.Invoke();
        }

        public Task<bool> RecordLibrarySnapshotAsync(
            IReadOnlyList<Track> libraryTracks,
            bool completeBackfillIfPending,
            CancellationToken ct = default)
        {
            bool changed = false;
            lock (_gate)
            {
                SnapshotCalls.Add((libraryTracks.Count, completeBackfillIfPending));
                foreach (var t in libraryTracks)
                {
                    var key = TrackLocator.NormalizeUpperKey(t.FilePath);
                    if (!_entries.TryGetValue(key, out var existing))
                    {
                        _entries[key] = new PlayHistoryEntry(0, null, DateTime.UtcNow);
                        changed = true;
                    }
                    else if (existing.FirstSeenUtc is null)
                    {
                        _entries[key] = existing with { FirstSeenUtc = DateTime.UtcNow };
                        changed = true;
                    }
                }

                if (completeBackfillIfPending && !_backfillCompleted)
                {
                    _backfillCompleted = true;
                    changed = true;
                    _completedBackfillTcs.TrySetResult();
                }
            }

            if (changed)
                HistoryChanged?.Invoke();

            return Task.FromResult(changed);
        }

        public Task WaitForCompletedBackfillCallAsync(TimeSpan timeout, CancellationToken ct) =>
            _completedBackfillTcs.Task.WaitAsync(timeout, ct);

        public Task FlushAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task CleanupAsync()
        {
            CleanupCalls++;
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }
    }
}
