using System.Xml.Linq;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class DesktopLyricsEntrypointsContractTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void PlayerBar_DefinesLeftAlignedDesktopLyricsButtonAsDirectSiblingOfNowPlayingButton()
    {
        var doc = LoadViewDocument("Views/Controls/PlayerBar.xaml");

        var button = doc.Descendants(PresentationNs + "Button")
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "DesktopLyricsButton");

        Assert.NotNull(button);
        Assert.Equal("Left", button.Attribute("HorizontalAlignment")?.Value);
        Assert.Equal("Center", button.Attribute("VerticalAlignment")?.Value);
        Assert.Equal("38,0,0,0", button.Attribute("Margin")?.Value);
        Assert.Equal("32", button.Attribute("Width")?.Value);
        Assert.Equal("32", button.Attribute("Height")?.Value);
        Assert.Equal("{StaticResource TransportAuxButtonStyle}", button.Attribute("Style")?.Value);
        Assert.Equal("False", button.Attribute("Focusable")?.Value);
        Assert.Equal("DesktopLyricsBtn_Click", button.Attribute("Click")?.Value);
        Assert.Equal("桌面歌词 (Ctrl+D)", button.Attribute("ToolTip")?.Value);
        Assert.Equal("桌面歌词", button.Attribute("AutomationProperties.Name")?.Value);

        // Must remain a direct sibling of NowPlayingButton and TransportDockBorder in Grid.Row="1",
        // never wrapping NowPlayingButton in a StackPanel and never inside the right-hand tools panel.
        var parentGrid = button.Parent;
        Assert.NotNull(parentGrid);
        Assert.Equal("Grid", parentGrid.Name.LocalName);
        Assert.Equal("1", parentGrid.Attribute("Grid.Row")?.Value);
        Assert.Contains(
            parentGrid.Elements(PresentationNs + "Button"),
            e => e.Attribute(XamlNs + "Name")?.Value == "NowPlayingButton");
        Assert.Contains(
            parentGrid.Elements(PresentationNs + "Border"),
            e => e.Attribute(XamlNs + "Name")?.Value == "TransportDockBorder");
        Assert.DoesNotContain(
            button.Ancestors(PresentationNs + "StackPanel"),
            sp => sp.Attribute("HorizontalAlignment")?.Value == "Right");

        var iconPath = button.Descendants(PresentationNs + "Path").SingleOrDefault();
        Assert.NotNull(iconPath);
        Assert.Equal("16", iconPath.Attribute("Width")?.Value);
        Assert.Equal("16", iconPath.Attribute("Height")?.Value);
        Assert.Contains("Icon.DesktopLyrics", iconPath.Attribute("Data")?.Value ?? string.Empty);

        var styleNodes = iconPath.Descendants().ToList();
        Assert.Contains(
            styleNodes,
            e => e.Name.LocalName == "Setter"
                 && e.Attribute("Property")?.Value == "Stroke"
                 && e.Attribute("Value")?.Value == "{DynamicResource ForegroundSecondary}");

        var activeTrigger = styleNodes.SingleOrDefault(
            e => e.Name.LocalName == "DataTrigger"
                 && (e.Attribute("Binding")?.Value?.Contains("DataContext.IsDesktopLyricsEnabled") ?? false)
                 && (e.Attribute("Binding")?.Value?.Contains("AncestorType=Window") ?? false)
                 && e.Attribute("Value")?.Value == "True");
        Assert.NotNull(activeTrigger);
        Assert.Contains(
            activeTrigger.Elements(PresentationNs + "Setter"),
            e => e.Attribute("Property")?.Value == "Stroke"
                 && e.Attribute("Value")?.Value == "{DynamicResource AccentPrimary}");

        var codeBehind = ReadRepoText("Views/Controls/PlayerBar.xaml.cs");
        Assert.Contains("private void DesktopLyricsBtn_Click(object sender, RoutedEventArgs e)", codeBehind);
        var handlerIndex = codeBehind.IndexOf("DesktopLyricsBtn_Click", StringComparison.Ordinal);
        var handlerBody = codeBehind[handlerIndex..Math.Min(codeBehind.Length, handlerIndex + 260)];
        Assert.Contains("CloseTransientPopups();", handlerBody);
        Assert.Contains("ToggleDesktopLyrics()", handlerBody);
    }

    [Fact]
    public void PlayerBarLayout_AdjustsDesktopLyricsButtonMarginForNarrowLayouts()
    {
        var layoutCode = ReadRepoText("Views/Controls/PlayerBar.Layout.cs");

        var wideBranchIndex = layoutCode.IndexOf("if (width >= WideLayoutThreshold)", StringComparison.Ordinal);
        Assert.True(wideBranchIndex >= 0, "Expected WideLayoutThreshold branch in PlayerBar.Layout.cs.");

        var returnIndex = layoutCode.IndexOf("return;", wideBranchIndex, StringComparison.Ordinal);
        Assert.True(returnIndex > wideBranchIndex, "Expected early return at end of wide layout branch.");

        var wideBranch = layoutCode[wideBranchIndex..returnIndex];
        var narrowSection = layoutCode[returnIndex..];

        Assert.Contains("DesktopLyricsButton.Margin = new Thickness(38, 0, 0, 0);", wideBranch);
        Assert.Contains("DesktopLyricsButton.Margin = new Thickness(34, 0, 0, 0);", narrowSection);
    }

    [Fact]
    public void SystemTrayHost_DefinesDesktopLyricsAndLockItemsWithModalAndEnabledGuards()
    {
        var trayCode = ReadRepoText("Views/SystemTrayHost.cs");

        Assert.Contains("Header = \"桌面歌词\"", trayCode);
        Assert.Contains("Header = \"锁定桌面歌词\"", trayCode);
        Assert.Contains("_vm.ToggleDesktopLyrics()", trayCode);
        Assert.Contains("_vm.ToggleDesktopLyricsLock()", trayCode);

        // Placement order: mute -> sep -> desktopLyrics -> lockDesktopLyrics -> sep -> show -> exit
        var addMute = trayCode.IndexOf("menu.Items.Add(mute);", StringComparison.Ordinal);
        var addDesktop = trayCode.IndexOf("menu.Items.Add(desktopLyrics);", StringComparison.Ordinal);
        var addLock = trayCode.IndexOf("menu.Items.Add(lockDesktopLyrics);", StringComparison.Ordinal);
        var addShow = trayCode.IndexOf("menu.Items.Add(show);", StringComparison.Ordinal);
        Assert.True(addMute >= 0 && addDesktop > addMute && addLock > addDesktop && addShow > addLock,
            "Desktop lyrics items must appear between mute and show menu items.");

        var sepBetweenMuteAndDesktop = trayCode[addMute..addDesktop];
        var sepBetweenLockAndShow = trayCode[addLock..addShow];
        Assert.Contains("new Separator", sepBetweenMuteAndDesktop);
        Assert.Contains("new Separator", sepBetweenLockAndShow);

        // ShowContextMenu state synchronization & modal guards
        Assert.Contains("_desktopLyricsItem.IsChecked = _vm.IsDesktopLyricsEnabled;", trayCode);
        Assert.Contains("_desktopLyricsItem.IsEnabled = !hasModal;", trayCode);
        Assert.Contains("_lockDesktopLyricsItem.IsChecked = _vm.IsDesktopLyricsLocked;", trayCode);
        Assert.Contains("_lockDesktopLyricsItem.IsEnabled = !hasModal && _vm.IsDesktopLyricsEnabled;", trayCode);
    }

    private static XDocument LoadViewDocument(string relativePath)
    {
        var fullPath = ResolveRepoFile(relativePath);
        Assert.True(File.Exists(fullPath), $"Expected view file does not exist: {relativePath}");
        return XDocument.Load(fullPath);
    }

    private static string ReadRepoText(string relativePath)
    {
        var fullPath = ResolveRepoFile(relativePath);
        Assert.True(File.Exists(fullPath), $"Expected source file does not exist: {relativePath}");
        return File.ReadAllText(fullPath);
    }

    private static string ResolveRepoFile(string relativePath)
        => Path.Combine(FindRepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "D-player.slnf")))
                return dir.FullName;

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate repository root containing D-player.slnf starting from {AppContext.BaseDirectory}");
    }
}
