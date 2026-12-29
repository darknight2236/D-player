using System.Xml.Linq;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class MiniPlayerSettingsXamlTests
{
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace DialogsNs = "clr-namespace:DPlayer.Views.Dialogs";

    [Fact]
    public void SettingsDialog_PageGeneral_MountsMiniPlayerSectionAfterDesktopLyricsSection()
    {
        var pageGeneral = LoadPageGeneral();

        var desktopLyricsSection = pageGeneral.Elements(DialogsNs + "DesktopLyricsSettingsSection")
            .FirstOrDefault(e => (string?)e.Attribute(XamlNs + "Name") == "DesktopLyricsSection");
        Assert.NotNull(desktopLyricsSection);

        var miniPlayerSection = desktopLyricsSection.ElementsAfterSelf(DialogsNs + "MiniPlayerSettingsSection")
            .FirstOrDefault();
        Assert.NotNull(miniPlayerSection);
        Assert.Equal("MiniPlayerSection", (string?)miniPlayerSection.Attribute(XamlNs + "Name"));
        Assert.Equal("0,16,0,0", (string?)miniPlayerSection.Attribute("Margin"));
    }

    [Fact]
    public void MiniPlayerSettingsSection_ContainsRequiredControlsAndStyles()
    {
        var doc = LoadMiniPlayerSectionXaml();
        var root = doc.Root;
        Assert.NotNull(root);

        var rootPanel = root.Element(PresentationNs + "StackPanel");
        Assert.NotNull(rootPanel);

        var header = rootPanel.Elements(PresentationNs + "TextBlock")
            .FirstOrDefault(e => (string?)e.Attribute("Text") == "迷你悬浮窗");
        Assert.NotNull(header);
        Assert.Equal("{StaticResource HeaderText}", (string?)header.Attribute("Style"));
        Assert.Equal("0,0,0,8", (string?)header.Attribute("Margin"));

        var card = header.ElementsAfterSelf(PresentationNs + "Border").FirstOrDefault();
        Assert.NotNull(card);
        Assert.Equal("{StaticResource ElevatedGlassCardBorderStyle}", (string?)card.Attribute("Style"));
        Assert.Equal("16", (string?)card.Attribute("Padding"));

        var autoOpenCheckBox = FindByName(card, PresentationNs + "CheckBox", "MiniPlayerAutoOpenCheckBox");
        Assert.NotNull(autoOpenCheckBox);
        Assert.Equal("最小化主窗口时自动切换为迷你悬浮窗", (string?)autoOpenCheckBox.Attribute("Content"));
        Assert.Equal("{StaticResource FluentToggleCheckBoxStyle}", (string?)autoOpenCheckBox.Attribute("Style"));

        var resetRow = card.Descendants(PresentationNs + "DockPanel").FirstOrDefault();
        Assert.NotNull(resetRow);
        Assert.Equal("0,12,0,0", (string?)resetRow.Attribute("Margin"));

        var resetButton = FindByName(resetRow, PresentationNs + "Button", "ResetMiniPlayerPositionButton");
        Assert.NotNull(resetButton);
        Assert.Equal("Right", (string?)resetButton.Attribute("DockPanel.Dock"));
        Assert.Equal("重置默认位置", (string?)resetButton.Attribute("Content"));
        Assert.Equal("{StaticResource GlassSecondaryButtonStyle}", (string?)resetButton.Attribute("Style"));
        Assert.Equal("12,6", (string?)resetButton.Attribute("Padding"));

        var caption = resetRow.Elements(PresentationNs + "TextBlock").FirstOrDefault();
        Assert.NotNull(caption);
        Assert.Equal(
            "默认停靠于主屏右上角；点击重置后下次打开或预览时归位，取消设置可回滚。",
            (string?)caption.Attribute("Text"));
        Assert.Equal("12", (string?)caption.Attribute("FontSize"));
        Assert.Equal("Wrap", (string?)caption.Attribute("TextWrapping"));
        Assert.Equal("{DynamicResource ForegroundSecondary}", (string?)caption.Attribute("Foreground"));
    }

    [Fact]
    public void MiniPlayerSettingsSection_CodeBehind_DefinesDraftLivePreviewResetAndGuardsLoadHydration()
    {
        var path = Path.Combine(FindRepoRoot(), "Views", "Dialogs", "MiniPlayerSettingsSection.xaml.cs");
        Assert.True(File.Exists(path), $"Expected code-behind file does not exist: {path}");

        var source = File.ReadAllText(path);
        Assert.Contains("internal readonly record struct MiniPlayerSettingsDraft(", source, StringComparison.Ordinal);
        Assert.Contains("bool IsLoaded", source, StringComparison.Ordinal);
        Assert.Contains("bool AutoOpenOnMinimize", source, StringComparison.Ordinal);
        Assert.Contains("bool ResetPosition", source, StringComparison.Ordinal);
        Assert.Contains("internal event Action<MiniPlayerSettingsDraft>? PreviewRequested;", source, StringComparison.Ordinal);
        Assert.Contains("internal void Load(AppSettings settings)", source, StringComparison.Ordinal);
        Assert.Contains("internal MiniPlayerSettingsDraft CaptureDraft()", source, StringComparison.Ordinal);
        Assert.Contains("_isLoading", source, StringComparison.Ordinal);
        Assert.Contains("_isLoaded", source, StringComparison.Ordinal);
        Assert.Contains("_resetPosition = false;", source, StringComparison.Ordinal);
        Assert.Contains("_resetPosition = true;", source, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsDialog_CodeBehind_WiresMiniPlayerPreviewCancelRollbackAndAtomicSaveWithinLocBudget()
    {
        var repoRoot = FindRepoRoot();
        var dialogPath = Path.Combine(repoRoot, "Views", "Dialogs", "SettingsDialog.xaml.cs");
        var partialPath = Path.Combine(repoRoot, "Views", "Dialogs", "SettingsDialog.MiniPlayer.cs");

        Assert.True(File.Exists(dialogPath), $"Expected code-behind file does not exist: {dialogPath}");
        Assert.True(File.Exists(partialPath), $"Expected partial code-behind file does not exist: {partialPath}");

        var dialogLines = File.ReadAllLines(dialogPath);
        Assert.True(dialogLines.Length <= 430, $"SettingsDialog.xaml.cs must stay <= 430 LOC, actual: {dialogLines.Length}");

        var partialSource = File.ReadAllText(partialPath);
        Assert.Contains("private MiniPlayerDialogSnapshot? _initialMiniPlayerSnapshot;", partialSource, StringComparison.Ordinal);
        Assert.Contains("private void WireMiniPlayerSettings()", partialSource, StringComparison.Ordinal);
        Assert.Contains("private void UnwireMiniPlayerSettings()", partialSource, StringComparison.Ordinal);
        Assert.Contains("private void LoadMiniPlayerSettings(AppSettings settings)", partialSource, StringComparison.Ordinal);
        Assert.Contains("private void RestoreMiniPlayerSettingsOnCancel()", partialSource, StringComparison.Ordinal);
        Assert.Contains("private void ApplySavedMiniPlayerSettings(MiniPlayerSettingsDraft draft)", partialSource, StringComparison.Ordinal);
        Assert.Contains("MiniPlayerSection.PreviewRequested += OnMiniPlayerPreviewRequested;", partialSource, StringComparison.Ordinal);
        Assert.Contains("MiniPlayerSection.PreviewRequested -= OnMiniPlayerPreviewRequested;", partialSource, StringComparison.Ordinal);
        Assert.Contains(".MiniPlayer.CaptureSnapshot()", partialSource, StringComparison.Ordinal);
        Assert.Contains("MiniPlayerSection.Load(settings);", partialSource, StringComparison.Ordinal);
        Assert.Contains(".MiniPlayer.PreviewSettings(", partialSource, StringComparison.Ordinal);
        Assert.Contains(".MiniPlayer.RestoreSnapshot(snapshot)", partialSource, StringComparison.Ordinal);
        Assert.Contains(".MiniPlayer.ApplySavedSettings(", partialSource, StringComparison.Ordinal);
        Assert.Contains("_initialMiniPlayerSnapshot = null;", partialSource, StringComparison.Ordinal);
        Assert.DoesNotContain("_persistence.UpdateAsync(", partialSource, StringComparison.Ordinal);

        var dialogSource = File.ReadAllText(dialogPath);
        Assert.Contains("WireMiniPlayerSettings();", dialogSource, StringComparison.Ordinal);
        Assert.Contains("UnwireMiniPlayerSettings();", dialogSource, StringComparison.Ordinal);
        Assert.Contains("LoadMiniPlayerSettings(settings);", dialogSource, StringComparison.Ordinal);
        Assert.Contains("RestoreMiniPlayerSettingsOnCancel();", dialogSource, StringComparison.Ordinal);
        Assert.Contains("var miniPlayerDraft = MiniPlayerSection.CaptureDraft();", dialogSource, StringComparison.Ordinal);
        Assert.Contains(
            "MiniPlayerAutoOpenOnMinimize = miniPlayerDraft.IsLoaded ? miniPlayerDraft.AutoOpenOnMinimize : s.MiniPlayerAutoOpenOnMinimize,",
            dialogSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "MiniPlayerLeft = miniPlayerDraft.IsLoaded && miniPlayerDraft.ResetPosition ? null : s.MiniPlayerLeft,",
            dialogSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "MiniPlayerTop = miniPlayerDraft.IsLoaded && miniPlayerDraft.ResetPosition ? null : s.MiniPlayerTop,",
            dialogSource,
            StringComparison.Ordinal);
        Assert.Contains("ApplySavedMiniPlayerSettings(miniPlayerDraft);", dialogSource, StringComparison.Ordinal);

        var updateAsyncCalls = dialogSource.Split("_persistence.UpdateAsync(", StringSplitOptions.None).Length - 1;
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

    private static XDocument LoadMiniPlayerSectionXaml()
    {
        var xamlPath = Path.Combine(FindRepoRoot(), "Views", "Dialogs", "MiniPlayerSettingsSection.xaml");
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
