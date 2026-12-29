using System.Xml.Linq;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class MiniPlayerEntrypointsContractTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace ShellNs = "clr-namespace:System.Windows.Shell;assembly=PresentationFramework";

    [Fact]
    public void TitleBar_DefinesCollapsedMiniModeButtonLeftOfMinButtonAndShowMiniModeDefaultFalse()
    {
        var doc = LoadViewDocument("Views/Controls/TitleBar.xaml");

        var minButton = doc.Descendants(PresentationNs + "Button")
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "MinButton");
        Assert.NotNull(minButton);

        var captionPanel = minButton.Parent;
        Assert.NotNull(captionPanel);
        Assert.Equal("StackPanel", captionPanel.Name.LocalName);

        var buttons = captionPanel.Elements(PresentationNs + "Button").ToList();
        var miniIndex = buttons.FindIndex(e => e.Attribute(XamlNs + "Name")?.Value == "MiniModeButton");
        var minIndex = buttons.FindIndex(e => e.Attribute(XamlNs + "Name")?.Value == "MinButton");

        Assert.True(miniIndex >= 0, "TitleBar.xaml must define Button x:Name=\"MiniModeButton\" inside the caption StackPanel.");
        Assert.Equal(miniIndex + 1, minIndex);

        var miniButton = buttons[miniIndex];
        Assert.Equal("{StaticResource TitleBarCaptionButtonStyle}", miniButton.Attribute("Style")?.Value);
        Assert.Equal("Collapsed", miniButton.Attribute("Visibility")?.Value);
        Assert.Equal("False", miniButton.Attribute("Focusable")?.Value);
        Assert.Equal("MiniMode_Click", miniButton.Attribute("Click")?.Value);
        Assert.Equal("True", miniButton.Attribute(ShellNs + "WindowChrome.IsHitTestVisibleInChrome")?.Value);
        Assert.Equal("迷你悬浮窗 (Ctrl+Shift+M)", miniButton.Attribute("ToolTip")?.Value);
        Assert.Equal("迷你悬浮窗", miniButton.Attribute("AutomationProperties.Name")?.Value);

        var iconPath = miniButton.Elements(PresentationNs + "Path").SingleOrDefault();
        Assert.NotNull(iconPath);
        Assert.Equal("{StaticResource IconPath}", iconPath.Attribute("Style")?.Value);
        Assert.Equal("12", iconPath.Attribute("Width")?.Value);
        Assert.Equal("12", iconPath.Attribute("Height")?.Value);
        Assert.Equal("1.5", iconPath.Attribute("StrokeThickness")?.Value);
        Assert.Equal("{StaticResource Icon.MiniPlayer}", iconPath.Attribute("Data")?.Value);
        Assert.Equal(
            "{Binding Foreground, RelativeSource={RelativeSource AncestorType=Button}}",
            iconPath.Attribute("Stroke")?.Value);

        var codeBehind = ReadRepoText("Views/Controls/TitleBar.xaml.cs");
        Assert.Contains("public static readonly DependencyProperty ShowMiniModeProperty =", codeBehind, StringComparison.Ordinal);
        Assert.Contains("DependencyProperty.Register(nameof(ShowMiniMode), typeof(bool), typeof(TitleBar),", codeBehind, StringComparison.Ordinal);
        Assert.Contains("new PropertyMetadata(false, OnShowMiniModeChanged))", codeBehind, StringComparison.Ordinal);
        Assert.Contains("public bool ShowMiniMode", codeBehind, StringComparison.Ordinal);
        Assert.Contains(
            "MiniModeButton.Visibility = ShowMiniMode ? Visibility.Visible : Visibility.Collapsed;",
            codeBehind,
            StringComparison.Ordinal);

        var applyShowMaxStart = codeBehind.IndexOf("private void ApplyShowMaximize()", StringComparison.Ordinal);
        Assert.True(applyShowMaxStart >= 0, "Expected ApplyShowMaximize() in TitleBar.xaml.cs.");
        var applyShowMaxEnd = codeBehind.IndexOf('}', applyShowMaxStart);
        Assert.True(applyShowMaxEnd > applyShowMaxStart);
        Assert.DoesNotContain("MiniModeButton", codeBehind[applyShowMaxStart..applyShowMaxEnd], StringComparison.Ordinal);

        Assert.Contains("private void MiniMode_Click(object sender, RoutedEventArgs e)", codeBehind, StringComparison.Ordinal);
        Assert.Contains("(_window?.DataContext as MainViewModel)?.EnterMiniPlayer();", codeBehind, StringComparison.Ordinal);
    }

    [Fact]
    public void MainWindowOptsIntoShowMiniMode_WhileModalDialogsKeepMiniModeHidden()
    {
        var mainDoc = LoadViewDocument("Views/MainWindow.xaml");
        var windowTitleBar = mainDoc.Descendants()
            .SingleOrDefault(e => e.Name.LocalName == "TitleBar"
                                  && e.Attribute(XamlNs + "Name")?.Value == "WindowTitleBar");
        Assert.NotNull(windowTitleBar);
        Assert.Equal("0", windowTitleBar.Attribute("Grid.Row")?.Value);
        Assert.Equal("D-player", windowTitleBar.Attribute("Title")?.Value);
        Assert.Equal("True", windowTitleBar.Attribute("ShowMaximize")?.Value);
        Assert.Equal("True", windowTitleBar.Attribute("ShowMiniMode")?.Value);

        string[] modalDialogPaths =
        [
            "Views/Dialogs/SettingsDialog.xaml",
            "Views/Dialogs/EqualizerDialog.xaml",
            "Views/Dialogs/NewPlaylistDialog.xaml",
            "Views/Dialogs/ConfirmDialog.xaml",
            "Views/Dialogs/AddToPlaylistDialog.xaml",
            "Views/Dialogs/PromptDialog.xaml",
        ];

        foreach (var dialogPath in modalDialogPaths)
        {
            var dialogDoc = LoadViewDocument(dialogPath);
            var dialogTitleBar = dialogDoc.Descendants()
                .SingleOrDefault(e => e.Name.LocalName == "TitleBar");
            Assert.NotNull(dialogTitleBar);
            Assert.NotEqual("True", dialogTitleBar.Attribute("ShowMiniMode")?.Value);
            Assert.DoesNotContain("ShowMiniMode=\"True\"", ReadRepoText(dialogPath), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void SystemTrayHost_DefinesMiniPlayerMenuItemAboveDesktopLyricsWithModalGuardAndLocBudget()
    {
        var fullPath = ResolveRepoFile("Views/SystemTrayHost.cs");
        var lines = File.ReadAllLines(fullPath);
        Assert.True(lines.Length <= 560, $"Views/SystemTrayHost.cs must remain <= 560 LOC (actual: {lines.Length}).");

        var trayCode = string.Join('\n', lines);
        Assert.Contains("private readonly MenuItem _miniPlayerItem;", trayCode, StringComparison.Ordinal);
        Assert.Contains("Header = \"迷你悬浮窗\"", trayCode, StringComparison.Ordinal);
        Assert.Contains("IsCheckable = false", trayCode, StringComparison.Ordinal);
        Assert.Contains("_vm.ToggleMiniPlayer()", trayCode, StringComparison.Ordinal);

        // Placement order: mute -> sep -> miniPlayer -> desktopLyrics -> lockDesktopLyrics -> sep -> show -> exit
        var addMute = trayCode.IndexOf("menu.Items.Add(mute);", StringComparison.Ordinal);
        var addMini = trayCode.IndexOf("menu.Items.Add(miniPlayer);", StringComparison.Ordinal);
        var addDesktop = trayCode.IndexOf("menu.Items.Add(desktopLyrics);", StringComparison.Ordinal);
        var addLock = trayCode.IndexOf("menu.Items.Add(lockDesktopLyrics);", StringComparison.Ordinal);
        var addShow = trayCode.IndexOf("menu.Items.Add(show);", StringComparison.Ordinal);
        var addExit = trayCode.IndexOf("menu.Items.Add(exit);", StringComparison.Ordinal);

        Assert.True(
            addMute >= 0
            && addMini > addMute
            && addDesktop > addMini
            && addLock > addDesktop
            && addShow > addLock
            && addExit > addShow,
            "Tray menu order must be mute -> sep -> miniPlayer -> desktopLyrics -> lockDesktopLyrics -> sep -> show -> exit.");

        var betweenMuteAndMini = trayCode[addMute..addMini];
        var betweenMiniAndDesktop = trayCode[addMini..addDesktop];
        var betweenLockAndShow = trayCode[addLock..addShow];
        Assert.Contains("new Separator", betweenMuteAndMini, StringComparison.Ordinal);
        Assert.DoesNotContain("new Separator", betweenMiniAndDesktop, StringComparison.Ordinal);
        Assert.Contains("new Separator", betweenLockAndShow, StringComparison.Ordinal);

        // ShowContextMenu state synchronization & modal guards
        Assert.Contains("_miniPlayerItem.IsChecked = _vm.IsMiniPlayerOpen;", trayCode, StringComparison.Ordinal);
        Assert.Contains("_miniPlayerItem.IsEnabled = !hasModal;", trayCode, StringComparison.Ordinal);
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
