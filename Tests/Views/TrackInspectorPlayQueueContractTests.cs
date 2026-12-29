using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class TrackInspectorPlayQueueContractTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static readonly Regex ControlsNamespaceDeclRegex = new(
        @"^\s*namespace\s+DPlayer\.Views\.Controls\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex DynamicResourceKeyRegex = new(
        @"\{DynamicResource\s+(?:ResourceKey\s*=\s*)?(?<key>[A-Za-z0-9_\.]+)\s*\}",
        RegexOptions.Compiled);

    private static readonly Regex StaticResourceKeyRegex = new(
        @"\{StaticResource\s+(?:ResourceKey\s*=\s*)?(?<key>[A-Za-z0-9_\.]+)\s*\}",
        RegexOptions.Compiled);

    [Fact]
    public void PlayQueueDrawerCodeBehind_PreservesStrictLocWatermarkAndExposesShortcutSelectionAccessor()
    {
        var mainCodePath = ResolveRepoFile("Views/Controls/PlayQueueDrawer.xaml.cs");
        var contextMenuCodePath = ResolveRepoFile("Views/Controls/PlayQueueDrawer.ContextMenu.cs");

        Assert.True(File.Exists(mainCodePath), $"Expected file to exist: {mainCodePath}");
        Assert.True(File.Exists(contextMenuCodePath), $"Expected file to exist: {contextMenuCodePath}");

        var mainLines = File.ReadAllLines(mainCodePath);
        Assert.True(
            mainLines.Length <= 588,
            $"Views/Controls/PlayQueueDrawer.xaml.cs must stay strictly <= 588 LOC with zero lines added (actual: {mainLines.Length}).");

        var contextMenuLines = File.ReadAllLines(contextMenuCodePath);
        Assert.True(
            contextMenuLines.Length <= 300,
            $"Views/Controls/PlayQueueDrawer.ContextMenu.cs must stay compact and well under 600 LOC (actual: {contextMenuLines.Length}).");

        var contextMenuCode = File.ReadAllText(contextMenuCodePath);
        Assert.True(
            ControlsNamespaceDeclRegex.IsMatch(contextMenuCode),
            "PlayQueueDrawer.ContextMenu.cs must declare file-scoped 'namespace DPlayer.Views.Controls;'.");
        Assert.Contains("public partial class PlayQueueDrawer", contextMenuCode, StringComparison.Ordinal);
        Assert.Contains(
            "internal IReadOnlyList<MediaTrack> GetSelectedTracksForShortcut()",
            contextMenuCode,
            StringComparison.Ordinal);

        var accessorIdx = contextMenuCode.IndexOf(
            "internal IReadOnlyList<MediaTrack> GetSelectedTracksForShortcut()",
            StringComparison.Ordinal);
        Assert.True(accessorIdx >= 0);
        var accessorBraceIdx = contextMenuCode.IndexOf('{', accessorIdx);
        var accessorBody = ExtractBalancedBlock(contextMenuCode, accessorBraceIdx);

        Assert.Contains("if (!IsOpen)", accessorBody, StringComparison.Ordinal);
        Assert.Contains("UpNextList", accessorBody, StringComparison.Ordinal);
        Assert.Contains("CurrentPlaylistList", accessorBody, StringComparison.Ordinal);
        Assert.Contains("IsListFocused", accessorBody, StringComparison.Ordinal);

        // Reference-counted selection index collection prevents off-screen duplicate Track references from falsely matching.
        Assert.DoesNotContain("CollectSelectedIndices(", contextMenuCode, StringComparison.Ordinal);
        Assert.DoesNotContain("ResolveContextMenuTracks(", contextMenuCode, StringComparison.Ordinal);
        var refBudgetBody = ExtractMethodBody(contextMenuCode, "CollectSelectedIndicesWithRefBudget");
        Assert.Contains("ReferenceEqualityComparer.Instance", refBudgetBody, StringComparison.Ordinal);
        Assert.Contains("ContainerFromIndex(", refBudgetBody, StringComparison.Ordinal);
        Assert.Contains(".Sort()", refBudgetBody, StringComparison.Ordinal);
    }

    [Fact]
    public void NowPlayingSection_DefinesDarkContextMenuWithRevealAndAltEnterPropertiesTargetingCurrentTrack()
    {
        var doc = LoadViewDocument("Views/Controls/PlayQueueDrawer.xaml");
        var nowPlayingSection = doc.Descendants(PresentationNs + "StackPanel")
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "NowPlayingSection");
        Assert.NotNull(nowPlayingSection);

        var cardBorder = nowPlayingSection.Elements(PresentationNs + "Border").SingleOrDefault();
        Assert.NotNull(cardBorder);

        var contextMenu = cardBorder
            .Elements(PresentationNs + "Border.ContextMenu")
            .Elements(PresentationNs + "ContextMenu")
            .SingleOrDefault();
        Assert.NotNull(contextMenu);
        Assert.Equal("{StaticResource DarkContextMenuStyle}", contextMenu.Attribute("Style")?.Value);

        var items = contextMenu.Elements().ToList();
        Assert.Equal(2, items.Count);

        Assert.Equal("MenuItem", items[0].Name.LocalName);
        Assert.Equal("在资源管理器中显示", items[0].Attribute("Header")?.Value);
        Assert.Equal("NowPlayingRevealInExplorer_Click", items[0].Attribute("Click")?.Value);

        Assert.Equal("MenuItem", items[1].Name.LocalName);
        Assert.Equal("曲目属性…", items[1].Attribute("Header")?.Value);
        Assert.Equal("Alt+Enter", items[1].Attribute("InputGestureText")?.Value);
        Assert.Equal("NowPlayingProperties_Click", items[1].Attribute("Click")?.Value);

        var contextMenuCode = ReadRepoText("Views/Controls/PlayQueueDrawer.ContextMenu.cs");

        var revealBody = ExtractMethodBody(contextMenuCode, "NowPlayingRevealInExplorer_Click");
        Assert.Contains("_vm?.Player.CurrentTrack", revealBody, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesDialogLauncher.RevealTracks(Window.GetWindow(this),", revealBody, StringComparison.Ordinal);

        var propsBody = ExtractMethodBody(contextMenuCode, "NowPlayingProperties_Click");
        Assert.Contains("_vm?.Player.CurrentTrack", propsBody, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesDialogLauncher.ShowForSingleTrack(Window.GetWindow(this),", propsBody, StringComparison.Ordinal);
    }

    [Fact]
    public void UpNextList_DefinesRightClickSelectionPreservationTransparentRowAndDarkContextMenu()
    {
        var doc = LoadViewDocument("Views/Controls/PlayQueueDrawer.xaml");

        var drawerRowStyle = doc.Descendants(PresentationNs + "Style")
            .SingleOrDefault(s => s.Attribute(XamlNs + "Key")?.Value == "DrawerRowItemStyle");
        Assert.NotNull(drawerRowStyle);

        var rightClickSetter = drawerRowStyle.Elements(PresentationNs + "EventSetter")
            .SingleOrDefault(s => s.Attribute("Event")?.Value == "PreviewMouseRightButtonDown");
        Assert.NotNull(rightClickSetter);
        Assert.Equal("UpNextListItem_PreviewMouseRightButtonDown", rightClickSetter.Attribute("Handler")?.Value);

        var upNextList = doc.Descendants(PresentationNs + "ListBox")
            .SingleOrDefault(l => l.Attribute(XamlNs + "Name")?.Value == "UpNextList");
        Assert.NotNull(upNextList);
        Assert.Equal("{StaticResource DrawerRowItemStyle}", upNextList.Attribute("ItemContainerStyle")?.Value);

        var dataTemplate = upNextList.Descendants(PresentationNs + "DataTemplate").SingleOrDefault();
        Assert.NotNull(dataTemplate);

        var templateRoot = dataTemplate.Elements().SingleOrDefault();
        Assert.NotNull(templateRoot);
        Assert.Equal("Transparent", templateRoot.Attribute("Background")?.Value);

        var contextMenu = templateRoot
            .Elements(PresentationNs + $"{templateRoot.Name.LocalName}.ContextMenu")
            .Elements(PresentationNs + "ContextMenu")
            .SingleOrDefault();
        Assert.NotNull(contextMenu);
        Assert.Equal("{StaticResource DarkContextMenuStyle}", contextMenu.Attribute("Style")?.Value);

        var items = contextMenu.Elements().ToList();
        Assert.Equal(4, items.Count);

        Assert.Equal("MenuItem", items[0].Name.LocalName);
        Assert.Equal("在资源管理器中显示", items[0].Attribute("Header")?.Value);
        Assert.Equal("UpNextRevealInExplorer_Click", items[0].Attribute("Click")?.Value);

        Assert.Equal("MenuItem", items[1].Name.LocalName);
        Assert.Equal("曲目属性…", items[1].Attribute("Header")?.Value);
        Assert.Equal("Alt+Enter", items[1].Attribute("InputGestureText")?.Value);
        Assert.Equal("UpNextProperties_Click", items[1].Attribute("Click")?.Value);

        Assert.Equal("Separator", items[2].Name.LocalName);
        Assert.Equal("{StaticResource DarkMenuSeparatorStyle}", items[2].Attribute("Style")?.Value);

        Assert.Equal("MenuItem", items[3].Name.LocalName);
        Assert.Equal("移除", items[3].Attribute("Header")?.Value);
        Assert.Equal("UpNextRemove_Click", items[3].Attribute("Click")?.Value);

        var contextMenuCode = ReadRepoText("Views/Controls/PlayQueueDrawer.ContextMenu.cs");

        var rightClickBody = ExtractMethodBody(contextMenuCode, "UpNextListItem_PreviewMouseRightButtonDown");
        Assert.Contains("VisualTreeHelpers.PreserveMultiSelectionOnRightClick(UpNextList,", rightClickBody, StringComparison.Ordinal);

        var revealBody = ExtractMethodBody(contextMenuCode, "UpNextRevealInExplorer_Click");
        Assert.Contains("TrackPropertiesDialogLauncher.RevealTracks(Window.GetWindow(this),", revealBody, StringComparison.Ordinal);
        Assert.Contains("anchorTrack", revealBody, StringComparison.Ordinal);

        var propsBody = ExtractMethodBody(contextMenuCode, "UpNextProperties_Click");
        Assert.Contains("TrackPropertiesDialogLauncher.ShowForTracks(Window.GetWindow(this),", propsBody, StringComparison.Ordinal);

        var removeBody = ExtractMethodBody(contextMenuCode, "UpNextRemove_Click");
        Assert.Contains("CollectSelectedIndicesWithRefBudget(UpNextList)", removeBody, StringComparison.Ordinal);
        Assert.Contains("RemoveUpNextTrackCommand.Execute(", removeBody, StringComparison.Ordinal);
    }

    [Fact]
    public void CurrentPlaylistList_AppendsSeparatorRevealAndAltEnterPropertiesPreservingOrderAndAnchorTrack()
    {
        var rawXaml = ReadRepoText("Views/Controls/PlayQueueDrawer.xaml");
        var doc = XDocument.Parse(rawXaml);

        var currentPlaylistList = doc.Descendants(PresentationNs + "ListBox")
            .SingleOrDefault(l => l.Attribute(XamlNs + "Name")?.Value == "CurrentPlaylistList");
        Assert.NotNull(currentPlaylistList);

        var rowBorder = currentPlaylistList
            .Descendants(PresentationNs + "DataTemplate")
            .Elements(PresentationNs + "Border")
            .SingleOrDefault();
        Assert.NotNull(rowBorder);
        Assert.Equal("Transparent", rowBorder.Attribute("Background")?.Value);

        var contextMenu = rowBorder
            .Elements(PresentationNs + "Border.ContextMenu")
            .Elements(PresentationNs + "ContextMenu")
            .SingleOrDefault();
        Assert.NotNull(contextMenu);
        Assert.Equal("{StaticResource DarkContextMenuStyle}", contextMenu.Attribute("Style")?.Value);

        var items = contextMenu.Elements().ToList();
        Assert.Equal(5, items.Count);

        Assert.Equal("MenuItem", items[0].Name.LocalName);
        Assert.Equal("下一首播放", items[0].Attribute("Header")?.Value);
        Assert.Equal("CurrentListEnqueueNext_Click", items[0].Attribute("Click")?.Value);

        Assert.Equal("MenuItem", items[1].Name.LocalName);
        Assert.Equal("加入队列末尾", items[1].Attribute("Header")?.Value);
        Assert.Equal("CurrentListEnqueueLast_Click", items[1].Attribute("Click")?.Value);

        Assert.Equal("Separator", items[2].Name.LocalName);
        Assert.Equal("{StaticResource DarkMenuSeparatorStyle}", items[2].Attribute("Style")?.Value);

        Assert.Equal("MenuItem", items[3].Name.LocalName);
        Assert.Equal("在资源管理器中显示", items[3].Attribute("Header")?.Value);
        Assert.Equal("CurrentListRevealInExplorer_Click", items[3].Attribute("Click")?.Value);

        Assert.Equal("MenuItem", items[4].Name.LocalName);
        Assert.Equal("曲目属性…", items[4].Attribute("Header")?.Value);
        Assert.Equal("Alt+Enter", items[4].Attribute("InputGestureText")?.Value);
        Assert.Equal("CurrentListProperties_Click", items[4].Attribute("Click")?.Value);

        var contextMenuCode = ReadRepoText("Views/Controls/PlayQueueDrawer.ContextMenu.cs");

        var revealBody = ExtractMethodBody(contextMenuCode, "CurrentListRevealInExplorer_Click");
        Assert.Contains("ResolveCurrentListMenuTracks(", revealBody, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesDialogLauncher.RevealTracks(Window.GetWindow(this),", revealBody, StringComparison.Ordinal);
        Assert.Contains("anchorTrack", revealBody, StringComparison.Ordinal);

        var propsBody = ExtractMethodBody(contextMenuCode, "CurrentListProperties_Click");
        Assert.Contains("ResolveCurrentListMenuTracks(", propsBody, StringComparison.Ordinal);
        Assert.Contains("TrackPropertiesDialogLauncher.ShowForTracks(Window.GetWindow(this),", propsBody, StringComparison.Ordinal);

        Assert.Contains("ResolveIndexedMenuTracks(UpNextList,", contextMenuCode, StringComparison.Ordinal);
        Assert.Contains("ResolveIndexedMenuTracks(CurrentPlaylistList,", contextMenuCode, StringComparison.Ordinal);
        var resolveIndexedBody = ExtractMethodBody(contextMenuCode, "ResolveIndexedMenuTracks");
        Assert.Contains("CollectSelectedIndicesWithRefBudget(listBox)", resolveIndexedBody, StringComparison.Ordinal);

        AssertPaletteAndIconResourceBindings(rawXaml);
    }

    private static void AssertPaletteAndIconResourceBindings(string rawXaml)
    {
        var darkDoc = XDocument.Load(ResolveRepoFile("Themes/Palettes/DarkTwilight.xaml"));
        var darkKeys = darkDoc.Root!.Elements()
            .Select(e => e.Attribute(XamlNs + "Key")?.Value)
            .Where(k => !string.IsNullOrEmpty(k))
            .ToHashSet(StringComparer.Ordinal);

        var iconsDoc = XDocument.Load(ResolveRepoFile("Themes/Icons.xaml"));
        var iconKeys = iconsDoc.Root!.Elements()
            .Select(e => e.Attribute(XamlNs + "Key")?.Value)
            .Where(k => !string.IsNullOrEmpty(k))
            .ToHashSet(StringComparer.Ordinal);

        foreach (Match match in DynamicResourceKeyRegex.Matches(rawXaml))
        {
            var key = match.Groups["key"].Value;
            Assert.True(
                darkKeys.Contains(key),
                $"PlayQueueDrawer.xaml references DynamicResource '{key}' which is not defined in DarkTwilight.xaml.");
        }

        foreach (Match match in StaticResourceKeyRegex.Matches(rawXaml))
        {
            var key = match.Groups["key"].Value;
            Assert.False(
                darkKeys.Contains(key),
                $"PlayQueueDrawer.xaml must use DynamicResource (not StaticResource) for palette key '{key}'.");

            if (key.StartsWith("Icon.", StringComparison.Ordinal))
            {
                Assert.True(
                    iconKeys.Contains(key),
                    $"PlayQueueDrawer.xaml references StaticResource '{key}' which is not defined in Themes/Icons.xaml.");
            }
        }
    }

    private static string ExtractMethodBody(string source, string methodName)
    {
        var declMatch = Regex.Match(
            source,
            $@"\b(?:private|internal|public|protected)\s+(?:static\s+)?[A-Za-z0-9_<>,\?\.\[\]]+\s+{Regex.Escape(methodName)}\s*\(");
        Assert.True(declMatch.Success, $"Expected method declaration '{methodName}' in PlayQueueDrawer.ContextMenu.cs.");
        var openBraceIdx = source.IndexOf('{', declMatch.Index + declMatch.Length);
        Assert.True(openBraceIdx > declMatch.Index, $"Expected method body braces for '{methodName}'.");
        return ExtractBalancedBlock(source, openBraceIdx);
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
