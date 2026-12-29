using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;
using DPlayer.ViewModels;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class MiniPlayerSessionControllerTests
{
    private readonly ISettingsPersistence _persistence = Substitute.For<ISettingsPersistence>();
    private AppSettings _stored = new();

    public MiniPlayerSessionControllerTests()
    {
        _persistence.UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>())
            .Returns(ci =>
            {
                var mutator = ci.ArgAt<Func<AppSettings, AppSettings>>(0);
                _stored = mutator(_stored);
                return Task.CompletedTask;
            });
    }

    private MiniPlayerSessionController CreateController() => new(_persistence);

    [Fact]
    public void Initialize_HydratesAndSanitizesCoordinatesWhileKeepingIsOpenFalseWithoutDiskWrite()
    {
        var controller = CreateController();
        controller.EnterMiniMode();
        Assert.True(controller.IsOpen);

        var stateChanges = 0;
        controller.StateChanged += () => stateChanges++;
        _persistence.ClearReceivedCalls();

        controller.Initialize(new AppSettings
        {
            MiniPlayerAutoOpenOnMinimize = true,
            MiniPlayerLeft = double.NaN,
            MiniPlayerTop = 48.5,
        });

        Assert.False(controller.IsOpen);
        Assert.True(controller.AutoOpenOnMinimize);
        Assert.Null(controller.SavedLeft);
        Assert.Equal(48.5, controller.SavedTop);
        Assert.Equal(1, stateChanges);
        _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
    }

    [Fact]
    public void SetAutoOpenOnMinimize_PersistsChangeAndSkipsRedundantNoOp()
    {
        var controller = CreateController();
        controller.Initialize(new AppSettings());
        _persistence.ClearReceivedCalls();

        var stateChanges = 0;
        controller.StateChanged += () => stateChanges++;

        controller.SetAutoOpenOnMinimize(true);
        Assert.True(controller.AutoOpenOnMinimize);
        Assert.True(_stored.MiniPlayerAutoOpenOnMinimize);
        Assert.Equal(1, stateChanges);

        _persistence.ClearReceivedCalls();
        controller.SetAutoOpenOnMinimize(true);
        Assert.Equal(1, stateChanges);
        _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
    }

    [Fact]
    public void RelayLifecycle_ManualEnterAutoMinimizeRestoreDismissExitAndToggle_EnforceMutualExclusionRules()
    {
        var controller = CreateController();
        controller.Initialize(new AppSettings { MiniPlayerAutoOpenOnMinimize = false });
        _persistence.ClearReceivedCalls();

        var stateChanges = 0;
        var minimizeRequests = 0;
        var restoreRequests = 0;
        controller.StateChanged += () => stateChanges++;
        controller.MinimizeMainWindowRequested += () => minimizeRequests++;
        controller.RestoreMainWindowRequested += () => restoreRequests++;

        // User minimize with AutoOpenOnMinimize == false does not open mini player.
        controller.NotifyMainWindowMinimized(isProgrammaticForMiniMode: false, hasBlockingModal: false);
        Assert.False(controller.IsOpen);
        Assert.Equal(0, stateChanges);

        // Manual EnterMiniMode sets IsOpen = true and requests MainWindow minimize.
        controller.EnterMiniMode();
        Assert.True(controller.IsOpen);
        Assert.Equal(1, stateChanges);
        Assert.Equal(1, minimizeRequests);

        // Repeating EnterMiniMode while already open still requests MainWindow minimize without extra StateChanged.
        controller.EnterMiniMode();
        Assert.True(controller.IsOpen);
        Assert.Equal(1, stateChanges);
        Assert.Equal(2, minimizeRequests);

        // MainWindow restored (e.g. from Taskbar / Tray / Output Error) closes IsOpen without RestoreMainWindowRequested.
        controller.NotifyMainWindowRestored();
        Assert.False(controller.IsOpen);
        Assert.Equal(2, stateChanges);
        Assert.Equal(0, restoreRequests);

        // Enable AutoOpenOnMinimize: programmatic minimize and modal-blocked minimize are ignored, user minimize opens.
        controller.SetAutoOpenOnMinimize(true);
        Assert.Equal(3, stateChanges);

        controller.NotifyMainWindowMinimized(isProgrammaticForMiniMode: true, hasBlockingModal: false);
        Assert.False(controller.IsOpen);

        controller.NotifyMainWindowMinimized(isProgrammaticForMiniMode: false, hasBlockingModal: true);
        Assert.False(controller.IsOpen);

        controller.NotifyMainWindowMinimized(isProgrammaticForMiniMode: false, hasBlockingModal: false);
        Assert.True(controller.IsOpen);
        Assert.Equal(4, stateChanges);

        // DismissMiniWindow ('x' button / tray uncheck) hides mini window WITHOUT restoring MainWindow.
        controller.DismissMiniWindow();
        Assert.False(controller.IsOpen);
        Assert.Equal(5, stateChanges);
        Assert.Equal(0, restoreRequests);

        // ToggleMiniMode enters when closed, and dismisses (without restoring MainWindow) when open.
        controller.ToggleMiniMode();
        Assert.True(controller.IsOpen);
        Assert.Equal(3, minimizeRequests);

        controller.ToggleMiniMode();
        Assert.False(controller.IsOpen);
        Assert.Equal(0, restoreRequests);

        // ExitMiniModeAndRestoreMainWindow closes IsOpen and raises RestoreMainWindowRequested.
        controller.EnterMiniMode();
        Assert.True(controller.IsOpen);
        controller.ExitMiniModeAndRestoreMainWindow();
        Assert.False(controller.IsOpen);
        Assert.Equal(1, restoreRequests);
    }

    [Fact]
    public void PreviewRestoreApplyAndUpdateSavedPosition_ManagePersistenceAndBoundsResetCleanly()
    {
        var controller = CreateController();
        controller.Initialize(new AppSettings
        {
            MiniPlayerAutoOpenOnMinimize = true,
            MiniPlayerLeft = 1420,
            MiniPlayerTop = 32,
        });
        _persistence.ClearReceivedCalls();

        var snapshot = controller.CaptureSnapshot();
        var boundsResets = 0;
        controller.BoundsResetRequested += () => boundsResets++;

        // Live preview with resetPosition = true mutates in-memory only and emits BoundsResetRequested.
        controller.PreviewSettings(autoOpenOnMinimize: false, resetPosition: true);
        Assert.False(controller.AutoOpenOnMinimize);
        Assert.Null(controller.SavedLeft);
        Assert.Null(controller.SavedTop);
        Assert.Equal(1, boundsResets);

        // Cancel rolls back to snapshot and emits BoundsResetRequested because coordinates changed.
        controller.RestoreSnapshot(snapshot);
        Assert.True(controller.AutoOpenOnMinimize);
        Assert.Equal(1420, controller.SavedLeft);
        Assert.Equal(32, controller.SavedTop);
        Assert.Equal(2, boundsResets);

        // ApplySavedSettings after atomic dialog save updates runtime state with zero disk write.
        controller.ApplySavedSettings(autoOpenOnMinimize: false, resetPosition: true);
        Assert.False(controller.AutoOpenOnMinimize);
        Assert.Null(controller.SavedLeft);
        Assert.Null(controller.SavedTop);
        Assert.Equal(3, boundsResets);
        _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());

        // UpdateSavedPosition sanitizes non-finite values, respects persist: false, and skips no-op writes.
        controller.UpdateSavedPosition(double.PositiveInfinity, 64, persist: false);
        Assert.Null(controller.SavedLeft);
        Assert.Equal(64, controller.SavedTop);
        _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());

        controller.UpdateSavedPosition(1280, 72, persist: true);
        Assert.Equal(1280, controller.SavedLeft);
        Assert.Equal(72, controller.SavedTop);
        Assert.Equal(1280, _stored.MiniPlayerLeft);
        Assert.Equal(72, _stored.MiniPlayerTop);

        _persistence.ClearReceivedCalls();
        controller.UpdateSavedPosition(1280, 72, persist: true);
        _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
    }

    [Fact]
    public async Task MainViewModel_ThreeWayCoordination_UnsuppressesDesktopLyricsWhenBackgroundedOrMiniOpen()
    {
        var player = Substitute.For<IPlaybackService>();
        var playlistService = Substitute.For<IPlaylistService>();
        var fileDialog = Substitute.For<IFileDialogService>();
        var metadataReader = Substitute.For<ITrackMetadataReader>();
        var playlistFiles = Substitute.For<IPlaylistFileService>();
        var rootScanner = Substitute.For<ILibraryRootScanner>();
        var cache = Substitute.For<ILibraryCache>();
        var watcher = Substitute.For<ILibraryWatcher>();

        _stored = new AppSettings
        {
            DesktopLyricsEnabled = true,
            MiniPlayerAutoOpenOnMinimize = true,
        };
        _persistence.LoadAsync().Returns(Task.FromResult(_stored));
        playlistService.LoadAsync().Returns(Task.FromResult(new QueueState()));
        watcher.ReplaceRootsAsync(Arg.Any<long>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()));

        var playerVm = new PlayerViewModel(player, _persistence, Options.Create(new AppSettings()));
        var playlists = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, player, fileDialog, metadataReader, playlistFiles),
            player, fileDialog, Substitute.For<ILibraryScannerService>(),
            Substitute.For<ILibraryCache>(), metadataReader,
            playlistFiles, Substitute.For<ILibraryRootScanner>());
        var library = new LibraryViewModel(
            _persistence, rootScanner, cache, metadataReader, playlists,
            watcher, new DPlayer.Tests.TestSupport.ManualTimeProvider());

        await using var mainVm = new MainViewModel(playerVm, playlists, library, player, playlistService, _persistence);

        await mainVm.InitializeAsync();
        Assert.True(mainVm.IsDesktopLyricsEnabled);
        Assert.True(mainVm.IsDesktopLyricsEffectiveVisible);
        Assert.True(mainVm.IsMiniPlayerAutoOpenOnMinimize);
        Assert.False(mainVm.IsMiniPlayerOpen);
        Assert.False(mainVm.IsMainWindowBackgrounded);

        // Opening NowPlaying while MainWindow is foregrounded suppresses DesktopLyrics.
        mainVm.OpenNowPlayingManual();
        Assert.True(mainVm.IsNowPlayingOpen);
        Assert.False(mainVm.IsDesktopLyricsEffectiveVisible);

        _persistence.ClearReceivedCalls();

        // Backgrounding MainWindow (minimized or hidden to tray) while NowPlaying is open lifts suppression without disk write.
        mainVm.SetMainWindowBackgrounded(true);
        Assert.True(mainVm.IsMainWindowBackgrounded);
        Assert.True(mainVm.IsDesktopLyricsEffectiveVisible);
        await _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());

        // Restoring MainWindow to foreground while NowPlaying remains open re-suppresses DesktopLyrics.
        mainVm.SetMainWindowBackgrounded(false);
        Assert.False(mainVm.IsDesktopLyricsEffectiveVisible);

        // Entering MiniPlayer also immediately lifts DesktopLyrics suppression with zero disk write.
        mainVm.EnterMiniPlayerCommand.Execute(null);
        Assert.True(mainVm.IsMiniPlayerOpen);
        Assert.True(mainVm.IsDesktopLyricsEffectiveVisible);
        await _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());

        // Restoring MainWindow while NowPlaying remains open closes MiniPlayer and re-suppresses DesktopLyrics.
        mainVm.SetMainWindowBackgrounded(false);
        mainVm.MiniPlayer.NotifyMainWindowRestored();
        Assert.False(mainVm.IsMiniPlayerOpen);
        Assert.False(mainVm.IsDesktopLyricsEffectiveVisible);

        // Verify facade commands wire through cleanly.
        mainVm.ToggleMiniPlayerCommand.Execute(null);
        Assert.True(mainVm.IsMiniPlayerOpen);

        mainVm.DismissMiniPlayerCommand.Execute(null);
        Assert.False(mainVm.IsMiniPlayerOpen);

        mainVm.EnterMiniPlayer();
        Assert.True(mainVm.IsMiniPlayerOpen);
        mainVm.ExitMiniPlayerAndRestoreCommand.Execute(null);
        Assert.False(mainVm.IsMiniPlayerOpen);
    }
}
