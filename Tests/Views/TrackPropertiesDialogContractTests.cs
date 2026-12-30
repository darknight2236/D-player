using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class TrackPropertiesDialogContractTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace ShellNs = "clr-namespace:System.Windows.Shell;assembly=PresentationFramework";
    private static readonly XNamespace ControlsNs = "clr-namespace:DPlayer.Views.Controls";

    private static readonly Regex DynamicResourceKeyRegex = new(
        @"\{DynamicResource\s+(?:ResourceKey\s*=\s*)?(?<key>[A-Za-z0-9_\.]+)\s*\}",
        RegexOptions.Compiled);

    private static readonly Regex StaticResourceKeyRegex = new(
        @"\{StaticResource\s+(?:ResourceKey\s*=\s*)?(?<key>[A-Za-z0-9_\.]+)\s*\}",
        RegexOptions.Compiled);

    private static readonly Regex ShellNamespaceDeclRegex = new(
        @"^\s*namespace\s+DPlayer\.Views\.Shell\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex DialogsNamespaceDeclRegex = new(
        @"^\s*namespace\s+DPlayer\.Views\.Dialogs\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex AnyViewsUsingRegex = new(
        @"^\s*using\s+DPlayer\.Views(?:\.[A-Za-z0-9_]+)*\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex ForbiddenDialogUsingRegex = new(
        @"^\s*using\s+DPlayer\.Views(?:\.Controls)?\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex UsingDeclRegex = new(
        @"^\s*using\s+(?<ns>[A-Za-z0-9_\.]+)\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    [Fact]
    public void WindowsExplorerLauncher_DeclaresIsolatedNamespaceNativeShellInteropAndFinallyPidlCleanup()
    {
        var path = ResolveRepoFile("Views/Shell/WindowsExplorerLauncher.cs");
        Assert.True(File.Exists(path), $"Expected file to exist: {path}");

        var code = File.ReadAllText(path);

        Assert.True(ShellNamespaceDeclRegex.IsMatch(code),
            "WindowsExplorerLauncher.cs must declare file-scoped 'namespace DPlayer.Views.Shell;'.");
        Assert.False(AnyViewsUsingRegex.IsMatch(code),
            "WindowsExplorerLauncher.cs must have zero 'using DPlayer.Views*' imports (M2 = 0).");

        foreach (Match match in UsingDeclRegex.Matches(code))
        {
            var ns = match.Groups["ns"].Value;
            Assert.True(
                ns == "DPlayer.Models" || ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal),
                $"WindowsExplorerLauncher.cs may only import System.* and DPlayer.Models, but found 'using {ns};'.");
        }

        Assert.Contains("public static class WindowsExplorerLauncher", code, StringComparison.Ordinal);
        Assert.Contains("public static bool TryExecute(ExplorerRevealPlan plan, out string? errorMessage)", code, StringComparison.Ordinal);
        Assert.Contains("ILCreateFromPathW", code, StringComparison.Ordinal);
        Assert.Contains("private static extern nint ILFindLastID(nint pidl);", code, StringComparison.Ordinal);
        Assert.Contains("ILFindLastID(fullItemPidl)", code, StringComparison.Ordinal);
        Assert.Contains("childPidls.Add(childPidl)", code, StringComparison.Ordinal);
        Assert.Contains("var apidl = childPidls.ToArray();", code, StringComparison.Ordinal);
        Assert.Contains("SHOpenFolderAndSelectItems(folderPidl, (uint)apidl.Length, apidl, 0u)", code, StringComparison.Ordinal);
        Assert.Contains("ILFree", code, StringComparison.Ordinal);
        Assert.Contains("explorer.exe", code, StringComparison.Ordinal);

        var finallyIdx = code.IndexOf("finally", StringComparison.Ordinal);
        Assert.True(finallyIdx >= 0, "Expected a finally block in WindowsExplorerLauncher.cs to release PIDLs.");
        var openBraceIdx = code.IndexOf('{', finallyIdx);
        Assert.True(openBraceIdx > finallyIdx);
        var finallyBody = ExtractBalancedBlock(code, openBraceIdx);

        Assert.Contains("allocatedItemPidls", finallyBody, StringComparison.Ordinal);
        Assert.Contains("folderPidl", finallyBody, StringComparison.Ordinal);
        Assert.DoesNotContain("childPidl", finallyBody, StringComparison.Ordinal);
        Assert.Equal(2, CountOccurrences(finallyBody, "ILFree("));

        var openFolderIdx = code.IndexOf("private static bool TryOpenFolderWithExplorer(", StringComparison.Ordinal);
        Assert.True(openFolderIdx >= 0, "Expected TryOpenFolderWithExplorer method.");
        var openFolderBraceIdx = code.IndexOf('{', openFolderIdx);
        var openFolderBody = ExtractBalancedBlock(code, openFolderBraceIdx);
        Assert.Contains("FileName = folderPath", openFolderBody, StringComparison.Ordinal);
        Assert.Contains("UseShellExecute = true", openFolderBody, StringComparison.Ordinal);
        Assert.Contains("TryStartExplorerProcess(", openFolderBody, StringComparison.Ordinal);
    }

    [Fact]
    public void TrackPropertiesDialogAndLauncher_RespectNamespaceIsolationAndPublicEntrypoints()
    {
        var dialogCodePath = ResolveRepoFile("Views/Dialogs/TrackPropertiesDialog.xaml.cs");
        var launcherCodePath = ResolveRepoFile("Views/Dialogs/TrackPropertiesDialogLauncher.cs");
        Assert.True(File.Exists(dialogCodePath), $"Expected file to exist: {dialogCodePath}");
        Assert.True(File.Exists(launcherCodePath), $"Expected file to exist: {launcherCodePath}");

        foreach (var filePath in new[] { dialogCodePath, launcherCodePath })
        {
            var content = File.ReadAllText(filePath);
            var fileName = Path.GetFileName(filePath);

            Assert.True(DialogsNamespaceDeclRegex.IsMatch(content),
                $"{fileName} must declare file-scoped 'namespace DPlayer.Views.Dialogs;'.");
            Assert.False(ForbiddenDialogUsingRegex.IsMatch(content),
                $"{fileName} must never import DPlayer.Views or DPlayer.Views.Controls (M2 = 0).");
            Assert.DoesNotContain("DropShadowEffect", content, StringComparison.Ordinal);
            Assert.DoesNotContain("BlurEffect", content, StringComparison.Ordinal);

            var lineCount = File.ReadAllLines(filePath).Length;
            Assert.True(lineCount <= 450, $"{fileName} must stay well under 600 LOC (actual: {lineCount}).");
        }

        var launcherCode = File.ReadAllText(launcherCodePath);
        Assert.Contains("public static class TrackPropertiesDialogLauncher", launcherCode, StringComparison.Ordinal);
        Assert.Contains("public static void ShowForTracks(Window? owner, IReadOnlyList<Track> tracks)", launcherCode, StringComparison.Ordinal);
        Assert.Contains("public static void ShowForSingleTrack(Window? owner, Track? track)", launcherCode, StringComparison.Ordinal);
        Assert.Contains("public static void RevealTracks(Window? owner, IReadOnlyList<Track> tracks, Track? anchorTrack = null)", launcherCode, StringComparison.Ordinal);
        Assert.Contains("public static void RevealAlbum(Window? owner, IReadOnlyList<Track> albumTracks)", launcherCode, StringComparison.Ordinal);
        Assert.Contains("public static void RevealFolder(Window? owner, string? folderPath)", launcherCode, StringComparison.Ordinal);
        Assert.Contains("public static void RevealDirectFile(Window? owner, string? filePath)", launcherCode, StringComparison.Ordinal);
        Assert.Contains("WindowsExplorerLauncher.TryExecute(", launcherCode, StringComparison.Ordinal);
        Assert.Contains("ConfirmDialog.ShowInfo(owner, \"定位文件\", errorMessage ?? \"无法打开文件所在位置。\")", launcherCode, StringComparison.Ordinal);
    }

    [Fact]
    public void TrackPropertiesDialogXaml_MeetsFormAGlassHeroDualTabsCardsAndFooterContracts()
    {
        var xamlPath = ResolveRepoFile("Views/Dialogs/TrackPropertiesDialog.xaml");
        Assert.True(File.Exists(xamlPath), $"Expected file to exist: {xamlPath}");

        var raw = File.ReadAllText(xamlPath);
        var doc = XDocument.Parse(raw);
        var root = doc.Root;
        Assert.NotNull(root);

        Assert.Equal("DPlayer.Views.Dialogs.TrackPropertiesDialog", root.Attribute(XamlNs + "Class")?.Value);
        Assert.Equal("460", root.Attribute("Width")?.Value);
        Assert.Equal("540", root.Attribute("Height")?.Value);
        Assert.Equal("SingleBorderWindow", root.Attribute("WindowStyle")?.Value);
        Assert.Equal("NoResize", root.Attribute("ResizeMode")?.Value);
        Assert.Equal("False", root.Attribute("ShowInTaskbar")?.Value);

        var chrome = root.Descendants(ShellNs + "WindowChrome").SingleOrDefault();
        Assert.NotNull(chrome);
        Assert.Equal("36", chrome.Attribute("CaptionHeight")?.Value);

        var titleBar = root.Descendants(ControlsNs + "TitleBar").SingleOrDefault();
        Assert.NotNull(titleBar);
        Assert.Equal("False", titleBar.Attribute("ShowMaximize")?.Value);
        Assert.NotEqual("True", titleBar.Attribute("ShowMiniMode")?.Value);

        var sheen = root.Descendants().SingleOrDefault(e => e.Name.LocalName == "AeroSheenOverlay");
        Assert.NotNull(sheen);
        Assert.Equal("90", sheen.Attribute("Panel.ZIndex")?.Value);

        Assert.DoesNotContain("ClearTypeHint", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("CornerRadiusPill", raw, StringComparison.Ordinal);
        Assert.DoesNotContain(doc.Descendants(), e => e.Name.LocalName is "DropShadowEffect" or "BlurEffect");

        var borders = doc.Descendants(PresentationNs + "Border").ToList();
        Assert.Contains(borders, b => b.Attribute(XamlNs + "Name")?.Value == "ShellSurfaceRoot");
        Assert.Contains(borders, b => b.Attribute(XamlNs + "Name")?.Value == "HeroAmbientOverlay");
        Assert.Contains(borders, b =>
            b.Attribute("Width")?.Value == "64"
            && b.Attribute("Height")?.Value == "64"
            && (b.Attribute("CornerRadius")?.Value ?? string.Empty).Contains("CornerRadiusCover", StringComparison.Ordinal));
        Assert.Contains(borders, b =>
            (b.Attribute("Style")?.Value ?? string.Empty).Contains("GlassPillBadgeStyle", StringComparison.Ordinal));
        Assert.Contains(borders, b =>
            (b.Attribute("Style")?.Value ?? string.Empty).Contains("NeutralPillBadgeStyle", StringComparison.Ordinal));
        Assert.Contains(borders, b =>
            (b.Attribute("Style")?.Value ?? string.Empty).Contains("ElevatedGlassCardBorderStyle", StringComparison.Ordinal));

        // Dual segmented tab buttons
        var tabTech = doc.Descendants(PresentationNs + "RadioButton")
            .SingleOrDefault(r => r.Attribute(XamlNs + "Name")?.Value == "TabTechButton");
        var tabTags = doc.Descendants(PresentationNs + "RadioButton")
            .SingleOrDefault(r => r.Attribute(XamlNs + "Name")?.Value == "TabTagsButton");
        Assert.NotNull(tabTech);
        Assert.NotNull(tabTags);
        Assert.Equal("音频与文件", ExtractButtonText(tabTech));
        Assert.Equal("标签元数据", ExtractButtonText(tabTags));

        // Monospace + Tabular numeric support and inline micro-buttons ("复制", "定位")
        Assert.Contains("MonoFont", raw, StringComparison.Ordinal);
        Assert.Contains("Tabular", raw, StringComparison.Ordinal);
        var allButtons = doc.Descendants(PresentationNs + "Button").ToList();
        Assert.Contains(allButtons, b => ExtractButtonText(b) == "复制");
        Assert.Contains(allButtons, b => ExtractButtonText(b) == "定位");

        // Fixed footer buttons
        var copySummaryBtn = allButtons.SingleOrDefault(b => b.Attribute(XamlNs + "Name")?.Value == "CopySummaryButton");
        var revealBtn = allButtons.SingleOrDefault(b => b.Attribute(XamlNs + "Name")?.Value == "RevealInExplorerButton");
        var closeBtn = allButtons.SingleOrDefault(b => b.Attribute(XamlNs + "Name")?.Value == "CloseButton");
        Assert.NotNull(copySummaryBtn);
        Assert.NotNull(revealBtn);
        Assert.NotNull(closeBtn);
        Assert.Equal("复制摘要", ExtractButtonText(copySummaryBtn));
        Assert.Equal("在资源管理器中显示", ExtractButtonText(revealBtn));
        Assert.Equal("关闭", ExtractButtonText(closeBtn));
        Assert.Equal("True", closeBtn.Attribute("IsCancel")?.Value);
        Assert.Equal("True", closeBtn.Attribute("IsDefault")?.Value);

        AssertPaletteAndIconResourceBindings(raw, doc);
    }

    [Fact]
    public void TrackPropertiesDialogCodeBehind_EnforcesThemeRegistrationSeedingAndClosedCleanup()
    {
        var code = File.ReadAllText(ResolveRepoFile("Views/Dialogs/TrackPropertiesDialog.xaml.cs"));

        Assert.Contains("ThemeManager.RegisterWindow(this, isDialog: true);", code, StringComparison.Ordinal);
        Assert.Contains("AlbumAccentSampler.GetAmbientGlowBrush(", code, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesSummaryFormatter.Format(", code, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesDialogLauncher.RevealDirectFile(", code, StringComparison.Ordinal);
        Assert.Contains("InspectAsync(", code, StringComparison.Ordinal);
        Assert.Contains("已复制", code, StringComparison.Ordinal);
        Assert.Contains("HeroTitleText.ToolTip", code, StringComparison.Ordinal);
        Assert.Contains("HeroSubtitleText.ToolTip", code, StringComparison.Ordinal);

        var onClosedIdx = code.IndexOf("protected override void OnClosed(", StringComparison.Ordinal);
        Assert.True(onClosedIdx >= 0, "Expected OnClosed override for deterministic resource cleanup.");
        var onClosedBraceIdx = code.IndexOf('{', onClosedIdx);
        var onClosedBody = ExtractBalancedBlock(code, onClosedBraceIdx);

        Assert.Contains("ThemeManager.EffectiveThemeChanged -=", onClosedBody, StringComparison.Ordinal);
        Assert.Contains(".Cancel()", onClosedBody, StringComparison.Ordinal);
        Assert.Contains(".Dispose()", onClosedBody, StringComparison.Ordinal);
        Assert.True(
            onClosedBody.Contains(".Stop()", StringComparison.Ordinal)
            || onClosedBody.Contains("ResetCopyFeedback()", StringComparison.Ordinal),
            "Expected OnClosed to stop the '已复制' feedback DispatcherTimer.");
    }

    private static string ExtractButtonText(XElement element)
    {
        if (element.Attribute("Content")?.Value is { Length: > 0 } contentAttr)
            return contentAttr;

        var textBlock = element.Descendants(PresentationNs + "TextBlock")
            .FirstOrDefault(t => !string.IsNullOrEmpty(t.Attribute("Text")?.Value));
        return textBlock?.Attribute("Text")?.Value ?? string.Empty;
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
                $"TrackPropertiesDialog.xaml references DynamicResource '{key}' which is not defined in DarkTwilight.xaml.");
        }

        foreach (Match match in StaticResourceKeyRegex.Matches(rawXaml))
        {
            var key = match.Groups["key"].Value;
            Assert.False(darkKeys.Contains(key),
                $"TrackPropertiesDialog.xaml must use DynamicResource (not StaticResource) for palette key '{key}'.");

            if (key.StartsWith("Icon.", StringComparison.Ordinal))
            {
                Assert.True(iconKeys.Contains(key),
                    $"TrackPropertiesDialog.xaml references StaticResource '{key}' which is not defined in Themes/Icons.xaml.");
            }
        }

        foreach (var stop in doc.Descendants(PresentationNs + "GradientStop"))
        {
            var colorVal = stop.Attribute("Color")?.Value ?? string.Empty;
            Assert.DoesNotContain("{DynamicResource", colorVal, StringComparison.Ordinal);
        }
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

    private static int CountOccurrences(string text, string token)
    {
        int count = 0;
        int idx = 0;
        while ((idx = text.IndexOf(token, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += token.Length;
        }

        return count;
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
