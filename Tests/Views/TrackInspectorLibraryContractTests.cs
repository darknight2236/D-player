using System.Xml.Linq;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class TrackInspectorLibraryContractTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void LibraryView_AlbumTileTemplateAndInspectorMenuPartial_ExposeExplorerRevealAndShortcutDispatch()
    {
        var doc = LoadViewDocument("Views/Controls/LibraryView.xaml");

        var albumTileTemplate = doc.Descendants(PresentationNs + "DataTemplate")
            .SingleOrDefault(dt => dt.Attribute(XamlNs + "Key")?.Value == "AlbumTileTemplate");
        Assert.NotNull(albumTileTemplate);

        var tileMenu = albumTileTemplate.Descendants(PresentationNs + "ContextMenu").SingleOrDefault();
        Assert.NotNull(tileMenu);

        var tileElements = tileMenu.Elements().ToList();
        var scanIdx = tileElements.FindIndex(e =>
            e.Name == PresentationNs + "MenuItem"
            && e.Attribute("Header")?.Value == "扫描专辑响度"
            && e.Attribute("Click")?.Value == "ScanReplayGainFromLibrary_Click");
        Assert.True(scanIdx >= 0, "Expected '扫描专辑响度' item in AlbumTileTemplate ContextMenu.");
        Assert.True(tileElements.Count >= scanIdx + 3,
            "Expected separator + '在资源管理器中显示' appended after '扫描专辑响度' in AlbumTileTemplate.");

        var sep = tileElements[scanIdx + 1];
        Assert.Equal(PresentationNs + "Separator", sep.Name);
        Assert.Equal("{StaticResource DarkMenuSeparatorStyle}", sep.Attribute("Style")?.Value);

        var revealItem = tileElements[scanIdx + 2];
        Assert.Equal(PresentationNs + "MenuItem", revealItem.Name);
        Assert.Equal("在资源管理器中显示", revealItem.Attribute("Header")?.Value);
        Assert.Equal("RevealAlbumFromLibrary_Click", revealItem.Attribute("Click")?.Value);

        Assert.DoesNotContain(tileElements, e => e.Attribute("Header")?.Value == "曲目属性…");

        // Both AlbumsList and ArtistAlbumsList must share AlbumTileTemplate
        var albumsList = doc.Descendants(PresentationNs + "ListBox")
            .SingleOrDefault(lb => lb.Attribute(XamlNs + "Name")?.Value == "AlbumsList");
        var artistAlbumsList = doc.Descendants(PresentationNs + "ListBox")
            .SingleOrDefault(lb => lb.Attribute(XamlNs + "Name")?.Value == "ArtistAlbumsList");
        Assert.NotNull(albumsList);
        Assert.NotNull(artistAlbumsList);
        Assert.Equal("{StaticResource AlbumTileTemplate}", albumsList.Attribute("ItemTemplate")?.Value);
        Assert.Equal("{StaticResource AlbumTileTemplate}", artistAlbumsList.Attribute("ItemTemplate")?.Value);

        var partialPath = ResolveRepoFile("Views/Controls/LibraryView.InspectorMenu.cs");
        Assert.True(File.Exists(partialPath), $"Expected partial file to exist: {partialPath}");
        var partialCode = File.ReadAllText(partialPath);

        Assert.Contains("namespace DPlayer.Views.Controls;", partialCode, StringComparison.Ordinal);
        Assert.Contains("public partial class LibraryView", partialCode, StringComparison.Ordinal);
        Assert.Contains("private void RevealAlbumFromLibrary_Click(object sender, RoutedEventArgs e)", partialCode, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesDialogLauncher.RevealAlbum(Window.GetWindow(this), album.Tracks)", partialCode, StringComparison.Ordinal);
        Assert.Contains("internal IReadOnlyList<MediaTrack> GetSelectedTracksForShortcut()", partialCode, StringComparison.Ordinal);
        Assert.Contains("LibraryPage.AlbumDetail => AlbumDetailView.GetSelectedOrAlbumTracksForShortcut()", partialCode, StringComparison.Ordinal);
        Assert.Contains("LibraryPage.Search => SearchView.GetSelectedTracksForShortcut()", partialCode, StringComparison.Ordinal);
        Assert.Contains("LibraryPage.Albums => (AlbumsList.SelectedItem as LibraryAlbum)?.Tracks ?? []", partialCode, StringComparison.Ordinal);
        Assert.Contains("LibraryPage.ArtistDetail => (ArtistAlbumsList.SelectedItem as LibraryAlbum)?.Tracks ?? []", partialCode, StringComparison.Ordinal);
    }

    [Fact]
    public void LibraryAlbumDetailView_TrackRowHeroCardAndInspectorMenuPartial_ExposeInspectorRevealAndKeepMainFileUntouched()
    {
        var doc = LoadViewDocument("Views/Controls/LibraryAlbumDetailView.xaml");

        var trackRowTemplate = doc.Descendants(PresentationNs + "DataTemplate")
            .SingleOrDefault(dt => dt.Attribute(XamlNs + "Key")?.Value == "TrackRowTemplate");
        Assert.NotNull(trackRowTemplate);

        var trackMenu = trackRowTemplate.Descendants(PresentationNs + "ContextMenu").SingleOrDefault();
        Assert.NotNull(trackMenu);

        var trackMenuElements = trackMenu.Elements().ToList();
        var scanAlbumIdx = trackMenuElements.FindIndex(e =>
            e.Name == PresentationNs + "MenuItem"
            && e.Attribute("Tag")?.Value == "ScanAlbum");
        Assert.True(scanAlbumIdx >= 0, "Expected Tag='ScanAlbum' item in TrackRowTemplate ContextMenu.");
        Assert.True(trackMenuElements.Count >= scanAlbumIdx + 4,
            "Expected separator + '在资源管理器中显示' + '曲目属性…' appended to TrackRowTemplate ContextMenu.");

        var trackSep = trackMenuElements[scanAlbumIdx + 1];
        Assert.Equal(PresentationNs + "Separator", trackSep.Name);
        Assert.Equal("{StaticResource DarkMenuSeparatorStyle}", trackSep.Attribute("Style")?.Value);

        var revealTrackItem = trackMenuElements[scanAlbumIdx + 2];
        Assert.Equal(PresentationNs + "MenuItem", revealTrackItem.Name);
        Assert.Equal("在资源管理器中显示", revealTrackItem.Attribute("Header")?.Value);
        Assert.Equal("RevealTrackInExplorer_Click", revealTrackItem.Attribute("Click")?.Value);

        var propsTrackItem = trackMenuElements[scanAlbumIdx + 3];
        Assert.Equal(PresentationNs + "MenuItem", propsTrackItem.Name);
        Assert.Equal("曲目属性…", propsTrackItem.Attribute("Header")?.Value);
        Assert.Equal("Alt+Enter", propsTrackItem.Attribute("InputGestureText")?.Value);
        Assert.Equal("OpenTrackProperties_Click", propsTrackItem.Attribute("Click")?.Value);

        // Hero Border.ContextMenu
        var heroMenu = doc.Root!
            .Elements(PresentationNs + "Grid")
            .Elements(PresentationNs + "Border")
            .FirstOrDefault(b => b.Attribute("Grid.Row")?.Value == "0")
            ?.Element(PresentationNs + "Border.ContextMenu")
            ?.Element(PresentationNs + "ContextMenu");
        Assert.NotNull(heroMenu);

        var heroElements = heroMenu.Elements().ToList();
        var heroScanIdx = heroElements.FindIndex(e =>
            e.Name == PresentationNs + "MenuItem"
            && e.Attribute("Header")?.Value == "扫描专辑响度"
            && e.Attribute("Click")?.Value == "ScanReplayGain_Click");
        Assert.True(heroScanIdx >= 0, "Expected '扫描专辑响度' item in Hero Border.ContextMenu.");
        Assert.True(heroElements.Count >= heroScanIdx + 3,
            "Expected separator + '在资源管理器中显示' appended to Hero Border.ContextMenu.");

        var heroSep = heroElements[heroScanIdx + 1];
        Assert.Equal(PresentationNs + "Separator", heroSep.Name);
        Assert.Equal("{StaticResource DarkMenuSeparatorStyle}", heroSep.Attribute("Style")?.Value);

        var heroReveal = heroElements[heroScanIdx + 2];
        Assert.Equal(PresentationNs + "MenuItem", heroReveal.Name);
        Assert.Equal("在资源管理器中显示", heroReveal.Attribute("Header")?.Value);
        Assert.Equal("RevealSelectedAlbumInExplorer_Click", heroReveal.Attribute("Click")?.Value);

        // LibraryAlbumDetailView.xaml.cs must stay untouched at <= 490 LOC
        var mainCodePath = ResolveRepoFile("Views/Controls/LibraryAlbumDetailView.xaml.cs");
        var mainCodeLines = File.ReadAllLines(mainCodePath);
        Assert.True(mainCodeLines.Length <= 490,
            $"LibraryAlbumDetailView.xaml.cs must remain <= 490 LOC (actual: {mainCodeLines.Length}).");
        var mainCode = string.Join('\n', mainCodeLines);
        Assert.DoesNotContain("GetSelectedOrAlbumTracksForShortcut", mainCode, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenTrackProperties_Click", mainCode, StringComparison.Ordinal);

        // Partial LibraryAlbumDetailView.InspectorMenu.cs
        var partialPath = ResolveRepoFile("Views/Controls/LibraryAlbumDetailView.InspectorMenu.cs");
        Assert.True(File.Exists(partialPath), $"Expected partial file to exist: {partialPath}");
        var partialCode = File.ReadAllText(partialPath);

        Assert.Contains("namespace DPlayer.Views.Controls;", partialCode, StringComparison.Ordinal);
        Assert.Contains("public partial class LibraryAlbumDetailView", partialCode, StringComparison.Ordinal);
        Assert.Contains("private void RevealTrackInExplorer_Click(object sender, RoutedEventArgs e)", partialCode, StringComparison.Ordinal);
        Assert.Contains("CollectSelectedAlbumTracks(sender)", partialCode, StringComparison.Ordinal);
        Assert.Contains("((sender as FrameworkElement)?.DataContext as LibraryAlbumTrackRow)?.Track", partialCode, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesDialogLauncher.RevealTracks(Window.GetWindow(this),", partialCode, StringComparison.Ordinal);
        Assert.Contains("private void OpenTrackProperties_Click(object sender, RoutedEventArgs e)", partialCode, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesDialogLauncher.ShowForTracks(Window.GetWindow(this),", partialCode, StringComparison.Ordinal);
        Assert.Contains("private void RevealSelectedAlbumInExplorer_Click(object sender, RoutedEventArgs e)", partialCode, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesDialogLauncher.RevealAlbum(Window.GetWindow(this),", partialCode, StringComparison.Ordinal);
        Assert.Contains("internal IReadOnlyList<MediaTrack> GetSelectedOrAlbumTracksForShortcut()", partialCode, StringComparison.Ordinal);
    }

    [Fact]
    public void LibrarySearchView_AlbumAndTrackTemplatesAndCodeBehind_ExposeInspectorRevealAndShortcutSelection()
    {
        var doc = LoadViewDocument("Views/Controls/LibrarySearchView.xaml");

        var templates = doc.Descendants(PresentationNs + "DataTemplate").ToList();
        var artistTemplate = templates.SingleOrDefault(dt =>
            (dt.Attribute("DataType")?.Value ?? string.Empty).Contains("vm:LibraryArtist", StringComparison.Ordinal));
        var albumTemplate = templates.SingleOrDefault(dt =>
            (dt.Attribute("DataType")?.Value ?? string.Empty).Contains("vm:LibraryAlbum", StringComparison.Ordinal));
        var trackTemplate = templates.SingleOrDefault(dt =>
            (dt.Attribute("DataType")?.Value ?? string.Empty).Contains("models:Track", StringComparison.Ordinal));

        Assert.NotNull(artistTemplate);
        Assert.NotNull(albumTemplate);
        Assert.NotNull(trackTemplate);

        // Artist template remains untouched by explorer reveal / track properties
        var artistMenuItems = artistTemplate.Descendants(PresentationNs + "MenuItem").ToList();
        Assert.DoesNotContain(artistMenuItems, m => m.Attribute("Header")?.Value is "在资源管理器中显示" or "曲目属性…");

        // Album search template context menu
        var albumMenu = albumTemplate.Descendants(PresentationNs + "ContextMenu").SingleOrDefault();
        Assert.NotNull(albumMenu);
        var albumElements = albumMenu.Elements().ToList();
        var albumScanIdx = albumElements.FindIndex(e =>
            e.Name == PresentationNs + "MenuItem"
            && e.Attribute("Header")?.Value == "扫描专辑响度"
            && e.Attribute("Click")?.Value == "ScanReplayGain_Click");
        Assert.True(albumScanIdx >= 0, "Expected '扫描专辑响度' item in LibrarySearchView album template.");
        Assert.True(albumElements.Count >= albumScanIdx + 3,
            "Expected separator + '在资源管理器中显示' appended to LibrarySearchView album template.");

        var albumSep = albumElements[albumScanIdx + 1];
        Assert.Equal(PresentationNs + "Separator", albumSep.Name);
        Assert.Equal("{StaticResource DarkMenuSeparatorStyle}", albumSep.Attribute("Style")?.Value);

        var albumReveal = albumElements[albumScanIdx + 2];
        Assert.Equal(PresentationNs + "MenuItem", albumReveal.Name);
        Assert.Equal("在资源管理器中显示", albumReveal.Attribute("Header")?.Value);
        Assert.Equal("RevealAlbumInExplorer_Click", albumReveal.Attribute("Click")?.Value);

        // Track search template context menu
        var trackMenu = trackTemplate.Descendants(PresentationNs + "ContextMenu").SingleOrDefault();
        Assert.NotNull(trackMenu);
        var trackElements = trackMenu.Elements().ToList();
        var trackScanIdx = trackElements.FindIndex(e =>
            e.Name == PresentationNs + "MenuItem"
            && e.Attribute("Header")?.Value == "扫描曲目响度"
            && e.Attribute("Click")?.Value == "ScanReplayGain_Click");
        Assert.True(trackScanIdx >= 0, "Expected '扫描曲目响度' item in LibrarySearchView track template.");
        Assert.True(trackElements.Count >= trackScanIdx + 4,
            "Expected separator + '在资源管理器中显示' + '曲目属性…' appended to LibrarySearchView track template.");

        var trackSep = trackElements[trackScanIdx + 1];
        Assert.Equal(PresentationNs + "Separator", trackSep.Name);
        Assert.Equal("{StaticResource DarkMenuSeparatorStyle}", trackSep.Attribute("Style")?.Value);

        var trackReveal = trackElements[trackScanIdx + 2];
        Assert.Equal(PresentationNs + "MenuItem", trackReveal.Name);
        Assert.Equal("在资源管理器中显示", trackReveal.Attribute("Header")?.Value);
        Assert.Equal("RevealTrackInExplorer_Click", trackReveal.Attribute("Click")?.Value);

        var trackProps = trackElements[trackScanIdx + 3];
        Assert.Equal(PresentationNs + "MenuItem", trackProps.Name);
        Assert.Equal("曲目属性…", trackProps.Attribute("Header")?.Value);
        Assert.Equal("Alt+Enter", trackProps.Attribute("InputGestureText")?.Value);
        Assert.Equal("OpenTrackProperties_Click", trackProps.Attribute("Click")?.Value);

        // LibrarySearchView.xaml.cs handlers & budget
        var searchCodePath = ResolveRepoFile("Views/Controls/LibrarySearchView.xaml.cs");
        var searchLines = File.ReadAllLines(searchCodePath);
        Assert.True(searchLines.Length < 500,
            $"LibrarySearchView.xaml.cs must stay comfortably < 500 LOC (actual: {searchLines.Length}).");

        var searchCode = string.Join('\n', searchLines);
        Assert.Contains("private void RevealAlbumInExplorer_Click(object sender, RoutedEventArgs e)", searchCode, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesDialogLauncher.RevealAlbum(Window.GetWindow(this),", searchCode, StringComparison.Ordinal);
        Assert.Contains("private void RevealTrackInExplorer_Click(object sender, RoutedEventArgs e)", searchCode, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesDialogLauncher.RevealTracks(Window.GetWindow(this),", searchCode, StringComparison.Ordinal);
        Assert.Contains("private void OpenTrackProperties_Click(object sender, RoutedEventArgs e)", searchCode, StringComparison.Ordinal);
        Assert.True(
            searchCode.Contains("TrackPropertiesDialogLauncher.ShowForSingleTrack(Window.GetWindow(this),", StringComparison.Ordinal)
            || searchCode.Contains("TrackPropertiesDialogLauncher.ShowForTracks(Window.GetWindow(this),", StringComparison.Ordinal),
            "Expected OpenTrackProperties_Click in LibrarySearchView.xaml.cs to invoke TrackPropertiesDialogLauncher.");
        Assert.Contains("internal IReadOnlyList<MediaTrack> GetSelectedTracksForShortcut()", searchCode, StringComparison.Ordinal);
        Assert.Contains("LibrarySearchRow", searchCode, StringComparison.Ordinal);
    }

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
