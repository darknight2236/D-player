using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class DesktopLyricsWindowsContractTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static readonly Regex DynamicResourceKeyRegex = new(
        @"\{DynamicResource\s+(?:ResourceKey\s*=\s*)?(?<key>[A-Za-z0-9_\.]+)\s*\}",
        RegexOptions.Compiled);

    private static readonly Regex ForbiddenUsingRegex = new(
        @"^\s*using\s+DPlayer\.Views(?:\.(?:Controls|Dialogs))?\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex NamespaceDeclRegex = new(
        @"^\s*namespace\s+DPlayer\.Views\.DesktopLyrics\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    [Fact]
    public void DesktopLyricsWindow_MeetsFloatingNoActivateAndVisualContracts()
    {
        var path = ResolveRepoFile("Views/DesktopLyrics/DesktopLyricsWindow.xaml");
        Assert.True(File.Exists(path), $"Expected file to exist: {path}");

        var raw = File.ReadAllText(path);
        var doc = XDocument.Parse(raw);
        var root = doc.Root;
        Assert.NotNull(root);

        AssertFloatingWindowAttributes(root);
        Assert.Equal("Height", root.Attribute("SizeToContent")?.Value);
        Assert.Equal("760", root.Attribute("Width")?.Value);
        Assert.Equal("420", root.Attribute("MinWidth")?.Value);
        Assert.Equal("1400", root.Attribute("MaxWidth")?.Value);
        Assert.DoesNotContain("ClearTypeHint=\"Enabled\"", raw);
        Assert.DoesNotContain(doc.Descendants(), e => e.Name.LocalName is "DropShadowEffect" or "BlurEffect");

        // LockButton must reference Icon.Lock and contain ZERO TextBlock descendants.
        var lockButton = doc.Descendants(PresentationNs + "Button")
            .SingleOrDefault(b => b.Attribute(XamlNs + "Name")?.Value == "LockButton");
        Assert.NotNull(lockButton);
        Assert.Equal("False", lockButton.Attribute("Focusable")?.Value);
        Assert.DoesNotContain(lockButton.Descendants(), e => e.Name.LocalName == "TextBlock");
        Assert.Contains(
            lockButton.Descendants(PresentationNs + "Path"),
            p => (p.Attribute("Data")?.Value ?? string.Empty).Contains("Icon.Lock", StringComparison.Ordinal));

        // Dual OutlinedLyricTextControl slots must stay visible (never collapsed).
        var primary = doc.Descendants()
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "PrimaryLineControl");
        var secondary = doc.Descendants()
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "SecondaryLineControl");
        Assert.NotNull(primary);
        Assert.NotNull(secondary);
        Assert.Equal("OutlinedLyricTextControl", primary.Name.LocalName);
        Assert.Equal("OutlinedLyricTextControl", secondary.Name.LocalName);
        Assert.Equal("True", primary.Attribute("IsPrimaryLine")?.Value);
        Assert.Equal("False", secondary.Attribute("IsPrimaryLine")?.Value);
        Assert.NotEqual("Collapsed", primary.Attribute("Visibility")?.Value);
        Assert.NotEqual("Collapsed", secondary.Attribute("Visibility")?.Value);
        Assert.NotEqual("Hidden", primary.Attribute("Visibility")?.Value);
        Assert.NotEqual("Hidden", secondary.Attribute("Visibility")?.Value);

        // Toolbar chrome controls must exist and be non-focusable.
        foreach (var btnName in new[] { "PrevButton", "PlayPauseButton", "NextButton", "FontDecButton", "FontIncButton", "CloseButton" })
        {
            var btn = doc.Descendants(PresentationNs + "Button")
                .SingleOrDefault(b => b.Attribute(XamlNs + "Name")?.Value == btnName);
            Assert.NotNull(btn);
            Assert.Equal("False", btn.Attribute("Focusable")?.Value);
        }

        Assert.Contains(
            doc.Descendants(),
            e => e.Name.LocalName == "TextBlock" && e.Attribute(XamlNs + "Name")?.Value == "ToolbarTitleText");

        Assert.Contains(
            doc.Descendants(),
            e => e.Name.LocalName == "Path" && e.Attribute(XamlNs + "Name")?.Value == "PlayPauseIconPath");

        AssertAllDynamicResourcesExistInPalettes(raw, "DesktopLyricsWindow.xaml");
    }

    [Fact]
    public void DesktopLyricsUnlockWindow_MeetsFloatingIconOnlyBadgeContracts()
    {
        var path = ResolveRepoFile("Views/DesktopLyrics/DesktopLyricsUnlockWindow.xaml");
        Assert.True(File.Exists(path), $"Expected file to exist: {path}");

        var raw = File.ReadAllText(path);
        var doc = XDocument.Parse(raw);
        var root = doc.Root;
        Assert.NotNull(root);

        AssertFloatingWindowAttributes(root);
        Assert.Equal("28", root.Attribute("Width")?.Value);
        Assert.Equal("28", root.Attribute("Height")?.Value);
        Assert.DoesNotContain("ClearTypeHint=\"Enabled\"", raw);
        Assert.DoesNotContain(doc.Descendants(), e => e.Name.LocalName is "DropShadowEffect" or "BlurEffect");

        var unlockButton = doc.Descendants(PresentationNs + "Button")
            .SingleOrDefault(b => b.Attribute(XamlNs + "Name")?.Value == "UnlockButton");
        Assert.NotNull(unlockButton);
        Assert.Equal("28", unlockButton.Attribute("Width")?.Value);
        Assert.Equal("28", unlockButton.Attribute("Height")?.Value);
        Assert.Equal("False", unlockButton.Attribute("Focusable")?.Value);
        Assert.DoesNotContain(unlockButton.Descendants(), e => e.Name.LocalName == "TextBlock");

        var iconPath = unlockButton.Descendants(PresentationNs + "Path").SingleOrDefault();
        Assert.NotNull(iconPath);
        Assert.Contains("Icon.Unlock", iconPath.Attribute("Data")?.Value ?? string.Empty, StringComparison.Ordinal);

        AssertAllDynamicResourcesExistInPalettes(raw, "DesktopLyricsUnlockWindow.xaml");
    }

    [Fact]
    public void DesktopLyricsCodeFiles_RespectNamespaceIsolationAndAvoidDropShadowEffect()
    {
        var dir = ResolveRepoFile("Views/DesktopLyrics");
        Assert.True(Directory.Exists(dir), $"Expected directory to exist: {dir}");

        var expectedFiles = new[]
        {
            "DesktopLyricsWin32Interop.cs",
            "OutlinedLyricTextControl.cs",
            "DesktopLyricsWindow.xaml.cs",
            "DesktopLyricsUnlockWindow.xaml.cs",
        };

        foreach (var fileName in expectedFiles)
        {
            var fullPath = Path.Combine(dir, fileName);
            Assert.True(File.Exists(fullPath), $"Expected source file to exist: {fileName}");
        }

        var csFiles = Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Assert.NotEmpty(csFiles);

        foreach (var file in csFiles)
        {
            var content = File.ReadAllText(file);
            var fileName = Path.GetFileName(file);
            Assert.True(NamespaceDeclRegex.IsMatch(content),
                $"{fileName} must declare file-scoped 'namespace DPlayer.Views.DesktopLyrics;'.");
            Assert.False(ForbiddenUsingRegex.IsMatch(content),
                $"{fileName} must NOT import DPlayer.Views, DPlayer.Views.Controls, or DPlayer.Views.Dialogs.");
        }

        var rendererContent = File.ReadAllText(Path.Combine(dir, "OutlinedLyricTextControl.cs"));
        Assert.DoesNotContain("DropShadowEffect", rendererContent, StringComparison.Ordinal);
        Assert.DoesNotContain("BlurEffect", rendererContent, StringComparison.Ordinal);

        var unlockCode = File.ReadAllText(Path.Combine(dir, "DesktopLyricsUnlockWindow.xaml.cs"));
        Assert.DoesNotContain("SetClickThrough", unlockCode, StringComparison.Ordinal);
        Assert.DoesNotContain("WS_EX_TRANSPARENT", unlockCode, StringComparison.Ordinal);

        var interopCode = File.ReadAllText(Path.Combine(dir, "DesktopLyricsWin32Interop.cs"));
        Assert.Contains("SWP_NOACTIVATE", interopCode, StringComparison.Ordinal);
        Assert.Contains("SWP_FRAMECHANGED", interopCode, StringComparison.Ordinal);
        Assert.Contains("SetWindowPos", interopCode, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopLyricsWindow_ToolbarAllowsTitleCompressionAndGuardsMouseCapture()
    {
        var doc = XDocument.Load(ResolveRepoFile("Views/DesktopLyrics/DesktopLyricsWindow.xaml"));
        var toolbarBorder = doc.Descendants(PresentationNs + "Border")
            .SingleOrDefault(b => b.Attribute(XamlNs + "Name")?.Value == "HoverToolbarBorder");
        Assert.NotNull(toolbarBorder);

        // Must use a 2-column Grid (* title + Auto actions) so long titles compress at MinWidth=420 without clipping CloseButton.
        var toolbarGrid = toolbarBorder.Elements().SingleOrDefault();
        Assert.NotNull(toolbarGrid);
        Assert.Equal("Grid", toolbarGrid.Name.LocalName);

        var colDefs = toolbarGrid.Element(PresentationNs + "Grid.ColumnDefinitions")?
            .Elements(PresentationNs + "ColumnDefinition").ToList();
        Assert.NotNull(colDefs);
        Assert.Equal(2, colDefs.Count);
        Assert.Equal("*", colDefs[0].Attribute("Width")?.Value);
        Assert.Equal("Auto", colDefs[1].Attribute("Width")?.Value);

        var title = toolbarGrid.Elements(PresentationNs + "TextBlock")
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "ToolbarTitleText");
        Assert.NotNull(title);
        Assert.Equal("0", title.Attribute("Grid.Column")?.Value ?? "0");
        Assert.Equal("160", title.Attribute("MaxWidth")?.Value);
        Assert.Equal("CharacterEllipsis", title.Attribute("TextTrimming")?.Value);

        var actionsPanel = toolbarGrid.Elements(PresentationNs + "StackPanel")
            .SingleOrDefault(e => e.Attribute("Grid.Column")?.Value == "1");
        Assert.NotNull(actionsPanel);
        foreach (var btnName in new[] { "PrevButton", "PlayPauseButton", "NextButton", "FontDecButton", "FontIncButton", "LockButton", "CloseButton" })
        {
            Assert.Contains(actionsPanel.Elements(PresentationNs + "Button"), b => b.Attribute(XamlNs + "Name")?.Value == btnName);
        }

        // Verify CaptureMouse() return check precedes _interactionMode assignment, and LostMouseCapture flushes changed bounds.
        var code = File.ReadAllText(ResolveRepoFile("Views/DesktopLyrics/DesktopLyricsWindow.xaml.cs"));

        var beginStart = code.IndexOf("private void BeginPointerInteraction(", StringComparison.Ordinal);
        var applyStart = code.IndexOf("private void ApplyPointerDelta(", beginStart, StringComparison.Ordinal);
        Assert.True(beginStart >= 0 && applyStart > beginStart);
        var beginBody = code[beginStart..applyStart];
        var captureIdx = beginBody.IndexOf("if (!target.CaptureMouse())", StringComparison.Ordinal);
        var modeAssignIdx = beginBody.IndexOf("_interactionMode = mode;", StringComparison.Ordinal);
        Assert.True(captureIdx >= 0 && modeAssignIdx > captureIdx,
            "BeginPointerInteraction must check target.CaptureMouse() before mutating _interactionMode.");

        var completeStart = code.IndexOf("private void CompletePointerInteraction(", StringComparison.Ordinal);
        var finishStart = code.IndexOf("private void FinishInteractionState(", completeStart, StringComparison.Ordinal);
        var hasChangedStart = code.IndexOf("private bool HasBoundsChanged(", finishStart, StringComparison.Ordinal);
        Assert.True(completeStart >= 0 && finishStart > completeStart && hasChangedStart > finishStart);

        var completeBody = code[completeStart..finishStart];
        Assert.Contains("HasBoundsChanged()", completeBody);
        Assert.Contains("UserBoundsChanged?.Invoke(Left, Top, Width);", completeBody);

        var finishBody = code[finishStart..hasChangedStart];
        Assert.Contains("HasBoundsChanged()", finishBody);
        Assert.Contains("UserBoundsChanged?.Invoke(Left, Top, Width);", finishBody);
    }

    private static void AssertFloatingWindowAttributes(XElement root)
    {
        Assert.Equal("None", root.Attribute("WindowStyle")?.Value);
        Assert.Equal("True", root.Attribute("AllowsTransparency")?.Value);
        Assert.Equal("Transparent", root.Attribute("Background")?.Value);
        Assert.Equal("True", root.Attribute("Topmost")?.Value);
        Assert.Equal("False", root.Attribute("ShowInTaskbar")?.Value);
        Assert.Equal("False", root.Attribute("ShowActivated")?.Value);
        Assert.Equal("NoResize", root.Attribute("ResizeMode")?.Value);
        Assert.Equal("False", root.Attribute("Focusable")?.Value);
        Assert.Null(root.Attribute("Owner"));
    }

    private static void AssertAllDynamicResourcesExistInPalettes(string rawXaml, string fileName)
    {
        var darkDoc = XDocument.Load(ResolveRepoFile("Themes/Palettes/DarkTwilight.xaml"));
        var darkKeys = darkDoc.Root!.Elements()
            .Select(e => e.Attribute(XamlNs + "Key")?.Value)
            .Where(k => !string.IsNullOrEmpty(k))
            .ToHashSet(StringComparer.Ordinal);

        foreach (Match match in DynamicResourceKeyRegex.Matches(rawXaml))
        {
            var key = match.Groups["key"].Value;
            Assert.True(darkKeys.Contains(key),
                $"{fileName} references DynamicResource '{key}' which is not defined in DarkTwilight.xaml.");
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
