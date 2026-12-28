using System.Xml.Linq;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class DesktopLyricsSettingsXamlTests
{
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace DialogsNs = "clr-namespace:DPlayer.Views.Dialogs";

    [Fact]
    public void SettingsDialog_PageGeneral_MountsDesktopLyricsSectionAfterNowPlayingCard()
    {
        var pageGeneral = LoadPageGeneral();

        var nowPlayingHeader = pageGeneral.Elements(PresentationNs + "TextBlock")
            .FirstOrDefault(e => (string?)e.Attribute("Text") == "沉浸播放页");
        Assert.NotNull(nowPlayingHeader);

        var nowPlayingCard = nowPlayingHeader.ElementsAfterSelf(PresentationNs + "Border").FirstOrDefault();
        Assert.NotNull(nowPlayingCard);

        var desktopLyricsSection = nowPlayingCard.ElementsAfterSelf(DialogsNs + "DesktopLyricsSettingsSection")
            .FirstOrDefault();
        Assert.NotNull(desktopLyricsSection);
        Assert.Equal("DesktopLyricsSection", (string?)desktopLyricsSection.Attribute(XamlNs + "Name"));
        Assert.Equal("0,16,0,0", (string?)desktopLyricsSection.Attribute("Margin"));
    }

    [Fact]
    public void DesktopLyricsSettingsSection_ContainsRequiredControlsAndStyles()
    {
        var doc = LoadDesktopLyricsSectionXaml();
        var root = doc.Root;
        Assert.NotNull(root);

        var rootPanel = root.Element(PresentationNs + "StackPanel");
        Assert.NotNull(rootPanel);

        var header = rootPanel.Elements(PresentationNs + "TextBlock")
            .FirstOrDefault(e => (string?)e.Attribute("Text") == "桌面歌词");
        Assert.NotNull(header);
        Assert.Equal("{StaticResource HeaderText}", (string?)header.Attribute("Style"));
        Assert.Equal("0,0,0,8", (string?)header.Attribute("Margin"));

        var card = header.ElementsAfterSelf(PresentationNs + "Border").FirstOrDefault();
        Assert.NotNull(card);
        Assert.Equal("{StaticResource ElevatedGlassCardBorderStyle}", (string?)card.Attribute("Style"));
        Assert.Equal("16", (string?)card.Attribute("Padding"));

        var enabledCheckBox = FindByName(card, PresentationNs + "CheckBox", "DesktopLyricsEnabledCheckBox");
        Assert.NotNull(enabledCheckBox);
        Assert.Equal("显示桌面歌词", (string?)enabledCheckBox.Attribute("Content"));
        Assert.Equal("{StaticResource FluentToggleCheckBoxStyle}", (string?)enabledCheckBox.Attribute("Style"));

        var lockedCheckBox = FindByName(card, PresentationNs + "CheckBox", "DesktopLyricsLockedCheckBox");
        Assert.NotNull(lockedCheckBox);
        Assert.Equal("锁定桌面歌词（开启鼠标穿透）", (string?)lockedCheckBox.Attribute("Content"));
        Assert.Equal("{StaticResource FluentToggleCheckBoxStyle}", (string?)lockedCheckBox.Attribute("Style"));

        var fontSizeLabel = card.Descendants(PresentationNs + "TextBlock")
            .FirstOrDefault(e => (string?)e.Attribute("Text") == "歌词字号");
        Assert.NotNull(fontSizeLabel);
        Assert.Equal("{DynamicResource ForegroundPrimary}", (string?)fontSizeLabel.Attribute("Foreground"));

        var fontSizeValue = FindByName(card, PresentationNs + "TextBlock", "DesktopLyricsFontSizeValue");
        Assert.NotNull(fontSizeValue);
        Assert.Equal("Right", (string?)fontSizeValue.Attribute("DockPanel.Dock"));
        Assert.Equal("46", (string?)fontSizeValue.Attribute("MinWidth"));
        Assert.Equal("Right", (string?)fontSizeValue.Attribute("TextAlignment"));
        Assert.Equal("{DynamicResource ForegroundSecondary}", (string?)fontSizeValue.Attribute("Foreground"));

        var fontSizeSlider = FindByName(card, PresentationNs + "Slider", "DesktopLyricsFontSizeSlider");
        Assert.NotNull(fontSizeSlider);
        Assert.Equal("20", (string?)fontSizeSlider.Attribute("Minimum"));
        Assert.Equal("40", (string?)fontSizeSlider.Attribute("Maximum"));
        Assert.Equal("2", (string?)fontSizeSlider.Attribute("TickFrequency"));
        Assert.Equal("2", (string?)fontSizeSlider.Attribute("SmallChange"));
        Assert.Equal("4", (string?)fontSizeSlider.Attribute("LargeChange"));
        Assert.Equal("True", (string?)fontSizeSlider.Attribute("IsSnapToTickEnabled"));

        var paletteLabel = card.Descendants(PresentationNs + "TextBlock")
            .FirstOrDefault(e => (string?)e.Attribute("Text") == "歌词配色");
        Assert.NotNull(paletteLabel);
        Assert.Equal("{DynamicResource ForegroundPrimary}", (string?)paletteLabel.Attribute("Foreground"));

        var paletteComboBox = FindByName(card, PresentationNs + "ComboBox", "DesktopLyricsPaletteComboBox");
        Assert.NotNull(paletteComboBox);
        Assert.Equal("Right", (string?)paletteComboBox.Attribute("DockPanel.Dock"));
        Assert.Equal("160", (string?)paletteComboBox.Attribute("MinWidth"));
        Assert.Equal("DisplayName", (string?)paletteComboBox.Attribute("DisplayMemberPath"));
        Assert.Equal("Key", (string?)paletteComboBox.Attribute("SelectedValuePath"));

        var resetButton = FindByName(card, PresentationNs + "Button", "ResetDesktopLyricsPositionButton");
        Assert.NotNull(resetButton);
        Assert.Equal("Right", (string?)resetButton.Attribute("DockPanel.Dock"));
        Assert.Equal("重置默认位置", (string?)resetButton.Attribute("Content"));
        Assert.Equal("{StaticResource GlassSecondaryButtonStyle}", (string?)resetButton.Attribute("Style"));
        Assert.Equal("12,6", (string?)resetButton.Attribute("Padding"));

        var caption = card.Descendants(PresentationNs + "TextBlock")
            .FirstOrDefault(e => ((string?)e.Attribute("Text"))?.Contains("默认居中于主屏底部") == true);
        Assert.NotNull(caption);
        Assert.Equal("Wrap", (string?)caption.Attribute("TextWrapping"));
        Assert.Equal("{DynamicResource ForegroundSecondary}", (string?)caption.Attribute("Foreground"));
    }

    [Fact]
    public void DesktopLyricsSettingsSection_CodeBehind_DefinesDraftAndGuardsLoadHydration()
    {
        var path = Path.Combine(FindRepoRoot(), "Views", "Dialogs", "DesktopLyricsSettingsSection.xaml.cs");
        Assert.True(File.Exists(path), $"Expected code-behind file does not exist: {path}");

        var source = File.ReadAllText(path);
        Assert.Contains("internal readonly record struct DesktopLyricsSettingsDraft(", source, StringComparison.Ordinal);
        Assert.Contains("DesktopLyricsPaletteComboBox.ItemsSource = DesktopLyricsPaletteCatalog.All;", source, StringComparison.Ordinal);
        Assert.Contains("internal event Action<DesktopLyricsSettingsDraft>? PreviewRequested;", source, StringComparison.Ordinal);
        Assert.Contains("internal void Load(AppSettings settings)", source, StringComparison.Ordinal);
        Assert.Contains("internal DesktopLyricsSettingsDraft CaptureDraft()", source, StringComparison.Ordinal);
        Assert.Contains("DesktopLyricsLayoutPolicy.ClampFontSize(", source, StringComparison.Ordinal);
        Assert.Contains("DesktopLyricsPaletteCatalog.NormalizeKey(", source, StringComparison.Ordinal);
        Assert.Contains("_isLoading", source, StringComparison.Ordinal);
        Assert.Contains("_isLoaded", source, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsDialog_CodeBehind_WiresLivePreviewCancelRollbackAndAtomicSave()
    {
        var path = Path.Combine(FindRepoRoot(), "Views", "Dialogs", "SettingsDialog.xaml.cs");
        Assert.True(File.Exists(path), $"Expected code-behind file does not exist: {path}");

        var lines = File.ReadAllLines(path);
        Assert.True(lines.Length <= 430, $"SettingsDialog.xaml.cs must stay <= 430 LOC, actual: {lines.Length}");

        var source = File.ReadAllText(path);
        Assert.Contains("private DesktopLyricsDialogSnapshot? _initialDesktopLyricsSnapshot;", source, StringComparison.Ordinal);
        Assert.Contains("DesktopLyricsSection.PreviewRequested += OnDesktopLyricsPreviewRequested;", source, StringComparison.Ordinal);
        Assert.Contains("DesktopLyricsSection.PreviewRequested -= OnDesktopLyricsPreviewRequested;", source, StringComparison.Ordinal);
        Assert.Contains(".DesktopLyrics.CaptureSnapshot()", source, StringComparison.Ordinal);
        Assert.Contains("DesktopLyricsSection.Load(settings);", source, StringComparison.Ordinal);
        Assert.Contains(".DesktopLyrics.PreviewSettings(", source, StringComparison.Ordinal);
        Assert.Contains(".DesktopLyrics.RestoreSnapshot(snapshot)", source, StringComparison.Ordinal);
        Assert.Contains("_initialDesktopLyricsSnapshot = null;", source, StringComparison.Ordinal);
        Assert.Contains("DesktopLyricsEnabled = desktopLyricsDraft.IsLoaded ? desktopLyricsDraft.IsEnabled : s.DesktopLyricsEnabled,", source, StringComparison.Ordinal);
        Assert.Contains("DesktopLyricsLocked = desktopLyricsDraft.IsLoaded ? desktopLyricsDraft.IsLocked : s.DesktopLyricsLocked,", source, StringComparison.Ordinal);
        Assert.Contains("DesktopLyricsFontSize = desktopLyricsDraft.IsLoaded ? desktopLyricsDraft.FontSize : s.DesktopLyricsFontSize,", source, StringComparison.Ordinal);
        Assert.Contains("DesktopLyricsPalette = desktopLyricsDraft.IsLoaded ? desktopLyricsDraft.PaletteKey : s.DesktopLyricsPalette,", source, StringComparison.Ordinal);
        Assert.Contains("DesktopLyricsLeft = desktopLyricsDraft.IsLoaded && desktopLyricsDraft.ResetPosition ? null : s.DesktopLyricsLeft,", source, StringComparison.Ordinal);
        Assert.Contains("DesktopLyricsTop = desktopLyricsDraft.IsLoaded && desktopLyricsDraft.ResetPosition ? null : s.DesktopLyricsTop,", source, StringComparison.Ordinal);
        Assert.Contains("DesktopLyricsWidth = desktopLyricsDraft.IsLoaded && desktopLyricsDraft.ResetPosition ? DesktopLyricsLayoutPolicy.DefaultWidth : s.DesktopLyricsWidth,", source, StringComparison.Ordinal);
        Assert.Contains(".DesktopLyrics.ApplySavedSettings(", source, StringComparison.Ordinal);

        var updateAsyncCalls = source.Split("_persistence.UpdateAsync(", StringSplitOptions.None).Length - 1;
        Assert.Equal(1, updateAsyncCalls);
    }

    private static XElement? FindByName(XElement container, XName elementName, string xName)
        => container.Descendants(elementName)
            .FirstOrDefault(e => (string?)e.Attribute(XamlNs + "Name") == xName);

    private static XElement LoadPageGeneral()
    {
        var xamlPath = Path.Combine(FindRepoRoot(), "Views", "Dialogs", "SettingsDialog.xaml");
        Assert.True(File.Exists(xamlPath), $"Expected XAML file does not exist: {xamlPath}");

        var doc = XDocument.Load(xamlPath);
        var pageGeneral = doc.Descendants(PresentationNs + "StackPanel")
            .FirstOrDefault(e => (string?)e.Attribute(XamlNs + "Name") == "PageGeneral");

        Assert.NotNull(pageGeneral);
        return pageGeneral;
    }

    private static XDocument LoadDesktopLyricsSectionXaml()
    {
        var xamlPath = Path.Combine(FindRepoRoot(), "Views", "Dialogs", "DesktopLyricsSettingsSection.xaml");
        Assert.True(File.Exists(xamlPath), $"Expected XAML file does not exist: {xamlPath}");
        return XDocument.Load(xamlPath);
    }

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
