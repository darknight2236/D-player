using System.Xml.Linq;
using DPlayer.Models;
using DPlayer.ViewModels;
using Xunit;

namespace DPlayer.Tests.ViewModels;

public sealed class NewPlaylistDialogStateTests
{
    [Fact]
    public void CreateForNew_DefaultsToNormalPlaylist_AndSwitchingToSmartUsesMostPlayed100()
    {
        var state = NewPlaylistDialogState.CreateForNew();

        Assert.False(state.IsEditMode);
        Assert.False(state.IsSmartPlaylist);
        Assert.Equal("新歌单", state.Name);
        Assert.False(state.HasUserEditedName);
        Assert.Equal(SmartPlaylistPreset.MostPlayed, state.SelectedPreset);
        Assert.Equal(100, state.SelectedParameterValue);
        Assert.True(state.HasParameters);
        Assert.Equal("数量上限", state.ParameterLabel);
        Assert.Equal(("新歌单", (SmartPlaylistRule?)null), state.BuildResult());

        state.SetIsSmartPlaylist(true);

        Assert.True(state.IsSmartPlaylist);
        Assert.False(state.HasUserEditedName);
        Assert.Equal("最常播放的歌 · 前 100 首", state.Name);
        Assert.Equal(
            new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 100),
            state.CurrentSmartRule);
        Assert.Equal(
            ("最常播放的歌 · 前 100 首", new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 100)),
            state.BuildResult());

        state.SetIsSmartPlaylist(false);

        Assert.False(state.IsSmartPlaylist);
        Assert.False(state.HasUserEditedName);
        Assert.Equal("新歌单", state.Name);
        Assert.Equal(("新歌单", (SmartPlaylistRule?)null), state.BuildResult());
    }

    [Fact]
    public void CreateForNew_WithCustomDefaultNormalName_RestoresDefaultOnModeToggle()
    {
        var state = NewPlaylistDialogState.CreateForNew("默认列表");

        Assert.Equal("默认列表", state.Name);

        state.SetIsSmartPlaylist(true);
        Assert.Equal("最常播放的歌 · 前 100 首", state.Name);

        state.SetIsSmartPlaylist(false);
        Assert.Equal("默认列表", state.Name);
    }

    [Fact]
    public void SelectPreset_AndSelectParameter_ResetToPresetDefaultAndAutoUpdateSuggestedName()
    {
        var state = NewPlaylistDialogState.CreateForNew();
        state.SetIsSmartPlaylist(true);

        // 从 MostPlayed(100) 切换到 RecentlyAdded 时重置为该预设默认参数 30
        state.SelectPreset(SmartPlaylistPreset.RecentlyAdded);
        Assert.Equal(SmartPlaylistPreset.RecentlyAdded, state.SelectedPreset);
        Assert.Equal(30, state.SelectedParameterValue);
        Assert.True(state.HasParameters);
        Assert.Equal("添加时间", state.ParameterLabel);
        Assert.Equal(6, state.ParameterOptions.Count);
        Assert.Equal("最近添加的歌 · 30 天内", state.Name);

        state.SelectParameter(7);
        Assert.Equal(7, state.SelectedParameterValue);
        Assert.Equal("最近添加的歌 · 7 天内", state.Name);

        // 非法参数归一化回当前预设默认值
        state.SelectParameter(999);
        Assert.Equal(30, state.SelectedParameterValue);
        Assert.Equal("最近添加的歌 · 30 天内", state.Name);

        state.SelectPreset(SmartPlaylistPreset.NotPlayedFor);
        Assert.Equal(90, state.SelectedParameterValue);
        Assert.Equal("未播放时长", state.ParameterLabel);
        Assert.Equal("很久没听的歌 · 90 天", state.Name);
    }

    [Fact]
    public void ParameterlessPresets_ReportHasParametersFalse_AndFallbackParameterLabel()
    {
        var state = NewPlaylistDialogState.CreateForNew();
        state.SetIsSmartPlaylist(true);

        state.SelectPreset(SmartPlaylistPreset.WholeLibrary);
        Assert.False(state.HasParameters);
        Assert.Empty(state.ParameterOptions);
        Assert.Null(state.SelectedParameterValue);
        Assert.Equal("范围", state.ParameterLabel);
        Assert.Equal("整个媒体库", state.Name);

        state.SelectParameter(30);
        Assert.Null(state.SelectedParameterValue);
        Assert.Equal("整个媒体库", state.Name);

        state.SelectPreset(SmartPlaylistPreset.NeverPlayed);
        Assert.False(state.HasParameters);
        Assert.Empty(state.ParameterOptions);
        Assert.Null(state.SelectedParameterValue);
        Assert.Equal("从没播放过的歌", state.Name);
    }

    [Fact]
    public void PlayedPreset_SupportsNullUnlimitedParameter_AndDayRangeOptions()
    {
        var state = NewPlaylistDialogState.CreateForNew();
        state.SetIsSmartPlaylist(true);

        state.SelectPreset(SmartPlaylistPreset.Played);
        Assert.True(state.HasParameters);
        Assert.Equal("时间范围", state.ParameterLabel);
        Assert.Null(state.SelectedParameterValue);
        Assert.Equal("有播放记录的歌", state.Name);
        Assert.Equal(
            ("有播放记录的歌", new SmartPlaylistRule(SmartPlaylistPreset.Played, null)),
            state.BuildResult());

        state.SelectParameter(30);
        Assert.Equal(30, state.SelectedParameterValue);
        Assert.Equal("有播放记录的歌 · 最近 30 天", state.Name);

        state.SelectParameter(null);
        Assert.Null(state.SelectedParameterValue);
        Assert.Equal("有播放记录的歌", state.Name);
    }

    [Fact]
    public void SetUserEnteredName_LocksAutoNameUpdates_WhileIdenticalAutoNameDoesNotLock()
    {
        var state = NewPlaylistDialogState.CreateForNew();

        // 与当前自动生成名称完全一致时，不触发手动改名锁定
        state.SetUserEnteredName("新歌单");
        Assert.False(state.HasUserEditedName);

        state.SetIsSmartPlaylist(true);
        Assert.Equal("最常播放的歌 · 前 100 首", state.Name);

        state.SetUserEnteredName("最常播放的歌 · 前 100 首");
        Assert.False(state.HasUserEditedName);

        // 用户输入自定义名称后锁定，后续切换预设/参数/类型均不再覆盖
        state.SetUserEnteredName("  我的高频歌单  ");
        Assert.True(state.HasUserEditedName);
        Assert.Equal("  我的高频歌单  ", state.Name);

        state.SelectPreset(SmartPlaylistPreset.RecentlyAdded);
        state.SelectParameter(14);
        Assert.Equal("  我的高频歌单  ", state.Name);

        state.SetIsSmartPlaylist(false);
        Assert.Equal("  我的高频歌单  ", state.Name);

        state.SetIsSmartPlaylist(true);
        Assert.Equal("  我的高频歌单  ", state.Name);

        var result = state.BuildResult();
        Assert.Equal("我的高频歌单", result.Name);
        Assert.Equal(new SmartPlaylistRule(SmartPlaylistPreset.RecentlyAdded, 14), result.SmartRule);
    }

    [Fact]
    public void BuildResult_WhenUserClearsNameToEmptyOrWhitespace_FallsBackToAutoName()
    {
        var normalState = NewPlaylistDialogState.CreateForNew();
        normalState.SetUserEnteredName("   ");
        Assert.True(normalState.HasUserEditedName);
        Assert.Equal(("新歌单", (SmartPlaylistRule?)null), normalState.BuildResult());

        var smartState = NewPlaylistDialogState.CreateForNew();
        smartState.SetIsSmartPlaylist(true);
        smartState.SelectPreset(SmartPlaylistPreset.NotPlayedFor);
        smartState.SelectParameter(180);
        smartState.SetUserEnteredName(string.Empty);
        Assert.True(smartState.HasUserEditedName);
        Assert.Equal(
            ("很久没听的歌 · 180 天", new SmartPlaylistRule(SmartPlaylistPreset.NotPlayedFor, 180)),
            smartState.BuildResult());
    }

    [Fact]
    public void CreateForEdit_WithAutoGeneratedOrBlankName_AutoUpdatesOnRuleChange_AndIgnoresModeToggle()
    {
        var state = NewPlaylistDialogState.CreateForEdit(
            "最常播放的歌 · 前 50 首",
            new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 50));

        Assert.True(state.IsEditMode);
        Assert.True(state.IsSmartPlaylist);
        Assert.Equal(SmartPlaylistPreset.MostPlayed, state.SelectedPreset);
        Assert.Equal(50, state.SelectedParameterValue);
        Assert.Equal("最常播放的歌 · 前 50 首", state.Name);
        Assert.False(state.HasUserEditedName);

        // 编辑模式下不允许切回普通歌单
        state.SetIsSmartPlaylist(false);
        Assert.True(state.IsSmartPlaylist);
        Assert.Equal("最常播放的歌 · 前 50 首", state.Name);

        state.SelectParameter(200);
        Assert.Equal("最常播放的歌 · 前 200 首", state.Name);

        state.SelectPreset(SmartPlaylistPreset.NeverPlayed);
        Assert.Equal("从没播放过的歌", state.Name);
        Assert.Equal(
            ("从没播放过的歌", new SmartPlaylistRule(SmartPlaylistPreset.NeverPlayed, null)),
            state.BuildResult());

        var blankNameState = NewPlaylistDialogState.CreateForEdit(
            "   ",
            new SmartPlaylistRule(SmartPlaylistPreset.RecentlyAdded, 999));
        Assert.Equal(SmartPlaylistPreset.RecentlyAdded, blankNameState.SelectedPreset);
        Assert.Equal(30, blankNameState.SelectedParameterValue);
        Assert.Equal("最近添加的歌 · 30 天内", blankNameState.Name);
        Assert.False(blankNameState.HasUserEditedName);
    }

    [Fact]
    public void CreateForEdit_WithCustomName_PreservesCustomNameAcrossRuleChanges()
    {
        var state = NewPlaylistDialogState.CreateForEdit(
            "  通勤精选  ",
            new SmartPlaylistRule(SmartPlaylistPreset.MostPlayed, 100));

        Assert.True(state.IsEditMode);
        Assert.True(state.IsSmartPlaylist);
        Assert.Equal("通勤精选", state.Name);
        Assert.True(state.HasUserEditedName);

        state.SelectPreset(SmartPlaylistPreset.Played);
        state.SelectParameter(90);

        Assert.Equal("通勤精选", state.Name);
        Assert.Equal(
            ("通勤精选", new SmartPlaylistRule(SmartPlaylistPreset.Played, 90)),
            state.BuildResult());
    }

    [Fact]
    public void ComboBoxTemplate_BindsItemTemplateSelectorAndStringFormat_ForNewPlaylistDialogDisplayMemberPath()
    {
        XNamespace presentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

        var repoRoot = FindRepoRoot();
        var dialogDoc = XDocument.Load(Path.Combine(repoRoot, "Views", "Dialogs", "NewPlaylistDialog.xaml"));
        var presetCombo = dialogDoc
            .Descendants(presentationNs + "ComboBox")
            .Single(e => e.Attribute(xamlNs + "Name")?.Value == "PresetComboBox");
        var parameterCombo = dialogDoc
            .Descendants(presentationNs + "ComboBox")
            .Single(e => e.Attribute(xamlNs + "Name")?.Value == "ParameterComboBox");

        Assert.Equal("DisplayName", presetCombo.Attribute("DisplayMemberPath")?.Value);
        Assert.Equal("DisplayText", parameterCombo.Attribute("DisplayMemberPath")?.Value);

        var controlsDoc = XDocument.Load(Path.Combine(repoRoot, "Themes", "Controls.xaml"));
        var comboTemplate = controlsDoc
            .Descendants(presentationNs + "ControlTemplate")
            .Single(e => e.Attribute(xamlNs + "Key")?.Value == "ComboBoxTemplate");
        var selectionPresenter = comboTemplate
            .Descendants(presentationNs + "ContentPresenter")
            .Single(e => e.Attribute("Content")?.Value == "{TemplateBinding SelectionBoxItem}");

        Assert.Equal(
            "{TemplateBinding SelectionBoxItemTemplate}",
            selectionPresenter.Attribute("ContentTemplate")?.Value);
        Assert.Equal(
            "{TemplateBinding ItemTemplateSelector}",
            selectionPresenter.Attribute("ContentTemplateSelector")?.Value);
        Assert.Equal(
            "{TemplateBinding SelectionBoxItemStringFormat}",
            selectionPresenter.Attribute("ContentStringFormat")?.Value);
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
