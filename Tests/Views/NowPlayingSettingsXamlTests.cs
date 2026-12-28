using System.Xml.Linq;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class NowPlayingSettingsXamlTests
{
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void SettingsDialog_PageGeneral_ContainsNowPlayingAutoOpenSection()
    {
        var pageGeneral = LoadPageGeneral();

        var sectionHeader = pageGeneral.Elements(PresentationNs + "TextBlock")
            .FirstOrDefault(e => (string?)e.Attribute("Text") == "沉浸播放页");

        Assert.NotNull(sectionHeader);
        Assert.Equal("{StaticResource HeaderText}", (string?)sectionHeader.Attribute("Style"));

        var generalHeader = pageGeneral.Elements(PresentationNs + "TextBlock")
            .FirstOrDefault(e => (string?)e.Attribute("Text") == "通用");
        Assert.NotNull(generalHeader);

        var generalCard = generalHeader.ElementsAfterSelf(PresentationNs + "Border").FirstOrDefault();
        Assert.NotNull(generalCard);
        Assert.Equal("0,0,0,16", (string?)generalCard.Attribute("Margin"));

        var nowPlayingCard = sectionHeader.ElementsAfterSelf(PresentationNs + "Border").FirstOrDefault();
        Assert.NotNull(nowPlayingCard);
        Assert.Equal("{StaticResource ElevatedGlassCardBorderStyle}", (string?)nowPlayingCard.Attribute("Style"));
    }

    [Fact]
    public void SettingsDialog_PageGeneral_ContainsNowPlayingAutoOpenCheckBox()
    {
        var pageGeneral = LoadPageGeneral();

        var checkBox = pageGeneral.Descendants(PresentationNs + "CheckBox")
            .FirstOrDefault(e => (string?)e.Attribute(XamlNs + "Name") == "NowPlayingAutoOpenCheckBox");

        Assert.NotNull(checkBox);
        Assert.Equal("{StaticResource FluentToggleCheckBoxStyle}", (string?)checkBox.Attribute("Style"));
        Assert.Equal("前台播放无操作时自动打开沉浸播放页", (string?)checkBox.Attribute("Content"));
        Assert.Equal("前台播放无操作时自动打开沉浸播放页", (string?)checkBox.Attribute("AutomationProperties.Name"));
    }

    [Fact]
    public void SettingsDialog_PageGeneral_ContainsNowPlayingIdleTimeoutComboBoxAndHint()
    {
        var pageGeneral = LoadPageGeneral();

        var comboBox = pageGeneral.Descendants(PresentationNs + "ComboBox")
            .FirstOrDefault(e => (string?)e.Attribute(XamlNs + "Name") == "NowPlayingIdleTimeoutComboBox");

        Assert.NotNull(comboBox);
        Assert.Equal("空闲等待时长", (string?)comboBox.Attribute("AutomationProperties.Name"));
        Assert.Equal("DisplayText", (string?)comboBox.Attribute("DisplayMemberPath"));
        Assert.Equal("Seconds", (string?)comboBox.Attribute("SelectedValuePath"));
        Assert.Equal("{Binding IsChecked, ElementName=NowPlayingAutoOpenCheckBox}", (string?)comboBox.Attribute("IsEnabled"));

        var label = pageGeneral.Descendants(PresentationNs + "TextBlock")
            .FirstOrDefault(e => (string?)e.Attribute("Text") == "空闲等待时长");
        Assert.NotNull(label);
        Assert.Equal("{StaticResource BodyText}", (string?)label.Attribute("Style"));

        var hintText = pageGeneral.Descendants(PresentationNs + "TextBlock")
            .FirstOrDefault(e => (string?)e.Attribute("Text") == "仅当 D-player 位于前台且正在播放、无打开弹窗时计时；自动进入后移动鼠标或按键即可返回");
        Assert.NotNull(hintText);
        Assert.Equal("{StaticResource CaptionText}", (string?)hintText.Attribute("Style"));
        Assert.Equal("Wrap", (string?)hintText.Attribute("TextWrapping"));
    }

    private static XElement LoadPageGeneral()
    {
        var repoRoot = FindRepoRoot();
        var xamlPath = Path.Combine(repoRoot, "Views", "Dialogs", "SettingsDialog.xaml");
        Assert.True(File.Exists(xamlPath), $"Expected XAML file does not exist: {xamlPath}");

        var doc = XDocument.Load(xamlPath);
        var pageGeneral = doc.Descendants(PresentationNs + "StackPanel")
            .FirstOrDefault(e => (string?)e.Attribute(XamlNs + "Name") == "PageGeneral");

        Assert.NotNull(pageGeneral);
        return pageGeneral;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "D-player.slnf")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate repository root containing D-player.slnf starting from {AppContext.BaseDirectory}");
    }
}
