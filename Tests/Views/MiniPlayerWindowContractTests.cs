using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class MiniPlayerWindowContractTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static readonly Regex DynamicResourceKeyRegex = new(
        @"\{DynamicResource\s+(?:ResourceKey\s*=\s*)?(?<key>[A-Za-z0-9_\.]+)\s*\}",
        RegexOptions.Compiled);

    private static readonly Regex StaticResourceKeyRegex = new(
        @"\{StaticResource\s+(?:ResourceKey\s*=\s*)?(?<key>[A-Za-z0-9_\.]+)\s*\}",
        RegexOptions.Compiled);

    private static readonly Regex ForbiddenUsingRegex = new(
        @"^\s*using\s+DPlayer\.Views(?:\.(?:Controls|Dialogs|DesktopLyrics))?\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex NamespaceDeclRegex = new(
        @"^\s*namespace\s+DPlayer\.Views\.MiniPlayer\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    [Fact]
    public void MiniPlayerWindow_MeetsFloatingNoActivateAndCapsuleVisualContracts()
    {
        var path = ResolveRepoFile("Views/MiniPlayer/MiniPlayerWindow.xaml");
        Assert.True(File.Exists(path), $"Expected file to exist: {path}");

        var raw = File.ReadAllText(path);
        var doc = XDocument.Parse(raw);
        var root = doc.Root;
        Assert.NotNull(root);

        Assert.Equal("DPlayer.Views.MiniPlayer.MiniPlayerWindow", root.Attribute(XamlNs + "Class")?.Value);
        Assert.Equal("internal", root.Attribute(XamlNs + "ClassModifier")?.Value);
        Assert.Equal("None", root.Attribute("WindowStyle")?.Value);
        Assert.Equal("True", root.Attribute("AllowsTransparency")?.Value);
        Assert.Equal("Transparent", root.Attribute("Background")?.Value);
        Assert.Equal("True", root.Attribute("Topmost")?.Value);
        Assert.Equal("False", root.Attribute("ShowInTaskbar")?.Value);
        Assert.Equal("False", root.Attribute("ShowActivated")?.Value);
        Assert.Equal("NoResize", root.Attribute("ResizeMode")?.Value);
        Assert.Equal("False", root.Attribute("Focusable")?.Value);
        Assert.Equal("368", root.Attribute("Width")?.Value);
        Assert.Equal("108", root.Attribute("Height")?.Value);
        Assert.Equal("True", root.Attribute("UseLayoutRounding")?.Value);
        Assert.Equal("True", root.Attribute("SnapsToDevicePixels")?.Value);
        Assert.Null(root.Attribute("Owner"));

        Assert.DoesNotContain("ClearTypeHint=\"Enabled\"", raw, StringComparison.Ordinal);
        Assert.DoesNotContain(doc.Descendants(), e => e.Name.LocalName is "DropShadowEffect" or "BlurEffect");

        // Dual bitmap-free shadow borders + 348x88 CornerRadius=16 glass card.
        var borders = doc.Descendants(PresentationNs + "Border").ToList();
        Assert.Contains(borders, b =>
            b.Attribute("IsHitTestVisible")?.Value == "False"
            && (b.Attribute("Background")?.Value ?? string.Empty).Contains("MiniPlayerOuterShadowBrush", StringComparison.Ordinal));
        Assert.Contains(borders, b =>
            b.Attribute("IsHitTestVisible")?.Value == "False"
            && (b.Attribute("Background")?.Value ?? string.Empty).Contains("MiniPlayerInnerShadowBrush", StringComparison.Ordinal));
        Assert.Contains(borders, b =>
            b.Attribute("CornerRadius")?.Value == "16"
            && (b.Attribute("Background")?.Value ?? string.Empty).Contains("MiniPlayerSurfaceBackground", StringComparison.Ordinal)
            && (b.Attribute("BorderBrush")?.Value ?? string.Empty).Contains("MiniPlayerBorderBrush", StringComparison.Ordinal));

        // Topmost visual overlays inside card.
        Assert.Contains(doc.Descendants(), e => e.Name.LocalName == "AeroSheenOverlay");
        Assert.Contains(doc.Descendants(), e =>
            e.Name.LocalName == "PointerRevealOverlay" && e.Attribute("CornerRadius")?.Value == "16");

        // Left 60x60 rounded CoverArtBox with placeholder music note + hover expand icon.
        var coverBox = borders.SingleOrDefault(b => b.Attribute(XamlNs + "Name")?.Value == "CoverArtBox");
        Assert.NotNull(coverBox);
        Assert.Equal("60", coverBox.Attribute("Width")?.Value);
        Assert.Equal("60", coverBox.Attribute("Height")?.Value);
        Assert.Equal("12", coverBox.Attribute("CornerRadius")?.Value);
        Assert.Contains(coverBox.Descendants(PresentationNs + "Path"),
            p => (p.Attribute("Data")?.Value ?? string.Empty).Contains("Icon.MusicNote", StringComparison.Ordinal));
        Assert.Contains(coverBox.Descendants(PresentationNs + "Path"),
            p => (p.Attribute("Data")?.Value ?? string.Empty).Contains("Icon.ExpandWindow", StringComparison.Ordinal));

        // Middle column top row: 2-column Grid (* + Auto) with TrackTitleText and TopChromeBar.
        var titleText = doc.Descendants(PresentationNs + "TextBlock")
            .SingleOrDefault(t => t.Attribute(XamlNs + "Name")?.Value == "TrackTitleText");
        Assert.NotNull(titleText);
        Assert.Equal("13", titleText.Attribute("FontSize")?.Value);
        Assert.Equal("SemiBold", titleText.Attribute("FontWeight")?.Value);
        Assert.Equal("CharacterEllipsis", titleText.Attribute("TextTrimming")?.Value);

        var topRowGrid = titleText.Parent;
        Assert.NotNull(topRowGrid);
        Assert.Equal("Grid", topRowGrid.Name.LocalName);
        var topRowCols = topRowGrid.Element(PresentationNs + "Grid.ColumnDefinitions")?
            .Elements(PresentationNs + "ColumnDefinition").ToList();
        Assert.NotNull(topRowCols);
        Assert.Equal(2, topRowCols.Count);
        Assert.Equal("*", topRowCols[0].Attribute("Width")?.Value);
        Assert.Equal("Auto", topRowCols[1].Attribute("Width")?.Value);

        var topChromeBar = topRowGrid.Descendants()
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "TopChromeBar");
        Assert.NotNull(topChromeBar);

        foreach (var (btnName, iconKey) in new[]
                 {
                     ("MiniLyricsButton", "Icon.DesktopLyrics"),
                     ("MiniRestoreButton", "Icon.ExpandWindow"),
                     ("MiniCloseButton", "Icon.Close"),
                 })
        {
            var btn = topChromeBar.Descendants(PresentationNs + "Button")
                .SingleOrDefault(b => b.Attribute(XamlNs + "Name")?.Value == btnName);
            Assert.NotNull(btn);
            Assert.Equal("21", btn.Attribute("Width")?.Value);
            Assert.Equal("21", btn.Attribute("Height")?.Value);
            Assert.Equal("False", btn.Attribute("Focusable")?.Value);
            Assert.DoesNotContain(btn.Descendants(), e => e.Name.LocalName == "TextBlock");
            Assert.Contains(btn.Descendants(PresentationNs + "Path"),
                p => (p.Attribute("Data")?.Value ?? string.Empty).Contains(iconKey, StringComparison.Ordinal));
        }

        Assert.Contains("CloseButtonHoverBrush", raw, StringComparison.Ordinal);

        // Middle column subtitle + tabular progress row + MiniSeekSlider.
        var subtitleText = doc.Descendants(PresentationNs + "TextBlock")
            .SingleOrDefault(t => t.Attribute(XamlNs + "Name")?.Value == "TrackSubtitleText");
        Assert.NotNull(subtitleText);
        Assert.Equal("11.5", subtitleText.Attribute("FontSize")?.Value);
        Assert.Equal("CharacterEllipsis", subtitleText.Attribute("TextTrimming")?.Value);

        Assert.Contains(doc.Descendants(PresentationNs + "TextBlock"),
            t => t.Attribute(XamlNs + "Name")?.Value == "CurrentTimeText");
        Assert.Contains(doc.Descendants(PresentationNs + "TextBlock"),
            t => t.Attribute(XamlNs + "Name")?.Value == "TotalTimeText");

        var seekSlider = doc.Descendants(PresentationNs + "Slider")
            .SingleOrDefault(s => s.Attribute(XamlNs + "Name")?.Value == "MiniSeekSlider");
        Assert.NotNull(seekSlider);
        Assert.Equal("0", seekSlider.Attribute("Minimum")?.Value);
        Assert.Equal("1", seekSlider.Attribute("Maximum")?.Value);
        Assert.Equal("False", seekSlider.Attribute("Focusable")?.Value);
        Assert.Equal("True", seekSlider.Attribute("IsMoveToPointEnabled")?.Value);

        // Right column transport trio (26 / 34 / 26) + non-focusable enforcement on all buttons.
        var prevBtn = doc.Descendants(PresentationNs + "Button")
            .SingleOrDefault(b => b.Attribute(XamlNs + "Name")?.Value == "MiniPrevButton");
        var playOrbBtn = doc.Descendants(PresentationNs + "Button")
            .SingleOrDefault(b => b.Attribute(XamlNs + "Name")?.Value == "MiniPlayPauseButton");
        var nextBtn = doc.Descendants(PresentationNs + "Button")
            .SingleOrDefault(b => b.Attribute(XamlNs + "Name")?.Value == "MiniNextButton");
        Assert.NotNull(prevBtn);
        Assert.NotNull(playOrbBtn);
        Assert.NotNull(nextBtn);
        Assert.Equal("26", prevBtn.Attribute("Width")?.Value);
        Assert.Equal("26", prevBtn.Attribute("Height")?.Value);
        Assert.Equal("34", playOrbBtn.Attribute("Width")?.Value);
        Assert.Equal("34", playOrbBtn.Attribute("Height")?.Value);
        Assert.Equal("26", nextBtn.Attribute("Width")?.Value);
        Assert.Equal("26", nextBtn.Attribute("Height")?.Value);
        Assert.Contains("PlayOrbFillBrush", raw, StringComparison.Ordinal);
        Assert.Contains("PlayOrbBorderBrush", raw, StringComparison.Ordinal);
        Assert.Contains("PlayOrbHoverFillBrush", raw, StringComparison.Ordinal);

        foreach (var button in doc.Descendants(PresentationNs + "Button"))
        {
            Assert.Equal("False", button.Attribute("Focusable")?.Value);
        }

        // Top-center volume HUD pill (explicit stadium Height=22 / CornerRadius=11; never CornerRadiusPill=999 which stretches non-square WPF Borders into an ellipse).
        var hudBorder = borders.SingleOrDefault(b => b.Attribute(XamlNs + "Name")?.Value == "VolumeHudBorder");
        Assert.NotNull(hudBorder);
        Assert.Equal("22", hudBorder.Attribute("Height")?.Value);
        Assert.Equal("11", hudBorder.Attribute("CornerRadius")?.Value);
        Assert.DoesNotContain("CornerRadiusPill", hudBorder.Attribute("CornerRadius")?.Value ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("MiniPlayerHudBackground", hudBorder.Attribute("Background")?.Value ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains(hudBorder.Descendants(PresentationNs + "TextBlock"),
            t => t.Attribute(XamlNs + "Name")?.Value == "VolumePercentText");

        AssertPaletteAndIconResourceBindings(raw, doc);
    }

    [Fact]
    public void MiniPlayerCodeFiles_RespectNamespaceIsolationWin32InteropAndLocBudget()
    {
        var dir = ResolveRepoFile("Views/MiniPlayer");
        Assert.True(Directory.Exists(dir), $"Expected directory to exist: {dir}");

        var interopPath = Path.Combine(dir, "MiniPlayerWin32Interop.cs");
        var windowCodePath = Path.Combine(dir, "MiniPlayerWindow.xaml.cs");
        Assert.True(File.Exists(interopPath), "Expected MiniPlayerWin32Interop.cs to exist.");
        Assert.True(File.Exists(windowCodePath), "Expected MiniPlayerWindow.xaml.cs to exist.");

        var csFiles = Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.NotEmpty(csFiles);

        foreach (var file in csFiles)
        {
            var content = File.ReadAllText(file);
            var fileName = Path.GetFileName(file);
            Assert.True(NamespaceDeclRegex.IsMatch(content),
                $"{fileName} must declare file-scoped 'namespace DPlayer.Views.MiniPlayer;'.");
            Assert.False(ForbiddenUsingRegex.IsMatch(content),
                $"{fileName} must NOT import DPlayer.Views, Controls, Dialogs, or DesktopLyrics.");
            Assert.DoesNotContain("DropShadowEffect", content, StringComparison.Ordinal);
            Assert.DoesNotContain("BlurEffect", content, StringComparison.Ordinal);
        }

        var windowLines = File.ReadAllLines(windowCodePath).Length;
        Assert.True(windowLines <= 420,
            $"MiniPlayerWindow.xaml.cs must stay <= 420 LOC (actual: {windowLines}).");

        var interopCode = File.ReadAllText(interopPath);
        Assert.Contains("public static void ApplyToolNoActivateStyle(nint hwnd, HwndSource? hwndSource)", interopCode, StringComparison.Ordinal);
        Assert.Contains("public static void RemoveToolNoActivateHook(HwndSource? hwndSource)", interopCode, StringComparison.Ordinal);
        Assert.Contains("public static bool TryGetCursorPhysicalPoint(out int x, out int y)", interopCode, StringComparison.Ordinal);
        Assert.Contains("WS_EX_TOOLWINDOW", interopCode, StringComparison.Ordinal);
        Assert.Contains("WS_EX_NOACTIVATE", interopCode, StringComparison.Ordinal);
        Assert.Contains("SWP_NOACTIVATE", interopCode, StringComparison.Ordinal);
        Assert.Contains("SWP_FRAMECHANGED", interopCode, StringComparison.Ordinal);
        Assert.Contains("SetWindowPos", interopCode, StringComparison.Ordinal);
        Assert.Contains("WM_MOUSEACTIVATE", interopCode, StringComparison.Ordinal);
        Assert.Contains("MA_NOACTIVATE", interopCode, StringComparison.Ordinal);
    }

    [Fact]
    public void MiniPlayerWindow_HandlesCoverDoubleClickMouseCaptureGuardAndLifecycleCleanup()
    {
        var code = File.ReadAllText(ResolveRepoFile("Views/MiniPlayer/MiniPlayerWindow.xaml.cs"));

        // Public/internal contract surfaces expected by Wave 2 MiniPlayerWindowHost.
        Assert.Contains("public event Action? RestoreRequested;", code, StringComparison.Ordinal);
        Assert.Contains("public event Action? DismissRequested;", code, StringComparison.Ordinal);
        Assert.Contains("public event Action<double, double>? UserPositionChanged;", code, StringComparison.Ordinal);
        Assert.Contains("public void AttachViewModel(MainViewModel vm)", code, StringComparison.Ordinal);
        Assert.Contains("public void ApplyHostClose()", code, StringComparison.Ordinal);

        // Cover double-click cancels drag capture before releasing capture (preventing UserPositionChanged) and raises RestoreRequested.
        var coverDownStart = code.IndexOf("private void CoverArtBox_MouseLeftButtonDown(", StringComparison.Ordinal);
        Assert.True(coverDownStart >= 0, "Expected CoverArtBox_MouseLeftButtonDown handler.");
        var coverDownEnd = code.IndexOf("\n    }", coverDownStart, StringComparison.Ordinal);
        Assert.True(coverDownEnd > coverDownStart);
        var coverDownBody = code[coverDownStart..coverDownEnd];
        Assert.Contains("e.ClickCount == 2", coverDownBody, StringComparison.Ordinal);
        Assert.Contains("CancelDragCapture();", coverDownBody, StringComparison.Ordinal);
        Assert.Contains("RestoreRequested?.Invoke();", coverDownBody, StringComparison.Ordinal);
        Assert.DoesNotContain("UserPositionChanged", coverDownBody, StringComparison.Ordinal);

        var cancelStart = code.IndexOf("private void CancelDragCapture()", StringComparison.Ordinal);
        Assert.True(cancelStart >= 0, "Expected CancelDragCapture helper.");
        var cancelEnd = code.IndexOf("\n    }", cancelStart, StringComparison.Ordinal);
        Assert.True(cancelEnd > cancelStart);
        var cancelBody = code[cancelStart..cancelEnd];
        var flagResetIdx = cancelBody.IndexOf("_isDragging = false;", StringComparison.Ordinal);
        var releaseIdx = cancelBody.IndexOf("RootGrid.ReleaseMouseCapture();", StringComparison.Ordinal);
        Assert.True(flagResetIdx >= 0 && releaseIdx > flagResetIdx,
            "CancelDragCapture must clear _isDragging before ReleaseMouseCapture so LostMouseCapture does not emit UserPositionChanged.");

        // Drag start must verify RootGrid.CaptureMouse() before setting _isDragging = true.
        var beginDragStart = code.IndexOf("private void BeginDragMove(", StringComparison.Ordinal);
        Assert.True(beginDragStart >= 0, "Expected BeginDragMove helper.");
        var beginDragEnd = code.IndexOf("\n    }", beginDragStart, StringComparison.Ordinal);
        Assert.True(beginDragEnd > beginDragStart);
        var beginDragBody = code[beginDragStart..beginDragEnd];
        var captureCheckIdx = beginDragBody.IndexOf("if (!RootGrid.CaptureMouse())", StringComparison.Ordinal);
        var dragAssignIdx = beginDragBody.IndexOf("_isDragging = true;", StringComparison.Ordinal);
        Assert.True(captureCheckIdx >= 0 && dragAssignIdx > captureCheckIdx,
            "BeginDragMove must check RootGrid.CaptureMouse() before setting _isDragging = true.");

        // Ambient glow refresh + OnClosing external WM_CLOSE guard + OnClosed cleanup.
        Assert.Contains("AlbumAccentSampler.GetAmbientGlowBrush(", code, StringComparison.Ordinal);
        Assert.Contains("handledEventsToo: true", code, StringComparison.Ordinal);
        Assert.Contains("AdjustVolumeByStep(", code, StringComparison.Ordinal);

        var onClosingStart = code.IndexOf("protected override void OnClosing(", StringComparison.Ordinal);
        var onClosedStart = code.IndexOf("protected override void OnClosed(", onClosingStart, StringComparison.Ordinal);
        Assert.True(onClosingStart >= 0 && onClosedStart > onClosingStart);

        var onClosingBody = code[onClosingStart..onClosedStart];
        Assert.Contains("if (!_allowHostClose)", onClosingBody, StringComparison.Ordinal);
        Assert.Contains("e.Cancel = true;", onClosingBody, StringComparison.Ordinal);
        Assert.Contains("DismissRequested?.Invoke();", onClosingBody, StringComparison.Ordinal);

        var afterOnClosed = code[onClosedStart..];
        Assert.Contains("ThemeManager.EffectiveThemeChanged -=", afterOnClosed, StringComparison.Ordinal);
        Assert.Contains("MiniPlayerWin32Interop.RemoveToolNoActivateHook(", afterOnClosed, StringComparison.Ordinal);
    }

    private static void AssertPaletteAndIconResourceBindings(string rawXaml, XDocument doc)
    {
        var darkDoc = XDocument.Load(ResolveRepoFile("Themes/Palettes/DarkTwilight.xaml"));
        var darkKeys = darkDoc.Root!.Elements()
            .Select(e => e.Attribute(XamlNs + "Key")?.Value)
            .Where(k => !string.IsNullOrEmpty(k))
            .ToHashSet(StringComparer.Ordinal);

        var iconsDoc = XDocument.Load(ResolveRepoFile("Themes/Icons.xaml"));
        var iconKeys = iconsDoc.Root!.Elements()
            .Select(e => e.Attribute(XamlNs + "Key")?.Value)
            .Where(k => !string.IsNullOrEmpty(k))
            .ToHashSet(StringComparer.Ordinal);

        foreach (Match match in DynamicResourceKeyRegex.Matches(rawXaml))
        {
            var key = match.Groups["key"].Value;
            Assert.True(darkKeys.Contains(key),
                $"MiniPlayerWindow.xaml references DynamicResource '{key}' which is not defined in DarkTwilight.xaml.");
        }

        foreach (Match match in StaticResourceKeyRegex.Matches(rawXaml))
        {
            var key = match.Groups["key"].Value;
            Assert.False(darkKeys.Contains(key),
                $"MiniPlayerWindow.xaml must use DynamicResource (not StaticResource) for palette key '{key}'.");

            if (key.StartsWith("Icon.", StringComparison.Ordinal))
            {
                Assert.True(iconKeys.Contains(key),
                    $"MiniPlayerWindow.xaml references StaticResource '{key}' which is not defined in Themes/Icons.xaml.");
            }
        }

        foreach (var stop in doc.Descendants(PresentationNs + "GradientStop"))
        {
            var colorVal = stop.Attribute("Color")?.Value ?? string.Empty;
            Assert.DoesNotContain("{DynamicResource", colorVal, StringComparison.Ordinal);
        }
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

        throw new DirectoryNotFoundException($"Could not locate repository root starting from {AppContext.BaseDirectory}");
    }
}
