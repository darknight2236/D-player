using DPlayer.Models;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class WindowFullscreenPlanTests
{
    [Fact]
    public void RequiresIntermediateNormalState_ReturnsTrueOnlyWhenMaximized()
    {
        Assert.True(WindowFullscreenPlan.RequiresIntermediateNormalState(true));
        Assert.False(WindowFullscreenPlan.RequiresIntermediateNormalState(false));
    }

    [Fact]
    public void ResolveBoundsToApplyOnExit_ReturnsNullWhenWasMaximized()
    {
        var snapshot = new WindowFullscreenRestoreState(120, 80, 1280, 720, WasMaximized: true);
        Assert.Null(WindowFullscreenPlan.ResolveBoundsToApplyOnExit(snapshot));
    }

    [Fact]
    public void ResolveBoundsToApplyOnExit_ReturnsSavedBoundsWhenWasNormal()
    {
        var snapshot = new WindowFullscreenRestoreState(120.5, 80.25, 1280, 720, WasMaximized: false);
        var resolved = WindowFullscreenPlan.ResolveBoundsToApplyOnExit(snapshot);

        Assert.NotNull(resolved);
        Assert.Equal((120.5, 80.25, 1280.0, 720.0), resolved.Value);
    }

    [Fact]
    public void TitleBarSource_DefinesIsTrueFullscreenPropertyAndResetsMarginToZero()
    {
        var repoRoot = FindRepoRoot();
        var titleBarPath = Path.Combine(repoRoot, "Views", "Controls", "TitleBar.xaml.cs");
        Assert.True(File.Exists(titleBarPath));

        var source = File.ReadAllText(titleBarPath);
        Assert.Contains("IsTrueFullscreenProperty", source, StringComparison.Ordinal);
        Assert.Contains("GetIsTrueFullscreen", source, StringComparison.Ordinal);
        Assert.Contains("SetIsTrueFullscreen", source, StringComparison.Ordinal);
        Assert.Contains("new Thickness(0)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void WindowFullscreenControllerSource_StepsThroughNormalBeforeRestoringStyleOnExitToMaximized()
    {
        var repoRoot = FindRepoRoot();
        var controllerPath = Path.Combine(repoRoot, "Views", "WindowFullscreenController.cs");
        Assert.True(File.Exists(controllerPath));

        var source = File.ReadAllText(controllerPath);
        var exitStart = source.IndexOf("private void ExitFullscreen()", StringComparison.Ordinal);
        Assert.True(exitStart >= 0, "Expected ExitFullscreen method in WindowFullscreenController.cs.");

        var exitEnd = source.IndexOf("private Rect ResolveNormalBoundsSnapshot()", exitStart, StringComparison.Ordinal);
        Assert.True(exitEnd > exitStart, "Expected end boundary of ExitFullscreen method.");

        var exitBody = source[exitStart..exitEnd];
        var normalIdx = exitBody.IndexOf("_window.WindowState = WindowState.Normal;", StringComparison.Ordinal);
        var clearFlagIdx = exitBody.IndexOf("TitleBar.SetIsTrueFullscreen(_window, false);", StringComparison.Ordinal);
        var styleIdx = exitBody.IndexOf("_window.WindowStyle = WindowStyle.SingleBorderWindow;", StringComparison.Ordinal);
        var resizeIdx = exitBody.IndexOf("_window.ResizeMode = ResizeMode.CanResize;", StringComparison.Ordinal);
        var maximizedIdx = exitBody.IndexOf("_window.WindowState = WindowState.Maximized;", StringComparison.Ordinal);
        var requiresNormalIdx = exitBody.IndexOf(
            "WindowFullscreenPlan.RequiresIntermediateNormalState(boundsToRestore is null)",
            StringComparison.Ordinal);

        Assert.True(requiresNormalIdx >= 0);
        Assert.True(normalIdx > requiresNormalIdx);
        Assert.True(clearFlagIdx > normalIdx);
        Assert.True(styleIdx > normalIdx);
        Assert.True(resizeIdx > normalIdx);
        Assert.True(maximizedIdx > resizeIdx);
    }

    [Fact]
    public void WindowFullscreenControllerSource_AvoidsWorkAreaRegionClipAndTogglesFullscreenCornerPreference()
    {
        var repoRoot = FindRepoRoot();
        var controllerPath = Path.Combine(repoRoot, "Views", "WindowFullscreenController.cs");
        var backdropPath = Path.Combine(repoRoot, "Views", "Theming", "WindowBackdropHelper.cs");
        Assert.True(File.Exists(controllerPath));
        Assert.True(File.Exists(backdropPath));

        var controllerSource = File.ReadAllText(controllerPath);
        var enterStart = controllerSource.IndexOf("private void EnterFullscreen()", StringComparison.Ordinal);
        var exitStart = controllerSource.IndexOf("private void ExitFullscreen()", StringComparison.Ordinal);
        var exitEnd = controllerSource.IndexOf("private Rect ResolveNormalBoundsSnapshot()", exitStart, StringComparison.Ordinal);
        Assert.True(enterStart >= 0 && exitStart > enterStart && exitEnd > exitStart);

        var enterBody = controllerSource[enterStart..exitStart];
        var exitBody = controllerSource[exitStart..exitEnd];

        // GlassFrameThickness = 0 on a maximized WindowChrome triggers WPF WindowChromeWorker._SetRoundingRegion
        // to apply an HRGN clipped to SystemParameters.WorkArea (exposing a blank taskbar-height strip at the bottom).
        Assert.DoesNotContain("GlassFrameThickness = new Thickness(0)", enterBody, StringComparison.Ordinal);
        Assert.Contains("GlassFrameThickness = new Thickness(-1)", enterBody, StringComparison.Ordinal);
        Assert.Contains("WindowBackdropHelper.ApplyFullscreenCornerPreference(_window, isFullscreen: true)", enterBody, StringComparison.Ordinal);
        Assert.Contains("WindowBackdropHelper.ApplyFullscreenCornerPreference(_window, isFullscreen: false)", exitBody, StringComparison.Ordinal);

        var backdropSource = File.ReadAllText(backdropPath);
        Assert.Contains("DwmwcpDoNotRound = 1", backdropSource, StringComparison.Ordinal);
        Assert.Contains("FullscreenWindows.TryGetValue(window", backdropSource, StringComparison.Ordinal);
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
