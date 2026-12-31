using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class PlaylistFilterContractTests
{
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void PlaylistView_Xaml_WiresDisplayTracksFourRowLayoutAndAdaptiveA1A2FilterControls()
    {
        var doc = XDocument.Load(ResolveRepoFile("Views/Controls/PlaylistView.xaml"));

        var queueList = doc.Descendants(PresentationNs + "ListBox")
            .Single(e => (string?)e.Attribute(XamlNs + "Name") == "QueueList");
        Assert.Equal("{Binding DisplayTracks}", (string?)queueList.Attribute("ItemsSource"));

        var toolbarGrid = doc.Descendants(PresentationNs + "Grid")
            .Single(e => (string?)e.Attribute(XamlNs + "Name") == "ToolbarGrid");
        Assert.Equal("0", (string?)toolbarGrid.Attribute("Grid.Row"));
        Assert.Equal("ToolbarGrid_SizeChanged", (string?)toolbarGrid.Attribute("SizeChanged"));

        var slideDownBorder = doc.Descendants(PresentationNs + "Border")
            .SingleOrDefault(e => (string?)e.Attribute(XamlNs + "Name") == "SlideDownFilterBorder");
        Assert.NotNull(slideDownBorder);
        Assert.Equal("1", (string?)slideDownBorder!.Attribute("Grid.Row"));
        Assert.Equal("34", (string?)slideDownBorder.Attribute("Height"));
        Assert.Equal("{StaticResource CornerRadiusControl}", (string?)slideDownBorder.Attribute("CornerRadius"));
        Assert.Equal("{DynamicResource SurfaceInputBackground}", (string?)slideDownBorder.Attribute("Background"));
        Assert.Equal("{DynamicResource AccentPrimary}", (string?)slideDownBorder.Attribute("BorderBrush"));
        Assert.Equal("1", (string?)slideDownBorder.Attribute("BorderThickness"));
        Assert.Equal("Collapsed", (string?)slideDownBorder.Attribute("Visibility"));

        var queueListBorder = doc.Descendants(PresentationNs + "Border")
            .Single(e => (string?)e.Attribute(XamlNs + "Name") == "QueueListBorder");
        Assert.Equal("2", (string?)queueListBorder.Attribute("Grid.Row"));

        var inlineBorder = doc.Descendants(PresentationNs + "Border")
            .SingleOrDefault(e => (string?)e.Attribute(XamlNs + "Name") == "InlineFilterBorder");
        Assert.NotNull(inlineBorder);
        Assert.Equal("210", (string?)inlineBorder!.Attribute("Width"));
        Assert.Equal("28", (string?)inlineBorder.Attribute("Height"));
        Assert.Equal("{StaticResource CornerRadiusControl}", (string?)inlineBorder.Attribute("CornerRadius"));
        Assert.Equal("{DynamicResource SurfaceInputBackground}", (string?)inlineBorder.Attribute("Background"));
        Assert.Equal("{DynamicResource AccentPrimary}", (string?)inlineBorder.Attribute("BorderBrush"));
        Assert.Equal("1", (string?)inlineBorder.Attribute("BorderThickness"));
        Assert.Equal("Collapsed", (string?)inlineBorder.Attribute("Visibility"));

        var inlineClipGeom = inlineBorder
            .Element(PresentationNs + "Border.Clip")
            ?.Element(PresentationNs + "RectangleGeometry");
        Assert.NotNull(inlineClipGeom);
        var inlineClipTransform = inlineClipGeom!
            .Element(PresentationNs + "RectangleGeometry.Transform")
            ?.Element(PresentationNs + "TranslateTransform");
        Assert.NotNull(inlineClipTransform);
        Assert.Equal("InlineFilterClipTransform", (string?)inlineClipTransform!.Attribute(XamlNs + "Name"));

        var inlineTranslate = inlineBorder
            .Element(PresentationNs + "Border.RenderTransform")
            ?.Element(PresentationNs + "TranslateTransform");
        Assert.NotNull(inlineTranslate);
        Assert.Equal("InlineFilterTranslateTransform", (string?)inlineTranslate!.Attribute(XamlNs + "Name"));
        Assert.DoesNotContain(inlineBorder.Descendants(PresentationNs + "ScaleTransform"), _ => true);

        var toggleBtn = doc.Descendants(PresentationNs + "Button")
            .SingleOrDefault(e => (string?)e.Attribute(XamlNs + "Name") == "ToggleFilterButton");
        Assert.NotNull(toggleBtn);
        Assert.Equal("28", (string?)toggleBtn!.Attribute("Width"));
        Assert.Equal("28", (string?)toggleBtn.Attribute("Height"));
        Assert.Equal("{StaticResource GlassSecondaryButtonStyle}", (string?)toggleBtn.Attribute("Style"));
        Assert.Equal("在歌单中搜索过滤 (Ctrl+F)", (string?)toggleBtn.Attribute("ToolTip"));
        Assert.Equal("在歌单中搜索过滤", (string?)toggleBtn.Attribute("AutomationProperties.Name"));

        // Verify filter TextBoxes bind TwoWay PropertyChanged to FilterQuery
        foreach (var boxName in new[] { "InlineFilterTextBox", "SlideDownFilterTextBox" })
        {
            var box = doc.Descendants(PresentationNs + "TextBox")
                .SingleOrDefault(e => (string?)e.Attribute(XamlNs + "Name") == boxName);
            Assert.NotNull(box);
            Assert.Equal("{Binding FilterQuery, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}", (string?)box!.Attribute("Text"));
        }

        // Verify ReplayGainScanBanner shifted to Grid.Row=3
        var banner = doc.Descendants()
            .Single(e => e.Name.LocalName == "ReplayGainScanBanner");
        Assert.Equal("3", (string?)banner.Attribute("Grid.Row"));

        // Verify no CornerRadiusPill on rectangular filter borders or clear buttons
        var rawXaml = File.ReadAllText(ResolveRepoFile("Views/Controls/PlaylistView.xaml"));
        Assert.DoesNotContain("CornerRadiusPill", rawXaml, StringComparison.Ordinal);

        // Verify filter empty-state overlay inside QueueListBorder
        var emptyText = queueListBorder.Descendants(PresentationNs + "TextBlock")
            .SingleOrDefault(tb => (string?)tb.Attribute("Text") == "{Binding FilterEmptyStateText}");
        Assert.NotNull(emptyText);
        var clearEmptyBtn = queueListBorder.Descendants(PresentationNs + "Button")
            .SingleOrDefault(b => (string?)b.Attribute("Content") == "清空过滤");
        Assert.NotNull(clearEmptyBtn);
        var emptyOverlay = emptyText!.Parent;
        Assert.NotNull(emptyOverlay);
        Assert.Equal("{Binding ShowFilterEmptyState, Converter={StaticResource BoolToVisibility}}", (string?)emptyOverlay!.Attribute("Visibility"));
    }

    [Fact]
    public void PlaylistView_FilterAndLocate_UsesOscillationFreeThresholdFocusMigrationAndAnimator()
    {
        var code = ReadRepoText("Views/Controls/PlaylistView.FilterAndLocate.cs");

        Assert.Contains("public void FocusFilter()", code, StringComparison.Ordinal);
        Assert.Contains("public void ClearOrCloseFilterFromShortcut()", code, StringComparison.Ordinal);
        Assert.Contains("public void ScrollAndFlashQueueTrack(int queueIndex)", code, StringComparison.Ordinal);
        Assert.Contains("PlaylistFilterMatcher.ShouldUseInlineFilter(", code, StringComparison.Ordinal);
        Assert.Contains("ToolbarGrid.ActualWidth", code, StringComparison.Ordinal);
        Assert.DoesNotContain("ToolbarActionsPanel.ActualWidth", code, StringComparison.Ordinal);
        Assert.DoesNotContain("ToolbarRightPanel.ActualWidth", code, StringComparison.Ordinal);
        Assert.Contains("CaretIndex", code, StringComparison.Ordinal);
        Assert.Contains("SelectionLength", code, StringComparison.Ordinal);
        Assert.Contains("DispatcherPriority.Loaded", code, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.CreateAnimation(", code, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.DecelerateEase", code, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.AccelerateEase", code, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.FilterExpandDuration", code, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.FilterCollapseDuration", code, StringComparison.Ordinal);
        Assert.DoesNotContain("FrameworkElement.WidthProperty", code, StringComparison.Ordinal);
        Assert.Contains("LocateHighlightAnimator.ScrollAndPulseListBoxIndex(QueueList, displayIndex);", code, StringComparison.Ordinal);
        Assert.DoesNotContain("LocateHighlightAnimator.ScrollAndPulseListBoxItem(", code, StringComparison.Ordinal);
        Assert.Contains("_vm.ClearAndCollapseFilter()", code, StringComparison.Ordinal);
    }

    [Fact]
    public void LocateHighlightAnimator_ScrollAndPulseListBoxIndex_SelectsScrollsAndResolvesByIndex()
    {
        var animatorCode = ReadRepoText("Views/Controls/LocateHighlightAnimator.cs");
        var methodIdx = animatorCode.IndexOf("public static void ScrollAndPulseListBoxIndex(ListBox listBox, int itemIndex)", StringComparison.Ordinal);
        Assert.True(methodIdx >= 0, "ScrollAndPulseListBoxIndex must exist on LocateHighlightAnimator.");
        var methodBody = ExtractBalancedBlock(animatorCode, animatorCode.IndexOf('{', methodIdx));

        Assert.Contains("if (itemIndex < 0 || itemIndex >= listBox.Items.Count)", methodBody, StringComparison.Ordinal);
        Assert.Contains("listBox.UnselectAll();", methodBody, StringComparison.Ordinal);
        Assert.Contains("listBox.SelectedIndex = itemIndex;", methodBody, StringComparison.Ordinal);
        Assert.Contains("VisualTreeHelpers.FindVisualChild<VirtualizingStackPanel>(listBox)", methodBody, StringComparison.Ordinal);
        Assert.Contains("BringIndexIntoViewPublic(itemIndex)", methodBody, StringComparison.Ordinal);
        Assert.Contains("ContainerFromIndex(itemIndex) as ListBoxItem", methodBody, StringComparison.Ordinal);
        Assert.Contains("listBox.UpdateLayout();", methodBody, StringComparison.Ordinal);
        Assert.Contains("container.BringIntoView();", methodBody, StringComparison.Ordinal);
        Assert.Contains("PulseBorder(border);", methodBody, StringComparison.Ordinal);
        Assert.DoesNotContain("SelectedItem =", methodBody, StringComparison.Ordinal);
        Assert.DoesNotContain("ContainerFromItem(", methodBody, StringComparison.Ordinal);
    }

    [Fact]
    public void PlaylistView_FilterTextBoxPreviewKeyDown_IgnoresRepeatedEscapeKey()
    {
        var code = ReadRepoText("Views/Controls/PlaylistView.FilterAndLocate.cs");
        var handlerIdx = code.IndexOf("private void FilterTextBox_PreviewKeyDown(", StringComparison.Ordinal);
        Assert.True(handlerIdx >= 0, "FilterTextBox_PreviewKeyDown must exist.");
        var handlerBody = ExtractBalancedBlock(code, code.IndexOf('{', handlerIdx));

        var keyCheckIdx = handlerBody.IndexOf("if (e.Key != Key.Escape)", StringComparison.Ordinal);
        var repeatCheckIdx = handlerBody.IndexOf("if (e.IsRepeat)", StringComparison.Ordinal);
        var clearCallIdx = handlerBody.IndexOf("ClearOrCloseFilterFromShortcut();", StringComparison.Ordinal);

        Assert.True(keyCheckIdx >= 0 && repeatCheckIdx > keyCheckIdx && clearCallIdx > repeatCheckIdx,
            "FilterTextBox_PreviewKeyDown must guard e.IsRepeat after Escape check and before ClearOrCloseFilterFromShortcut().");
        var repeatBlock = ExtractBalancedBlock(handlerBody, handlerBody.IndexOf('{', repeatCheckIdx));
        Assert.Contains("e.Handled = true;", repeatBlock, StringComparison.Ordinal);
        Assert.Contains("return;", repeatBlock, StringComparison.Ordinal);
    }

    [Fact]
    public void PlaylistView_FilterAndLocate_PreservesInFlightAnimationOnSteadyStateRefreshes()
    {
        var code = ReadRepoText("Views/Controls/PlaylistView.FilterAndLocate.cs");

        var focusIdx = code.IndexOf("public void FocusFilter()", StringComparison.Ordinal);
        var focusBody = ExtractBalancedBlock(code, code.IndexOf('{', focusIdx));
        Assert.Contains("if (!_lastExpandedVisualState)", focusBody, StringComparison.Ordinal);

        var inlineIdx = code.IndexOf("private void ApplyInlineFilterState(", StringComparison.Ordinal);
        var inlineBody = ExtractBalancedBlock(code, code.IndexOf('{', inlineIdx));
        Assert.Contains("if (!animate && visible == _inlineFilterVisible)", inlineBody, StringComparison.Ordinal);
        Assert.True(
            inlineBody.IndexOf("if (!animate && visible == _inlineFilterVisible)", StringComparison.Ordinal)
            < inlineBody.IndexOf("BeginAnimation(", StringComparison.Ordinal),
            "ApplyInlineFilterState must short-circuit before calling BeginAnimation(..., null).");
        Assert.Contains("_inlineFilterVisible = visible;", inlineBody, StringComparison.Ordinal);

        var slideIdx = code.IndexOf("private void ApplySlideDownFilterState(", StringComparison.Ordinal);
        var slideBody = ExtractBalancedBlock(code, code.IndexOf('{', slideIdx));
        Assert.Contains("if (!animate && visible == _slideDownFilterVisible)", slideBody, StringComparison.Ordinal);
        Assert.True(
            slideBody.IndexOf("if (!animate && visible == _slideDownFilterVisible)", StringComparison.Ordinal)
            < slideBody.IndexOf("BeginAnimation(", StringComparison.Ordinal),
            "ApplySlideDownFilterState must short-circuit before calling BeginAnimation(..., null).");
        Assert.Contains("_slideDownFilterVisible = visible;", slideBody, StringComparison.Ordinal);
    }

    [Fact]
    public void PlaylistView_CodeBehind_MapsDisplayIndicesSafelyAndAvoidsQueueIndexOf()
    {
        var code = ReadRepoText("Views/Controls/PlaylistView.xaml.cs");

        Assert.Contains("_vm?.DisplayTracks.Count ?? 0", code, StringComparison.Ordinal);
        Assert.Contains("i => _vm!.DisplayTracks[i]", code, StringComparison.Ordinal);
        Assert.Contains("var tracks = _vm.DisplayTracks;", code, StringComparison.Ordinal);
        Assert.Contains("MapQueueIndexToDisplayIndex(_vm.CurrentIndex)", code, StringComparison.Ordinal);
        Assert.Contains("MapDisplayIndexToQueueIndex(", code, StringComparison.Ordinal);
        Assert.Contains("ItemContainerGenerator.IndexFromContainer(item)", code, StringComparison.Ordinal);
        Assert.DoesNotContain("_vm.Queue.IndexOf(", code, StringComparison.Ordinal);
    }

    [Fact]
    public void PlaylistView_ContextMenu_UsesTwoPassReferenceCountedBudgetOverDisplayTracks()
    {
        var code = ReadRepoText("Views/Controls/PlaylistView.ContextMenu.cs");

        Assert.Contains("Dictionary<object, int>(ReferenceEqualityComparer.Instance)", code, StringComparison.Ordinal);
        Assert.Contains("remainingBudget", code, StringComparison.Ordinal);
        Assert.Contains("_vm.DisplayTracks[", code, StringComparison.Ordinal);
        Assert.DoesNotContain("_vm.Queue[", code, StringComparison.Ordinal);
    }

    [Fact]
    public void PlaylistView_DragDrop_SuppressesInternalReorderWhenFilteredButAllowsFileDrop()
    {
        var code = ReadRepoText("Views/Controls/PlaylistView.DragDrop.cs");

        var moveIdx = code.IndexOf("private void QueueList_PreviewMouseMove(", StringComparison.Ordinal);
        var moveBody = ExtractBalancedBlock(code, code.IndexOf('{', moveIdx));
        Assert.Contains("_vm.IsFilterActive", moveBody, StringComparison.Ordinal);

        var dragOverIdx = code.IndexOf("private void QueueList_DragOver(", StringComparison.Ordinal);
        var dragOverBody = ExtractBalancedBlock(code, code.IndexOf('{', dragOverIdx));
        Assert.Contains("_vm.IsFilterActive", dragOverBody, StringComparison.Ordinal);
        Assert.Contains("DataFormats.FileDrop", dragOverBody, StringComparison.Ordinal);

        var dropIdx = code.IndexOf("private void QueueList_Drop(", StringComparison.Ordinal);
        var dropBody = ExtractBalancedBlock(code, code.IndexOf('{', dropIdx));
        Assert.Contains("_vm.IsFilterActive", dropBody, StringComparison.Ordinal);
        Assert.Contains("DataFormats.FileDrop", dropBody, StringComparison.Ordinal);
    }

    [Fact]
    public void ModifiedFiles_RespectLineCountCeilings()
    {
        var vmLines = File.ReadAllLines(ResolveRepoFile("D-player.Core/ViewModels/PlaylistViewModel.cs")).Length;
        var viewLines = File.ReadAllLines(ResolveRepoFile("Views/Controls/PlaylistView.xaml.cs")).Length;

        Assert.True(vmLines <= 595, $"PlaylistViewModel.cs exceeded 595 LOC ({vmLines}).");
        Assert.True(viewLines <= 520, $"PlaylistView.xaml.cs exceeded 520 LOC ({viewLines}).");
    }

    private static string ExtractBalancedBlock(string source, int openBraceIndex)
    {
        int depth = 0;
        for (int i = openBraceIndex; i < source.Length; i++)
        {
            if (source[i] == '{')
                depth++;
            else if (source[i] == '}')
            {
                depth--;
                if (depth == 0)
                    return source[openBraceIndex..(i + 1)];
            }
        }

        throw new InvalidOperationException("Unbalanced braces.");
    }

    private static string ReadRepoText(string relativePath)
        => File.ReadAllText(ResolveRepoFile(relativePath));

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
