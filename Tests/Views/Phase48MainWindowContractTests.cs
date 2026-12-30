using System.Text.RegularExpressions;
using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class Phase48MainWindowContractTests
{
    private static readonly Regex ViewsNamespaceDeclRegex = new(
        @"^\s*namespace\s+DPlayer\.Views\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    [Fact]
    public void MainWindowCodeBehind_StaysWithin575Loc_AndWiresPhase48ShortcutsAndLocateBridge()
    {
        var mainPath = ResolveRepoFile("Views/MainWindow.xaml.cs");
        Assert.True(File.Exists(mainPath), $"Expected file to exist: {mainPath}");

        var lines = File.ReadAllLines(mainPath);
        Assert.True(
            lines.Length <= 575,
            $"Views/MainWindow.xaml.cs must stay <= 575 LOC (actual: {lines.Length}).");

        var code = string.Join('\n', lines);

        var ctorBody = ExtractSlice(code, "public MainWindow(", "private void OnMainViewModelPropertyChanged(");
        var initMiniIdx = ctorBody.IndexOf("InitializeMiniPlayerHost();", StringComparison.Ordinal);
        var initLocateIdx = ctorBody.IndexOf("InitializeLocateBridge();", StringComparison.Ordinal);
        Assert.True(
            initMiniIdx >= 0 && initLocateIdx > initMiniIdx,
            "MainWindow constructor must call InitializeLocateBridge() right after InitializeMiniPlayerHost().");

        var closingBody = ExtractSlice(code, "private async void Window_Closing(", "private Rect? ResolveBoundsToPersist()");
        var hideReturnIdx = closingBody.IndexOf("Hide();\n            return;", StringComparison.Ordinal);
        var disposeMiniIdx = closingBody.IndexOf("DisposeMiniPlayerHost();", StringComparison.Ordinal);
        var disposeLocateIdx = closingBody.IndexOf("DisposeLocateBridge();", StringComparison.Ordinal);
        var cleanupIdx = closingBody.IndexOf("await _vm.CleanupAsync();", StringComparison.Ordinal);
        Assert.True(
            hideReturnIdx >= 0
            && disposeMiniIdx > hideReturnIdx
            && disposeLocateIdx > disposeMiniIdx
            && cleanupIdx > disposeLocateIdx,
            "Window_Closing must call DisposeLocateBridge() strictly after CloseToTray early return and DisposeMiniPlayerHost(), and before CleanupAsync().");

        var keyDownBody = ExtractSlice(
            code,
            "private void MainWindow_PreviewKeyDown(",
            "private static ShortcutKey MapKey(");
        Assert.Contains(
            "IsPlaylistFilterExpanded: _vm.Playlists.ViewedPlaylist?.IsFilterBoxExpanded == true",
            keyDownBody,
            StringComparison.Ordinal);

        var mapKeyBody = ExtractSlice(
            code,
            "private static ShortcutKey MapKey(",
            "private void DispatchShortcut(");
        Assert.Contains("Key.J => ShortcutKey.J,", mapKeyBody, StringComparison.Ordinal);

        var dispatchBody = ExtractSlice(
            code,
            "private void DispatchShortcut(",
            "private void OpenSettingsDialog()");
        Assert.Contains(
            "case WindowShortcutAction.FocusPlaylistFilter: PlaylistPanel.FocusFilter(); break;",
            dispatchBody,
            StringComparison.Ordinal);
        Assert.Contains(
            "case WindowShortcutAction.ClearOrClosePlaylistFilter: PlaylistPanel.ClearOrCloseFilterFromShortcut(); break;",
            dispatchBody,
            StringComparison.Ordinal);
        Assert.Contains(
            "case WindowShortcutAction.LocateCurrentTrack: _vm.LocateCurrentTrack(); break;",
            dispatchBody,
            StringComparison.Ordinal);
    }

    [Fact]
    public void MainWindowLocatePartial_SubscribesSafelyAndDispatchesAllLocateKindsOnLoadedPriority()
    {
        var partialPath = ResolveRepoFile("Views/MainWindow.Locate.cs");
        Assert.True(File.Exists(partialPath), $"Expected file to exist: {partialPath}");

        var code = File.ReadAllText(partialPath);
        Assert.True(
            ViewsNamespaceDeclRegex.IsMatch(code),
            "MainWindow.Locate.cs must declare file-scoped 'namespace DPlayer.Views;'.");
        Assert.Contains("public partial class MainWindow", code, StringComparison.Ordinal);
        Assert.Contains("private bool _locateBridgeSubscribed;", code, StringComparison.Ordinal);

        var initBody = ExtractMethodBody(code, "private void InitializeLocateBridge()");
        Assert.Contains("if (_locateBridgeSubscribed)", initBody, StringComparison.Ordinal);
        Assert.Contains("_vm.LocateExecuted += OnLocateExecuted;", initBody, StringComparison.Ordinal);
        Assert.Contains("_locateBridgeSubscribed = true;", initBody, StringComparison.Ordinal);

        var disposeBody = ExtractMethodBody(code, "private void DisposeLocateBridge()");
        Assert.Contains("if (!_locateBridgeSubscribed)", disposeBody, StringComparison.Ordinal);
        Assert.Contains("_vm.LocateExecuted -= OnLocateExecuted;", disposeBody, StringComparison.Ordinal);
        Assert.Contains("_locateBridgeSubscribed = false;", disposeBody, StringComparison.Ordinal);

        var handlerBody = ExtractMethodBody(code, "private void OnLocateExecuted(CurrentTrackLocateResult result)");
        var outerClosingIdx = handlerBody.IndexOf("if (_isClosing", StringComparison.Ordinal);
        var beginInvokeIdx = handlerBody.IndexOf("Dispatcher.BeginInvoke(", StringComparison.Ordinal);
        var loadedPriorityIdx = handlerBody.IndexOf("DispatcherPriority.Loaded", StringComparison.Ordinal);
        var innerClosingIdx = handlerBody.IndexOf("if (_isClosing)", loadedPriorityIdx >= 0 ? loadedPriorityIdx : 0, StringComparison.Ordinal);

        Assert.True(
            outerClosingIdx >= 0
            && beginInvokeIdx > outerClosingIdx
            && loadedPriorityIdx > beginInvokeIdx
            && innerClosingIdx > loadedPriorityIdx,
            "OnLocateExecuted must guard _isClosing both before and inside Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ...).");

        var loadedSwitchBody = ExtractSlice(handlerBody, "switch (result.Kind)", "});");
        var playlistCase = ExtractSlice(loadedSwitchBody, "case CurrentTrackLocateKind.PlaylistTrack:", "break;");
        AssertGuardPrecedesCall(
            playlistCase,
            "if (!_vm.IsLibraryViewActive && ReferenceEquals(_vm.Playlists.ViewedPlaylist, result.Playlist))",
            "PlaylistPanel.ScrollAndFlashQueueTrack(result.TrackIndex);",
            "PlaylistTrack");

        var libraryCase = ExtractSlice(loadedSwitchBody, "case CurrentTrackLocateKind.LibraryAlbumTrack:", "break;");
        AssertGuardPrecedesCall(
            libraryCase,
            "if (_vm.IsLibraryViewActive && _vm.Library.IsAlbumDetailPage && ReferenceEquals(_vm.Library.SelectedAlbum, result.Album))",
            "LibraryPanel.ScrollAndFlashAlbumTrack(result.TrackIndex);",
            "LibraryAlbumTrack");

        var fallbackCase = ExtractSlice(loadedSwitchBody, "case CurrentTrackLocateKind.OpenPlayQueueFallback:", "break;");
        AssertGuardPrecedesCall(
            fallbackCase,
            "if (_vm.IsPlayQueueOpen)",
            "PlayQueueDrawerOverlay.FlashNowPlayingCard();",
            "OpenPlayQueueFallback");
    }

    private static void AssertGuardPrecedesCall(string caseSlice, string expectedGuard, string expectedCall, string caseName)
    {
        var guardIdx = caseSlice.IndexOf(expectedGuard, StringComparison.Ordinal);
        var callIdx = caseSlice.IndexOf(expectedCall, StringComparison.Ordinal);
        Assert.True(
            guardIdx >= 0 && callIdx > guardIdx,
            $"Case {caseName} must verify stale-context guard '{expectedGuard}' before calling '{expectedCall}'.");
    }

    [Fact]
    public void WindowShortcutResolver_RoutesCtrlFSplitCtrlJAndEscFilterLayerInExpectedOrder()
    {
        var baseContext = new ShortcutFocusContext(
            IsBlockedByModalOrMenu: false,
            IsTextInputFocused: false,
            IsSliderFocused: false,
            IsSpaceConsumerFocused: false,
            IsLibraryViewActive: false,
            IsRepeat: false,
            IsPlayQueueOpen: false,
            IsNowPlayingOpen: false,
            IsPlaylistFilterExpanded: false);

        // Ctrl+F splits cleanly between Library search and Playlist filter; blocked when NowPlaying overlay is open
        Assert.Equal(
            WindowShortcutAction.FocusPlaylistFilter,
            WindowShortcutResolver.Resolve(ShortcutKey.F, ShortcutModifiers.Control, baseContext));
        Assert.Equal(
            WindowShortcutAction.FocusPlaylistFilter,
            WindowShortcutResolver.Resolve(ShortcutKey.F, ShortcutModifiers.Control, baseContext with { IsTextInputFocused = true }));
        Assert.Equal(
            WindowShortcutAction.FocusLibrarySearch,
            WindowShortcutResolver.Resolve(ShortcutKey.F, ShortcutModifiers.Control, baseContext with { IsLibraryViewActive = true }));
        Assert.Equal(
            WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.F, ShortcutModifiers.Control, baseContext with { IsNowPlayingOpen = true }));

        // Ctrl+J works across views when unblocked and not repeating
        Assert.Equal(
            WindowShortcutAction.LocateCurrentTrack,
            WindowShortcutResolver.Resolve(ShortcutKey.J, ShortcutModifiers.Control, baseContext));
        Assert.Equal(
            WindowShortcutAction.LocateCurrentTrack,
            WindowShortcutResolver.Resolve(ShortcutKey.J, ShortcutModifiers.Control, baseContext with { IsLibraryViewActive = true, IsNowPlayingOpen = true }));
        Assert.Equal(
            WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.J, ShortcutModifiers.Control, baseContext with { IsBlockedByModalOrMenu = true }));
        Assert.Equal(
            WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.J, ShortcutModifiers.Control, baseContext with { IsRepeat = true }));

        // Esc layering: PlayQueue -> NowPlaying -> PlaylistFilter -> None
        var filterExpanded = baseContext with { IsPlaylistFilterExpanded = true };
        Assert.Equal(
            WindowShortcutAction.ClearOrClosePlaylistFilter,
            WindowShortcutResolver.Resolve(ShortcutKey.Escape, ShortcutModifiers.None, filterExpanded));
        Assert.Equal(
            WindowShortcutAction.CloseNowPlaying,
            WindowShortcutResolver.Resolve(ShortcutKey.Escape, ShortcutModifiers.None, filterExpanded with { IsNowPlayingOpen = true }));
        Assert.Equal(
            WindowShortcutAction.ClosePlayQueue,
            WindowShortcutResolver.Resolve(ShortcutKey.Escape, ShortcutModifiers.None, filterExpanded with { IsNowPlayingOpen = true, IsPlayQueueOpen = true }));
        Assert.Equal(
            WindowShortcutAction.None,
            WindowShortcutResolver.Resolve(ShortcutKey.Escape, ShortcutModifiers.None, filterExpanded with { IsLibraryViewActive = true }));
    }

    private static string ExtractMethodBody(string source, string signature)
    {
        var idx = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(idx >= 0, $"Method signature not found: {signature}");
        var openBrace = source.IndexOf('{', idx);
        return ExtractBalancedBlock(source, openBrace);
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
