using System.Xml.Linq;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class NowPlayingEntrypointsXamlTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void PlayerBar_DefinesLeftAlignedNowPlayingButtonOutsideRightToolsPanel()
    {
        var doc = LoadViewDocument("Views/Controls/PlayerBar.xaml");

        var button = doc.Descendants(PresentationNs + "Button")
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "NowPlayingButton");

        Assert.NotNull(button);
        Assert.Equal("Left", button.Attribute("HorizontalAlignment")?.Value);
        Assert.Equal("Center", button.Attribute("VerticalAlignment")?.Value);
        Assert.Equal("32", button.Attribute("Width")?.Value);
        Assert.Equal("32", button.Attribute("Height")?.Value);
        Assert.Equal("沉浸播放页 (Ctrl+I)", button.Attribute("ToolTip")?.Value);
        Assert.Equal("沉浸播放页", button.Attribute("AutomationProperties.Name")?.Value);

        // Must sit directly inside the Row 1 transport Grid (sibling of TransportDockBorder),
        // never inside the right-hand tools StackPanel (MuteButton .. SettingsButton).
        var parentGrid = button.Parent;
        Assert.NotNull(parentGrid);
        Assert.Equal("Grid", parentGrid.Name.LocalName);
        Assert.Equal("1", parentGrid.Attribute("Grid.Row")?.Value);
        Assert.Contains(
            parentGrid.Elements(PresentationNs + "Border"),
            e => e.Attribute(XamlNs + "Name")?.Value == "TransportDockBorder");

        Assert.DoesNotContain(
            button.Ancestors(PresentationNs + "StackPanel"),
            sp => sp.Attribute("HorizontalAlignment")?.Value == "Right");

        var iconPath = button.Descendants(PresentationNs + "Path").SingleOrDefault();
        Assert.NotNull(iconPath);
        Assert.Contains("Icon.NowPlaying", iconPath.Attribute("Data")?.Value ?? string.Empty);

        var settersAndTriggers = iconPath.Descendants().ToList();
        Assert.Contains(
            settersAndTriggers,
            e => e.Name.LocalName == "Setter"
                 && e.Attribute("Property")?.Value == "Stroke"
                 && e.Attribute("Value")?.Value == "{DynamicResource ForegroundSecondary}");

        var activeTrigger = settersAndTriggers.SingleOrDefault(
            e => e.Name.LocalName == "DataTrigger"
                 && (e.Attribute("Binding")?.Value?.Contains("DataContext.IsNowPlayingOpen") ?? false)
                 && (e.Attribute("Binding")?.Value?.Contains("AncestorType=Window") ?? false)
                 && e.Attribute("Value")?.Value == "True");
        Assert.NotNull(activeTrigger);
        Assert.Contains(
            activeTrigger.Elements(PresentationNs + "Setter"),
            e => e.Attribute("Property")?.Value == "Stroke"
                 && e.Attribute("Value")?.Value == "{DynamicResource AccentPrimary}");
    }

    [Fact]
    public void TrackInfoView_DefinesManualNowPlayingHitTargetsAndBottomSpectrumView()
    {
        var doc = LoadViewDocument("Views/Controls/TrackInfoView.xaml");

        var expandedContainer = doc.Descendants(PresentationNs + "Grid")
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "ExpandedCoverContainer");
        Assert.NotNull(expandedContainer);

        var expandedChildren = expandedContainer.Elements().ToList();
        var hitTargetIndex = expandedChildren.FindIndex(
            e => e.Attribute(XamlNs + "Name")?.Value == "ExpandedCoverHitTarget");
        var collapseButtonIndex = expandedChildren.FindIndex(
            e => e.Attribute(XamlNs + "Name")?.Value == "CollapseCoverButton");

        Assert.True(hitTargetIndex >= 0, "ExpandedCoverContainer must define ExpandedCoverHitTarget.");
        Assert.True(collapseButtonIndex >= 0, "ExpandedCoverContainer must define CollapseCoverButton.");
        Assert.True(hitTargetIndex < collapseButtonIndex,
            "ExpandedCoverHitTarget must appear before CollapseCoverButton in XAML so CollapseCoverButton stays on top in Z-order.");

        var expandedHitTarget = expandedChildren[hitTargetIndex];
        Assert.Equal("Hand", expandedHitTarget.Attribute("Cursor")?.Value);
        Assert.Equal("打开沉浸播放页 (Ctrl+I)", expandedHitTarget.Attribute("ToolTip")?.Value);
        Assert.Contains(
            expandedHitTarget.Descendants(PresentationNs + "Path"),
            p => (p.Attribute("Data")?.Value ?? string.Empty).Contains("Icon.NowPlaying"));

        var collapsedHeader = doc.Descendants(PresentationNs + "Grid")
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "CollapsedHeaderGrid");
        Assert.NotNull(collapsedHeader);

        var collapsedHitTarget = collapsedHeader.Descendants()
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "CollapsedCoverHitTarget");
        Assert.NotNull(collapsedHitTarget);
        Assert.Equal("Hand", collapsedHitTarget.Attribute("Cursor")?.Value);
        Assert.Equal("打开沉浸播放页 (Ctrl+I)", collapsedHitTarget.Attribute("ToolTip")?.Value);

        var spectrumView = doc.Descendants()
            .SingleOrDefault(e => e.Name.LocalName == "SpectrumView");
        Assert.NotNull(spectrumView);
        Assert.Equal("BottomSpectrumView", spectrumView.Attribute(XamlNs + "Name")?.Value);
    }

    private static XDocument LoadViewDocument(string relativePath)
    {
        var repoRoot = FindRepoRoot();
        var fullPath = Path.Combine(repoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(fullPath), $"Expected view file does not exist: {relativePath}");
        return XDocument.Load(fullPath);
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
