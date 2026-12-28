using System.Text.RegularExpressions;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class DesktopLyricsHostAndMainWindowContractTests
{
    private static readonly Regex ForbiddenUsingRegex = new(
        @"^\s*using\s+DPlayer\.Views(?:\.(?:Controls|Dialogs))?\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex NamespaceDeclRegex = new(
        @"^\s*namespace\s+DPlayer\.Views\.DesktopLyrics\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    [Fact]
    public void DesktopLyricsWindowHost_RespectsNamespaceIsolationAndLazyCreationContracts()
    {
        var path = ResolveRepoFile("Views/DesktopLyrics/DesktopLyricsWindowHost.cs");
        Assert.True(File.Exists(path), $"Expected file to exist: {path}");

        var code = File.ReadAllText(path);

        Assert.True(NamespaceDeclRegex.IsMatch(code),
            "DesktopLyricsWindowHost.cs must declare 'namespace DPlayer.Views.DesktopLyrics;'.");
        Assert.False(ForbiddenUsingRegex.IsMatch(code),
            "DesktopLyricsWindowHost.cs must NOT import DPlayer.Views, DPlayer.Views.Controls, or DPlayer.Views.Dialogs.");
        Assert.Contains("internal sealed class DesktopLyricsWindowHost : IDisposable", code, StringComparison.Ordinal);
        Assert.Contains("ArgumentNullException.ThrowIfNull(vm);", code, StringComparison.Ordinal);
        Assert.Contains("Dispatcher.CurrentDispatcher", code, StringComparison.Ordinal);

        // Constructor must not eagerly construct floating windows.
        var ctorBody = ExtractSlice(code, "public DesktopLyricsWindowHost(", "public void Dispose()");
        Assert.DoesNotContain("new DesktopLyricsWindow(", ctorBody, StringComparison.Ordinal);
        Assert.DoesNotContain("new DesktopLyricsUnlockWindow(", ctorBody, StringComparison.Ordinal);

        // Window instantiation must stay inside lazy helpers gated on visibility / unlock delay.
        var syncBody = ExtractSlice(code, "private void SyncVisibilityAndContent()", "private DesktopLyricsWindow EnsureLyricsWindow()");
        Assert.Contains("if (!_vm.DesktopLyrics.IsEffectiveVisible)", syncBody, StringComparison.Ordinal);
        Assert.Contains("StopHoverMonitorAndHideUnlock();", syncBody, StringComparison.Ordinal);
        Assert.Contains("EnsureLyricsWindow()", syncBody, StringComparison.Ordinal);

        // Snapshot & layout policy bindings must wire to Core resolvers and actual MainViewModel methods.
        Assert.Contains("DesktopLyricsLineResolver.Resolve(", code, StringComparison.Ordinal);
        Assert.Contains("DesktopLyricsLayoutPolicy.ResolveBounds(", code, StringComparison.Ordinal);
        Assert.Contains("_vm.PreviousTrack()", code, StringComparison.Ordinal);
        Assert.Contains("_vm.TogglePlayPause()", code, StringComparison.Ordinal);
        Assert.Contains("_vm.NextTrack()", code, StringComparison.Ordinal);
        Assert.Contains("_vm.DesktopLyrics.StepFontSize(", code, StringComparison.Ordinal);
        Assert.Contains("_vm.DesktopLyrics.SetLocked(true)", code, StringComparison.Ordinal);
        Assert.Contains("_vm.DesktopLyrics.SetLocked(false)", code, StringComparison.Ordinal);
        Assert.Contains("_vm.DesktopLyrics.SetEnabled(false)", code, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopLyricsWindowHost_Implements80msPhysicalPixelHoverMonitorWithDpiScaledBridge()
    {
        var path = ResolveRepoFile("Views/DesktopLyrics/DesktopLyricsWindowHost.cs");
        Assert.True(File.Exists(path), $"Expected file to exist: {path}");

        var code = File.ReadAllText(path);

        Assert.Contains("TimeSpan.FromMilliseconds(80)", code, StringComparison.Ordinal);
        Assert.Contains("LockedHoverProbeState", code, StringComparison.Ordinal);
        Assert.Contains("DesktopLyricsWin32Interop.TryGetCursorPhysicalPoint(", code, StringComparison.Ordinal);
        Assert.Contains("DesktopLyricsWin32Interop.TryGetWindowPhysicalRect(", code, StringComparison.Ordinal);
        Assert.Contains("VisualTreeHelper.GetDpi(_lyricsWindow).DpiScaleY", code, StringComparison.Ordinal);
        Assert.Contains("Math.Max(8, (int)Math.Ceiling(8.0 *", code, StringComparison.Ordinal);
        Assert.Contains("PhysicalRect.IsPointInHoverZone(", code, StringComparison.Ordinal);
        Assert.Contains("_hoverProbeState.EvaluateTick(", code, StringComparison.Ordinal);
        Assert.Contains("Stopwatch.GetTimestamp()", code, StringComparison.Ordinal);
        Assert.Contains("Stopwatch.Frequency", code, StringComparison.Ordinal);

        // Hover timer must run strictly while IsEffectiveVisible && IsLocked.
        Assert.Contains("_vm.DesktopLyrics.IsEffectiveVisible && _vm.DesktopLyrics.IsLocked", code, StringComparison.Ordinal);
        var stopHelper = ExtractSlice(code, "private void StopHoverMonitorAndHideUnlock()", "private void HideUnlockWindow()");
        Assert.Contains("_hoverTimer.Stop();", stopHelper, StringComparison.Ordinal);
        Assert.Contains("_hoverProbeState.Reset();", stopHelper, StringComparison.Ordinal);
        Assert.Contains("HideUnlockWindow();", stopHelper, StringComparison.Ordinal);

        var tickBody = ExtractSlice(code, "private void OnHoverTimerTick(", "private void OnBoundsSaveTimerTick(");
        Assert.Contains("EnsureUnlockWindow()", tickBody, StringComparison.Ordinal);
        Assert.Contains("PositionAbove(_lyricsWindow)", tickBody, StringComparison.Ordinal);
        Assert.Contains("HideUnlockWindow()", tickBody, StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopLyricsWindowHost_DebouncesBounds400msFlushesAndCleansUpDeterministically()
    {
        var path = ResolveRepoFile("Views/DesktopLyrics/DesktopLyricsWindowHost.cs");
        Assert.True(File.Exists(path), $"Expected file to exist: {path}");

        var code = File.ReadAllText(path);

        Assert.Contains("TimeSpan.FromMilliseconds(400)", code, StringComparison.Ordinal);
        Assert.Contains("UpdateSavedBounds(", code, StringComparison.Ordinal);
        Assert.Contains("persist: true", code, StringComparison.Ordinal);
        Assert.Contains("SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;", code, StringComparison.Ordinal);
        Assert.Contains("INotifyCollectionChanged", code, StringComparison.Ordinal);

        // Dispose must be idempotent, stop timers, flush pending bounds before closing windows,
        // unsubscribe every event including static SystemEvents.DisplaySettingsChanged, and call ApplyHostClose().
        var disposeBody = ExtractSlice(code, "public void Dispose()", "private void OnDesktopLyricsStateChanged()");
        Assert.Contains("if (_disposed) return;", disposeBody, StringComparison.Ordinal);
        Assert.Contains("_disposed = true;", disposeBody, StringComparison.Ordinal);

        var flushIdx = disposeBody.IndexOf("FlushPendingBounds();", StringComparison.Ordinal);
        var teardownUnlockIdx = disposeBody.IndexOf("DisposeUnlockWindow();", StringComparison.Ordinal);
        var teardownLyricsIdx = disposeBody.IndexOf("DisposeLyricsWindow();", StringComparison.Ordinal);
        Assert.True(flushIdx >= 0 && teardownUnlockIdx > flushIdx && teardownLyricsIdx > flushIdx,
            "Dispose() must flush pending bounds before disposing floating windows.");

        Assert.Contains("_hoverTimer.Stop();", disposeBody, StringComparison.Ordinal);
        Assert.Contains("_boundsSaveTimer.Stop();", disposeBody, StringComparison.Ordinal);
        Assert.Contains("_vm.DesktopLyrics.StateChanged -= OnDesktopLyricsStateChanged;", disposeBody, StringComparison.Ordinal);
        Assert.Contains("_vm.DesktopLyrics.BoundsResetRequested -= OnBoundsResetRequested;", disposeBody, StringComparison.Ordinal);
        Assert.Contains("_vm.Player.PropertyChanged -= OnPlayerPropertyChanged;", disposeBody, StringComparison.Ordinal);
        Assert.Contains("DetachLyricItemsCollection();", disposeBody, StringComparison.Ordinal);
        Assert.Contains("SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;", disposeBody, StringComparison.Ordinal);

        var disposeUnlockBody = ExtractSlice(code, "private void DisposeUnlockWindow()", "private void DisposeLyricsWindow()");
        Assert.Contains(".ApplyHostClose();", disposeUnlockBody, StringComparison.Ordinal);
        Assert.Contains(".Close();", disposeUnlockBody, StringComparison.Ordinal);

        var disposeLyricsBody = ExtractSlice(code, "private void DisposeLyricsWindow()", "private DesktopLyricsSnapshot");
        Assert.Contains(".ApplyHostClose();", disposeLyricsBody, StringComparison.Ordinal);
        Assert.Contains(".Close();", disposeLyricsBody, StringComparison.Ordinal);

        // DisplaySettingsChanged must marshal to UI dispatcher and re-clamp without leaking.
        var displayChangedBody = ExtractSlice(code, "private void OnDisplaySettingsChanged(", "private void OnLyricItemsCollectionChanged(");
        Assert.Contains("if (_disposed) return;", displayChangedBody, StringComparison.Ordinal);
        Assert.Contains("_dispatcher.CheckAccess()", displayChangedBody, StringComparison.Ordinal);
        Assert.Contains("_dispatcher.BeginInvoke(", displayChangedBody, StringComparison.Ordinal);
    }

    [Fact]
    public void App_ExplicitlySetsMainWindowAndOnMainWindowCloseShutdownMode()
    {
        var code = File.ReadAllText(ResolveRepoFile("App.xaml.cs"));
        var createIdx = code.IndexOf("var mainWindow = new Views.MainWindow(", StringComparison.Ordinal);
        var assignIdx = code.IndexOf("MainWindow = mainWindow;", StringComparison.Ordinal);
        var shutdownModeIdx = code.IndexOf("ShutdownMode = ShutdownMode.OnMainWindowClose;", StringComparison.Ordinal);
        var showIdx = code.IndexOf("mainWindow.Show();", StringComparison.Ordinal);

        Assert.True(createIdx >= 0 && assignIdx > createIdx && shutdownModeIdx > createIdx && showIdx > assignIdx && showIdx > shutdownModeIdx,
            "App.OnStartup must assign MainWindow and ShutdownMode.OnMainWindowClose before mainWindow.Show().");
    }

    [Fact]
    public void MainWindow_WiresShortcutHostAndDisposesStrictlyAfterCloseToTrayGuard()
    {
        var path = ResolveRepoFile("Views/MainWindow.xaml.cs");
        var lines = File.ReadAllLines(path);
        var code = string.Join('\n', lines);

        Assert.True(lines.Length <= 575,
            $"Views/MainWindow.xaml.cs must stay <= 575 LOC (actual: {lines.Length}).");

        Assert.Contains("private DesktopLyricsWindowHost? _desktopLyricsHost;", code, StringComparison.Ordinal);
        Assert.Contains("_desktopLyricsHost = new DesktopLyricsWindowHost(_vm);", code, StringComparison.Ordinal);
        Assert.Contains("Key.D => ShortcutKey.D,", code, StringComparison.Ordinal);
        Assert.Contains("case WindowShortcutAction.ToggleDesktopLyrics:", code, StringComparison.Ordinal);
        Assert.Contains("_vm.ToggleDesktopLyrics();", code, StringComparison.Ordinal);

        var closingBody = ExtractSlice(code, "private async void Window_Closing(", "private Rect? ResolveBoundsToPersist()");
        var closeToTrayIdx = closingBody.IndexOf("if (!_exitRequested && !_isClosing && _vm.Player.CloseToTray)", StringComparison.Ordinal);
        var hideReturnIdx = closingBody.IndexOf("Hide();\n            return;", closeToTrayIdx, StringComparison.Ordinal);
        if (hideReturnIdx < 0)
            hideReturnIdx = closingBody.IndexOf("Hide();", closeToTrayIdx, StringComparison.Ordinal);

        var disposeIdx = closingBody.IndexOf("_desktopLyricsHost?.Dispose();", StringComparison.Ordinal);
        var nullIdx = closingBody.IndexOf("_desktopLyricsHost = null;", disposeIdx, StringComparison.Ordinal);
        var cleanupIdx = closingBody.IndexOf("await _vm.CleanupAsync();", StringComparison.Ordinal);

        Assert.True(closeToTrayIdx >= 0 && hideReturnIdx > closeToTrayIdx,
            "Window_Closing must preserve CloseToTray Hide() early return.");
        Assert.True(disposeIdx > hideReturnIdx && nullIdx > disposeIdx && cleanupIdx > nullIdx,
            "_desktopLyricsHost must be disposed strictly AFTER CloseToTray early return and BEFORE _vm.CleanupAsync().");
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
