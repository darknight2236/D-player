using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;
using DPlayer.ViewModels;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class DesktopLyricsSessionControllerTests
{
    private readonly ISettingsPersistence _persistence = Substitute.For<ISettingsPersistence>();
    private AppSettings _stored = new();

    public DesktopLyricsSessionControllerTests()
    {
        _persistence.UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>())
            .Returns(ci =>
            {
                var mutator = ci.ArgAt<Func<AppSettings, AppSettings>>(0);
                _stored = mutator(_stored);
                return Task.CompletedTask;
            });
    }

    private DesktopLyricsSessionController CreateController() => new(_persistence);

    [Fact]
    public void Initialize_HydratesAndNormalizesWithoutPersisting()
    {
        var controller = CreateController();
        var stateChanges = 0;
        controller.StateChanged += () => stateChanges++;

        controller.Initialize(new AppSettings
        {
            DesktopLyricsEnabled = true,
            DesktopLyricsLocked = true,
            DesktopLyricsFontSize = 99,
            DesktopLyricsPalette = "frostcyan",
            DesktopLyricsLeft = double.NaN,
            DesktopLyricsTop = 320,
            DesktopLyricsWidth = 200,
        });

        Assert.True(controller.IsEnabled);
        Assert.True(controller.IsLocked);
        Assert.True(controller.IsEffectiveVisible);
        Assert.Equal(40, controller.FontSize);
        Assert.Equal("FrostCyan", controller.PaletteKey);
        Assert.Null(controller.SavedLeft);
        Assert.Equal(320, controller.SavedTop);
        Assert.Equal(420, controller.SavedWidth);
        Assert.Equal(1, stateChanges);
        _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
    }

    [Fact]
    public void ToggleEnableLockAndStepFontSize_PersistAndClampBetween20And40()
    {
        var controller = CreateController();
        controller.Initialize(new AppSettings());
        _persistence.ClearReceivedCalls();

        controller.ToggleEnabled();
        Assert.True(controller.IsEnabled);
        Assert.True(_stored.DesktopLyricsEnabled);

        controller.ToggleLocked();
        Assert.True(controller.IsLocked);
        Assert.True(_stored.DesktopLyricsLocked);

        // No-op when setting same value.
        _persistence.ClearReceivedCalls();
        controller.SetEnabled(true);
        controller.SetLocked(true);
        _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());

        // StepFontSize clamps to [20, 40].
        controller.StepFontSize(100);
        Assert.Equal(40, controller.FontSize);
        Assert.Equal(40, _stored.DesktopLyricsFontSize);

        _persistence.ClearReceivedCalls();
        controller.StepFontSize(2);
        _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());

        controller.StepFontSize(-100);
        Assert.Equal(20, controller.FontSize);
        Assert.Equal(20, _stored.DesktopLyricsFontSize);
    }

    [Fact]
    public void SetSuppressedByNowPlaying_UpdatesEffectiveVisibilityWithoutDiskWrite()
    {
        var controller = CreateController();
        controller.Initialize(new AppSettings { DesktopLyricsEnabled = true });
        _persistence.ClearReceivedCalls();

        var changes = 0;
        controller.StateChanged += () => changes++;

        controller.SetSuppressedByNowPlaying(true);
        Assert.True(controller.IsEnabled);
        Assert.True(controller.IsSuppressedByNowPlaying);
        Assert.False(controller.IsEffectiveVisible);
        Assert.Equal(1, changes);

        controller.SetSuppressedByNowPlaying(false);
        Assert.False(controller.IsSuppressedByNowPlaying);
        Assert.True(controller.IsEffectiveVisible);
        Assert.Equal(2, changes);

        _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
    }

    [Fact]
    public void PreviewRestoreAndApplySavedSettings_NeverWriteDiskAndEmitBoundsResetRequested()
    {
        var controller = CreateController();
        controller.Initialize(new AppSettings
        {
            DesktopLyricsEnabled = true,
            DesktopLyricsLocked = false,
            DesktopLyricsFontSize = 28,
            DesktopLyricsPalette = "TwilightCrystal",
            DesktopLyricsLeft = 100,
            DesktopLyricsTop = 200,
            DesktopLyricsWidth = 900,
        });
        _persistence.ClearReceivedCalls();

        var snapshot = controller.CaptureSnapshot();
        var resets = 0;
        controller.BoundsResetRequested += () => resets++;

        // Live preview with resetPosition = true mutates in-memory only and raises BoundsResetRequested.
        controller.PreviewSettings(false, true, 36, "WarmAmber", resetPosition: true);
        Assert.False(controller.IsEnabled);
        Assert.True(controller.IsLocked);
        Assert.Equal(36, controller.FontSize);
        Assert.Equal("WarmAmber", controller.PaletteKey);
        Assert.Null(controller.SavedLeft);
        Assert.Null(controller.SavedTop);
        Assert.Equal(DesktopLyricsLayoutPolicy.DefaultWidth, controller.SavedWidth);
        Assert.Equal(1, resets);

        // Cancel restores full snapshot and raises BoundsResetRequested because bounds changed.
        controller.RestoreSnapshot(snapshot);
        Assert.True(controller.IsEnabled);
        Assert.False(controller.IsLocked);
        Assert.Equal(28, controller.FontSize);
        Assert.Equal("TwilightCrystal", controller.PaletteKey);
        Assert.Equal(100, controller.SavedLeft);
        Assert.Equal(200, controller.SavedTop);
        Assert.Equal(900, controller.SavedWidth);
        Assert.Equal(2, resets);

        // ApplySavedSettings updates runtime state without extra UpdateAsync write.
        controller.ApplySavedSettings(true, true, 32, "VividViolet", resetPosition: true);
        Assert.True(controller.IsEnabled);
        Assert.True(controller.IsLocked);
        Assert.Equal(32, controller.FontSize);
        Assert.Equal("VividViolet", controller.PaletteKey);
        Assert.Null(controller.SavedLeft);
        Assert.Null(controller.SavedTop);
        Assert.Equal(DesktopLyricsLayoutPolicy.DefaultWidth, controller.SavedWidth);
        Assert.Equal(3, resets);

        _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());
    }

    [Fact]
    public void UpdateSavedBounds_SanitizesAndRespectsPersistFlag()
    {
        var controller = CreateController();
        controller.Initialize(new AppSettings());
        _persistence.ClearReceivedCalls();

        controller.UpdateSavedBounds(double.PositiveInfinity, 40, 2000, persist: false);
        Assert.Null(controller.SavedLeft);
        Assert.Equal(40, controller.SavedTop);
        Assert.Equal(DesktopLyricsLayoutPolicy.MaxWidth, controller.SavedWidth);
        _persistence.DidNotReceive().UpdateAsync(Arg.Any<Func<AppSettings, AppSettings>>());

        controller.UpdateSavedBounds(120, 340, 820, persist: true);
        Assert.Equal(120, controller.SavedLeft);
        Assert.Equal(340, controller.SavedTop);
        Assert.Equal(820, controller.SavedWidth);
        Assert.Equal(120, _stored.DesktopLyricsLeft);
        Assert.Equal(340, _stored.DesktopLyricsTop);
        Assert.Equal(820, _stored.DesktopLyricsWidth);
    }

    [Fact]
    public async Task MainViewModelFacade_HydratesTogglesAndSuppressesDuringNowPlaying()
    {
        var player = Substitute.For<IPlaybackService>();
        var playlistService = Substitute.For<IPlaylistService>();
        var fileDialog = Substitute.For<IFileDialogService>();
        var metadataReader = Substitute.For<ITrackMetadataReader>();
        var playlistFiles = Substitute.For<IPlaylistFileService>();
        var rootScanner = Substitute.For<ILibraryRootScanner>();
        var cache = Substitute.For<ILibraryCache>();
        var watcher = Substitute.For<ILibraryWatcher>();

        _stored = new AppSettings { DesktopLyricsEnabled = true, DesktopLyricsLocked = false };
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

        var changedProps = new List<string?>();
        mainVm.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);

        await mainVm.InitializeAsync();
        Assert.True(mainVm.IsDesktopLyricsEnabled);
        Assert.False(mainVm.IsDesktopLyricsLocked);
        Assert.True(mainVm.IsDesktopLyricsEffectiveVisible);
        Assert.Contains(nameof(MainViewModel.IsDesktopLyricsEnabled), changedProps);
        Assert.Contains(nameof(MainViewModel.IsDesktopLyricsEffectiveVisible), changedProps);

        mainVm.OpenNowPlayingManual();
        Assert.True(mainVm.IsDesktopLyricsEnabled);
        Assert.False(mainVm.IsDesktopLyricsEffectiveVisible);

        mainVm.CloseNowPlaying();
        Assert.True(mainVm.IsDesktopLyricsEffectiveVisible);

        mainVm.ToggleDesktopLyricsLockCommand.Execute(null);
        Assert.True(mainVm.IsDesktopLyricsLocked);
        Assert.True(_stored.DesktopLyricsLocked);

        mainVm.ToggleDesktopLyricsCommand.Execute(null);
        Assert.False(mainVm.IsDesktopLyricsEnabled);
        Assert.False(mainVm.IsDesktopLyricsEffectiveVisible);
        Assert.False(_stored.DesktopLyricsEnabled);

        mainVm.SetDesktopLyricsEnabled(true);
        Assert.True(mainVm.IsDesktopLyricsEnabled);
        Assert.True(_stored.DesktopLyricsEnabled);
    }
}
