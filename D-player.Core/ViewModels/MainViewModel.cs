using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.Cue;
using DPlayer.Services.PlayHistory;

namespace DPlayer.ViewModels;

/// <summary>
/// Phase 6/24 Facade: Player + Playlists 容器 + Library 视图模型 + 窗口生命周期清理。
/// 集中持有 debounce save 的 CancellationTokenSource ——
/// 任何子 VM 状态变化(PlaylistsViewModel.StateChanged) 触发 500ms 后写盘;
/// 在 500ms 内连发的变更只产出一次 SaveAsync。
///
/// 边界约束(COUPLING.md, Phase 6 新不变量):
///   - 不再暴露单个 PlaylistViewModel; 只暴露 Player + Playlists + Library + CleanupAsync + InitializeAsync
///   - debounce 状态(_saveCts)只在本类持有, 子 VM 不感知存盘
///   - CleanupAsync 关闭前 flush: 取消挂起的 timer, 立即同步 SaveAsync, 再 Dispose Player
///   - Phase 24: IsLibraryViewActive 是壳级导航状态（播放列表 ↔ 音乐库），子 VM 不自持
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable, IDisposable
{
    private const int DebounceMs = 500;

    /// <summary>主窗口快捷键 ←/→ 快退/快进步进。</summary>
    public static readonly TimeSpan ShortcutSeekStep = TimeSpan.FromSeconds(5);

    /// <summary>主窗口快捷键 Ctrl+↑/↓ 音量微调步进。</summary>
    public const float ShortcutVolumeStep = 0.05f;

    private readonly IPlaybackService _player;
    private readonly IPlaylistService _playlistService;
    private readonly ISettingsPersistence _settings;
    private readonly IReplayGainService? _replayGainService;
    private readonly SmartPlaylistCoordinator _smartPlaylists;
    private CancellationTokenSource? _saveCts;
    private Task? _saveTask;
    private volatile bool _hydrated;
    private readonly OneShotCleanup _cleanup = new();

    public PlayerViewModel Player { get; }
    public PlaylistsViewModel Playlists { get; }

    public LibraryViewModel Library { get; }
    public NowPlayingSessionController NowPlayingSession { get; }

    [ObservableProperty]
    private bool _isLibraryViewActive;

    /// <summary>Phase 38: 右侧「正在播放队列」抽屉是否展开（会话态，不持久化）。</summary>
    [ObservableProperty]
    private bool _isPlayQueueOpen;

    /// <summary>启动水化与导航恢复完成后才显示中间内容，避免先闪歌单视图。</summary>
    [ObservableProperty]
    private bool _isInitialized;

    public bool IsNowPlayingOpen => NowPlayingSession.IsOpen;
    public NowPlayingOpenMode NowPlayingOpenMode => NowPlayingSession.OpenMode;
    public bool IsNowPlayingFullscreen => NowPlayingSession.IsFullscreen;

    public MainViewModel(
        PlayerViewModel player,
        PlaylistsViewModel playlists,
        LibraryViewModel library,
        IPlaybackService playbackService,
        IPlaylistService playlistService,
        ISettingsPersistence settings,
        IReplayGainService? replayGainService = null,
        IPlayHistoryService? playHistoryService = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        Player = player;
        ArgumentNullException.ThrowIfNull(playlists);
        Playlists = playlists;
        ArgumentNullException.ThrowIfNull(library);
        Library = library;
        ArgumentNullException.ThrowIfNull(playbackService);
        _player = playbackService;
        ArgumentNullException.ThrowIfNull(playlistService);
        _playlistService = playlistService;
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _replayGainService = replayGainService;
        var timeProvider = clock ?? TimeProvider.System;
        _smartPlaylists = new SmartPlaylistCoordinator(
            Playlists, Library, _player, playHistoryService, timeProvider);
        NowPlayingSession = new NowPlayingSessionController(timeProvider);
        NowPlayingSession.StateChanged += OnNowPlayingStateChanged;
        DesktopLyrics = new DesktopLyricsSessionController(_settings);
        DesktopLyrics.StateChanged += OnDesktopLyricsStateChanged;
        MiniPlayer = new MiniPlayerSessionController(_settings);
        MiniPlayer.StateChanged += OnMiniPlayerStateChanged;
        InitializeLocateForwarding();
    }

    public void ShowLibrary(LibraryPage page)
    {
        if (page == LibraryPage.Albums)
            Library.ShowAlbums();
        else
            Library.ShowArtists();
        IsLibraryViewActive = true;
    }

    public void ShowPlaylist()
    {
        Library.ClearSearch();
        IsLibraryViewActive = false;
    }

    [RelayCommand]
    private void TogglePlayQueue() => IsPlayQueueOpen = !IsPlayQueueOpen;

    public void ClosePlayQueue() => IsPlayQueueOpen = false;

    public void OpenNowPlayingManual() => NowPlayingSession.OpenManual();

    [RelayCommand]
    public void ToggleNowPlaying() => NowPlayingSession.ToggleManual();

    [RelayCommand]
    public void ToggleNowPlayingFullscreen() => NowPlayingSession.ToggleFullscreen();

    [RelayCommand]
    public void CloseNowPlaying() => NowPlayingSession.Close();

    public void ApplyNowPlayingAutoOpenSettings(bool enabled, int idleSeconds)
        => NowPlayingSession.ConfigureAutoOpen(enabled, idleSeconds);

    private void OnNowPlayingStateChanged()
    {
        OnPropertyChanged(nameof(IsNowPlayingOpen));
        OnPropertyChanged(nameof(NowPlayingOpenMode));
        OnPropertyChanged(nameof(IsNowPlayingFullscreen));
        SyncDesktopLyricsSuppression();
    }

    // —— Phase 36: 统一传输门面（快捷键 / SMTC / 托盘菜单共用） ——

    /// <summary>无当前曲目时优先回落查看中的歌单，否则回落当前活跃歌单（覆盖音乐库视图 ViewedPlaylist == null）。</summary>
    private PlaylistViewModel? ResolveFallbackPlayPlaylist()
    {
        if (Playlists.ViewedPlaylist is { Queue.Count: > 0 } viewed)
            return viewed;
        if (Playlists.CurrentPlaylist is { Queue.Count: > 0 } current)
            return current;
        return null;
    }

    public bool CanPlayOrPause =>
        Player.CurrentTrack is not null
        || ResolveFallbackPlayPlaylist() is not null
        || Playlists.HasUpNextTracks;

    public bool CanPreviousTrack => Playlists.CanPreviousTrack;

    public bool CanNextTrack => Playlists.CanNextTrack;

    private void StartFallbackPlaylistPlayback()
    {
        var playlist = ResolveFallbackPlayPlaylist();
        if (playlist is not null)
        {
            if (playlist.PlayCurrentCommand.CanExecute(null))
                playlist.PlayCurrentCommand.Execute(null);
            else if (playlist.Queue.Count > 0)
                playlist.PlayTrackAtCommand.Execute(0);
            return;
        }

        if (Playlists.HasUpNextTracks)
            Playlists.PlayUpNextAtCommand.Execute(0);
    }

    [RelayCommand]
    public void TogglePlayPause()
    {
        if (Player.CurrentTrack is not null)
        {
            Player.PlayPauseCommand.Execute(null);
            return;
        }

        StartFallbackPlaylistPlayback();
    }

    public void PlayFromTransport()
    {
        if (Player.CurrentTrack is not null)
        {
            if (Player.PlayState != PlayState.Playing)
                Player.PlayPauseCommand.Execute(null);
            return;
        }

        StartFallbackPlaylistPlayback();
    }

    public void PauseFromTransport()
    {
        if (Player.CurrentTrack is not null && Player.PlayState == PlayState.Playing)
            _player.Pause();
    }

    public void StopFromTransport()
    {
        if (Player.CurrentTrack is not null && Player.PlayState != PlayState.Stopped)
            _player.Stop();
    }

    public void PreviousTrack()
    {
        if (Playlists.PrevTrackCommand.CanExecute(null))
            Playlists.PrevTrackCommand.Execute(null);
    }

    public void NextTrack()
    {
        if (Playlists.NextTrackCommand.CanExecute(null))
            Playlists.NextTrackCommand.Execute(null);
    }

    partial void OnIsLibraryViewActiveChanged(bool value)
    {
        // 库视图没有“查看中的歌单”：启动恢复直接置位时也要清掉 Hydrate 选中的第一个歌单，
        // 否则库页与侧栏歌单会同时高亮。
        if (value)
            Playlists.ViewedPlaylist = null;
    }

    /// <summary>
    /// MainWindow Loaded 时调用一次。读 queue.json (含 v1→v2 迁移), Hydrate 容器, 开始监听 StateChanged,
    /// 读库缓存回填库播放队列, 然后做断点续播就位（只加载不出声）, 最后启动两路后台扫描。
    /// 库初始化失败只会留下空库, 不影响断点续播与后台扫描。
    /// 返回非 null = 恢复被跳过、需要向用户提示的原因。
    /// </summary>
    public async Task<string?> InitializeAsync()
    {
        try
        {
            return await InitializeCoreAsync().ConfigureAwait(true);
        }
        finally
        {
            IsInitialized = true;
        }
    }

    private async Task<string?> InitializeCoreAsync()
    {
        if (_hydrated) return null;
        var snapshot = await _playlistService.LoadAsync().ConfigureAwait(true);
        Playlists.Hydrate(snapshot);
        Playlists.StateChanged += OnPlaylistsStateChanged;
        _hydrated = true;

        // 先读库缓存并回填隐藏的库播放队列，再恢复上次播放位置。
        // 库是可选能力：缓存/元数据失败不能连累断点续播与后台扫描，也不能把启动变成
        // 半初始化状态。_hydrated 保持在上方（若挪到末尾，重试会重跑 Hydrate 并重复订阅
        // StateChanged），所以这里只吞异常、继续往下走。
        try
        {
            await Library.InitializeAsync().ConfigureAwait(true);
            Playlists.ApplyCachedMetadataToLibraryPlayback(Library.CachedEntriesByPath);
            Playlists.ApplyCachedMetadataToSmartPlaylists(Library.CachedEntriesByPath);
        }
        catch
        {
            // 库初始化失败：保留空库，继续断点续播与两路后台扫描。
        }

        Playlists.HydrateUpNextMetadata(Library.CachedEntriesByPath);

        AppSettings? settings = null;
        try { settings = await _settings.LoadAsync().ConfigureAwait(true); }
        catch { /* 设置读不出来时跳过恢复，不打扰启动 */ }

        if (settings is not null)
        {
            ApplyNowPlayingAutoOpenSettings(settings.NowPlayingAutoOpenEnabled, settings.NowPlayingAutoOpenIdleSeconds);
            DesktopLyrics.Initialize(settings);
            MiniPlayer.Initialize(settings);
        }

        RestoreLibraryView(settings);
        var restoreWarning = await RestoreLastPlayedAsync(settings).ConfigureAwait(true);
        await _smartPlaylists.InitializeAfterResumeAsync(
            hasResumedStandbyTrack: _player.CurrentTrack is not null && _player.State == PlayState.Stopped)
            .ConfigureAwait(true);

        // Phase 10/24: 后台扫描文件夹歌单与音乐库，不阻塞 UI。
        _ = Playlists.RescanFolderBoundPlaylistsAsync();
        _ = Library.ScanInBackgroundAsync();

        return restoreWarning;
    }

    /// <summary>
    /// 断点续播：把上次播放的曲目与位置装进播放器（**不**自动出声，▶ 才出声）。
    /// 跳过恢复时返回给用户看的原因；正常恢复或本就无记录返回 null。
    /// </summary>
    private void RestoreLibraryView(AppSettings? settings)
    {
        if (settings is not { LibraryViewActive: true } || !Library.HasLibraryRoots)
            return;

        var page = settings.LibraryViewPage;
        if (page == nameof(LibraryPage.AlbumDetail) &&
            settings.LibraryViewAlbumTrackPath is { Length: > 0 } trackPath)
        {
            var album = Library.Albums.FirstOrDefault(a => a.Tracks.Any(t =>
                string.Equals(t.FilePath, trackPath, StringComparison.OrdinalIgnoreCase)));
            if (album is not null)
            {
                Library.OpenAlbum(album, fromArtist: false);
                IsLibraryViewActive = true;
                return;
            }
        }

        if (page == nameof(LibraryPage.ArtistDetail) &&
            settings.LibraryViewArtistName is { Length: > 0 } artistName)
        {
            var artist = Library.Artists.FirstOrDefault(a =>
                string.Equals(a.Name, artistName, StringComparison.CurrentCultureIgnoreCase));
            if (artist is not null)
            {
                Library.OpenArtist(artist);
                IsLibraryViewActive = true;
                return;
            }
        }

        if (page == nameof(LibraryPage.Albums) || page == nameof(LibraryPage.AlbumDetail))
        {
            Library.ShowAlbums();
            IsLibraryViewActive = true;
            return;
        }

        if (page == nameof(LibraryPage.Artists) || page == nameof(LibraryPage.ArtistDetail))
        {
            Library.ShowArtists();
            IsLibraryViewActive = true;
        }
    }

    private async Task<string?> RestoreLastPlayedAsync(AppSettings? settings)
    {
        if (settings is null)
        {
            Playlists.RestoreActiveUpNextTrack(null);
            return null;
        }

        var path = settings.LastPlayedPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            Playlists.RestoreActiveUpNextTrack(null);
            return null;
        }

        if (!CueSheetCache.Exists(path))
        {
            Playlists.RestoreActiveUpNextTrack(null);
            return $"上次播放的文件已不存在，未恢复播放位置：\n{path}";
        }

        // Phase 38: 优先命中退出前正在播放的插队曲（保留原有 CurrentPlaylistId 与锚点，含孤立态空串）
        if (!string.IsNullOrWhiteSpace(Playlists.PendingActiveUpNextPath) &&
            string.Equals(Playlists.PendingActiveUpNextPath, path, StringComparison.OrdinalIgnoreCase))
        {
            var upNextTrack = await Playlists.ReadTrackMetadataForResumeAsync(path).ConfigureAwait(true);
            Playlists.RestoreActiveUpNextTrack(upNextTrack);
            _replayGainService?.StageActivePlaybackContext(upNextTrack.FilePath, preferAlbumGain: false);
            await _player.LoadAsync(upNextTrack, attachOutput: false).ConfigureAwait(true);

            var upNextPosition = TimeSpan.FromSeconds(settings.LastPlayedPositionSeconds);
            if (upNextPosition > TimeSpan.Zero)
                _player.Seek(upNextPosition);

            Player.SaveLastPlayedState();
            return null;
        }

        Playlists.RestoreActiveUpNextTrack(null);

        var found = Playlists.FindPlaylistTrackByPath(path);
        if (found is null)
            return $"上次播放的曲目已不在任何歌单中，未恢复播放位置：\n{path}";

        var (owner, track) = found.Value;
        // 归属同步：恢复的曲目属于哪个歌单，哪个歌单就是当前播放歌单。
        // 旧版本从 ViewedPlaylist 发起播放时不会同步指针，升级后首次启动可能不一致；
        // 不同步会让用户按 ▶ 出声后，TrackEnded 守卫推进错误的歌单。
        if (Playlists.CurrentPlaylistId != owner.Id)
            Playlists.CurrentPlaylistId = owner.Id;

        track = await owner.EnsureAlbumArtAsync(track).ConfigureAwait(true);
        var trackIndex = FindTrackIndexForReplayGain(owner, track);
        _replayGainService?.StageActivePlaybackContext(
            track.FilePath,
            owner.ComputePreferAlbumGainForIndex(trackIndex));
        await _player.LoadAsync(track, attachOutput: false).ConfigureAwait(true);

        var position = TimeSpan.FromSeconds(settings.LastPlayedPositionSeconds);
        if (position > TimeSpan.Zero)
            _player.Seek(position);

        // 立即回写一次：启动后若马上退出/被杀，不会把位置退回 0
        Player.SaveLastPlayedState();
        return null;
    }

    private void OnPlaylistsStateChanged(object? sender, EventArgs e) => ScheduleSave();

    private void ScheduleSave()
    {
        _saveCts?.Cancel();
        _saveCts?.Dispose();
        var cts = new CancellationTokenSource();
        _saveCts = cts;
        _saveTask = SaveAfterDelayAsync(cts.Token);
    }

    private async Task SaveAfterDelayAsync(CancellationToken ct)
    {
        // ConfigureAwait(true): 续延仍在 UI 线程, 这样 BuildSnapshot 读 ObservableCollection
        // 不会与 UI 线程的拖拽/Add/Remove 撞车 (Code review C1)。
        try { await Task.Delay(DebounceMs, ct).ConfigureAwait(true); }
        catch (TaskCanceledException) { return; }

        QueueState snapshot;
        try { snapshot = Playlists.BuildSnapshot(); }
        catch { return; } // 集合在快照过程中被并发改动 → 放弃这一轮; 下个 StateChanged 会重排。

        try
        {
            // 实际 IO 走线程池, 不阻塞 UI。
            await _playlistService.SaveAsync(snapshot).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // 吞掉 —— Phase 6 容忍 IO 失败, 用户下次操作会再次触发 debounce save。
        }
    }

    /// <summary>
    /// 窗口关闭路径: 取消挂起 debounce, 等当前 in-flight save 跑完(避免被它的旧快照
    /// 覆盖最终写), 立即同步 flush, 解绑事件, 释放音频。MainWindow.Window_Closing
    /// 用 cancel-and-close 模式包住此调用 (memory: wpf-async-void-closing-dispatcher-race)。
    /// </summary>
    public Task CleanupAsync()
        => _cleanup.RunAsync(CleanupCoreAsync, continueOnCapturedContext: true);

    private async Task CleanupCoreAsync()
    {
        var libraryViewActive = IsLibraryViewActive;
        var navigation = Library.CaptureNavigation();

        // 先封闭库、歌单、智能歌单与 ReplayGain 服务入口并等待内部收尾，再写最终快照。
        var libraryCleanup = Library.CleanupAsync();
        var playlistsCleanup = Playlists.CleanupAsync();
        var replayGainCleanup = _replayGainService?.CleanupAsync() ?? Task.CompletedTask;
        var smartPlaylistsCleanup = _smartPlaylists.CleanupAsync();

        Playlists.StateChanged -= OnPlaylistsStateChanged;
        NowPlayingSession.StateChanged -= OnNowPlayingStateChanged;
        DesktopLyrics.StateChanged -= OnDesktopLyricsStateChanged;
        MiniPlayer.StateChanged -= OnMiniPlayerStateChanged;
        DisposeLocateForwarding();
        _saveCts?.Cancel();

        // 等任何 in-flight SaveAfterDelayAsync 收尾, 否则它的旧快照会在我们写完后覆盖。
        // _saveTask 自身不抛 (内部已捕 IOException 与 TaskCanceledException), 这里防御性兜底。
        if (_saveTask is not null)
        {
            try { await _saveTask.ConfigureAwait(true); } catch { /* 已在内部处理 */ }
        }

        _saveCts?.Dispose();
        _saveCts = null;
        _saveTask = null;

        await Task.WhenAll(libraryCleanup, playlistsCleanup, replayGainCleanup, smartPlaylistsCleanup)
            .ConfigureAwait(true);

        if (_hydrated)
        {
            try
            {
                var snapshot = Playlists.BuildSnapshot();
                await _playlistService.SaveAsync(snapshot).ConfigureAwait(true);
            }
            catch (IOException) { /* 吞掉, 关闭路径不阻塞 */ }

            // 关闭路径同时把 PlaylistViewModel.TrackEnded 订阅一并解掉, 与 Hydrate / RemovePlaylist
            // 的容器换出路径对称(Code review M3)。
            foreach (var vm in Playlists.Playlists)
                vm.Cleanup();
            Playlists.LibraryPlayback?.Cleanup();

            try
            {
                await _settings.UpdateAsync(s => s with
                {
                    LibraryViewActive = libraryViewActive,
                    LibraryViewPage = libraryViewActive
                        ? navigation switch
                        {
                            ArtistDetailNavigation => nameof(LibraryPage.ArtistDetail),
                            AlbumDetailNavigation => nameof(LibraryPage.AlbumDetail),
                            AlbumsNavigation => nameof(LibraryPage.Albums),
                            _ => nameof(LibraryPage.Artists),
                        }
                        : null,
                    LibraryViewArtistName = libraryViewActive &&
                        navigation is ArtistDetailNavigation artistNavigation
                            ? artistNavigation.ArtistName
                            : null,
                    LibraryViewAlbumTrackPath = libraryViewActive &&
                        navigation is AlbumDetailNavigation albumNavigation
                            ? albumNavigation.AlbumTrackPath
                            : null,
                }).ConfigureAwait(true);
            }
            catch
            {
                // 关闭流程不打扰用户；导航状态丢失不影响播放数据。
            }
        }

        await Player.CleanupAsync().ConfigureAwait(true);
        _player.Dispose();
    }

    private static int FindTrackIndexForReplayGain(PlaylistViewModel owner, Track track)
    {
        for (int i = 0; i < owner.Queue.Count; i++)
        {
            if (ReferenceEquals(owner.Queue[i], track))
                return i;
        }

        if (owner.HasCurrentTrack
            && string.Equals(owner.Queue[owner.CurrentIndex].FilePath, track.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            return owner.CurrentIndex;
        }

        for (int i = 0; i < owner.Queue.Count; i++)
        {
            if (string.Equals(owner.Queue[i].FilePath, track.FilePath, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return -1;
    }

    public async ValueTask DisposeAsync() => await CleanupAsync().ConfigureAwait(false);

    /// <summary>
    /// 无操作标记：同步 ServiceProvider.Dispose 遇到只实现 IAsyncDisposable 的单例会抛
    /// "Use DisposeAsync to dispose the container"，加上 IDisposable 后容器才能越过本实例，
    /// 继续释放 Json 单例等资源。真正的清理仍由 MainWindow.Closing 驱动 CleanupAsync。
    /// </summary>
    public void Dispose()
    {
    }
}
