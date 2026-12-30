using System.IO;
using System.Xml.Linq;
using DPlayer.Configuration;
using DPlayer.Extensions;
using DPlayer.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class TrackInspectorPlaylistAndSidebarContractTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public async Task AddDPlayerCore_RegistersTrackInspectorServiceAsSingleton()
    {
        var root = Path.Combine(Path.GetTempPath(), $"dplayer-ti-di-{Guid.NewGuid():N}");
        try
        {
            var services = new ServiceCollection();
            services.AddDPlayerCore(
                new ConfigurationBuilder().Build(),
                new DPlayerDataPaths { Root = root, FolderName = "D-player-test" });

            await using var provider = services.BuildServiceProvider();

            var inspector = provider.GetRequiredService<ITrackInspectorService>();
            Assert.IsType<TrackInspectorService>(inspector);
            Assert.Same(inspector, provider.GetRequiredService<ITrackInspectorService>());
        }
        finally
        {
            try
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // Ignore transient cleanup failure in temp directory
            }
        }
    }

    [Fact]
    public void PlaylistView_RowContextMenuAndCodeBehind_ExposeExplorerRevealTrackPropertiesAndOrderedSelection()
    {
        var doc = LoadXmlDocument("Views/Controls/PlaylistView.xaml");

        var contextMenu = doc.Descendants(PresentationNs + "ContextMenu")
            .SingleOrDefault(m => m.Attribute("Style")?.Value == "{StaticResource DarkContextMenuStyle}");
        Assert.NotNull(contextMenu);

        var children = contextMenu.Elements().ToList();
        Assert.Equal(7, children.Count);

        AssertMenuItem(children[0], expectedHeader: "下一首播放", expectedClick: "EnqueueNextMenuItem_Click");
        AssertMenuItem(children[1], expectedHeader: "加入队列末尾", expectedClick: "EnqueueLastMenuItem_Click");
        AssertSeparator(children[2]);
        AssertMenuItem(children[3], expectedHeader: "扫描响度", expectedClick: "ScanReplayGainMenuItem_Click");
        AssertSeparator(children[4]);
        AssertMenuItem(children[5], expectedHeader: "在资源管理器中显示", expectedClick: "RevealInExplorerMenuItem_Click");
        AssertMenuItem(
            children[6],
            expectedHeader: "曲目属性…",
            expectedClick: "TrackPropertiesMenuItem_Click",
            expectedGesture: "Alt+Enter");

        var code = ReadRepoText("Views/Controls/PlaylistView.ContextMenu.cs");
        Assert.Contains("internal IReadOnlyList<MediaTrack> GetSelectedTracksInOrder()", code, StringComparison.Ordinal);
        Assert.Contains("RevealInExplorerMenuItem_Click", code, StringComparison.Ordinal);
        Assert.Contains("(sender as MenuItem)?.DataContext as MediaTrack", code, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesDialogLauncher.RevealTracks(Window.GetWindow(this), tracks, anchorTrack)", code, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesMenuItem_Click", code, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesDialogLauncher.ShowForTracks(Window.GetWindow(this), tracks)", code, StringComparison.Ordinal);
    }

    [Fact]
    public void PlaylistsSidebarView_ContextMenuAndCodeBehind_GateRevealFolderToSingleFolderBoundPlaylist()
    {
        var doc = LoadXmlDocument("Views/Controls/PlaylistsSidebarView.xaml");

        var contextMenu = doc.Descendants(PresentationNs + "ContextMenu")
            .SingleOrDefault(m => m.Attribute("Opened")?.Value == "PlaylistContextMenu_Opened");
        Assert.NotNull(contextMenu);
        Assert.Equal("{StaticResource DarkContextMenuStyle}", contextMenu.Attribute("Style")?.Value);

        var menuItems = contextMenu.Elements(PresentationNs + "MenuItem").ToList();
        var revealItem = menuItems.SingleOrDefault(m => m.Attribute("Tag")?.Value == "RevealFolder");
        Assert.NotNull(revealItem);
        Assert.Equal("在资源管理器中显示", revealItem.Attribute("Header")?.Value);
        Assert.Equal("RevealPlaylistFolder_Click", revealItem.Attribute("Click")?.Value);

        var children = contextMenu.Elements().ToList();
        var revealIndex = children.IndexOf(revealItem);
        var separatorIndex = children.FindIndex(e => e.Name == PresentationNs + "Separator");
        var deleteIndex = children.FindIndex(e => e.Attribute("Tag")?.Value == "Delete");
        Assert.True(revealIndex >= 0 && separatorIndex > revealIndex && deleteIndex > separatorIndex,
            "Expected RevealFolder MenuItem to appear above the Delete separator.");

        var code = ReadRepoText("Views/Controls/PlaylistsSidebarView.xaml.cs");

        var openedIdx = code.IndexOf("private void PlaylistContextMenu_Opened(", StringComparison.Ordinal);
        Assert.True(openedIdx >= 0, "Expected PlaylistContextMenu_Opened in PlaylistsSidebarView.xaml.cs.");
        var openedBody = ExtractBalancedBlock(code, code.IndexOf('{', openedIdx));
        Assert.Contains("case \"RevealFolder\":", openedBody, StringComparison.Ordinal);
        Assert.Contains("count == 1 && selected[0].HasSourceFolder", openedBody, StringComparison.Ordinal);
        Assert.Contains("Visibility.Visible", openedBody, StringComparison.Ordinal);
        Assert.Contains("Visibility.Collapsed", openedBody, StringComparison.Ordinal);

        var clickIdx = code.IndexOf("private void RevealPlaylistFolder_Click(", StringComparison.Ordinal);
        Assert.True(clickIdx >= 0, "Expected RevealPlaylistFolder_Click in PlaylistsSidebarView.xaml.cs.");
        var clickBody = ExtractBalancedBlock(code, code.IndexOf('{', clickIdx));
        Assert.Contains("HasSourceFolder", clickBody, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesDialogLauncher.RevealFolder(Window.GetWindow(this), playlist.SourceFolder)", clickBody, StringComparison.Ordinal);
    }

    [Fact]
    public void TrackInfoView_AttachesSharedDarkContextMenuToExpandedAndCollapsedHeadersWithoutBreakingHitTargets()
    {
        var doc = LoadXmlDocument("Views/Controls/TrackInfoView.xaml");

        var resourcesElement = doc.Root?.Element(PresentationNs + "UserControl.Resources");
        Assert.NotNull(resourcesElement);

        var sharedMenu = resourcesElement.Elements(PresentationNs + "ContextMenu").SingleOrDefault();
        Assert.NotNull(sharedMenu);

        var menuKey = sharedMenu.Attribute(XamlNs + "Key")?.Value;
        Assert.False(string.IsNullOrWhiteSpace(menuKey));
        Assert.Equal("{StaticResource DarkContextMenuStyle}", sharedMenu.Attribute("Style")?.Value);

        var children = sharedMenu.Elements().ToList();
        Assert.Equal(4, children.Count);
        AssertMenuItem(
            children[0],
            expectedHeader: "定位当前播放曲目",
            expectedClick: "LocateCurrentTrack_Click",
            expectedGesture: "Ctrl+J");
        AssertSeparator(children[1]);
        var locateClick = children[0].Attribute("Click")?.Value;
        var revealClick = children[2].Attribute("Click")?.Value;
        var propertiesClick = children[3].Attribute("Click")?.Value;
        Assert.Equal("在资源管理器中显示", children[2].Attribute("Header")?.Value);
        Assert.False(string.IsNullOrWhiteSpace(revealClick));
        Assert.Equal("曲目属性…", children[3].Attribute("Header")?.Value);
        Assert.Equal("Alt+Enter", children[3].Attribute("InputGestureText")?.Value);
        Assert.False(string.IsNullOrWhiteSpace(propertiesClick));

        var expectedMenuBinding = $"{{StaticResource {menuKey}}}";

        var expandedScroll = doc.Descendants(PresentationNs + "ScrollViewer")
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "ExpandedHeaderScroll");
        Assert.NotNull(expandedScroll);
        var expandedHeaderPanel = expandedScroll.Elements(PresentationNs + "StackPanel").SingleOrDefault();
        Assert.NotNull(expandedHeaderPanel);
        Assert.Equal("Transparent", expandedHeaderPanel.Attribute("Background")?.Value);
        Assert.Equal(expectedMenuBinding, expandedHeaderPanel.Attribute("ContextMenu")?.Value);
        var expandedOpeningHandler = expandedHeaderPanel.Attribute("ContextMenuOpening")?.Value;
        Assert.False(string.IsNullOrWhiteSpace(expandedOpeningHandler));

        var collapsedHeaderGrid = doc.Descendants(PresentationNs + "Grid")
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "CollapsedHeaderGrid");
        Assert.NotNull(collapsedHeaderGrid);
        Assert.Equal("Transparent", collapsedHeaderGrid.Attribute("Background")?.Value);
        Assert.Equal(expectedMenuBinding, collapsedHeaderGrid.Attribute("ContextMenu")?.Value);
        Assert.Equal(expandedOpeningHandler, collapsedHeaderGrid.Attribute("ContextMenuOpening")?.Value);

        // Ensure left-click Now Playing and Collapse/Expand cover buttons remain untouched
        var expandedCoverContainer = expandedHeaderPanel.Descendants(PresentationNs + "Grid")
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "ExpandedCoverContainer");
        Assert.NotNull(expandedCoverContainer);
        var coverChildren = expandedCoverContainer.Elements().ToList();
        var hitIdx = coverChildren.FindIndex(e => e.Attribute(XamlNs + "Name")?.Value == "ExpandedCoverHitTarget");
        var collapseIdx = coverChildren.FindIndex(e => e.Attribute(XamlNs + "Name")?.Value == "CollapseCoverButton");
        Assert.True(hitIdx >= 0 && collapseIdx > hitIdx);
        Assert.Equal("CoverHitTarget_Click", coverChildren[hitIdx].Attribute("Click")?.Value);

        var collapsedHitTarget = collapsedHeaderGrid.Descendants(PresentationNs + "Button")
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "CollapsedCoverHitTarget");
        Assert.NotNull(collapsedHitTarget);
        Assert.Equal("CoverHitTarget_Click", collapsedHitTarget.Attribute("Click")?.Value);

        var expandCoverBtn = collapsedHeaderGrid.Descendants(PresentationNs + "Button")
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "ExpandCoverButton");
        Assert.NotNull(expandCoverBtn);

        var code = ReadRepoText("Views/Controls/TrackInfoView.xaml.cs");
        Assert.Contains(expandedOpeningHandler!, code, StringComparison.Ordinal);
        Assert.Contains("_vm?.CurrentTrack is null", code, StringComparison.Ordinal);
        Assert.Contains("e.Handled = true;", code, StringComparison.Ordinal);
        Assert.Contains(locateClick!, code, StringComparison.Ordinal);
        Assert.Contains("(Window.GetWindow(this)?.DataContext as MainViewModel)?.LocateCurrentTrack();", code, StringComparison.Ordinal);
        Assert.Contains(revealClick!, code, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesDialogLauncher.RevealTracks(", code, StringComparison.Ordinal);
        Assert.Contains(propertiesClick!, code, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesDialogLauncher.ShowForSingleTrack(", code, StringComparison.Ordinal);
    }

    [Fact]
    public void ModifiedFiles_StayWithinLineCountBudget()
    {
        var budgets = new (string RelativePath, int MaxLines)[]
        {
            ("D-player.Core/Extensions/ServiceCollectionExtensions.cs", 560),
            ("Views/Controls/PlaylistView.ContextMenu.cs", 560),
            ("Views/Controls/PlaylistsSidebarView.xaml.cs", 550),
            ("Views/Controls/TrackInfoView.xaml.cs", 560),
        };

        foreach (var (relativePath, maxLines) in budgets)
        {
            var fullPath = ResolveRepoFile(relativePath);
            var lineCount = File.ReadAllLines(fullPath).Length;
            Assert.True(
                lineCount <= maxLines,
                $"{relativePath} exceeded line budget ({lineCount} > {maxLines}).");
        }
    }

    private static void AssertMenuItem(
        XElement element,
        string expectedHeader,
        string expectedClick,
        string? expectedGesture = null)
    {
        Assert.Equal(PresentationNs + "MenuItem", element.Name);
        Assert.Equal(expectedHeader, element.Attribute("Header")?.Value);
        Assert.Equal(expectedClick, element.Attribute("Click")?.Value);
        if (expectedGesture is not null)
            Assert.Equal(expectedGesture, element.Attribute("InputGestureText")?.Value);
    }

    private static void AssertSeparator(XElement element)
    {
        Assert.Equal(PresentationNs + "Separator", element.Name);
        Assert.Equal("{StaticResource DarkMenuSeparatorStyle}", element.Attribute("Style")?.Value);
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

    private static XDocument LoadXmlDocument(string relativePath)
        => XDocument.Load(ResolveRepoFile(relativePath));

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
