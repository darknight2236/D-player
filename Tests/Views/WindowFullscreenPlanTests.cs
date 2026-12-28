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
