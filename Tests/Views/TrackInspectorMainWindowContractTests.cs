using System.Text.RegularExpressions;
using System.Xml.Linq;
using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class TrackInspectorMainWindowContractTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly Regex ViewsNamespaceDeclRegex = new(
        @"^\s*namespace\s+DPlayer\.Views\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    [Fact]
    public void MainWindowXaml_DeclaresNamedPanelsForShortcutSelectionResolution()
    {
        var doc = XDocument.Load(ResolveRepoFile("Views/MainWindow.xaml"));

        var playlistPanel = doc.Descendants()
            .SingleOrDefault(e => e.Name.LocalName == "PlaylistView");
        Assert.NotNull(playlistPanel);
        Assert.Equal("PlaylistPanel", playlistPanel.Attribute(XamlNs + "Name")?.Value);

        var libraryPanel = doc.Descendants()
            .SingleOrDefault(e => e.Name.LocalName == "LibraryView");
        Assert.NotNull(libraryPanel);
        Assert.Equal("LibraryPanel", libraryPanel.Attribute(XamlNs + "Name")?.Value);

        var nowPlayingOverlay = doc.Descendants()
            .SingleOrDefault(e => e.Name.LocalName == "NowPlayingOverlayView");
        Assert.NotNull(nowPlayingOverlay);
        Assert.Equal("NowPlayingOverlay", nowPlayingOverlay.Attribute(XamlNs + "Name")?.Value);

        var playQueueDrawer = doc.Descendants()
            .SingleOrDefault(e => e.Name.LocalName == "PlayQueueDrawer");
        Assert.NotNull(playQueueDrawer);
        Assert.Equal("PlayQueueDrawerOverlay", playQueueDrawer.Attribute(XamlNs + "Name")?.Value);
    }

    [Fact]
    public void MainWindowCodeBehind_StaysWithin575Loc_UnwrapsKeySystem_MapsReturnKey_AndDispatchesOpenTrackProperties()
    {
        var mainPath = ResolveRepoFile("Views/MainWindow.xaml.cs");
        Assert.True(File.Exists(mainPath), $"Expected file to exist: {mainPath}");

        var lines = File.ReadAllLines(mainPath);
        Assert.True(
            lines.Length <= 575,
            $"Views/MainWindow.xaml.cs must stay <= 575 LOC (actual: {lines.Length}).");

        var code = string.Join('\n', lines);

        var keyDownBody = ExtractSlice(
            code,
            "private void MainWindow_PreviewKeyDown(",
            "private static ShortcutKey MapKey(");

        var unwrapIdx = keyDownBody.IndexOf(
            "var effectiveKey = e.Key == Key.System ? e.SystemKey : e.Key;",
            StringComparison.Ordinal);
        var autoIdleGuardIdx = keyDownBody.IndexOf(
            "if (_vm.NowPlayingOpenMode == NowPlayingOpenMode.AutoIdle || effectiveKey == Key.ImeProcessed)",
            StringComparison.Ordinal);
        var mapCallIdx = keyDownBody.IndexOf(
            "var shortcutKey = MapKey(effectiveKey);",
            StringComparison.Ordinal);

        Assert.True(
            unwrapIdx >= 0 && autoIdleGuardIdx > unwrapIdx && mapCallIdx > autoIdleGuardIdx,
            "MainWindow_PreviewKeyDown must unwrap Key.System into effectiveKey before guarding AutoIdle/ImeProcessed and calling MapKey(effectiveKey).");
        Assert.DoesNotContain("or Key.System", keyDownBody, StringComparison.Ordinal);
        Assert.DoesNotContain("MapKey(e.Key)", keyDownBody, StringComparison.Ordinal);

        var mapKeyBody = ExtractSlice(
            code,
            "private static ShortcutKey MapKey(",
            "private void DispatchShortcut(");
        Assert.Contains("Key.Return => ShortcutKey.Enter,", mapKeyBody, StringComparison.Ordinal);

        var dispatchBody = ExtractSlice(
            code,
            "private void DispatchShortcut(",
            "private void OpenSettingsDialog()");
        Assert.Contains("case WindowShortcutAction.OpenTrackProperties:", dispatchBody, StringComparison.Ordinal);
        Assert.Contains("OpenTrackPropertiesFromShortcut();", dispatchBody, StringComparison.Ordinal);
    }

    [Fact]
    public void MainWindowTrackInspectorPartial_ImplementsFourTierPriorityFallbackAndQuietNoOp()
    {
        var partialPath = ResolveRepoFile("Views/MainWindow.TrackInspector.cs");
        Assert.True(File.Exists(partialPath), $"Expected file to exist: {partialPath}");

        var lines = File.ReadAllLines(partialPath);
        Assert.True(
            lines.Length <= 100,
            $"Views/MainWindow.TrackInspector.cs should remain compact (actual: {lines.Length} LOC).");

        var code = File.ReadAllText(partialPath);
        Assert.True(
            ViewsNamespaceDeclRegex.IsMatch(code),
            "MainWindow.TrackInspector.cs must declare file-scoped 'namespace DPlayer.Views;'.");
        Assert.Contains("public partial class MainWindow", code, StringComparison.Ordinal);

        var methodIdx = code.IndexOf("private void OpenTrackPropertiesFromShortcut()", StringComparison.Ordinal);
        Assert.True(methodIdx >= 0, "Expected 'private void OpenTrackPropertiesFromShortcut()' in MainWindow.TrackInspector.cs.");
        var methodBody = ExtractBalancedBlock(code, code.IndexOf('{', methodIdx));

        var tier1QueueFlagIdx = methodBody.IndexOf("_vm.IsPlayQueueOpen", StringComparison.Ordinal);
        var tier1QueueCallIdx = methodBody.IndexOf("PlayQueueDrawerOverlay.GetSelectedTracksForShortcut()", StringComparison.Ordinal);
        var tier2NowPlayingIdx = methodBody.IndexOf("_vm.IsNowPlayingOpen", StringComparison.Ordinal);
        var tier3LibraryFlagIdx = methodBody.IndexOf("_vm.IsLibraryViewActive", StringComparison.Ordinal);
        var tier3LibraryCallIdx = methodBody.IndexOf("LibraryPanel.GetSelectedTracksForShortcut()", StringComparison.Ordinal);
        var tier4PlaylistCallIdx = methodBody.IndexOf("PlaylistPanel.GetSelectedTracksInOrder()", StringComparison.Ordinal);
        var fallbackCurrentTrackIdx = methodBody.IndexOf("_vm.Player.CurrentTrack", StringComparison.Ordinal);
        var emptyGuardIdx = methodBody.IndexOf("if (targets.Count == 0)", StringComparison.Ordinal);
        var launchCallIdx = methodBody.IndexOf("TrackPropertiesDialogLauncher.ShowForTracks(this, targets);", StringComparison.Ordinal);

        Assert.True(
            tier1QueueFlagIdx >= 0
            && tier1QueueCallIdx > tier1QueueFlagIdx
            && tier2NowPlayingIdx > tier1QueueCallIdx
            && tier3LibraryFlagIdx > tier2NowPlayingIdx
            && tier3LibraryCallIdx > tier3LibraryFlagIdx
            && tier4PlaylistCallIdx > tier3LibraryCallIdx
            && fallbackCurrentTrackIdx > tier4PlaylistCallIdx
            && emptyGuardIdx > fallbackCurrentTrackIdx
            && launchCallIdx > emptyGuardIdx,
            "OpenTrackPropertiesFromShortcut() must evaluate priority tiers strictly in order: "
            + "IsPlayQueueOpen -> IsNowPlayingOpen -> IsLibraryViewActive -> PlaylistPanel -> Player.CurrentTrack -> empty no-op -> ShowForTracks(this, targets).");

        var nowPlayingBranchSlice = methodBody[tier2NowPlayingIdx..tier3LibraryFlagIdx];
        Assert.Contains("[]", nowPlayingBranchSlice, StringComparison.Ordinal);
    }

    [Fact]
    public void WindowShortcutResolver_AltEnterResolvesAcrossSurfacesWhileBlockingModalTextRepeatAndOtherAltCombos()
    {
        var baseContext = new ShortcutFocusContext(
            IsBlockedByModalOrMenu: false,
            IsTextInputFocused: false,
            IsSliderFocused: true,
            IsSpaceConsumerFocused: true,
            IsLibraryViewActive: false,
            IsRepeat: false,
            IsPlayQueueOpen: false,
            IsNowPlayingOpen: false);

        // Active across Playlist, Library, NowPlaying, and PlayQueueDrawer even when a slider/button has focus
        Assert.Equal(
            WindowShortcutAction.OpenTrackProperties,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Alt, baseContext));
        Assert.Equal(
            WindowShortcutAction.OpenTrackProperties,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Alt, baseContext with { IsLibraryViewActive = true }));
        Assert.Equal(
            WindowShortcutAction.OpenTrackProperties,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Alt, baseContext with { IsNowPlayingOpen = true }));
        Assert.Equal(
            WindowShortcutAction.OpenTrackProperties,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Alt, baseContext with { IsPlayQueueOpen = true, IsNowPlayingOpen = true }));

        // Guarded against modal/menu, text input focus, key repeat, and extra modifiers
        Assert.Equal(
            WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Alt, baseContext with { IsBlockedByModalOrMenu = true }));
        Assert.Equal(
            WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Alt, baseContext with { IsTextInputFocused = true }));
        Assert.Equal(
            WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Alt, baseContext with { IsRepeat = true }));
        Assert.Equal(
            WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Control | ShortcutModifiers.Alt, baseContext));
        Assert.Equal(
            WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Enter, ShortcutModifiers.Alt | ShortcutModifiers.Shift, baseContext));

        // Other Alt+key combinations remain None so OS/window shortcuts (e.g. Alt+Space) are never swallowed
        foreach (var otherKey in new[] { ShortcutKey.Space, ShortcutKey.F, ShortcutKey.D, ShortcutKey.Left, ShortcutKey.F11, ShortcutKey.Escape })
        {
            Assert.Equal(
                WindowShortcutAction.None,
                WindowShortcutResolver.Resolve(otherKey, ShortcutModifiers.Alt, baseContext));
        }
    }

    private static string ExtractSlice(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Start marker not found: {startMarker}");
        var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.True(end > start, $"End marker not found after '{startMarker}': {endMarker}");
        return source[start..end];
    }

    private static string ExtractBalancedBlock(string source, int openBraceIndex)
    {
        Assert.True(openBraceIndex >= 0 && openBraceIndex < source.Length && source[openBraceIndex] == '{',
            "Expected valid opening brace index.");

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
