using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class FluentMotionAndSmoothnessContractTests
{
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly Regex DPlayerUsingRegex = new(
        @"^\s*using\s+(?<ns>DPlayer(?:\.[A-Za-z0-9_]+)*)\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex AnimationNamespaceRegex = new(
        @"^\s*namespace\s+DPlayer\.Views\.Animation\s*;",
        RegexOptions.Compiled | RegexOptions.Multiline);

    [Fact]
    public void FluentMotion_AndTactilePressBehavior_ArePureLeafAnimationNamespaceWith120FpsAndAccessibilityFallback()
    {
        var motionPath = ResolveRepoFile("Views/Animation/FluentMotion.cs");
        var tactilePath = ResolveRepoFile("Views/Animation/TactilePressBehavior.cs");

        Assert.True(File.Exists(motionPath), $"Expected file to exist: {motionPath}");
        Assert.True(File.Exists(tactilePath), $"Expected file to exist: {tactilePath}");

        var motionCode = File.ReadAllText(motionPath);
        var tactileCode = File.ReadAllText(tactilePath);

        Assert.True(File.ReadAllLines(motionPath).Length <= 400, "FluentMotion.cs should stay concise and well under 600 LOC.");
        Assert.True(File.ReadAllLines(tactilePath).Length <= 250, "TactilePressBehavior.cs should stay concise and well under 600 LOC.");

        foreach (var (name, code) in new[] { ("FluentMotion.cs", motionCode), ("TactilePressBehavior.cs", tactileCode) })
        {
            Assert.True(AnimationNamespaceRegex.IsMatch(code), $"{name} must declare file-scoped 'namespace DPlayer.Views.Animation;'.");

            var dplayerUsings = DPlayerUsingRegex.Matches(code)
                .Select(m => m.Groups["ns"].Value)
                .ToArray();

            foreach (var ns in dplayerUsings)
            {
                Assert.True(
                    string.Equals(ns, "DPlayer.Models", StringComparison.Ordinal),
                    $"{name} must remain a pure leaf namespace importing only System.* and DPlayer.Models (found: using {ns};).");
            }

            Assert.DoesNotContain("BlurEffect", code, StringComparison.Ordinal);
            Assert.DoesNotContain("DropShadowEffect", code, StringComparison.Ordinal);
        }

        // High-refresh frame rate, accessibility toggle, frozen easings, and duration tokens
        Assert.Contains("public const int HighRefreshFrameRate = 120;", motionCode, StringComparison.Ordinal);
        Assert.Contains("public static bool? ForceAnimationOverride { get; set; }", motionCode, StringComparison.Ordinal);
        Assert.Contains("SystemParameters.ClientAreaAnimation", motionCode, StringComparison.Ordinal);
        Assert.Contains("Timeline.SetDesiredFrameRate(", motionCode, StringComparison.Ordinal);

        foreach (var member in new[]
        {
            "DecelerateEase",
            "EmphasizedDecelerateEase",
            "AccelerateEase",
            "TactileReleaseEase",
            "PressInDuration",
            "PressOutDuration",
            "PopupEntranceDuration",
            "FilterCollapseDuration",
            "FilterExpandDuration",
            "TabSwitchDuration",
            "DialogEntranceDuration",
            "PageEntranceDuration",
            "CrossfadeDuration",
            "CreateAnimation(",
            "NextToken(",
            "GetToken(",
            "AttachTransientCache(",
            "ClearTransientCache(",
            "PlayEntrance(",
            "EnableDialogEntranceProperty",
            "GetEnableDialogEntrance(",
            "SetEnableDialogEntrance(",
            "EnableTactilePressProperty",
            "GetEnableTactilePress(",
            "SetEnableTactilePress(",
            "PressScaleProperty",
            "GetPressScale(",
            "SetPressScale(",
            "0.93",
        })
        {
            Assert.Contains(member, motionCode, StringComparison.Ordinal);
        }

        // TactilePressBehavior handles full press/release/cancel lifecycle at 120 FPS
        Assert.Contains("public static class TactilePressBehavior", tactileCode, StringComparison.Ordinal);
        foreach (var token in new[]
        {
            "PreviewMouseLeftButtonDown",
            "PreviewMouseLeftButtonUp",
            "MouseLeave",
            "LostMouseCapture",
            "IsEnabledChanged",
            "Unloaded",
            "FluentMotion.CreateAnimation(",
            "FluentMotion.PressInDuration",
            "FluentMotion.PressOutDuration",
            "FluentMotion.TactileReleaseEase",
            "ScaleTransform.ScaleXProperty",
            "ScaleTransform.ScaleYProperty",
        })
        {
            Assert.Contains(token, tactileCode, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void FluentMotion_ClearsBitmapCacheAndClocksDeterministicallyOnCompleteAndUnload()
    {
        var motionCode = ReadRepoText("Views/Animation/FluentMotion.cs");
        var tactileCode = ReadRepoText("Views/Animation/TactilePressBehavior.cs");

        var attachCacheBody = ExtractMethodBody(motionCode, "AttachTransientCache");
        Assert.Contains("new BitmapCache", attachCacheBody, StringComparison.Ordinal);
        Assert.Contains("EnableClearType = false", attachCacheBody, StringComparison.Ordinal);

        var clearCacheBody = ExtractMethodBody(motionCode, "ClearTransientCache");
        Assert.Contains("CacheMode = null;", clearCacheBody, StringComparison.Ordinal);

        var playEntranceBody = ExtractMethodBody(motionCode, "PlayEntrance");
        Assert.Contains("NextToken(", playEntranceBody, StringComparison.Ordinal);
        Assert.Contains("IsAnimationEnabled", playEntranceBody, StringComparison.Ordinal);
        Assert.Contains("Completed +=", playEntranceBody, StringComparison.Ordinal);
        Assert.Contains("ClearTransientCache(", playEntranceBody, StringComparison.Ordinal);
        Assert.DoesNotContain("IsHitTestVisible = false", playEntranceBody, StringComparison.Ordinal);

        // Dialog entrance animates 0.965 -> 1.0 over DialogEntranceDuration and clears cache + clocks on completion & unload
        Assert.Contains("0.965", motionCode, StringComparison.Ordinal);
        Assert.Contains("DialogEntranceDuration", motionCode, StringComparison.Ordinal);
        Assert.Contains("Unloaded +=", motionCode, StringComparison.Ordinal);
        Assert.Contains("BeginAnimation(UIElement.OpacityProperty, null)", motionCode, StringComparison.Ordinal);
        Assert.Contains("BeginAnimation(TranslateTransform.XProperty, null)", motionCode, StringComparison.Ordinal);
        Assert.Contains("BeginAnimation(TranslateTransform.YProperty, null)", motionCode, StringComparison.Ordinal);
        Assert.Contains("BeginAnimation(ScaleTransform.ScaleXProperty, null)", motionCode, StringComparison.Ordinal);
        Assert.Contains("BeginAnimation(ScaleTransform.ScaleYProperty, null)", motionCode, StringComparison.Ordinal);

        // TactilePressBehavior clears scale transform clocks on release completion & unload
        Assert.Contains("BeginAnimation(ScaleTransform.ScaleXProperty, null)", tactileCode, StringComparison.Ordinal);
        Assert.Contains("BeginAnimation(ScaleTransform.ScaleYProperty, null)", tactileCode, StringComparison.Ordinal);
        Assert.Contains("Completed +=", tactileCode, StringComparison.Ordinal);
        Assert.Contains("Unloaded +=", tactileCode, StringComparison.Ordinal);
    }

    [Fact]
    public void PlayQueueDrawer_ExtractsAnimationPartialUsesFluentMotionCacheAndBackgroundHydration()
    {
        var mainPath = ResolveRepoFile("Views/Controls/PlayQueueDrawer.xaml.cs");
        var animPath = ResolveRepoFile("Views/Controls/PlayQueueDrawer.Animation.cs");

        Assert.True(File.Exists(animPath), $"Expected file to exist: {animPath}");

        var mainLines = File.ReadAllLines(mainPath);
        Assert.True(mainLines.Length <= 588, $"PlayQueueDrawer.xaml.cs must stay <= 588 LOC (actual: {mainLines.Length}).");

        var mainCode = File.ReadAllText(mainPath);
        Assert.DoesNotContain("private void AnimateOpen(", mainCode, StringComparison.Ordinal);
        Assert.DoesNotContain("private void AnimateClose(", mainCode, StringComparison.Ordinal);
        Assert.Contains("ClearDrawerAnimations();", ExtractMethodBody(mainCode, "OnUnloaded"), StringComparison.Ordinal);

        var animCode = File.ReadAllText(animPath);
        Assert.True(File.ReadAllLines(animPath).Length <= 250, "PlayQueueDrawer.Animation.cs should stay compact.");
        Assert.Contains("namespace DPlayer.Views.Controls;", animCode, StringComparison.Ordinal);
        Assert.Contains("using DPlayer.Views.Animation;", animCode, StringComparison.Ordinal);
        Assert.Contains("public partial class PlayQueueDrawer", animCode, StringComparison.Ordinal);
        Assert.DoesNotContain("new DoubleAnimation", animCode, StringComparison.Ordinal);

        var clearBody = ExtractMethodBody(animCode, "ClearDrawerAnimations");
        Assert.Contains("FluentMotion.ClearTransientCache(DrawerSlideContainer);", clearBody, StringComparison.Ordinal);

        var openBody = ExtractMethodBody(animCode, "AnimateOpen");
        Assert.Contains("FluentMotion.IsAnimationEnabled", openBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.AttachTransientCache(DrawerSlideContainer);", openBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.CreateAnimation(", openBody, StringComparison.Ordinal);
        Assert.Contains("DispatcherPriority.Background", openBody, StringComparison.Ordinal);
        Assert.DoesNotContain("DispatcherPriority.Loaded", openBody, StringComparison.Ordinal);
        Assert.Contains("RefreshUpNextIndices();", openBody, StringComparison.Ordinal);
        Assert.Contains("ScrollCurrentTrackIntoView();", openBody, StringComparison.Ordinal);
        Assert.Contains("RefreshCurrentPlaylistRows();", openBody, StringComparison.Ordinal);

        var closeBody = ExtractMethodBody(animCode, "AnimateClose");
        Assert.Contains("FluentMotion.AttachTransientCache(DrawerSlideContainer);", closeBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.CreateAnimation(", closeBody, StringComparison.Ordinal);
        Assert.Contains("ClearDrawerAnimations();", closeBody, StringComparison.Ordinal);
    }

    [Fact]
    public void NowPlayingOverlayView_UsesFluentMotion120FpsTransientCacheAndSinglePostOpenLyricSnap()
    {
        var mainCode = ReadRepoText("Views/Controls/NowPlayingOverlayView.xaml.cs");
        var transportCode = ReadRepoText("Views/Controls/NowPlayingOverlayView.Transport.cs");

        Assert.Contains("using DPlayer.Views.Animation;", mainCode, StringComparison.Ordinal);
        Assert.Contains("using DPlayer.Views.Animation;", transportCode, StringComparison.Ordinal);
        Assert.DoesNotContain("new DoubleAnimation", mainCode, StringComparison.Ordinal);
        Assert.DoesNotContain("new DoubleAnimation", transportCode, StringComparison.Ordinal);

        var stageBody = ExtractMethodBody(mainCode, "BeginStageTransition");
        Assert.Contains("FluentMotion.IsAnimationEnabled", stageBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.AttachTransientCache(OverlaySurfaceRoot);", stageBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.CreateAnimation(", stageBody, StringComparison.Ordinal);

        var clearStageBody = ExtractMethodBody(mainCode, "ClearStageAnimations");
        Assert.Contains("FluentMotion.ClearTransientCache(OverlaySurfaceRoot);", clearStageBody, StringComparison.Ordinal);

        // Single deferred post-open lyric snap (no duplicate synchronous SnapToCurrentLine on frame 0)
        var animateOpenBody = ExtractMethodBody(mainCode, "AnimateOpen");
        var snapCount = Regex.Matches(animateOpenBody, Regex.Escape("_lyricsScroll.SnapToCurrentLine()")).Count;
        Assert.Equal(1, snapCount);
        Assert.Contains("Dispatcher.BeginInvoke(", animateOpenBody, StringComparison.Ordinal);

        var chromeBody = ExtractMethodBody(transportCode, "SetChromeVisibility");
        Assert.Contains("FluentMotion.IsAnimationEnabled", chromeBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.CreateAnimation(", chromeBody, StringComparison.Ordinal);
    }

    [Fact]
    public void PlaylistFilterContract_UsesCollapseGenerationTokensPreventingStaleCollapseCallbackFromHidingReopenedBox()
    {
        var doc = XDocument.Load(ResolveRepoFile("Views/Controls/PlaylistView.xaml"));
        var inlineBorder = doc.Descendants(PresentationNs + "Border")
            .Single(e => (string?)e.Attribute(XamlNs + "Name") == "InlineFilterBorder");
        Assert.Equal("1,0.5", (string?)inlineBorder.Attribute("RenderTransformOrigin"));

        var transformGroup = inlineBorder
            .Element(PresentationNs + "Border.RenderTransform")
            ?.Element(PresentationNs + "TransformGroup");
        Assert.NotNull(transformGroup);
        Assert.Contains(transformGroup!.Elements(PresentationNs + "ScaleTransform"), e => (string?)e.Attribute(XamlNs + "Name") == "InlineFilterScaleTransform");
        Assert.Contains(transformGroup.Elements(PresentationNs + "TranslateTransform"), e => (string?)e.Attribute(XamlNs + "Name") == "InlineFilterTranslateTransform");

        var code = ReadRepoText("Views/Controls/PlaylistView.FilterAndLocate.cs");
        Assert.Contains("using DPlayer.Views.Animation;", code, StringComparison.Ordinal);
        Assert.DoesNotContain("FrameworkElement.WidthProperty", code, StringComparison.Ordinal);
        Assert.DoesNotContain("new DoubleAnimation", code, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.FilterExpandDuration", code, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.FilterCollapseDuration", code, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.CreateAnimation(", code, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.IsAnimationEnabled", code, StringComparison.Ordinal);

        var inlineBody = ExtractMethodBody(code, "ApplyInlineFilterState");
        var inlineGuardIdx = inlineBody.IndexOf("if (!animate && visible == _inlineFilterVisible)", StringComparison.Ordinal);
        var inlineAnimIdx = inlineBody.IndexOf("BeginAnimation(", StringComparison.Ordinal);
        Assert.True(inlineGuardIdx >= 0 && inlineAnimIdx > inlineGuardIdx,
            "ApplyInlineFilterState must preserve steady-state short-circuit before BeginAnimation.");
        Assert.Contains("++_inlineFilterAnimationToken", inlineBody, StringComparison.Ordinal);
        Assert.Contains("token != _inlineFilterAnimationToken || _inlineFilterVisible", inlineBody, StringComparison.Ordinal);
        Assert.Contains("InlineFilterScaleTransform", inlineBody, StringComparison.Ordinal);
        Assert.Contains("InlineFilterTranslateTransform", inlineBody, StringComparison.Ordinal);
        Assert.Contains("ApplyToggleFilterButtonState(", inlineBody, StringComparison.Ordinal);

        var slideBody = ExtractMethodBody(code, "ApplySlideDownFilterState");
        var slideGuardIdx = slideBody.IndexOf("if (!animate && visible == _slideDownFilterVisible)", StringComparison.Ordinal);
        var slideAnimIdx = slideBody.IndexOf("BeginAnimation(", StringComparison.Ordinal);
        Assert.True(slideGuardIdx >= 0 && slideAnimIdx > slideGuardIdx,
            "ApplySlideDownFilterState must preserve steady-state short-circuit before BeginAnimation.");
        Assert.Contains("++_slideDownFilterAnimationToken", slideBody, StringComparison.Ordinal);
        Assert.Contains("token != _slideDownFilterAnimationToken || _slideDownFilterVisible", slideBody, StringComparison.Ordinal);
    }

    [Fact]
    public void LyricsSmoothScrollController_Uses280MsQuarticSubPixelPlannerWithoutMidFlightSnap()
    {
        var code = ReadRepoText("Views/Controls/LyricsSmoothScrollController.cs");

        Assert.Contains("using DPlayer.Models;", code, StringComparison.Ordinal);
        Assert.Contains("TimeSpan.FromMilliseconds(280)", code, StringComparison.Ordinal);
        Assert.DoesNotContain("TimeSpan.FromMilliseconds(220)", code, StringComparison.Ordinal);

        var onRenderingBody = ExtractMethodBody(code, "OnRendering");
        Assert.Contains("MotionTransitionPlanner.ComputeLyricScrollOffset(", onRenderingBody, StringComparison.Ordinal);
        Assert.DoesNotContain("SnapToDevicePixel(", onRenderingBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Math.Pow(", onRenderingBody, StringComparison.Ordinal);

        var snapBody = ExtractMethodBody(code, "SnapToDevicePixel");
        Assert.Contains("MotionTransitionPlanner.SnapToDevicePixel(", snapBody, StringComparison.Ordinal);
    }

    private static string ExtractMethodBody(string source, string methodName)
    {
        var declMatch = Regex.Match(
            source,
            $@"\b(?:private|internal|public|protected)\s+(?:static\s+)?[A-Za-z0-9_<>,\?\.\[\]]+\s+{Regex.Escape(methodName)}\s*\(");
        Assert.True(declMatch.Success, $"Expected method declaration '{methodName}'.");
        var openBraceIdx = source.IndexOf('{', declMatch.Index + declMatch.Length);
        if (openBraceIdx < 0)
        {
            var arrowIdx = source.IndexOf("=>", declMatch.Index + declMatch.Length, StringComparison.Ordinal);
            Assert.True(arrowIdx > declMatch.Index, $"Expected method body for '{methodName}'.");
            var semiIdx = source.IndexOf(';', arrowIdx);
            Assert.True(semiIdx > arrowIdx, $"Expected terminating semicolon for '{methodName}'.");
            return source[arrowIdx..(semiIdx + 1)];
        }

        // Check if expression-bodied method comes before a brace from a later method
        var exprArrowIdx = source.IndexOf("=>", declMatch.Index + declMatch.Length, StringComparison.Ordinal);
        if (exprArrowIdx > declMatch.Index && exprArrowIdx < openBraceIdx)
        {
            var semiIdx = source.IndexOf(';', exprArrowIdx);
            if (semiIdx > exprArrowIdx && semiIdx < openBraceIdx)
                return source[exprArrowIdx..(semiIdx + 1)];
        }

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
