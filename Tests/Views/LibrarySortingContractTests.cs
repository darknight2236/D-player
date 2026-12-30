using System.Xml.Linq;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class LibrarySortingContractTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void LibraryView_ExposesC1SortControls_CheckableMenuAndSelectedArtistAlbumsBinding()
    {
        var doc = LoadViewDocument("Views/Controls/LibraryView.xaml");
        var raw = File.ReadAllText(ResolveRepoFile("Views/Controls/LibraryView.xaml"));

        // Local checkable menu style using DynamicResource brushes for live Dark/Light switching
        var menuItemStyle = doc.Descendants(PresentationNs + "Style")
            .SingleOrDefault(s => s.Attribute(XamlNs + "Key")?.Value == "SortMenuItemStyle");
        Assert.NotNull(menuItemStyle);
        var menuItemXml = menuItemStyle.ToString();
        Assert.Contains("checkMark", menuItemXml, StringComparison.Ordinal);
        Assert.Contains("IsChecked", menuItemXml, StringComparison.Ordinal);
        Assert.Contains("{DynamicResource AccentPrimary}", menuItemXml, StringComparison.Ordinal);
        Assert.Contains("{DynamicResource HoverFillBrush}", menuItemXml, StringComparison.Ordinal);

        var contextMenuStyle = doc.Descendants(PresentationNs + "Style")
            .SingleOrDefault(s => s.Attribute(XamlNs + "Key")?.Value == "SortContextMenuStyle");
        Assert.NotNull(contextMenuStyle);
        var contextMenuXml = contextMenuStyle.ToString();
        Assert.Contains("Style.Resources", contextMenuXml, StringComparison.Ordinal);
        Assert.DoesNotContain("ItemContainerStyle", contextMenuXml, StringComparison.Ordinal);
        Assert.Contains("{DynamicResource SurfacePopupBackground}", contextMenuXml, StringComparison.Ordinal);

        // TopBar C1 sort controls
        var topFieldBtn = FindButton(doc, "TopBarSortFieldButton");
        var topDirBtn = FindButton(doc, "TopBarSortDirectionButton");
        Assert.NotNull(topFieldBtn);
        Assert.NotNull(topDirBtn);

        Assert.Equal("{StaticResource GlassSecondaryButtonStyle}", topFieldBtn.Attribute("Style")?.Value);
        Assert.Equal("{StaticResource GlassSecondaryButtonStyle}", topDirBtn.Attribute("Style")?.Value);
        Assert.Equal("28", topFieldBtn.Attribute("Height")?.Value);
        Assert.Equal("28", topDirBtn.Attribute("Width")?.Value);
        Assert.Equal("28", topDirBtn.Attribute("Height")?.Value);

        var topFieldXml = topFieldBtn.ToString();
        Assert.Contains("Icon.Sort", topFieldXml, StringComparison.Ordinal);
        Assert.Contains("ActiveTopBarSortDisplayText", topFieldXml, StringComparison.Ordinal);
        Assert.Contains("Icon.ChevronDown", topFieldXml, StringComparison.Ordinal);

        var topDirXml = topDirBtn.ToString();
        Assert.Contains("ActiveTopBarSortAscending", topDirXml, StringComparison.Ordinal);
        Assert.Contains("ActiveTopBarSortDirectionToolTip", topDirXml, StringComparison.Ordinal);
        Assert.Contains("Icon.ArrowUp", topDirXml, StringComparison.Ordinal);
        Assert.Contains("Icon.ArrowDown", topDirXml, StringComparison.Ordinal);

        // Sort pair visibility bound to ShowTopBarSortControls and grouped with Refresh button
        var topSortContainer = topFieldBtn.Parent;
        Assert.NotNull(topSortContainer);
        Assert.Contains("ShowTopBarSortControls", topSortContainer.Attribute("Visibility")?.Value ?? string.Empty, StringComparison.Ordinal);
        Assert.NotNull(topSortContainer.Parent?.Descendants(PresentationNs + "Button")
            .SingleOrDefault(b => b.Attribute("Click")?.Value == "Refresh_Click"));

        // Artist Detail C1 sort controls
        var detailFieldBtn = FindButton(doc, "ArtistDetailSortFieldButton");
        var detailDirBtn = FindButton(doc, "ArtistDetailSortDirectionButton");
        Assert.NotNull(detailFieldBtn);
        Assert.NotNull(detailDirBtn);

        Assert.Equal("{StaticResource GlassSecondaryButtonStyle}", detailFieldBtn.Attribute("Style")?.Value);
        Assert.Equal("{StaticResource GlassSecondaryButtonStyle}", detailDirBtn.Attribute("Style")?.Value);
        Assert.Equal("28", detailFieldBtn.Attribute("Height")?.Value);
        Assert.Equal("28", detailDirBtn.Attribute("Width")?.Value);
        Assert.Equal("28", detailDirBtn.Attribute("Height")?.Value);

        var detailFieldXml = detailFieldBtn.ToString();
        Assert.Contains("Icon.Sort", detailFieldXml, StringComparison.Ordinal);
        Assert.Contains("ArtistDetailSortDisplayText", detailFieldXml, StringComparison.Ordinal);
        Assert.Contains("Icon.ChevronDown", detailFieldXml, StringComparison.Ordinal);

        var detailDirXml = detailDirBtn.ToString();
        Assert.Contains("ArtistDetailSortAscending", detailDirXml, StringComparison.Ordinal);
        Assert.Contains("ArtistDetailSortDirectionToolTip", detailDirXml, StringComparison.Ordinal);
        Assert.Contains("Icon.ArrowUp", detailDirXml, StringComparison.Ordinal);
        Assert.Contains("Icon.ArrowDown", detailDirXml, StringComparison.Ordinal);

        // ArtistAlbumsList bound to SelectedArtistAlbums
        var artistAlbumsList = doc.Descendants(PresentationNs + "ListBox")
            .SingleOrDefault(lb => lb.Attribute(XamlNs + "Name")?.Value == "ArtistAlbumsList");
        Assert.NotNull(artistAlbumsList);
        Assert.Equal("{Binding SelectedArtistAlbums}", artistAlbumsList.Attribute("ItemsSource")?.Value);

        // No CornerRadiusPill on rectangular sort buttons and no bitmap Effect
        Assert.DoesNotContain("CornerRadiusPill", topFieldXml, StringComparison.Ordinal);
        Assert.DoesNotContain("CornerRadiusPill", topDirXml, StringComparison.Ordinal);
        Assert.DoesNotContain("CornerRadiusPill", detailFieldXml, StringComparison.Ordinal);
        Assert.DoesNotContain("CornerRadiusPill", detailDirXml, StringComparison.Ordinal);
        Assert.DoesNotContain("DropShadowEffect", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("BlurEffect", raw, StringComparison.Ordinal);
    }

    [Fact]
    public void LibraryView_HeaderAndArtistDetailActionRow_UseTwoColumnStarAutoLayoutToPreventOverlap()
    {
        var doc = LoadViewDocument("Views/Controls/LibraryView.xaml");

        var headerGrid = doc.Descendants(PresentationNs + "Grid")
            .Single(g => g.Attribute("Grid.Row")?.Value == "0"
                && g.Descendants(PresentationNs + "Button").Any(b => b.Attribute(XamlNs + "Name")?.Value == "BackButton")
                && g.Descendants(PresentationNs + "Button").Any(b => b.Attribute(XamlNs + "Name")?.Value == "TopBarSortFieldButton"));
        AssertStarAutoTwoColumnGrid(headerGrid, "LibraryView Row 0 header");

        var backButton = headerGrid.Descendants(PresentationNs + "Button")
            .Single(b => b.Attribute(XamlNs + "Name")?.Value == "BackButton");
        var leftHeaderHost = backButton.Parent;
        Assert.NotNull(leftHeaderHost);
        Assert.Equal("0", leftHeaderHost.Attribute("Grid.Column")?.Value);
        var headerTitle = leftHeaderHost.Descendants(PresentationNs + "TextBlock")
            .Single(tb => tb.Attribute("Text")?.Value == "{Binding HeaderTitle}");
        Assert.Equal("CharacterEllipsis", headerTitle.Attribute("TextTrimming")?.Value);
        Assert.Equal("8,0,8,0", headerTitle.Attribute("Margin")?.Value);

        var topRightPanel = headerGrid.Elements(PresentationNs + "StackPanel")
            .Single(sp => sp.Descendants(PresentationNs + "Button").Any(b => b.Attribute(XamlNs + "Name")?.Value == "TopBarSortFieldButton"));
        Assert.Equal("1", topRightPanel.Attribute("Grid.Column")?.Value);

        var artistActionGrid = doc.Descendants(PresentationNs + "Grid")
            .Single(g => g.Attribute("Margin")?.Value == "0,10,0,0"
                && g.Descendants(PresentationNs + "Button").Any(b => b.Attribute("Content")?.Value == "播放全部")
                && g.Descendants(PresentationNs + "Button").Any(b => b.Attribute(XamlNs + "Name")?.Value == "ArtistDetailSortFieldButton"));
        AssertStarAutoTwoColumnGrid(artistActionGrid, "LibraryView Artist Detail action row");

        var playAllButton = artistActionGrid.Elements(PresentationNs + "Button")
            .Single(b => b.Attribute("Content")?.Value == "播放全部");
        Assert.Equal("0", playAllButton.Attribute("Grid.Column")?.Value);
        Assert.Equal("0,0,8,0", playAllButton.Attribute("Margin")?.Value);

        var detailSortPanel = artistActionGrid.Elements(PresentationNs + "StackPanel")
            .Single(sp => sp.Descendants(PresentationNs + "Button").Any(b => b.Attribute(XamlNs + "Name")?.Value == "ArtistDetailSortFieldButton"));
        Assert.Equal("1", detailSortPanel.Attribute("Grid.Column")?.Value);
    }

    private static void AssertStarAutoTwoColumnGrid(XElement grid, string description)
    {
        var colDefs = grid.Element(PresentationNs + "Grid.ColumnDefinitions")
            ?.Elements(PresentationNs + "ColumnDefinition")
            .ToArray();
        Assert.True(colDefs is { Length: 2 }, $"{description} must declare exactly 2 ColumnDefinitions.");
        Assert.Equal("*", colDefs![0].Attribute("Width")?.Value);
        Assert.Equal("Auto", colDefs[1].Attribute("Width")?.Value);
    }

    [Fact]
    public void PartialFiles_ExposeLocateAndSorting_AndKeepAlbumDetailMainFileUntouched()
    {
        var sortingPath = ResolveRepoFile("Views/Controls/LibraryView.Sorting.cs");
        Assert.True(File.Exists(sortingPath), $"Expected file to exist: {sortingPath}");
        var sortingCode = File.ReadAllText(sortingPath);

        Assert.Contains("public partial class LibraryView", sortingCode, StringComparison.Ordinal);
        Assert.Contains("public void ScrollAndFlashAlbumTrack(int trackIndex)", sortingCode, StringComparison.Ordinal);
        Assert.Contains("AlbumDetailView.ScrollAndFlashTrack(trackIndex)", sortingCode, StringComparison.Ordinal);
        Assert.Contains("LibrarySortCatalog.ArtistOptions", sortingCode, StringComparison.Ordinal);
        Assert.Contains("LibrarySortCatalog.AlbumOptions", sortingCode, StringComparison.Ordinal);
        Assert.Contains("LibrarySortCatalog.ArtistDetailOptions", sortingCode, StringComparison.Ordinal);
        Assert.Contains("SortContextMenuStyle", sortingCode, StringComparison.Ordinal);

        var locatePath = ResolveRepoFile("Views/Controls/LibraryAlbumDetailView.Locate.cs");
        Assert.True(File.Exists(locatePath), $"Expected file to exist: {locatePath}");
        var locateCode = File.ReadAllText(locatePath);

        Assert.Contains("public partial class LibraryAlbumDetailView", locateCode, StringComparison.Ordinal);
        Assert.Contains("public void ScrollAndFlashTrack(int trackIndex)", locateCode, StringComparison.Ordinal);
        Assert.Contains("LocateHighlightAnimator.ScrollAndPulseListBoxItem(AlbumTracksList, targetRow)", locateCode, StringComparison.Ordinal);

        var detailMainPath = ResolveRepoFile("Views/Controls/LibraryAlbumDetailView.xaml.cs");
        var detailLines = File.ReadAllLines(detailMainPath);
        Assert.True(detailLines.Length <= 490,
            $"LibraryAlbumDetailView.xaml.cs must stay <= 490 LOC (actual: {detailLines.Length}).");
        Assert.DoesNotContain("ScrollAndFlashTrack", string.Join('\n', detailLines), StringComparison.Ordinal);
    }

    private static XElement? FindButton(XDocument doc, string name)
        => doc.Descendants(PresentationNs + "Button")
            .SingleOrDefault(b => b.Attribute(XamlNs + "Name")?.Value == name);

    private static XDocument LoadViewDocument(string relativePath)
    {
        var fullPath = ResolveRepoFile(relativePath);
        Assert.True(File.Exists(fullPath), $"Expected view file does not exist: {relativePath}");
        return XDocument.Load(fullPath);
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
