using System.Text.RegularExpressions;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class MiniPlayerHostAndMainWindowContractTests
{
    private static readonly Regex ForbiddenUsingRegex = new(
        @"^\s*using\s+DPlayer\.Views(?:\.(?:Controls|Dialogs|DesktopLyrics))?\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex NamespaceDeclRegex = new(
        @"^\s*namespace\s+DPlayer\.Views\.MiniPlayer\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    [Fact]
    public void MiniPlayerWindowHost_RespectsNamespaceIsolationSignatureAndLazyCreationContracts()
    {
        var path = ResolveRepoFile("Views/MiniPlayer/MiniPlayerWindowHost.cs");
        Assert.True(File.Exists(path), $"Expected file to exist: {path}");

        var code = File.ReadAllText(path);

        Assert.True(NamespaceDeclRegex.IsMatch(code),
            "MiniPlayerWindowHost.cs must declare 'namespace DPlayer.Views.MiniPlayer;'.");
        Assert.False(ForbiddenUsingRegex.IsMatch(code),
            "MiniPlayerWindowHost.cs must NOT import DPlayer.Views, Controls, Dialogs, or DesktopLyrics.");
        Assert.Contains("internal sealed class MiniPlayerWindowHost : IDisposable", code, StringComparison.Ordinal);
        Assert.Contains(
            "public MiniPlayerWindowHost(Window mainWindow, MainViewModel vm, Func<bool> hasOpenModalChild, Action restoreMainWindow)",
            code,
            StringComparison.Ordinal);

        Assert.Contains("ArgumentNullException.ThrowIfNull(mainWindow);", code, StringComparison.Ordinal);
        Assert.Contains("ArgumentNullException.ThrowIfNull(vm);", code, StringComparison.Ordinal);
        Assert.Contains("ArgumentNullException.ThrowIfNull(hasOpenModalChild);", code, StringComparison.Ordinal);
        Assert.Contains("ArgumentNullException.ThrowIfNull(restoreMainWindow);", code, StringComparison.Ordinal);

        var ctorBody = ExtractSlice(code, "public MiniPlayerWindowHost(", "public void Dispose()");
        Assert.DoesNotContain("new MiniPlayerWindow(", ctorBody, StringComparison.Ordinal);
        Assert.Contains("_mainWindow.StateChanged += OnMainWindowStateChanged;", ctorBody, StringComparison.Ordinal);
        Assert.Contains("_vm.MiniPlayer.StateChanged += OnMiniPlayerStateChanged;", ctorBody, StringComparison.Ordinal);
        Assert.Contains("_vm.MiniPlayer.BoundsResetRequested += OnBoundsResetRequested;", ctorBody, StringComparison.Ordinal);
        Assert.Contains("_vm.MiniPlayer.MinimizeMainWindowRequested += OnMinimizeMainWindowRequested;", ctorBody, StringComparison.Ordinal);
        Assert.Contains("_vm.MiniPlayer.RestoreMainWindowRequested += OnRestoreMainWindowRequested;", ctorBody, StringComparison.Ordinal);
        Assert.Contains("SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;", ctorBody, StringComparison.Ordinal);

        var syncBody = ExtractSlice(code, "private void SyncVisibility()", "private MiniPlayerWindow EnsureMiniWindow()");
        Assert.Contains("if (!_vm.MiniPlayer.IsOpen)", syncBody, StringComparison.Ordinal);
        var flushOnHideIdx = syncBody.IndexOf("FlushPendingPosition();", StringComparison.Ordinal);
        var hideIdx = syncBody.IndexOf(".Hide();", StringComparison.Ordinal);
        Assert.True(flushOnHideIdx >= 0 && hideIdx > flushOnHideIdx,
            "SyncVisibility() must flush pending dragged position before hiding MiniPlayerWindow.");
        Assert.Contains("EnsureMiniWindow()", syncBody, StringComparison.Ordinal);
        Assert.Contains("AttachViewModel(_vm)", syncBody, StringComparison.Ordinal);

        var ensureBody = ExtractSlice(code, "private MiniPlayerWindow EnsureMiniWindow()", "private void DisposeMiniWindow()");
        Assert.Contains("new MiniPlayerWindow()", ensureBody, StringComparison.Ordinal);
        Assert.Contains("window.RestoreRequested += OnWindowRestoreRequested;", ensureBody, StringComparison.Ordinal);
        Assert.Contains("window.DismissRequested += OnWindowDismissRequested;", ensureBody, StringComparison.Ordinal);
        Assert.Contains("window.UserPositionChanged += OnUserPositionChanged;", ensureBody, StringComparison.Ordinal);
        Assert.Contains("_vm.ExitMiniPlayerAndRestore()", code, StringComparison.Ordinal);
        Assert.Contains("_vm.DismissMiniPlayer()", code, StringComparison.Ordinal);
    }

    [Fact]
    public void MiniPlayerWindowHost_GuardsProgrammaticMinimizeFromFullscreenAndRelaysMutualExclusion()
    {
        var path = ResolveRepoFile("Views/MiniPlayer/MiniPlayerWindowHost.cs");
        Assert.True(File.Exists(path), $"Expected file to exist: {path}");

        var code = File.ReadAllText(path);

        var minimizeBody = ExtractSlice(
            code,
            "private void OnMinimizeMainWindowRequested()",
            "private void OnRestoreMainWindowRequested()");
        var guardTrueIdx = minimizeBody.IndexOf("_isProgrammaticMinimize = true;", StringComparison.Ordinal);
        var tryIdx = minimizeBody.IndexOf("try", guardTrueIdx >= 0 ? guardTrueIdx : 0, StringComparison.Ordinal);
        var closeNowPlayingIdx = minimizeBody.IndexOf("_vm.CloseNowPlaying();", StringComparison.Ordinal);
        var windowMinimizeIdx = minimizeBody.IndexOf("_mainWindow.WindowState = WindowState.Minimized;", StringComparison.Ordinal);
        var setBackgroundedIdx = minimizeBody.IndexOf(
            "_vm.SetMainWindowBackgrounded(!_mainWindow.IsVisible || _mainWindow.WindowState == WindowState.Minimized);",
            StringComparison.Ordinal);
        var finallyIdx = minimizeBody.IndexOf("finally", StringComparison.Ordinal);
        var guardFalseIdx = minimizeBody.IndexOf("_isProgrammaticMinimize = false;", finallyIdx >= 0 ? finallyIdx : 0, StringComparison.Ordinal);

        Assert.True(
            guardTrueIdx >= 0
            && tryIdx > guardTrueIdx
            && closeNowPlayingIdx > tryIdx
            && windowMinimizeIdx > closeNowPlayingIdx
            && setBackgroundedIdx > windowMinimizeIdx
            && finallyIdx > setBackgroundedIdx
            && guardFalseIdx > finallyIdx,
            "OnMinimizeMainWindowRequested must wrap CloseNowPlaying() + WindowState.Minimized + SetMainWindowBackgrounded inside _isProgrammaticMinimize try/finally.");
        Assert.Contains("if (_vm.IsNowPlayingOpen)", minimizeBody, StringComparison.Ordinal);
        Assert.Contains("if (_mainWindow.IsVisible && _mainWindow.WindowState != WindowState.Minimized)", minimizeBody, StringComparison.Ordinal);

        var stateChangedBody = ExtractSlice(
            code,
            "private void OnMainWindowStateChanged(",
            "private void OnMiniPlayerStateChanged()");
        Assert.Contains("if (_mainWindow.WindowState == WindowState.Minimized)", stateChangedBody, StringComparison.Ordinal);
        Assert.Contains("_vm.SetMainWindowBackgrounded(true);", stateChangedBody, StringComparison.Ordinal);
        Assert.Contains("_vm.MiniPlayer.NotifyMainWindowMinimized(_isProgrammaticMinimize, _hasOpenModalChild());", stateChangedBody, StringComparison.Ordinal);
        Assert.Contains("if (!_isProgrammaticMinimize && _mainWindow.IsVisible && _mainWindow.WindowState != WindowState.Minimized)", stateChangedBody, StringComparison.Ordinal);
        Assert.Contains("_vm.SetMainWindowBackgrounded(false);", stateChangedBody, StringComparison.Ordinal);
        Assert.Contains("_vm.MiniPlayer.NotifyMainWindowRestored();", stateChangedBody, StringComparison.Ordinal);

        var hiddenToTrayBody = ExtractSlice(
            code,
            "public void NotifyMainWindowHiddenToTray()",
            "public void NotifyMainWindowRestored()");
        Assert.Contains("_vm.SetMainWindowBackgrounded(true);", hiddenToTrayBody, StringComparison.Ordinal);
        Assert.DoesNotContain("EnterMiniMode", hiddenToTrayBody, StringComparison.Ordinal);
        Assert.DoesNotContain("EnterMiniPlayer", hiddenToTrayBody, StringComparison.Ordinal);
        Assert.DoesNotContain("NotifyMainWindowMinimized", hiddenToTrayBody, StringComparison.Ordinal);

        var restoredBody = ExtractSlice(
            code,
            "public void NotifyMainWindowRestored()",
            "private void OnMainWindowStateChanged(");
        Assert.Contains("_vm.SetMainWindowBackgrounded(false);", restoredBody, StringComparison.Ordinal);
        Assert.Contains("_vm.MiniPlayer.NotifyMainWindowRestored();", restoredBody, StringComparison.Ordinal);
    }

    [Fact]
    public void MiniPlayerWindowHost_DebouncesPosition400msFlushesBeforeCloseAndCleansUpDeterministically()
    {
        var path = ResolveRepoFile("Views/MiniPlayer/MiniPlayerWindowHost.cs");
        Assert.True(File.Exists(path), $"Expected file to exist: {path}");

        var code = File.ReadAllText(path);

        Assert.Contains("TimeSpan.FromMilliseconds(400)", code, StringComparison.Ordinal);
        Assert.Contains("MiniPlayerLayoutPolicy.ResolveBounds(", code, StringComparison.Ordinal);
        Assert.Contains("UpdateSavedPosition(", code, StringComparison.Ordinal);
        Assert.Contains("persist: true", code, StringComparison.Ordinal);

        var disposeBody = ExtractSlice(code, "public void Dispose()", "public void NotifyMainWindowHiddenToTray()");
        Assert.Contains("if (_disposed) return;", disposeBody, StringComparison.Ordinal);
        Assert.Contains("_disposed = true;", disposeBody, StringComparison.Ordinal);
        Assert.Contains("_positionSaveTimer.Stop();", disposeBody, StringComparison.Ordinal);
        Assert.Contains("_positionSaveTimer.Tick -= OnPositionSaveTimerTick;", disposeBody, StringComparison.Ordinal);
        Assert.Contains("_mainWindow.StateChanged -= OnMainWindowStateChanged;", disposeBody, StringComparison.Ordinal);
        Assert.Contains("_vm.MiniPlayer.StateChanged -= OnMiniPlayerStateChanged;", disposeBody, StringComparison.Ordinal);
        Assert.Contains("_vm.MiniPlayer.BoundsResetRequested -= OnBoundsResetRequested;", disposeBody, StringComparison.Ordinal);
        Assert.Contains("_vm.MiniPlayer.MinimizeMainWindowRequested -= OnMinimizeMainWindowRequested;", disposeBody, StringComparison.Ordinal);
        Assert.Contains("_vm.MiniPlayer.RestoreMainWindowRequested -= OnRestoreMainWindowRequested;", disposeBody, StringComparison.Ordinal);
        Assert.Contains("SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;", disposeBody, StringComparison.Ordinal);

        var flushIdx = disposeBody.IndexOf("FlushPendingPosition();", StringComparison.Ordinal);
        var teardownIdx = disposeBody.IndexOf("DisposeMiniWindow();", StringComparison.Ordinal);
        Assert.True(flushIdx >= 0 && teardownIdx > flushIdx,
            "Dispose() must flush pending position before disposing MiniPlayerWindow.");

        var disposeWindowBody = ExtractSlice(code, "private void DisposeMiniWindow()", "private void OnPositionSaveTimerTick(");
        Assert.Contains("window.RestoreRequested -= OnWindowRestoreRequested;", disposeWindowBody, StringComparison.Ordinal);
        Assert.Contains("window.DismissRequested -= OnWindowDismissRequested;", disposeWindowBody, StringComparison.Ordinal);
        Assert.Contains("window.UserPositionChanged -= OnUserPositionChanged;", disposeWindowBody, StringComparison.Ordinal);
        var applyCloseIdx = disposeWindowBody.IndexOf("window.ApplyHostClose();", StringComparison.Ordinal);
        var closeIdx = disposeWindowBody.IndexOf("window.Close();", StringComparison.Ordinal);
        Assert.True(applyCloseIdx >= 0 && closeIdx > applyCloseIdx,
            "DisposeMiniWindow() must call ApplyHostClose() before Close().");

        var displayChangedBody = ExtractSlice(code, "private void OnDisplaySettingsChanged(", "private void SyncVisibility()");
        Assert.Contains("if (_disposed) return;", displayChangedBody, StringComparison.Ordinal);
        Assert.Contains("_dispatcher.CheckAccess()", displayChangedBody, StringComparison.Ordinal);
        Assert.Contains("_dispatcher.BeginInvoke(", displayChangedBody, StringComparison.Ordinal);
        Assert.Contains("ReclampBounds()", displayChangedBody, StringComparison.Ordinal);
    }

    [Fact]
    public void MainWindow_WiresMiniPlayerPartialRelayShortcutAndDisposesStrictlyAfterCloseToTrayGuard()
    {
        var partialPath = ResolveRepoFile("Views/MainWindow.MiniPlayer.cs");
        Assert.True(File.Exists(partialPath), $"Expected file to exist: {partialPath}");

        var partialCode = File.ReadAllText(partialPath);
        Assert.Contains("using DPlayer.Views.MiniPlayer;", partialCode, StringComparison.Ordinal);
        Assert.Contains("namespace DPlayer.Views;", partialCode, StringComparison.Ordinal);
        Assert.Contains("public partial class MainWindow", partialCode, StringComparison.Ordinal);
        Assert.Contains("private MiniPlayerWindowHost? _miniPlayerHost;", partialCode, StringComparison.Ordinal);
        Assert.Contains(
            "_miniPlayerHost = new MiniPlayerWindowHost(this, _vm, () => HasOpenModalChild, RestoreFromTray);",
            partialCode,
            StringComparison.Ordinal);
        Assert.Contains("_miniPlayerHost?.NotifyMainWindowRestored();", partialCode, StringComparison.Ordinal);
        Assert.Contains("_miniPlayerHost?.NotifyMainWindowHiddenToTray();", partialCode, StringComparison.Ordinal);
        Assert.Contains("_miniPlayerHost?.Dispose();", partialCode, StringComparison.Ordinal);
        Assert.Contains("_miniPlayerHost = null;", partialCode, StringComparison.Ordinal);

        var mainPath = ResolveRepoFile("Views/MainWindow.xaml.cs");
        var lines = File.ReadAllLines(mainPath);
        var code = string.Join('\n', lines);

        Assert.True(lines.Length <= 575,
            $"Views/MainWindow.xaml.cs must stay <= 575 LOC (actual: {lines.Length}).");

        Assert.Contains("InitializeMiniPlayerHost();", code, StringComparison.Ordinal);

        var restoreBody = ExtractSlice(code, "internal void RestoreFromTray()", "internal void RequestExit()");
        Assert.Contains("NotifyMiniPlayerMainWindowRestored();", restoreBody, StringComparison.Ordinal);

        var dispatchBody = ExtractSlice(code, "private void DispatchShortcut(", "private void OpenSettingsDialog()");
        Assert.Contains("case WindowShortcutAction.EnterMiniPlayer:", dispatchBody, StringComparison.Ordinal);
        Assert.Contains("_vm.EnterMiniPlayer();", dispatchBody, StringComparison.Ordinal);

        var closingBody = ExtractSlice(code, "private async void Window_Closing(", "private Rect? ResolveBoundsToPersist()");
        var closeToTrayIdx = closingBody.IndexOf("if (!_exitRequested && !_isClosing && _vm.Player.CloseToTray)", StringComparison.Ordinal);
        var notifyTrayIdx = closingBody.IndexOf("NotifyMiniPlayerMainWindowHiddenToTray();", closeToTrayIdx >= 0 ? closeToTrayIdx : 0, StringComparison.Ordinal);
        var hideReturnIdx = closingBody.IndexOf("Hide();\n            return;", closeToTrayIdx >= 0 ? closeToTrayIdx : 0, StringComparison.Ordinal);
        var disposeIdx = closingBody.IndexOf("DisposeMiniPlayerHost();", StringComparison.Ordinal);
        var cleanupIdx = closingBody.IndexOf("await _vm.CleanupAsync();", StringComparison.Ordinal);

        Assert.True(
            closeToTrayIdx >= 0
            && notifyTrayIdx > closeToTrayIdx
            && hideReturnIdx > notifyTrayIdx,
            "Window_Closing CloseToTray branch must call NotifyMiniPlayerMainWindowHiddenToTray() immediately before 'Hide(); return;'.");
        Assert.True(
            disposeIdx > hideReturnIdx && cleanupIdx > disposeIdx,
            "Window_Closing must dispose MiniPlayerWindowHost strictly AFTER the CloseToTray early return and BEFORE _vm.CleanupAsync().");
    }

    private static string ExtractSlice(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Start marker not found: {startMarker}");
        var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.True(end > start, $"End marker not found after '{startMarker}': {endMarker}");
        return source[start..end];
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

        throw new DirectoryNotFoundException($"Could not locate repository root starting from {AppContext.BaseDirectory}");
    }
}
