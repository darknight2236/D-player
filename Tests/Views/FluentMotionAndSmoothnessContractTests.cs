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
            "LockCrispTextSubtree(",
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
    public void FluentMotion_LocksCrispTextHintingForbidsBitmapCacheAndClearsClocksDeterministically()
    {
        var motionCode = ReadRepoText("Views/Animation/FluentMotion.cs");
        var tactileCode = ReadRepoText("Views/Animation/TactilePressBehavior.cs");

        Assert.DoesNotContain("new BitmapCache", motionCode, StringComparison.Ordinal);
        Assert.Contains("LockPopupTextProperty", motionCode, StringComparison.Ordinal);
        Assert.Contains("ContextMenu.OpenedEvent", motionCode, StringComparison.Ordinal);

        var lockBody = ExtractMethodBody(motionCode, "LockCrispTextSubtree");
        Assert.Contains("TextOptions.SetTextHintingMode(", lockBody, StringComparison.Ordinal);
        Assert.Contains("TextHintingMode.Fixed", lockBody, StringComparison.Ordinal);

        var clearCacheBody = ExtractMethodBody(motionCode, "ClearTransientCache");
        Assert.Contains("CacheMode = null;", clearCacheBody, StringComparison.Ordinal);

        var playEntranceBody = ExtractMethodBody(motionCode, "PlayEntrance");
        Assert.Contains("NextToken(", playEntranceBody, StringComparison.Ordinal);
        Assert.Contains("IsAnimationEnabled", playEntranceBody, StringComparison.Ordinal);
        Assert.Contains("LockCrispTextSubtree(", playEntranceBody, StringComparison.Ordinal);
        Assert.Contains("ClearTransientCache(", playEntranceBody, StringComparison.Ordinal);
        Assert.DoesNotContain("IsHitTestVisible = false", playEntranceBody, StringComparison.Ordinal);
        Assert.Contains("CompositionTarget.Rendering", motionCode, StringComparison.Ordinal);
        Assert.Contains("MotionTransitionPlanner.SnapSignedOffsetToDevicePixel(", motionCode, StringComparison.Ordinal);
        Assert.Contains("LayoutUpdated", motionCode, StringComparison.Ordinal);

        // Dialog entrance uses unscaled vertical translation + fast opacity settle (never scaling dialog text)
        var dialogLoadedBody = ExtractMethodBody(motionCode, "OnDialogSurfaceLoaded");
        Assert.Contains("EnsureTranslateTransform(", dialogLoadedBody, StringComparison.Ordinal);
        Assert.Contains("LockCrispTextSubtree(", dialogLoadedBody, StringComparison.Ordinal);
        Assert.DoesNotContain("EnsureScaleTransform(", dialogLoadedBody, StringComparison.Ordinal);
        Assert.DoesNotContain("0.965", motionCode, StringComparison.Ordinal);
        Assert.Contains("DialogEntranceDuration", motionCode, StringComparison.Ordinal);
        Assert.Contains("Unloaded +=", motionCode, StringComparison.Ordinal);
        Assert.Contains("BeginAnimation(UIElement.OpacityProperty, null)", motionCode, StringComparison.Ordinal);
        Assert.Contains("BeginAnimation(TranslateTransform.XProperty, null)", motionCode, StringComparison.Ordinal);
        Assert.Contains("BeginAnimation(TranslateTransform.YProperty, null)", motionCode, StringComparison.Ordinal);

        // TactilePressBehavior clears scale transform clocks on release completion & unload
        Assert.Contains("BeginAnimation(ScaleTransform.ScaleXProperty, null)", tactileCode, StringComparison.Ordinal);
        Assert.Contains("BeginAnimation(ScaleTransform.ScaleYProperty, null)", tactileCode, StringComparison.Ordinal);
        Assert.Contains("Completed +=", tactileCode, StringComparison.Ordinal);
        Assert.Contains("Unloaded +=", tactileCode, StringComparison.Ordinal);
    }

    [Fact]
    public void FontsControlsAndMainWindow_EnforceFixedTextHintingAndLayoutRoundingFor1080p100PercentCrispness()
    {
        var fontsDoc = XDocument.Load(ResolveRepoFile("Themes/Fonts.xaml"));
        var textStyles = fontsDoc.Descendants(PresentationNs + "Style")
            .Where(s => (string?)s.Attribute("TargetType") == "TextBlock")
            .ToList();

        // Implicit TextBlock style + named base TextBlock styles must lock TextOptions.TextHintingMode=Fixed
        Assert.Contains(textStyles, s => s.Attribute(XamlNs + "Key") is null
            && s.Elements(PresentationNs + "Setter").Any(setter =>
                (string?)setter.Attribute("Property") == "TextOptions.TextHintingMode"
                && (string?)setter.Attribute("Value") == "Fixed"));

        foreach (var styleKey in new[] { "DisplayTitleText", "HeaderText", "SubtitleText", "BodyText", "CaptionText" })
        {
            var namedStyle = textStyles.Single(s => (string?)s.Attribute(XamlNs + "Key") == styleKey);
            Assert.Contains(namedStyle.Elements(PresentationNs + "Setter"), setter =>
                (string?)setter.Attribute("Property") == "TextOptions.TextHintingMode"
                && (string?)setter.Attribute("Value") == "Fixed");
        }

        var controlsDoc = XDocument.Load(ResolveRepoFile("Themes/Controls.xaml"));
        var windowStyle = controlsDoc.Descendants(PresentationNs + "Style")
            .Single(s => (string?)s.Attribute("TargetType") == "Window" && s.Attribute(XamlNs + "Key") is null);
        Assert.Contains(windowStyle.Elements(PresentationNs + "Setter"), setter =>
            (string?)setter.Attribute("Property") == "UseLayoutRounding"
            && (string?)setter.Attribute("Value") == "True");

        var textBoxStyle = controlsDoc.Descendants(PresentationNs + "Style")
            .Single(s => (string?)s.Attribute("TargetType") == "TextBox" && s.Attribute(XamlNs + "Key") is null);
        Assert.Contains(textBoxStyle.Elements(PresentationNs + "Setter"), setter =>
            (string?)setter.Attribute("Property") == "TextOptions.TextHintingMode"
            && (string?)setter.Attribute("Value") == "Fixed");

        var mainWinDoc = XDocument.Load(ResolveRepoFile("Views/MainWindow.xaml"));
        Assert.Equal("True", (string?)mainWinDoc.Root?.Attribute("UseLayoutRounding"));

        // Every TextBlock inside any DataTemplate or ControlTemplate across Views/ and Themes/ must either
        // bind a named Style (which carries Fixed hinting) or explicitly set TextOptions.TextHintingMode="Fixed",
        // because WPF does not apply implicit Application.Resources TextBlock styles across template boundaries.
        var repoRoot = Path.GetDirectoryName(ResolveRepoFile("D-player.slnf"))!;
        var xamlFiles = Directory.GetFiles(Path.Combine(repoRoot, "Views"), "*.xaml", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(Path.Combine(repoRoot, "Themes"), "*.xaml", SearchOption.AllDirectories));

        var missingTemplateTextBlocks = new List<string>();
        foreach (var xamlFile in xamlFiles)
        {
            var xdoc = XDocument.Load(xamlFile);
            var templateTextBlocks = xdoc.Descendants(PresentationNs + "DataTemplate")
                .Concat(xdoc.Descendants(PresentationNs + "ControlTemplate"))
                .SelectMany(t => t.Descendants(PresentationNs + "TextBlock"));

            foreach (var tb in templateTextBlocks)
            {
                var hasNamedStyle = !string.IsNullOrWhiteSpace((string?)tb.Attribute("Style"));
                var hasInlineFixedSetter = tb.Element(PresentationNs + "TextBlock.Style")?
                    .Descendants(PresentationNs + "Setter")
                    .Any(s => (string?)s.Attribute("Property") == "TextOptions.TextHintingMode"
                              && (string?)s.Attribute("Value") == "Fixed") == true;
                var hasDirectFixedAttr = (string?)tb.Attribute("TextOptions.TextHintingMode") == "Fixed";

                if (!hasNamedStyle && !hasInlineFixedSetter && !hasDirectFixedAttr)
                {
                    var rel = Path.GetRelativePath(repoRoot, xamlFile);
                    var name = (string?)tb.Attribute(XamlNs + "Name") ?? (string?)tb.Attribute("Text") ?? "<unnamed>";
                    missingTemplateTextBlocks.Add($"{rel}: {name}");
                }
            }
        }

        Assert.True(
            missingTemplateTextBlocks.Count == 0,
            "Template TextBlocks missing TextOptions.TextHintingMode=Fixed:\n" + string.Join("\n", missingTemplateTextBlocks));
    }

    [Fact]
    public void PlayQueueDrawer_ExtractsAnimationPartialLocksCrispTextWithoutBitmapCacheOrPanelOpacityLayer()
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
        Assert.DoesNotContain("AttachTransientCache", animCode, StringComparison.Ordinal);
        Assert.DoesNotContain("DrawerSlideContainer.BeginAnimation(OpacityProperty,", animCode, StringComparison.Ordinal);

        var clearBody = ExtractMethodBody(animCode, "ClearDrawerAnimations");
        Assert.Contains("FluentMotion.ClearTransientCache(DrawerSlideContainer);", clearBody, StringComparison.Ordinal);

        var openBody = ExtractMethodBody(animCode, "AnimateOpen");
        Assert.Contains("FluentMotion.IsAnimationEnabled", openBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.LockCrispTextSubtree(DrawerSlideContainer);", openBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.CreateAnimation(", openBody, StringComparison.Ordinal);
        Assert.Contains("DispatcherPriority.Background", openBody, StringComparison.Ordinal);
        Assert.DoesNotContain("DispatcherPriority.Loaded", openBody, StringComparison.Ordinal);
        Assert.Contains("RefreshUpNextIndices();", openBody, StringComparison.Ordinal);
        Assert.Contains("ScrollCurrentTrackIntoView();", openBody, StringComparison.Ordinal);
        Assert.Contains("RefreshCurrentPlaylistRows();", openBody, StringComparison.Ordinal);

        var closeBody = ExtractMethodBody(animCode, "AnimateClose");
        Assert.Contains("FluentMotion.CreateAnimation(", closeBody, StringComparison.Ordinal);
        Assert.Contains("ClearDrawerAnimations();", closeBody, StringComparison.Ordinal);
    }

    [Fact]
    public void NowPlayingOverlayView_UsesFluentMotion120FpsUnscaledCrispStageTransitionAndSinglePostOpenLyricSnap()
    {
        var overlayDoc = XDocument.Load(ResolveRepoFile("Views/Controls/NowPlayingOverlayView.xaml"));
        var overlayRoot = overlayDoc.Descendants(PresentationNs + "Grid")
            .Single(g => (string?)g.Attribute(XamlNs + "Name") == "OverlaySurfaceRoot");
        Assert.DoesNotContain(overlayRoot.Elements(PresentationNs + "Grid.RenderTransform").Descendants(PresentationNs + "ScaleTransform"), _ => true);
        Assert.Contains(overlayRoot.Elements(PresentationNs + "Grid.RenderTransform").Descendants(PresentationNs + "TranslateTransform"),
            t => (string?)t.Attribute(XamlNs + "Name") == "StageTranslateTransform");

        var mainCode = ReadRepoText("Views/Controls/NowPlayingOverlayView.xaml.cs");
        var transportCode = ReadRepoText("Views/Controls/NowPlayingOverlayView.Transport.cs");

        Assert.Contains("using DPlayer.Views.Animation;", mainCode, StringComparison.Ordinal);
        Assert.Contains("using DPlayer.Views.Animation;", transportCode, StringComparison.Ordinal);
        Assert.DoesNotContain("new DoubleAnimation", mainCode, StringComparison.Ordinal);
        Assert.DoesNotContain("new DoubleAnimation", transportCode, StringComparison.Ordinal);
        Assert.DoesNotContain("AttachTransientCache", mainCode, StringComparison.Ordinal);
        Assert.DoesNotContain("StageScaleTransform", mainCode, StringComparison.Ordinal);

        var stageBody = ExtractMethodBody(mainCode, "BeginStageTransition");
        Assert.Contains("FluentMotion.IsAnimationEnabled", stageBody, StringComparison.Ordinal);
        Assert.Contains("FluentMotion.LockCrispTextSubtree(OverlaySurfaceRoot);", stageBody, StringComparison.Ordinal);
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
    public void PlaylistFilterContract_UsesUnscaledClipRevealAndCollapseGenerationTokens()
    {
        var doc = XDocument.Load(ResolveRepoFile("Views/Controls/PlaylistView.xaml"));
        var inlineBorder = doc.Descendants(PresentationNs + "Border")
            .Single(e => (string?)e.Attribute(XamlNs + "Name") == "InlineFilterBorder");
        Assert.DoesNotContain(inlineBorder.Descendants(PresentationNs + "ScaleTransform"), _ => true);

        var clipTransform = inlineBorder
            .Element(PresentationNs + "Border.Clip")
            ?.Element(PresentationNs + "RectangleGeometry")
            ?.Element(PresentationNs + "RectangleGeometry.Transform")
            ?.Element(PresentationNs + "TranslateTransform");
        Assert.NotNull(clipTransform);
        Assert.Equal("InlineFilterClipTransform", (string?)clipTransform!.Attribute(XamlNs + "Name"));

        var inlineTranslate = inlineBorder
            .Element(PresentationNs + "Border.RenderTransform")
            ?.Element(PresentationNs + "TranslateTransform");
        Assert.NotNull(inlineTranslate);
        Assert.Equal("InlineFilterTranslateTransform", (string?)inlineTranslate!.Attribute(XamlNs + "Name"));

        var code = ReadRepoText("Views/Controls/PlaylistView.FilterAndLocate.cs");
        Assert.Contains("using DPlayer.Views.Animation;", code, StringComparison.Ordinal);
        Assert.DoesNotContain("FrameworkElement.WidthProperty", code, StringComparison.Ordinal);
        Assert.DoesNotContain("InlineFilterScaleTransform", code, StringComparison.Ordinal);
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
        Assert.Contains("InlineFilterClipTransform", inlineBody, StringComparison.Ordinal);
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
    public void LyricsSmoothScrollController_Uses280MsQuarticDevicePixelSnappedPlanner()
    {
        var code = ReadRepoText("Views/Controls/LyricsSmoothScrollController.cs");

        Assert.Contains("using DPlayer.Models;", code, StringComparison.Ordinal);
        Assert.Contains("TimeSpan.FromMilliseconds(280)", code, StringComparison.Ordinal);
        Assert.DoesNotContain("TimeSpan.FromMilliseconds(220)", code, StringComparison.Ordinal);

        var onRenderingBody = ExtractMethodBody(code, "OnRendering");
        Assert.Contains("MotionTransitionPlanner.ComputeLyricScrollOffset(", onRenderingBody, StringComparison.Ordinal);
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
