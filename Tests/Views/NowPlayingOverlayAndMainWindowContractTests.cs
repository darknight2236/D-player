using System.Xml.Linq;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlaylistFiles;
using DPlayer.Tests.TestSupport;
using DPlayer.ViewModels;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class NowPlayingOverlayAndMainWindowContractTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void MainWindow_MountsNowPlayingOverlayAndDynamicPlayQueueLayering()
    {
        var doc = LoadDocument("Views/MainWindow.xaml");

        var titleBar = doc.Descendants()
            .SingleOrDefault(e => e.Name.LocalName == "TitleBar");
        Assert.NotNull(titleBar);
        Assert.Equal("WindowTitleBar", titleBar.Attribute(XamlNs + "Name")?.Value);

        var overlay = doc.Descendants()
            .SingleOrDefault(e => e.Name.LocalName == "NowPlayingOverlayView");
        Assert.NotNull(overlay);
        Assert.Equal("NowPlayingOverlay", overlay.Attribute(XamlNs + "Name")?.Value);
        Assert.Equal("1", overlay.Attribute("Grid.Row")?.Value);
        Assert.Equal("2", overlay.Attribute("Grid.RowSpan")?.Value);
        Assert.Equal("40", overlay.Attribute("Panel.ZIndex")?.Value);
        Assert.Equal("{Binding}", overlay.Attribute("DataContext")?.Value);
        Assert.Equal("{Binding IsNowPlayingOpen}", overlay.Attribute("IsOpen")?.Value);

        var drawer = doc.Descendants()
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "PlayQueueDrawerOverlay");
        Assert.NotNull(drawer);
        Assert.Equal("1", drawer.Attribute("Grid.Row")?.Value);
        Assert.True(int.TryParse(drawer.Attribute("Panel.ZIndex")?.Value, out var drawerZ) && drawerZ >= 60,
            "PlayQueueDrawerOverlay must declare Panel.ZIndex >= 60 above NowPlayingOverlay.");
        Assert.Null(drawer.Attribute("Grid.RowSpan"));

        var drawerStyle = drawer.Descendants(PresentationNs + "Style").FirstOrDefault();
        Assert.NotNull(drawerStyle);
        Assert.Contains(
            drawerStyle.Elements(PresentationNs + "Setter"),
            s => s.Attribute("Property")?.Value == "Grid.RowSpan" && s.Attribute("Value")?.Value == "1");

        var drawerOpenTrigger = drawerStyle.Descendants(PresentationNs + "DataTrigger")
            .SingleOrDefault(t =>
                (t.Attribute("Binding")?.Value?.Contains("IsNowPlayingOpen") ?? false)
                && t.Attribute("Value")?.Value == "True");
        Assert.NotNull(drawerOpenTrigger);
        Assert.Contains(
            drawerOpenTrigger.Elements(PresentationNs + "Setter"),
            s => s.Attribute("Property")?.Value == "Grid.RowSpan" && s.Attribute("Value")?.Value == "2");

        var sheen = doc.Descendants()
            .SingleOrDefault(e => e.Name.LocalName == "AeroSheenOverlay");
        Assert.NotNull(sheen);
        Assert.Equal("90", sheen.Attribute("Panel.ZIndex")?.Value);
        Assert.True(drawerZ < 90, "PlayQueueDrawerOverlay must stay below AeroSheenOverlay (ZIndex 90).");
    }

    [Fact]
    public void TrackInfoView_SuspendsBottomSpectrumWhenNowPlayingIsOpen()
    {
        var doc = LoadDocument("Views/Controls/TrackInfoView.xaml");
        var bottomSpectrum = doc.Descendants()
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "BottomSpectrumView");

        Assert.NotNull(bottomSpectrum);
        var binding = bottomSpectrum.Attribute("IsRenderingSuspended")?.Value ?? string.Empty;
        Assert.Contains("DataContext.IsNowPlayingOpen", binding);
        Assert.Contains("AncestorType=Window", binding);
    }

    [Fact]
    public void NowPlayingOverlayView_MeetsLayoutLyricsSpectrumControlsAndThemeContracts()
    {
        var doc = LoadDocument("Views/Controls/NowPlayingOverlayView.xaml");
        var raw = File.ReadAllText(ResolveRepoFile("Views/Controls/NowPlayingOverlayView.xaml"));

        // Zero WPF BlurEffect or DropShadowEffect
        Assert.DoesNotContain(doc.Descendants(), e => e.Name.LocalName is "BlurEffect" or "DropShadowEffect");

        // Palette brush usages
        Assert.Contains("NowPlayingBackdropScrimBrush", raw);
        Assert.Contains("NowPlayingDockBackground", raw);
        Assert.DoesNotContain("ClearTypeHint=\"Enabled\"", raw);

        // No DynamicResource inside GradientStop.Color
        foreach (var stop in doc.Descendants(PresentationNs + "GradientStop"))
        {
            var color = stop.Attribute("Color")?.Value ?? string.Empty;
            Assert.DoesNotContain("{DynamicResource", color);
        }

        // Left-aligned LyricsFont styles
        var lyricStyles = doc.Descendants(PresentationNs + "Style")
            .Where(s => s.Descendants(PresentationNs + "Setter")
                .Any(st => st.Attribute("Property")?.Value == "FontFamily"
                           && st.Attribute("Value")?.Value == "{StaticResource LyricsFont}"))
            .ToList();
        Assert.True(lyricStyles.Count >= 2, "Expected primary and secondary lyric styles using LyricsFont.");
        foreach (var style in lyricStyles)
        {
            Assert.Contains(
                style.Elements(PresentationNs + "Setter"),
                st => st.Attribute("Property")?.Value == "TextAlignment"
                      && st.Attribute("Value")?.Value == "Left");
        }

        // Adaptive ambient spectrum suspended when IsNowPlayingOpen is false
        var spectrum = doc.Descendants()
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "ImmersiveSpectrumView");
        Assert.NotNull(spectrum);
        Assert.Equal("True", spectrum.Attribute("UseAdaptiveLayout")?.Value);
        Assert.Equal("False", spectrum.Attribute("IsHitTestVisible")?.Value);
        Assert.Equal("Bottom", spectrum.Attribute("VerticalAlignment")?.Value);
        var spectrumStyle = spectrum.Descendants(PresentationNs + "Style").FirstOrDefault();
        Assert.NotNull(spectrumStyle);
        Assert.Contains(
            spectrumStyle.Elements(PresentationNs + "Setter"),
            s => s.Attribute("Property")?.Value == "IsRenderingSuspended" && s.Attribute("Value")?.Value == "True");
        Assert.Contains(
            spectrumStyle.Descendants(PresentationNs + "DataTrigger"),
            t => (t.Attribute("Binding")?.Value?.Contains("IsNowPlayingOpen") ?? false)
                 && t.Attribute("Value")?.Value == "True"
                 && t.Elements(PresentationNs + "Setter").Any(s =>
                     s.Attribute("Property")?.Value == "IsRenderingSuspended" && s.Attribute("Value")?.Value == "False"));

        // Top-right controls & GlassDock
        var fullscreenBtn = doc.Descendants(PresentationNs + "Button")
            .SingleOrDefault(b => b.Attribute(XamlNs + "Name")?.Value == "ToggleFullscreenButton");
        var closeBtn = doc.Descendants(PresentationNs + "Button")
            .SingleOrDefault(b => b.Attribute(XamlNs + "Name")?.Value == "CloseOverlayButton");
        Assert.NotNull(fullscreenBtn);
        Assert.NotNull(closeBtn);
        Assert.Equal("False", fullscreenBtn.Attribute("Focusable")?.Value);
        Assert.Equal("False", closeBtn.Attribute("Focusable")?.Value);

        var dock = doc.Descendants(PresentationNs + "Border")
            .SingleOrDefault(b => b.Attribute(XamlNs + "Name")?.Value == "GlassDock");
        Assert.NotNull(dock);
        Assert.Equal("680", dock.Attribute("MaxWidth")?.Value);
        Assert.Equal("{DynamicResource NowPlayingDockBackground}", dock.Attribute("Background")?.Value);
    }

    [Fact]
    public void NowPlayingOverlayView_GuardsCompact600x500VerticalBudgetForDualAndFocusStages()
    {
        var doc = LoadDocument("Views/Controls/NowPlayingOverlayView.xaml");
        var code = File.ReadAllText(ResolveRepoFile("Views/Controls/NowPlayingOverlayView.xaml.cs"));

        // Named badge containers and ellipsis subtitles must exist in both stages.
        foreach (var name in new[] { "DualBadgesPanel", "FocusBadgesPanel", "DualSubtitleText", "FocusSubtitleText" })
        {
            Assert.Contains(doc.Descendants(), e => e.Attribute(XamlNs + "Name")?.Value == name);
        }

        // Compact layout reserves full GlassDock height (bottom >= 102) and clears TopChromeBar (top = 50 >= 48).
        Assert.Contains("top = 50.0, bottom = isCompact ? 102.0 : 112.0", code);
        Assert.Contains("DualSubtitleText.Margin = new Thickness(0, isCompact ? 4.0 : 6.0, 0, 0);", code);
        Assert.Contains("FocusTitleText.Margin = new Thickness(0, isCompact ? 12.0 : 20.0, 0, 0);", code);
        Assert.Contains("FocusSubtitleText.Margin = new Thickness(0, isCompact ? 4.0 : 6.0, 0, 0);", code);
        Assert.Contains("FocusBadgesPanel.Margin = new Thickness(0, isCompact ? 8.0 : 12.0, 0, 0);", code);

        // Subtitles collapse to single ellipsized line in compact mode with explicit MaxHeight cap.
        Assert.Contains("ApplySubtitleLayout(DualSubtitleText, isCompact,", code);
        Assert.Contains("ApplySubtitleLayout(FocusSubtitleText, isCompact,", code);
        Assert.Contains("TextWrapping.NoWrap", code);
        Assert.Contains("TextTrimming.CharacterEllipsis", code);
        Assert.Contains("block.MaxHeight = isCompact ?", code);

        // Verify worst-case 600x500 (overlay height 464 DIP) vertical sum fits strictly inside stageH.
        const double stageH = 464.0 - 50.0 - 102.0; // 312 DIP
        Assert.Contains("stageH - 164.0", code);
        Assert.Contains("stageH - 168.0", code);

        double dualCover = Math.Clamp(stageH - 164.0, 150.0, 185.0); // 150 DIP (floor)
        double dualTitleMaxH = Math.Ceiling(Math.Round(16.5 * 1.28, 1) * 2.0 + 1.0); // 44 DIP
        double subtitleMaxH = Math.Ceiling(12.5 * 1.45 + 1.0); // 20 DIP
        const double twoWrappedBadgeRows = 50.0; // 2 * (15 + 2 + 4 + 4)
        double dualWorstCase = dualCover + (12.0 + dualTitleMaxH) + (4.0 + subtitleMaxH) + (8.0 + twoWrappedBadgeRows);
        Assert.True(dualWorstCase < stageH, $"Dual worst-case height {dualWorstCase} must fit within {stageH}.");

        double focusCover = Math.Clamp(stageH - 168.0, 144.0, 204.0); // 144 DIP
        double focusTitleMaxH = Math.Ceiling(Math.Round(19.0 * 1.28, 1) * 2.0 + 1.0); // 50 DIP
        double focusWorstCase = focusCover + (12.0 + focusTitleMaxH) + (4.0 + subtitleMaxH) + (8.0 + twoWrappedBadgeRows);
        Assert.True(focusWorstCase < stageH, $"Focus worst-case height {focusWorstCase} must fit within {stageH}.");
    }

    [Fact]
    public void MainWindow_SubscribesPreviewKeyDownAfterIdleMonitor_AndGuardsAutoIdleAndMenus()
    {
        var xaml = File.ReadAllText(ResolveRepoFile("Views/MainWindow.xaml"));
        var doc = LoadDocument("Views/MainWindow.xaml");
        var source = File.ReadAllText(ResolveRepoFile("Views/MainWindow.xaml.cs"));

        Assert.DoesNotContain("PreviewKeyDown=\"MainWindow_PreviewKeyDown\"", xaml);
        Assert.Null(doc.Root?.Attribute("PreviewKeyDown"));

        var idleIdx = source.IndexOf("new ForegroundIdleMonitor(", StringComparison.Ordinal);
        var subscribeIdx = source.IndexOf("PreviewKeyDown += MainWindow_PreviewKeyDown;", StringComparison.Ordinal);
        Assert.True(idleIdx >= 0 && subscribeIdx > idleIdx,
            "MainWindow must subscribe PreviewKeyDown += MainWindow_PreviewKeyDown strictly after constructing ForegroundIdleMonitor.");

        Assert.Contains("PreviewKeyDown -= MainWindow_PreviewKeyDown;", source);

        var keyDownStart = source.IndexOf("private void MainWindow_PreviewKeyDown(", StringComparison.Ordinal);
        var mapKeyStart = source.IndexOf("private static ShortcutKey MapKey(", keyDownStart, StringComparison.Ordinal);
        Assert.True(keyDownStart >= 0 && mapKeyStart > keyDownStart);
        var keyDownBody = source[keyDownStart..mapKeyStart];
        Assert.Contains("NowPlayingOpenMode.AutoIdle", keyDownBody);
        Assert.Contains("IsAnyMenuOpen()", keyDownBody);

        var idleStateStart = source.IndexOf("GetIdleHostState()", StringComparison.Ordinal);
        var hasModalStart = source.IndexOf("internal bool HasOpenModalChild", idleStateStart, StringComparison.Ordinal);
        Assert.True(idleStateStart >= 0 && hasModalStart > idleStateStart);
        Assert.Contains("IsAnyMenuOpen()", source[idleStateStart..hasModalStart]);
        Assert.Contains("private bool IsAnyMenuOpen()", source);
    }

    [Fact]
    public void NowPlayingOverlayView_AttachesLyricsScrollOnlyWhenOpen_AndGuardsHiddenLayoutUpdated()
    {
        var overlayCode = File.ReadAllText(ResolveRepoFile("Views/Controls/NowPlayingOverlayView.xaml.cs"));
        var lyricsCode = File.ReadAllText(ResolveRepoFile("Views/Controls/LyricsSmoothScrollController.cs"));

        var openStart = overlayCode.IndexOf("private void AnimateOpen()", StringComparison.Ordinal);
        var closeStart = overlayCode.IndexOf("private void AnimateClose()", openStart, StringComparison.Ordinal);
        Assert.True(openStart >= 0 && closeStart > openStart);
        var openBody = overlayCode[openStart..closeStart];
        var visIdx = openBody.IndexOf("Visibility = Visibility.Visible;", StringComparison.Ordinal);
        var attachCallIdx = openBody.IndexOf("AttachViewModel(", StringComparison.Ordinal);
        Assert.True(visIdx >= 0 && attachCallIdx > visIdx,
            "AnimateOpen must set Visibility = Visibility.Visible strictly before AttachViewModel.");

        var beginTransitionStart = overlayCode.IndexOf("private int BeginStageTransition(", closeStart, StringComparison.Ordinal);
        Assert.True(beginTransitionStart > closeStart);
        Assert.Contains("_lyricsScroll.Detach();", overlayCode[closeStart..beginTransitionStart]);

        var attachVmStart = overlayCode.IndexOf("private void AttachViewModel(", StringComparison.Ordinal);
        var detachVmStart = overlayCode.IndexOf("private void DetachViewModel()", attachVmStart, StringComparison.Ordinal);
        Assert.True(attachVmStart >= 0 && detachVmStart > attachVmStart);
        var attachVmBody = overlayCode[attachVmStart..detachVmStart];
        Assert.Contains("if (IsOpen)", attachVmBody);
        Assert.Contains("_lyricsScroll.Attach(_playerVm);", attachVmBody);
        Assert.Contains("else", attachVmBody);
        Assert.Contains("_lyricsScroll.Detach();", attachVmBody);

        var dataCtxStart = overlayCode.IndexOf("private void OnDataContextChanged(", StringComparison.Ordinal);
        Assert.True(dataCtxStart >= 0 && attachVmStart > dataCtxStart);
        Assert.Contains("_lyricsScroll.SnapToCurrentLine();", overlayCode[dataCtxStart..attachVmStart]);

        var tryCenterStart = lyricsCode.IndexOf("private bool TryCenterLine(", StringComparison.Ordinal);
        var attachRenderStart = lyricsCode.IndexOf("private void AttachRenderingHook()", tryCenterStart, StringComparison.Ordinal);
        Assert.True(tryCenterStart >= 0 && attachRenderStart > tryCenterStart);
        var tryCenterBody = lyricsCode[tryCenterStart..attachRenderStart];
        Assert.Contains("_owner.Visibility != Visibility.Visible", tryCenterBody);
        Assert.Contains("DetachLayoutUpdatedHook();", tryCenterBody);
        Assert.Contains("return false;", tryCenterBody);

        var queueStart = lyricsCode.IndexOf("private void QueueCenterLine(", StringComparison.Ordinal);
        Assert.True(queueStart >= 0 && tryCenterStart > queueStart);
        Assert.Contains("_owner.Visibility != Visibility.Visible", lyricsCode[queueStart..tryCenterStart]);
    }

    [Fact]
    public void MainWindowCodeBehind_WiresFullscreenIdleGuardShortcutsAndCleanup()
    {
        var source = File.ReadAllText(ResolveRepoFile("Views/MainWindow.xaml.cs"));

        Assert.Contains("new WindowFullscreenController(", source);
        Assert.Contains("IsBoundsTrackingFrozen: true", source);
        Assert.Contains("new ForegroundIdleMonitor(", source);
        Assert.Contains("HasOpenTransientPopup", source);
        Assert.Contains("Key.I => ShortcutKey.I", source);
        Assert.Contains("Key.F11 => ShortcutKey.F11", source);
        Assert.Contains("IsNowPlayingOpen: _vm.IsNowPlayingOpen", source);
        Assert.Contains("WindowShortcutAction.ToggleNowPlaying", source);
        Assert.Contains("WindowShortcutAction.ToggleNowPlayingFullscreen", source);
        Assert.Contains("WindowShortcutAction.CloseNowPlaying", source);
        Assert.Contains("_idleMonitor?.Dispose()", source);

        var closingStart = source.IndexOf("private async void Window_Closing", StringComparison.Ordinal);
        var closingEnd = source.IndexOf("private Rect? ResolveBoundsToPersist()", closingStart, StringComparison.Ordinal);
        Assert.True(closingStart >= 0 && closingEnd > closingStart);
        Assert.Contains("_vm.CloseNowPlaying()", source[closingStart..closingEnd]);

        var errorStart = source.IndexOf("private void HandleOutputDeviceError", StringComparison.Ordinal);
        var errorEnd = source.IndexOf("private void EnsureVisible()", errorStart, StringComparison.Ordinal);
        Assert.True(errorStart >= 0 && errorEnd > errorStart);
        var errorBody = source[errorStart..errorEnd];
        Assert.Contains("NowPlayingOpenMode.AutoIdle", errorBody);
        Assert.Contains("_vm.CloseNowPlaying()", errorBody);
    }

    [Fact]
    public async Task MainViewModel_InitializeAsync_LoadsNowPlayingAutoOpenSettings()
    {
        var settings = Substitute.For<ISettingsPersistence>();
        settings.LoadAsync().Returns(Task.FromResult(new AppSettings
        {
            NowPlayingAutoOpenEnabled = true,
            NowPlayingAutoOpenIdleSeconds = 300,
        }));

        var vm = CreateMainViewModel(settings);
        await vm.InitializeAsync();

        Assert.True(vm.NowPlayingSession.AutoOpenEnabled);
        Assert.Equal(300, vm.NowPlayingSession.AutoOpenIdleSeconds);
    }

    [Fact]
    public void MainViewModel_ToggleFullscreenAndLayeredEscapeSequence_BehaveEndToEnd()
    {
        var settings = Substitute.For<ISettingsPersistence>();
        settings.LoadAsync().Returns(Task.FromResult(new AppSettings()));
        var vm = CreateMainViewModel(settings);

        Assert.False(vm.IsNowPlayingOpen);
        Assert.False(vm.IsNowPlayingFullscreen);
        Assert.Equal(NowPlayingOpenMode.Closed, vm.NowPlayingOpenMode);

        // ToggleNowPlayingFullscreen from closed -> Manual + Fullscreen
        vm.ToggleNowPlayingFullscreen();
        Assert.True(vm.IsNowPlayingOpen);
        Assert.Equal(NowPlayingOpenMode.Manual, vm.NowPlayingOpenMode);
        Assert.True(vm.IsNowPlayingFullscreen);

        // Open play queue over fullscreen Now Playing
        vm.TogglePlayQueueCommand.Execute(null);
        Assert.True(vm.IsPlayQueueOpen);

        // First Esc peels off PlayQueue while keeping NowPlaying open & fullscreen
        var firstAction = WindowShortcutResolver.Resolve(
            ShortcutKey.Escape,
            ShortcutModifiers.None,
            new ShortcutFocusContext(
                IsBlockedByModalOrMenu: false,
                IsTextInputFocused: false,
                IsSliderFocused: false,
                IsSpaceConsumerFocused: false,
                IsLibraryViewActive: false,
                IsRepeat: false,
                IsPlayQueueOpen: vm.IsPlayQueueOpen,
                IsNowPlayingOpen: vm.IsNowPlayingOpen));
        Assert.Equal(WindowShortcutAction.ClosePlayQueue, firstAction);
        vm.ClosePlayQueue();

        Assert.False(vm.IsPlayQueueOpen);
        Assert.True(vm.IsNowPlayingOpen);
        Assert.True(vm.IsNowPlayingFullscreen);

        // Second Esc closes Now Playing and resets fullscreen
        var secondAction = WindowShortcutResolver.Resolve(
            ShortcutKey.Escape,
            ShortcutModifiers.None,
            new ShortcutFocusContext(
                IsBlockedByModalOrMenu: false,
                IsTextInputFocused: false,
                IsSliderFocused: false,
                IsSpaceConsumerFocused: false,
                IsLibraryViewActive: false,
                IsRepeat: false,
                IsPlayQueueOpen: vm.IsPlayQueueOpen,
                IsNowPlayingOpen: vm.IsNowPlayingOpen));
        Assert.Equal(WindowShortcutAction.CloseNowPlaying, secondAction);
        vm.CloseNowPlaying();

        Assert.False(vm.IsNowPlayingOpen);
        Assert.Equal(NowPlayingOpenMode.Closed, vm.NowPlayingOpenMode);
        Assert.False(vm.IsNowPlayingFullscreen);

        // Direct F11 from Closed -> F11 returns directly to Closed (normal main UI)
        vm.ToggleNowPlayingFullscreen();
        Assert.True(vm.IsNowPlayingOpen);
        Assert.True(vm.IsNowPlayingFullscreen);

        vm.ToggleNowPlayingFullscreen();
        Assert.False(vm.IsNowPlayingOpen);
        Assert.Equal(NowPlayingOpenMode.Closed, vm.NowPlayingOpenMode);
        Assert.False(vm.IsNowPlayingFullscreen);
    }

    private static MainViewModel CreateMainViewModel(ISettingsPersistence settings)
    {
        var player = Substitute.For<IPlaybackService>();
        var playlistService = Substitute.For<IPlaylistService>();
        var fileDialog = Substitute.For<IFileDialogService>();
        var metadataReader = Substitute.For<ITrackMetadataReader>();
        var playlistFiles = Substitute.For<IPlaylistFileService>();
        var rootScanner = Substitute.For<ILibraryRootScanner>();
        var cache = Substitute.For<ILibraryCache>();
        var watcher = Substitute.For<ILibraryWatcher>();
        var clock = new ManualTimeProvider();

        playlistService.LoadAsync().Returns(Task.FromResult(new QueueState()));
        rootScanner.ScanAsync(Arg.Any<string>(), Arg.Any<LibraryScanLease>())
            .Returns(ci => Task.FromResult(new LibraryRootSnapshot(
                ci.ArgAt<string>(0), Array.Empty<LibraryCacheEntry>(),
                IsUnavailable: true, CacheWriteFailed: false,
                Array.Empty<string>(), Array.Empty<string>())));
        watcher.ReplaceRootsAsync(Arg.Any<long>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()));

        var playerVm = new PlayerViewModel(player, settings, Options.Create(new AppSettings()));
        var playlists = new PlaylistsViewModel(
            seed => new PlaylistViewModel(seed, player, fileDialog, metadataReader, playlistFiles),
            player, fileDialog, Substitute.For<ILibraryScannerService>(),
            Substitute.For<ILibraryCache>(), Substitute.For<ITrackMetadataReader>(),
            playlistFiles, Substitute.For<ILibraryRootScanner>());
        var library = new LibraryViewModel(settings, rootScanner, cache, metadataReader, playlists, watcher, clock);
        return new MainViewModel(playerVm, playlists, library, player, playlistService, settings, clock: clock);
    }

    private static XDocument LoadDocument(string relativePath)
        => XDocument.Load(ResolveRepoFile(relativePath));

    private static string ResolveRepoFile(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "D-player.slnf")))
                return Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException($"Could not locate repository root starting from {AppContext.BaseDirectory}");
    }
}
