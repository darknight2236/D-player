using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class Phase49TransitionsAndDialogsContractTests
{
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace MotionNs = "clr-namespace:DPlayer.Views.Animation";

    private static readonly Regex DialogsNamespaceDeclRegex = new(
        @"^\s*namespace\s+DPlayer\.Views\.Dialogs\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex ForbiddenDialogUsingRegex = new(
        @"^\s*using\s+DPlayer\.Views(?:\.Controls)?\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly string[] SevenDialogXamlPaths =
    [
        "Views/Dialogs/SettingsDialog.xaml",
        "Views/Dialogs/EqualizerDialog.xaml",
        "Views/Dialogs/NewPlaylistDialog.xaml",
        "Views/Dialogs/AddToPlaylistDialog.xaml",
        "Views/Dialogs/TrackPropertiesDialog.xaml",
        "Views/Dialogs/ConfirmDialog.xaml",
        "Views/Dialogs/PromptDialog.xaml",
    ];

    [Fact]
    public void AllSevenGlassDialogs_EnableDialogEntranceOnShellSurfaceRoot_AndKeepTrackPropertiesIsolatedAndUnder450Loc()
    {
        foreach (var relativePath in SevenDialogXamlPaths)
        {
            var raw = ReadRepoText(relativePath);
            var doc = XDocument.Parse(raw);
            var root = doc.Root;
            Assert.NotNull(root);
            Assert.Equal("True", (string?)root!.Attribute("UseLayoutRounding"));

            Assert.Contains("xmlns:motion=\"clr-namespace:DPlayer.Views.Animation\"", raw, StringComparison.Ordinal);
            Assert.DoesNotContain(doc.Descendants(), e => e.Name.LocalName is "BlurEffect" or "DropShadowEffect");

            var shellSurface = doc.Descendants(PresentationNs + "Border")
                .SingleOrDefault(b => (string?)b.Attribute(XamlNs + "Name") == "ShellSurfaceRoot");
            Assert.NotNull(shellSurface);
            Assert.Equal("True", (string?)shellSurface!.Attribute(MotionNs + "FluentMotion.EnableDialogEntrance"));
        }

        var trackPropsMainPath = ResolveRepoFile("Views/Dialogs/TrackPropertiesDialog.xaml.cs");
        var trackPropsMotionPath = ResolveRepoFile("Views/Dialogs/TrackPropertiesDialog.Motion.cs");
        Assert.True(File.Exists(trackPropsMainPath), $"Expected file to exist: {trackPropsMainPath}");
        Assert.True(File.Exists(trackPropsMotionPath), $"Expected file to exist: {trackPropsMotionPath}");

        var mainLines = File.ReadAllLines(trackPropsMainPath);
        Assert.True(mainLines.Length <= 450,
            $"TrackPropertiesDialog.xaml.cs must stay <= 450 LOC (actual: {mainLines.Length}).");

        foreach (var path in new[] { trackPropsMainPath, trackPropsMotionPath })
        {
            var code = File.ReadAllText(path);
            var fileName = Path.GetFileName(path);
            Assert.True(DialogsNamespaceDeclRegex.IsMatch(code),
                $"{fileName} must declare file-scoped 'namespace DPlayer.Views.Dialogs;'.");
            Assert.False(ForbiddenDialogUsingRegex.IsMatch(code),
                $"{fileName} must NOT import DPlayer.Views or DPlayer.Views.Controls (M2 = 0).");
            Assert.DoesNotContain("BlurEffect", code, StringComparison.Ordinal);
            Assert.DoesNotContain("DropShadowEffect", code, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void SettingsAndTrackPropertiesDialogs_AnimateDirectionalTabTransitionsWithMotionPlannerAndTabSwitchDuration()
    {
        var settingsCode = ReadRepoText("Views/Dialogs/SettingsDialog.xaml.cs");
        Assert.Contains("using DPlayer.Views.Animation;", settingsCode, StringComparison.Ordinal);
        var applyTabBody = ExtractMethodBody(settingsCode, "ApplyActiveTab");
        Assert.Contains("MotionTransitionPlanner.ComputeTabOffsetX(", applyTabBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.PlayEntrance(", applyTabBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.TabSwitchDuration", applyTabBody, StringComparison.Ordinal);

        var trackPropsMain = ReadRepoText("Views/Dialogs/TrackPropertiesDialog.xaml.cs");
        var inspectorTabBody = ExtractMethodBody(trackPropsMain, "InspectorTab_Checked");
        Assert.Contains("AnimateTabTransition(", inspectorTabBody, StringComparison.Ordinal);

        var trackPropsMotion = ReadRepoText("Views/Dialogs/TrackPropertiesDialog.Motion.cs");
        Assert.Contains("using DPlayer.Models;", trackPropsMotion, StringComparison.Ordinal);
        Assert.Contains("using DPlayer.Views.Animation;", trackPropsMotion, StringComparison.Ordinal);
        var animateTabBody = ExtractMethodBody(trackPropsMotion, "AnimateTabTransition");
        Assert.Contains("MotionTransitionPlanner.ComputeTabOffsetX(", animateTabBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.PlayEntrance(", animateTabBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.TabSwitchDuration", animateTabBody, StringComparison.Ordinal);
    }

    [Fact]
    public void LibraryViewAndSearchView_UseDirectionalTransitionPlannerAndKeepSearchBoxStationary()
    {
        var libraryXaml = ReadRepoText("Views/Controls/LibraryView.xaml");
        var libraryDoc = XDocument.Parse(libraryXaml);

        foreach (var requiredName in new[] { "ArtistsPageBorder", "AlbumsPageBorder", "ArtistDetailPageGrid", "AlbumDetailView" })
        {
            Assert.Contains(
                libraryDoc.Descendants(),
                e => (string?)e.Attribute(XamlNs + "Name") == requiredName);
        }

        // SortContextMenuStyle declares 125ms 120 FPS entrance without HoldEnd clocks
        var sortMenuStyle = libraryDoc.Descendants(PresentationNs + "Style")
            .Single(s => (string?)s.Attribute(XamlNs + "Key") == "SortContextMenuStyle");
        AssertHas120FpsPopupEntranceStoryboard(sortMenuStyle, "SortContextMenuStyle");

        // LibraryView.Motion.cs uses MotionTransitionPlanner and calls SearchView.PlayResultsEntrance
        var motionPath = ResolveRepoFile("Views/Controls/LibraryView.Motion.cs");
        Assert.True(File.Exists(motionPath), $"Expected file to exist: {motionPath}");
        var motionCode = File.ReadAllText(motionPath);
        Assert.Contains("namespace DPlayer.Views.Controls;", motionCode, StringComparison.Ordinal);
        Assert.Contains("using DPlayer.Models;", motionCode, StringComparison.Ordinal);
        Assert.Contains("using DPlayer.Views.Animation;", motionCode, StringComparison.Ordinal);
        Assert.Contains("MotionTransitionPlanner.ClassifyLibraryTransition(", motionCode, StringComparison.Ordinal);
        Assert.Contains("MotionTransitionPlanner.GetLibraryEntranceOffset(", motionCode, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.PlayEntrance(", motionCode, StringComparison.Ordinal);
        Assert.Contains("SearchView.PlayResultsEntrance(", motionCode, StringComparison.Ordinal);
        Assert.DoesNotContain("FluentMotion.PlayEntrance(SearchView", motionCode, StringComparison.Ordinal);

        // LibrarySearchView animates ONLY ResultsScroll in Row 1, keeping Row 0 SearchBox stationary
        var searchDoc = XDocument.Load(ResolveRepoFile("Views/Controls/LibrarySearchView.xaml"));
        var searchBarPanel = searchDoc.Descendants(PresentationNs + "Grid")
            .SingleOrDefault(g => (string?)g.Attribute(XamlNs + "Name") == "SearchBarPanel");
        var resultsScroll = searchDoc.Descendants()
            .SingleOrDefault(e => (string?)e.Attribute(XamlNs + "Name") == "ResultsScroll");
        Assert.NotNull(searchBarPanel);
        Assert.NotNull(resultsScroll);
        Assert.Equal("0", (string?)searchBarPanel!.Attribute("Grid.Row"));
        Assert.Equal("1", (string?)resultsScroll!.Attribute("Grid.Row"));
        Assert.DoesNotContain(
            resultsScroll.Descendants(),
            e => (string?)e.Attribute(XamlNs + "Name") == "SearchBox");

        var searchCode = ReadRepoText("Views/Controls/LibrarySearchView.xaml.cs");
        Assert.Contains("using DPlayer.Views.Animation;", searchCode, StringComparison.Ordinal);
        var playResultsBody = ExtractMethodBody(searchCode, "PlayResultsEntrance");
        Assert.Contains("FluentMotion.PlayEntrance(ResultsScroll,", playResultsBody, StringComparison.Ordinal);
        Assert.DoesNotContain("SearchBox", playResultsBody, StringComparison.Ordinal);
        Assert.DoesNotContain("SearchBarPanel", playResultsBody, StringComparison.Ordinal);
    }

    [Fact]
    public void TrackInfoViewMotion_CrossfadesAmbientGlowAndResetsOverlayOnThemeChangeAndUnload()
    {
        var xamlRaw = ReadRepoText("Views/Controls/TrackInfoView.xaml");
        var doc = XDocument.Parse(xamlRaw);
        Assert.DoesNotContain(doc.Descendants(), e => e.Name.LocalName is "BlurEffect" or "DropShadowEffect");

        var baseGlow = doc.Descendants(PresentationNs + "Border")
            .SingleOrDefault(b => (string?)b.Attribute(XamlNs + "Name") == "AmbientGlowOverlay");
        var fadeGlow = doc.Descendants(PresentationNs + "Border")
            .SingleOrDefault(b => (string?)b.Attribute(XamlNs + "Name") == "AmbientGlowFadeOverlay");
        Assert.NotNull(baseGlow);
        Assert.NotNull(fadeGlow);
        Assert.Same(baseGlow!.Parent, fadeGlow!.Parent);
        Assert.Equal("2", (string?)fadeGlow.Attribute("Grid.RowSpan"));
        Assert.Equal("False", (string?)fadeGlow.Attribute("IsHitTestVisible"));
        Assert.Equal("0", (string?)fadeGlow.Attribute("Opacity"));

        Assert.Contains(doc.Descendants(), e => (string?)e.Attribute(XamlNs + "Name") == "ExpandedCoverArtHost");
        Assert.Contains(doc.Descendants(), e => (string?)e.Attribute(XamlNs + "Name") == "CollapsedCoverArtBorder");

        var mainCode = ReadRepoText("Views/Controls/TrackInfoView.xaml.cs");
        var onUnloadedBody = ExtractMethodBody(mainCode, "OnUnloaded");
        Assert.Contains("ResetMotionVisuals()", onUnloadedBody, StringComparison.Ordinal);

        var onThemeBody = ExtractMethodBody(mainCode, "OnEffectiveThemeChanged");
        Assert.Contains("UpdateAmbientGlow(animate: false)", onThemeBody, StringComparison.Ordinal);

        var motionPath = ResolveRepoFile("Views/Controls/TrackInfoView.Motion.cs");
        Assert.True(File.Exists(motionPath), $"Expected file to exist: {motionPath}");
        var motionCode = File.ReadAllText(motionPath);
        Assert.Contains("namespace DPlayer.Views.Controls;", motionCode, StringComparison.Ordinal);
        Assert.Contains("using DPlayer.Views.Animation;", motionCode, StringComparison.Ordinal);
        Assert.DoesNotContain("new DoubleAnimation", motionCode, StringComparison.Ordinal);
        Assert.DoesNotContain("BlurEffect", motionCode, StringComparison.Ordinal);
        Assert.DoesNotContain("DropShadowEffect", motionCode, StringComparison.Ordinal);

        // 240ms 120 FPS ambient glow crossfade + clean reset on theme change & unload (Review Focus #5)
        Assert.Contains("TimeSpan.FromMilliseconds(240)", motionCode, StringComparison.Ordinal);
        Assert.Contains("TimeSpan.FromMilliseconds(200)", motionCode, StringComparison.Ordinal);
        Assert.Contains("TimeSpan.FromMilliseconds(155)", motionCode, StringComparison.Ordinal);

        var updateGlowBody = ExtractMethodBody(motionCode, "UpdateAmbientGlow");
        Assert.Contains("ResetAmbientGlowCrossfade();", updateGlowBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.CreateAnimation(", updateGlowBody, StringComparison.Ordinal);
        Assert.Contains("AmbientGlowFadeOverlay.Background = targetBrush;", updateGlowBody, StringComparison.Ordinal);
        Assert.Contains("AmbientGlowOverlay.Background = targetBrush;", updateGlowBody, StringComparison.Ordinal);
        Assert.Contains("AmbientGlowFadeOverlay.BeginAnimation(UIElement.OpacityProperty, null);", updateGlowBody, StringComparison.Ordinal);
        Assert.Contains("AmbientGlowFadeOverlay.Background = null;", updateGlowBody, StringComparison.Ordinal);

        var resetGlowBody = ExtractMethodBody(motionCode, "ResetAmbientGlowCrossfade");
        Assert.Contains("_ambientGlowToken++", resetGlowBody, StringComparison.Ordinal);
        Assert.Contains("AmbientGlowFadeOverlay.BeginAnimation(UIElement.OpacityProperty, null);", resetGlowBody, StringComparison.Ordinal);
        Assert.Contains("AmbientGlowFadeOverlay.Opacity = 0.0;", resetGlowBody, StringComparison.Ordinal);
        Assert.Contains("AmbientGlowFadeOverlay.Background = null;", resetGlowBody, StringComparison.Ordinal);

        // 200ms cover art settle on ExpandedCoverArtHost / CollapsedCoverArtBorder
        var coverSettleBody = ExtractMethodBody(motionCode, "AnimateCoverArtSettle");
        Assert.Contains("CollapsedCoverArtBorder", coverSettleBody, StringComparison.Ordinal);
        Assert.Contains("ExpandedCoverArtHost", coverSettleBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.CreateAnimation(", coverSettleBody, StringComparison.Ordinal);

        // 155ms directional fold/expand on CollapsedHeaderGrid / ExpandedHeaderScroll
        var foldBody = ExtractMethodBody(motionCode, "HandleCoverCollapsedChanged");
        Assert.Contains("FluentMotion.PlayEntrance(CollapsedHeaderGrid, 0.0, -8.0,", foldBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.PlayEntrance(ExpandedHeaderScroll, 0.0, 8.0,", foldBody, StringComparison.Ordinal);
    }

    [Fact]
    public void PopupsAndTransportControls_Declare120FpsEntranceAndTactilePressSpringWithoutViolatingVisualInvariants()
    {
        // Themes/Controls.xaml: DarkContextMenuStyle & ComboBox PART_Popup dropdown border
        var controlsRaw = ReadRepoText("Themes/Controls.xaml");
        var controlsDoc = XDocument.Parse(controlsRaw);
        Assert.DoesNotContain(controlsDoc.Descendants(), e => e.Name.LocalName is "BlurEffect" or "DropShadowEffect");

        var darkMenuStyle = controlsDoc.Descendants(PresentationNs + "Style")
            .Single(s => (string?)s.Attribute(XamlNs + "Key") == "DarkContextMenuStyle");
        AssertHas120FpsPopupEntranceStoryboard(darkMenuStyle, "DarkContextMenuStyle");

        var comboTemplate = controlsDoc.Descendants(PresentationNs + "ControlTemplate")
            .Single(t => (string?)t.Attribute(XamlNs + "Key") == "ComboBoxTemplate");
        var comboPopup = comboTemplate.Descendants(PresentationNs + "Popup")
            .Single(p => (string?)p.Attribute(XamlNs + "Name") == "PART_Popup");
        Assert.Equal("None", (string?)comboPopup.Attribute("PopupAnimation"));
        AssertHas120FpsPopupEntranceStoryboard(comboPopup, "ComboBox PART_Popup");

        // PlayerBar.xaml: output/volume popups + tactile press + PlayPauseButton PressScale="0.91"
        var playerBarRaw = ReadRepoText("Views/Controls/PlayerBar.xaml");
        var playerBarDoc = XDocument.Parse(playerBarRaw);
        Assert.Contains("xmlns:motion=\"clr-namespace:DPlayer.Views.Animation\"", playerBarRaw, StringComparison.Ordinal);
        Assert.DoesNotContain(playerBarDoc.Descendants(), e => e.Name.LocalName is "BlurEffect" or "DropShadowEffect");

        var outputMenuStyle = playerBarDoc.Descendants(PresentationNs + "Style")
            .Single(s => (string?)s.Attribute(XamlNs + "Key") == "OutputDeviceContextMenuStyle");
        AssertHas120FpsPopupEntranceStoryboard(outputMenuStyle, "OutputDeviceContextMenuStyle");

        var volumePopup = playerBarDoc.Descendants(PresentationNs + "Popup")
            .Single(p => (string?)p.Attribute(XamlNs + "Name") == "VolumePopup");
        AssertHas120FpsPopupEntranceStoryboard(volumePopup, "VolumePopup");

        var playPauseBtn = playerBarDoc.Descendants(PresentationNs + "Button")
            .Single(b => (string?)b.Attribute(XamlNs + "Name") == "PlayPauseButton");
        Assert.Equal("True", (string?)playPauseBtn.Attribute(MotionNs + "FluentMotion.EnableTactilePress"));
        Assert.Equal("0.91", (string?)playPauseBtn.Attribute(MotionNs + "FluentMotion.PressScale"));

        foreach (var btnName in new[] { "PrevTrackButton", "NextTrackButton", "ShuffleButton", "RepeatButton", "PlayQueueButton" })
        {
            var btn = playerBarDoc.Descendants(PresentationNs + "Button")
                .Single(b => (string?)b.Attribute(XamlNs + "Name") == btnName);
            Assert.Equal("True", (string?)btn.Attribute(MotionNs + "FluentMotion.EnableTactilePress"));
        }

        // NowPlayingOverlayView.xaml: GlassDock transport buttons tactile press
        var overlayRaw = ReadRepoText("Views/Controls/NowPlayingOverlayView.xaml");
        var overlayDoc = XDocument.Parse(overlayRaw);
        Assert.Contains("xmlns:motion=\"clr-namespace:DPlayer.Views.Animation\"", overlayRaw, StringComparison.Ordinal);
        var glassDock = overlayDoc.Descendants(PresentationNs + "Border")
            .Single(b => (string?)b.Attribute(XamlNs + "Name") == "GlassDock");
        var dockButtons = glassDock.Descendants(PresentationNs + "Button").ToList();
        Assert.True(dockButtons.Count >= 5, "Expected transport buttons inside NowPlayingOverlayView GlassDock.");
        Assert.All(dockButtons, btn =>
            Assert.Equal("True", (string?)btn.Attribute(MotionNs + "FluentMotion.EnableTactilePress")));

        // MiniPlayerWindow.xaml: 3 permanent transport buttons tactile press
        var miniRaw = ReadRepoText("Views/MiniPlayer/MiniPlayerWindow.xaml");
        var miniDoc = XDocument.Parse(miniRaw);
        Assert.Contains("xmlns:motion=\"clr-namespace:DPlayer.Views.Animation\"", miniRaw, StringComparison.Ordinal);
        foreach (var miniBtnName in new[] { "MiniPrevButton", "MiniPlayPauseButton", "MiniNextButton" })
        {
            var btn = miniDoc.Descendants(PresentationNs + "Button")
                .Single(b => (string?)b.Attribute(XamlNs + "Name") == miniBtnName);
            Assert.Equal("True", (string?)btn.Attribute(MotionNs + "FluentMotion.EnableTactilePress"));
        }
    }

    private static void AssertHas120FpsPopupEntranceStoryboard(XElement container, string description)
    {
        var storyboard = container.Descendants(PresentationNs + "Storyboard").FirstOrDefault();
        Assert.NotNull(storyboard);
        Assert.Equal("120", (string?)storyboard!.Attribute("Timeline.DesiredFrameRate"));

        var animations = storyboard.Elements(PresentationNs + "DoubleAnimation").ToList();
        Assert.True(animations.Count >= 2, $"{description} entrance storyboard should animate Opacity and TranslateTransform.Y.");
        Assert.All(animations, anim => Assert.Equal("Stop", (string?)anim.Attribute("FillBehavior")));

        var opacityAnim = animations.Single(a => ((string?)a.Attribute("Storyboard.TargetProperty"))?.Contains("Opacity", StringComparison.Ordinal) == true);
        var translateAnim = animations.Single(a => ((string?)a.Attribute("Storyboard.TargetProperty"))?.Contains("TranslateTransform.Y", StringComparison.Ordinal) == true);
        Assert.Equal("0:0:0.08", (string?)opacityAnim.Attribute("Duration"));
        Assert.Equal("0:0:0.125", (string?)translateAnim.Attribute("Duration"));

        var popupBorders = container.Descendants(PresentationNs + "Border")
            .Where(b => b.Element(PresentationNs + "Border.RenderTransform") is not null)
            .ToList();
        Assert.NotEmpty(popupBorders);
        Assert.All(popupBorders, b => Assert.Equal("True", (string?)b.Attribute("UseLayoutRounding")));
    }

    private static string ExtractMethodBody(string source, string methodName)
    {
        var declMatch = Regex.Match(
            source,
            $@"\b(?:private|internal|public|protected)\s+(?:static\s+)?[A-Za-z0-9_<>,\?\.\[\]]+\s+{Regex.Escape(methodName)}\s*\(");
        Assert.True(declMatch.Success, $"Expected method declaration '{methodName}'.");
        var openBraceIdx = source.IndexOf('{', declMatch.Index + declMatch.Length);
        if (openBraceIdx < 0)
        {
            var arrowIdx = source.IndexOf("=>", declMatch.Index + declMatch.Length, StringComparison.Ordinal);
            Assert.True(arrowIdx > declMatch.Index, $"Expected method body for '{methodName}'.");
            var semiIdx = source.IndexOf(';', arrowIdx);
            Assert.True(semiIdx > arrowIdx, $"Expected terminating semicolon for '{methodName}'.");
            return source[arrowIdx..(semiIdx + 1)];
        }

        var exprArrowIdx = source.IndexOf("=>", declMatch.Index + declMatch.Length, StringComparison.Ordinal);
        if (exprArrowIdx > declMatch.Index && exprArrowIdx < openBraceIdx)
        {
            var semiIdx = source.IndexOf(';', exprArrowIdx);
            if (semiIdx > exprArrowIdx && semiIdx < openBraceIdx)
                return source[exprArrowIdx..(semiIdx + 1)];
        }

        return ExtractBalancedBlock(source, openBraceIdx);
    }

    private static string ExtractBalancedBlock(string source, int openBraceIndex)
    {
        int depth = 0;
        for (int i = openBraceIndex; i < source.Length; i++)
        {
            if (source[i] == '{')
            {
                depth++;
            }
            else if (source[i] == '}')
            {
                depth--;
                if (depth == 0)
                    return source[openBraceIndex..(i + 1)];
            }
        }

        throw new InvalidOperationException("Unbalanced braces while extracting code block.");
    }

    private static string ReadRepoText(string relativePath)
    {
        var fullPath = ResolveRepoFile(relativePath);
        Assert.True(File.Exists(fullPath), $"Expected source file does not exist: {relativePath}");
        return File.ReadAllText(fullPath);
    }

    private static string ResolveRepoFile(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "D-player.slnf")))
                return Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate repository root containing D-player.slnf starting from {AppContext.BaseDirectory}");
    }
}
