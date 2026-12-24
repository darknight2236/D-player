using System.IO;
using Microsoft.Extensions.Options;
using NSubstitute;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;
using DPlayer.ViewModels;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class PlayerViewModelReplayGainTests : IDisposable
{
    private readonly IPlaybackService _player = Substitute.For<IPlaybackService>();
    private readonly ISettingsPersistence _persistence = Substitute.For<ISettingsPersistence>();
    private readonly IReplayGainService _replayGain = Substitute.For<IReplayGainService>();
    private readonly IPlaylistService _playlistService = Substitute.For<IPlaylistService>();
    private readonly IFileDialogService _fileDialog = Substitute.For<IFileDialogService>();
    private readonly ITrackMetadataReader _metadataReader = Substitute.For<ITrackMetadataReader>();
    private readonly IPlaylistFileService _playlistFiles = Substitute.For<IPlaylistFileService>();
    private readonly ILibraryRootScanner _rootScanner = Substitute.For<ILibraryRootScanner>();
    private readonly ILibraryCache _cache = Substitute.For<ILibraryCache>();
    private readonly ILibraryWatcher _watcher = Substitute.For<ILibraryWatcher>();
    private readonly DPlayer.Tests.TestSupport.ManualTimeProvider _clock = new();

    private readonly string _albumDir;
    private readonly string _track1Path;
    private readonly string _track2Path;

    public PlayerViewModelReplayGainTests()
    {
        _albumDir = Path.Combine(Path.GetTempPath(), $"dplayer-rg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_albumDir);
        _track1Path = Path.Combine(_albumDir, "01.flac");
        _track2Path = Path.Combine(_albumDir, "02.flac");
        File.WriteAllBytes(_track1Path, [0]);
        File.WriteAllBytes(_track2Path, [0]);

        _player.SpectrumConfig.Returns(new SpectrumConfig());
        _player.SetNextTrackAsync(Arg.Any<Track?>()).Returns(Task.CompletedTask);
        _player.LoadAsync(Arg.Any<Track>(), Arg.Any<bool>()).Returns(Task.CompletedTask);
        _persistence.LoadAsync().Returns(Task.FromResult(new AppSettings()));
        _replayGain.Config.Returns(ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true));
        _replayGain.CurrentPlaybackState.Returns(ReplayGainPlaybackSnapshot.Empty);
        _replayGain.ScanSnapshot.Returns(ReplayGainScanSnapshot.Idle());
        _replayGain.EnsureCacheLoadedAsync(Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        _replayGain.CleanupAsync().Returns(Task.CompletedTask);
        _metadataReader.CreateFallback(Arg.Any<string>())
            .Returns(ci => MakeTrack(ci.ArgAt<string>(0)));
        _metadataReader.ReadAsync(Arg.Any<string>())
            .Returns(ci => Task.FromResult(MakeTrack(ci.ArgAt<string>(0))));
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
        if (Directory.Exists(_albumDir))
            Directory.Delete(_albumDir, recursive: true);
    }

    private static Track MakeTrack(string path, string artist = "夜鹿", string album = "Album A", int sampleRate = 96000)
        => new(path, Path.GetFileNameWithoutExtension(path), artist, album, null, 2024, sampleRate, null, TimeSpan.FromMinutes(3), 1);

    private PlayerViewModel CreatePlayerVm(AppSettings? persisted = null)
    {
        _persistence.LoadAsync().Returns(Task.FromResult(persisted ?? new AppSettings()));
        return new PlayerViewModel(
            _player,
            _persistence,
            Options.Create(new AppSettings()),
            deviceManager: null,
            lyricsService: null,
            replayGainService: _replayGain);
    }

    [Fact]
    public void StatusAndSubtitle_HiddenWhenDisabledOrTrackHasNoGainData()
    {
        var track = MakeTrack(_track1Path);
        var vm = CreatePlayerVm(new AppSettings
        {
            ReplayGainMode = "Off",
            ReplayGainPreampWithoutRgDb = -4.0,
        });

        _player.CurrentTrack.Returns(track);
        _player.TrackChanged += Raise.Event<Action<Track?>>(track);

        Assert.False(vm.IsReplayGainEnabled);
        Assert.False(vm.ShowReplayGainStatus);
        Assert.Equal(string.Empty, vm.ReplayGainStatusText);
        Assert.Null(vm.ReplayGainDetailToolTip);
        Assert.Equal("夜鹿 · 96,000 Hz", vm.CollapsedSubtitleText);
        Assert.DoesNotContain("未扫描", vm.CollapsedSubtitleText);

        // 开启响度均衡且存在无 RG 前置增益，但当前曲目没有任何响度数据 → 仍必须完全隐藏
        var enabledConfig = ReplayGainConfig.Create(ReplayGainMode.Auto, 0.0, -4.0, true);
        var noDataResolution = new ReplayGainResolution(
            IsEnabled: true,
            RequestedMode: ReplayGainMode.Auto,
            EffectiveMode: ReplayGainMode.Track,
            UsedAlbumFallbackToTrack: false,
            HasGainData: false,
            ActiveDataSource: ReplayGainDataSource.None,
            RawGainDb: null,
            Peak: null,
            PreampDb: -4.0,
            AppliedGainDb: -4.0,
            LinearGain: 0.631f,
            WasClippingPrevented: false);
        var noDataSnapshot = new ReplayGainPlaybackSnapshot(
            track.FilePath, ReplayGainTrackData.Empty, PreferAlbumGain: false, noDataResolution);

        _replayGain.Config.Returns(enabledConfig);
        _replayGain.CurrentPlaybackState.Returns(noDataSnapshot);
        vm.ApplyReplayGainSettings(enabledConfig);

        Assert.True(vm.IsReplayGainEnabled);
        Assert.False(vm.IsReplayGainActiveForCurrentTrack);
        Assert.False(vm.ShowReplayGainStatus);
        Assert.Equal(string.Empty, vm.ReplayGainStatusText);
        Assert.Null(vm.ReplayGainDetailToolTip);
        Assert.Equal("夜鹿 · 96,000 Hz", vm.CollapsedSubtitleText);
        Assert.DoesNotContain("未扫描", vm.CollapsedSubtitleText);
        Assert.DoesNotContain("响度", vm.CollapsedSubtitleText);
    }

    [Fact]
    public void StatusAndSubtitle_ShowsChineseAlbumOrTrackTextAndDetailedToolTipWhenDataPresent()
    {
        var track = MakeTrack(_track1Path);
        var enabledConfig = ReplayGainConfig.Create(ReplayGainMode.Auto, 2.0, 0.0, true);
        _replayGain.Config.Returns(enabledConfig);

        var vm = CreatePlayerVm(new AppSettings
        {
            ReplayGainMode = "Auto",
            ReplayGainPreampWithRgDb = 2.0,
            ReplayGainPreventClipping = true,
        });

        _player.CurrentTrack.Returns(track);
        _player.TrackChanged += Raise.Event<Action<Track?>>(track);

        // 1. 专辑增益命中，来自文件标签，无前置增益，未限幅
        var albumResolution = new ReplayGainResolution(
            IsEnabled: true,
            RequestedMode: ReplayGainMode.Auto,
            EffectiveMode: ReplayGainMode.Album,
            UsedAlbumFallbackToTrack: false,
            HasGainData: true,
            ActiveDataSource: ReplayGainDataSource.FileTag,
            RawGainDb: -6.2,
            Peak: 0.850,
            PreampDb: 0.0,
            AppliedGainDb: -6.2,
            LinearGain: 0.49f,
            WasClippingPrevented: false);
        var albumSnapshot = new ReplayGainPlaybackSnapshot(
            track.FilePath,
            new ReplayGainTrackData(-5.0, 0.9, -6.2, 0.85, ReplayGainDataSource.FileTag, ReplayGainDataSource.FileTag),
            PreferAlbumGain: true,
            albumResolution);

        _replayGain.CurrentPlaybackState.Returns(albumSnapshot);
        // 故意传入 Empty 事件参数，确认 ViewModel 始终读取服务侧权威 CurrentPlaybackState
        _replayGain.ActivePlaybackStateChanged += Raise.Event<Action<ReplayGainPlaybackSnapshot>>(ReplayGainPlaybackSnapshot.Empty);

        Assert.True(vm.ShowReplayGainStatus);
        Assert.Equal("响度均衡 · 专辑 -6.2 dB", vm.ReplayGainStatusText);
        Assert.Equal("夜鹿 · 96,000 Hz · 响度 -6.2 dB", vm.CollapsedSubtitleText);
        Assert.Equal(
            "响度均衡：专辑模式（生效 -6.2 dB）\n数据来源：音频文件标签\n原始增益：-6.2 dB · 真峰值：0.850（未触发防削波）",
            vm.ReplayGainDetailToolTip);

        // 2. 缺专辑增益回退单曲，来自本地缓存，含前置增益与防削波限幅
        var fallbackResolution = new ReplayGainResolution(
            IsEnabled: true,
            RequestedMode: ReplayGainMode.Album,
            EffectiveMode: ReplayGainMode.Track,
            UsedAlbumFallbackToTrack: true,
            HasGainData: true,
            ActiveDataSource: ReplayGainDataSource.LocalCache,
            RawGainDb: -1.5,
            Peak: 0.992,
            PreampDb: 2.0,
            AppliedGainDb: 0.1,
            LinearGain: 1.008f,
            WasClippingPrevented: true);
        var fallbackSnapshot = new ReplayGainPlaybackSnapshot(
            track.FilePath,
            new ReplayGainTrackData(-1.5, 0.992, null, null, ReplayGainDataSource.LocalCache, ReplayGainDataSource.None),
            PreferAlbumGain: true,
            fallbackResolution);

        _replayGain.CurrentPlaybackState.Returns(fallbackSnapshot);
        _replayGain.ActivePlaybackStateChanged += Raise.Event<Action<ReplayGainPlaybackSnapshot>>(albumSnapshot);

        Assert.Equal("响度均衡 · 单曲 +0.1 dB", vm.ReplayGainStatusText);
        Assert.Equal("夜鹿 · 96,000 Hz · 响度 +0.1 dB", vm.CollapsedSubtitleText);
        Assert.Equal(
            "响度均衡：单曲模式（缺专辑增益已回退，生效 +0.1 dB）\n数据来源：本地扫描缓存\n前置增益：+2.0 dB\n原始增益：-1.5 dB · 真峰值：0.992（已限幅防削波）",
            vm.ReplayGainDetailToolTip);

        // 3. 切回无曲目时立即清空状态
        _player.CurrentTrack.Returns((Track?)null);
        _player.TrackChanged += Raise.Event<Action<Track?>>([(Track?)null]);

        Assert.False(vm.ShowReplayGainStatus);
        Assert.Equal(string.Empty, vm.ReplayGainStatusText);
        Assert.Null(vm.ReplayGainDetailToolTip);
    }

    [Fact]
    public async Task ScanBanner_UpdatesDuringScanShowsCompletionSummaryAndCancels()
    {
        var vm = CreatePlayerVm();
        try
        {
            Assert.False(vm.HasReplayGainScanBanner);
            Assert.False(vm.IsReplayGainScanning);

            var staleSnapshot = new ReplayGainScanSnapshot(
                ReplayGainScanPhase.Running, 1, 10, 1, 0, 0, "旧文件.flac", 1);
            var latestRunning = new ReplayGainScanSnapshot(
                ReplayGainScanPhase.Running, 5, 10, 4, 1, 0, "05.flac", 4);

            _replayGain.ScanSnapshot.Returns(latestRunning);
            // 事件携带过期快照时仍必须读取权威 ScanSnapshot
            _replayGain.ScanStateChanged += Raise.Event<Action<ReplayGainScanSnapshot>>(staleSnapshot);

            Assert.True(vm.IsReplayGainScanning);
            Assert.True(vm.HasReplayGainScanBanner);
            Assert.Equal(50.0, vm.ReplayGainScanProgressPercent);
            Assert.Equal("正在扫描响度 5 / 10 · 05.flac", vm.ReplayGainScanBannerText);

            vm.CancelReplayGainScanCommand.Execute(null);
            _replayGain.Received(1).CancelScan();

            var completed = new ReplayGainScanSnapshot(
                ReplayGainScanPhase.Completed, 10, 10, 7, 2, 1, null, 7);
            _replayGain.ScanSnapshot.Returns(completed);
            _replayGain.ScanStateChanged += Raise.Event<Action<ReplayGainScanSnapshot>>(latestRunning);

            Assert.False(vm.IsReplayGainScanning);
            Assert.True(vm.HasReplayGainScanBanner);
            Assert.Equal("响度扫描完成：新增 7 首，跳过 2 首，失败 1 首", vm.ReplayGainScanBannerText);

            var idleAfterClear = ReplayGainScanSnapshot.Idle(0);
            _replayGain.ScanSnapshot.Returns(idleAfterClear);
            _replayGain.ScanStateChanged += Raise.Event<Action<ReplayGainScanSnapshot>>(completed);

            Assert.False(vm.IsReplayGainScanning);
            Assert.False(vm.HasReplayGainScanBanner);
            Assert.Equal(string.Empty, vm.ReplayGainScanBannerText);

            var canceled = new ReplayGainScanSnapshot(
                ReplayGainScanPhase.Canceled, 4, 10, 3, 0, 1, null, 3);
            _replayGain.ScanSnapshot.Returns(canceled);
            _replayGain.ScanStateChanged += Raise.Event<Action<ReplayGainScanSnapshot>>(idleAfterClear);

            Assert.False(vm.IsReplayGainScanning);
            Assert.True(vm.HasReplayGainScanBanner);
            Assert.Equal("已取消响度扫描（已保存 3 首，失败 1 首）", vm.ReplayGainScanBannerText);
        }
        finally
        {
            await vm.CleanupAsync();
        }
    }

    [Fact]
    public async Task ShuffleToggle_RefreshesActiveContext_AndUpdatesArmedNextSlotWithoutReopenOnDedupShortCircuit()
    {
        var playlists = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles, _replayGain),
            _player, _fileDialog, Substitute.For<ILibraryScannerService>(),
            _cache, _metadataReader, _playlistFiles, _rootScanner, _replayGain);

        var seed = new Playlist(
            Id: "pl-1",
            Name: "Album Playlist",
            Items: [_track1Path, _track2Path],
            CurrentIndex: -1,
            ShuffleEnabled: false,
            RepeatMode: RepeatMode.Off);

        playlists.Hydrate(new QueueState
        {
            Playlists = [seed],
            CurrentPlaylistId = seed.Id,
            ShuffleEnabled = false,
            RepeatMode = RepeatMode.Off,
        });

        var playlist = playlists.Playlists[0];
        _player.State.Returns(PlayState.Playing);

        await playlists.HandleDoubleClickPlay(playlist, 0);
        await playlist.PendingGaplessPreloadTask;

        _replayGain.Received(1).StageActivePlaybackContext(_track1Path, true);
        _replayGain.Received(1).StageNextPlaybackContext(_track2Path, true);
        await _player.Received(1).SetNextTrackAsync(Arg.Is<Track?>(t => t != null && t.FilePath == _track2Path));

        _player.ClearReceivedCalls();
        _replayGain.ClearReceivedCalls();

        // 两曲队列中 index 0 已播放，切到随机模式时唯一候选仍是 _track2Path → 去重短路更新上下文且不重开解码器
        playlists.ToggleShuffleCommand.Execute(null);

        _replayGain.Received(1).NotifyActiveContextChanged(false);
        _replayGain.Received(1).UpdateNextPlaybackContext(_track2Path, false);
        _replayGain.DidNotReceive().StageNextPlaybackContext(Arg.Any<string>(), Arg.Any<bool>());
        await _player.DidNotReceive().SetNextTrackAsync(Arg.Any<Track?>());

        _replayGain.ClearReceivedCalls();

        // 再切回顺序模式，上下文恢复 true，同样不重开解码器
        playlists.ToggleShuffleCommand.Execute(null);

        _replayGain.Received(1).NotifyActiveContextChanged(true);
        _replayGain.Received(1).UpdateNextPlaybackContext(_track2Path, true);
        await _player.DidNotReceive().SetNextTrackAsync(Arg.Any<Track?>());
    }

    [Fact]
    public async Task ArmCandidateAsync_ShuffleToggledMidFlight_StagesLatestPreferAlbumGain()
    {
        var preloadTcs = new TaskCompletionSource<Track>(TaskCreationOptions.RunContinuationsAsynchronously);
        var suspendTrack2Preload = false;
        _metadataReader.ReadAsync(_track2Path)
            .Returns(_ => suspendTrack2Preload ? preloadTcs.Task : Task.FromResult(MakeTrack(_track2Path)));

        var playlists = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles, _replayGain),
            _player, _fileDialog, Substitute.For<ILibraryScannerService>(),
            _cache, _metadataReader, _playlistFiles, _rootScanner, _replayGain);

        var seed = new Playlist(
            Id: "pl-inflight",
            Name: "Album Playlist",
            Items: [_track1Path, _track2Path],
            CurrentIndex: -1,
            ShuffleEnabled: false,
            RepeatMode: RepeatMode.Off);

        playlists.Hydrate(new QueueState
        {
            Playlists = [seed],
            CurrentPlaylistId = seed.Id,
            ShuffleEnabled = false,
            RepeatMode = RepeatMode.Off,
        });

        var playlist = playlists.Playlists[0];
        _player.State.Returns(PlayState.Playing);
        suspendTrack2Preload = true;

        await playlists.HandleDoubleClickPlay(playlist, 0);
        var preloadTask = playlist.PendingGaplessPreloadTask;
        Assert.False(preloadTask.IsCompleted);
        _replayGain.DidNotReceive().StageNextPlaybackContext(Arg.Any<string>(), Arg.Any<bool>());

        // 在途预读期间切换 Shuffle：命中去重短路，不递增刷新版本，仅刷新 _armedPreferAlbumGain
        playlists.ToggleShuffleCommand.Execute(null);
        _replayGain.Received(1).UpdateNextPlaybackContext(_track2Path, false);

        preloadTcs.SetResult(MakeTrack(_track2Path));
        await preloadTask;

        _replayGain.Received(1).StageNextPlaybackContext(_track2Path, false);
        _replayGain.DidNotReceive().StageNextPlaybackContext(_track2Path, true);
        await _player.Received(1).SetNextTrackAsync(Arg.Is<Track?>(t => t != null && t.FilePath == _track2Path));
    }

    [Fact]
    public async Task MainViewModel_CleanupAsync_AwaitsReplayGainServiceCleanup()
    {
        var cleanupTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _replayGain.CleanupAsync().Returns(cleanupTcs.Task);

        var playerVm = CreatePlayerVm();
        var playlists = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, _player, _fileDialog, _metadataReader, _playlistFiles, _replayGain),
            _player, _fileDialog, Substitute.For<ILibraryScannerService>(),
            _cache, _metadataReader, _playlistFiles, _rootScanner, _replayGain);
        var library = new LibraryViewModel(
            _persistence, _rootScanner, _cache, _metadataReader, playlists,
            _watcher, _clock);
        var mainVm = new MainViewModel(
            playerVm, playlists, library, _player, _playlistService, _persistence, _replayGain);

        var cleanupTask = mainVm.CleanupAsync();
        await Task.Delay(30, TestContext.Current.CancellationToken);

        Assert.False(cleanupTask.IsCompleted);
        _player.DidNotReceive().Dispose();

        cleanupTcs.SetResult();
        await cleanupTask;

        await _replayGain.Received(1).CleanupAsync();
        _player.Received(1).Dispose();
    }
}
