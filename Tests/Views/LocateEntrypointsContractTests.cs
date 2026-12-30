using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace DPlayer.Tests.Views;

public sealed class LocateEntrypointsContractTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void PlayerBar_DefinesLeftAlignedLocateCurrentTrackButtonWithIconAndDisabledTrigger()
    {
        var doc = LoadViewDocument("Views/Controls/PlayerBar.xaml");

        var button = doc.Descendants(PresentationNs + "Button")
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "LocateCurrentTrackButton");

        Assert.NotNull(button);
        Assert.Equal("Left", button.Attribute("HorizontalAlignment")?.Value);
        Assert.Equal("Center", button.Attribute("VerticalAlignment")?.Value);
        Assert.Equal("76,0,0,0", button.Attribute("Margin")?.Value);
        Assert.Equal("32", button.Attribute("Width")?.Value);
        Assert.Equal("32", button.Attribute("Height")?.Value);
        Assert.Equal("{StaticResource TransportAuxButtonStyle}", button.Attribute("Style")?.Value);
        Assert.Equal("False", button.Attribute("Focusable")?.Value);
        Assert.Equal("{Binding HasCurrentTrack}", button.Attribute("IsEnabled")?.Value);
        Assert.Equal("LocateCurrentTrackBtn_Click", button.Attribute("Click")?.Value);
        Assert.Equal("定位当前播放曲目 (Ctrl+J)", button.Attribute("ToolTip")?.Value);
        Assert.Equal("定位当前播放曲目", button.Attribute("AutomationProperties.Name")?.Value);

        // Must remain a direct sibling of NowPlayingButton, DesktopLyricsButton, and TransportDockBorder in Grid.Row="1".
        var parentGrid = button.Parent;
        Assert.NotNull(parentGrid);
        Assert.Equal("Grid", parentGrid.Name.LocalName);
        Assert.Equal("1", parentGrid.Attribute("Grid.Row")?.Value);
        Assert.Contains(
            parentGrid.Elements(PresentationNs + "Button"),
            e => e.Attribute(XamlNs + "Name")?.Value == "NowPlayingButton");
        Assert.Contains(
            parentGrid.Elements(PresentationNs + "Button"),
            e => e.Attribute(XamlNs + "Name")?.Value == "DesktopLyricsButton");
        Assert.Contains(
            parentGrid.Elements(PresentationNs + "Border"),
            e => e.Attribute(XamlNs + "Name")?.Value == "TransportDockBorder");
        Assert.DoesNotContain(
            button.Ancestors(PresentationNs + "StackPanel"),
            sp => sp.Attribute("HorizontalAlignment")?.Value == "Right");

        var iconPath = button.Descendants(PresentationNs + "Path").SingleOrDefault();
        Assert.NotNull(iconPath);
        Assert.Equal("16", iconPath.Attribute("Width")?.Value);
        Assert.Equal("16", iconPath.Attribute("Height")?.Value);
        Assert.Equal("{StaticResource Icon.LocateTrack}", iconPath.Attribute("Data")?.Value);

        var iconsDoc = LoadViewDocument("Themes/Icons.xaml");
        Assert.Contains(
            iconsDoc.Root!.Elements(),
            e => e.Attribute(XamlNs + "Key")?.Value == "Icon.LocateTrack");

        var pathStyle = iconPath.Element(PresentationNs + "Path.Style")?.Element(PresentationNs + "Style");
        Assert.NotNull(pathStyle);
        Assert.Equal("{StaticResource IconPath}", pathStyle.Attribute("BasedOn")?.Value);
        Assert.Contains(
            pathStyle.Elements(PresentationNs + "Setter"),
            e => e.Attribute("Property")?.Value == "Stroke"
                 && e.Attribute("Value")?.Value == "{DynamicResource ForegroundSecondary}");

        var disabledTrigger = pathStyle.Descendants(PresentationNs + "DataTrigger").SingleOrDefault(
            e => (e.Attribute("Binding")?.Value?.Contains("IsEnabled") ?? false)
                 && (e.Attribute("Binding")?.Value?.Contains("AncestorType=Button") ?? false)
                 && e.Attribute("Value")?.Value == "False");
        Assert.NotNull(disabledTrigger);
        Assert.Contains(
            disabledTrigger.Elements(PresentationNs + "Setter"),
            e => e.Attribute("Property")?.Value == "Stroke"
                 && e.Attribute("Value")?.Value == "{DynamicResource ForegroundDisabled}");

        var codeBehind = ReadRepoText("Views/Controls/PlayerBar.xaml.cs");
        var handlerBody = ExtractMethodBody(codeBehind, "LocateCurrentTrackBtn_Click");
        Assert.Contains("CloseTransientPopups();", handlerBody, StringComparison.Ordinal);
        Assert.Contains("(Window.GetWindow(this)?.DataContext as MainViewModel)?.LocateCurrentTrack();", handlerBody, StringComparison.Ordinal);
    }

    [Fact]
    public void PlayerBarLayout_AdjustsLocateButtonMarginsAndMaintainsNarrow600PxClearance()
    {
        var layoutCode = ReadRepoText("Views/Controls/PlayerBar.Layout.cs");

        var wideBranchIndex = layoutCode.IndexOf("if (width >= WideLayoutThreshold)", StringComparison.Ordinal);
        Assert.True(wideBranchIndex >= 0, "Expected WideLayoutThreshold branch in PlayerBar.Layout.cs.");

        var returnIndex = layoutCode.IndexOf("return;", wideBranchIndex, StringComparison.Ordinal);
        Assert.True(returnIndex > wideBranchIndex, "Expected early return at end of wide layout branch.");

        var wideBranch = layoutCode[wideBranchIndex..returnIndex];
        var narrowSection = layoutCode[returnIndex..];

        Assert.Contains("LocateCurrentTrackButton.Margin = new Thickness(76, 0, 0, 0);", wideBranch, StringComparison.Ordinal);
        Assert.Contains("LocateCurrentTrackButton.Margin = new Thickness(68, 0, 0, 0);", narrowSection, StringComparison.Ordinal);

        double wideDesktopLeft = ParseThicknessLeft(wideBranch, "DesktopLyricsButton");
        double wideLocateLeft = ParseThicknessLeft(wideBranch, "LocateCurrentTrackButton");
        double narrowDesktopLeft = ParseThicknessLeft(narrowSection, "DesktopLyricsButton");
        double narrowLocateLeft = ParseThicknessLeft(narrowSection, "LocateCurrentTrackButton");

        var doc = LoadViewDocument("Views/Controls/PlayerBar.xaml");
        var outerBorder = doc.Root!.Element(PresentationNs + "Border");
        Assert.NotNull(outerBorder);
        var outerPadding = ParseThicknessHorizontalSum(outerBorder.Attribute("Padding")?.Value);

        var nowPlayingBtn = doc.Descendants(PresentationNs + "Button")
            .Single(e => e.Attribute(XamlNs + "Name")?.Value == "NowPlayingButton");
        var desktopBtn = doc.Descendants(PresentationNs + "Button")
            .Single(e => e.Attribute(XamlNs + "Name")?.Value == "DesktopLyricsButton");
        var locateBtn = doc.Descendants(PresentationNs + "Button")
            .Single(e => e.Attribute(XamlNs + "Name")?.Value == "LocateCurrentTrackButton");
        var playPauseBtn = doc.Descendants(PresentationNs + "Button")
            .Single(e => e.Attribute(XamlNs + "Name")?.Value == "PlayPauseButton");
        var dockBorder = doc.Descendants(PresentationNs + "Border")
            .Single(e => e.Attribute(XamlNs + "Name")?.Value == "TransportDockBorder");

        double nowPlayingWidth = ParseDouble(nowPlayingBtn.Attribute("Width")?.Value);
        double desktopWidth = ParseDouble(desktopBtn.Attribute("Width")?.Value);
        double locateWidth = ParseDouble(locateBtn.Attribute("Width")?.Value);
        double playPauseWidth = ParseDouble(playPauseBtn.Attribute("Width")?.Value);
        double dockBorderThickness = ParseUniformOrHorizontalSum(dockBorder.Attribute("BorderThickness")?.Value);

        double compactAuxSize = ParseConstDouble(layoutCode, "CompactAuxButtonSize");
        double compactDockPadding = ParseStaticThicknessHorizontalSum(layoutCode, "CompactDockPadding");
        var compactSizingMatch = Regex.Match(
            layoutCode,
            @"ApplyTransportButtonSizing\s*\(\s*CompactAuxButtonSize\s*,\s*(?<gap>[0-9]+(?:\.[0-9]+)?)\s*\)");
        Assert.True(compactSizingMatch.Success, "Expected compact ApplyTransportButtonSizing call.");
        double compactGap = ParseDouble(compactSizingMatch.Groups["gap"].Value);

        // Non-overlapping left-side circular buttons in both wide and narrow modes.
        Assert.True(wideDesktopLeft >= nowPlayingWidth, $"Wide DesktopLyricsButton overlaps NowPlayingButton: {wideDesktopLeft} < {nowPlayingWidth}.");
        Assert.True(wideLocateLeft >= wideDesktopLeft + desktopWidth, $"Wide LocateCurrentTrackButton overlaps DesktopLyricsButton: {wideLocateLeft} < {wideDesktopLeft + desktopWidth}.");
        Assert.True(narrowDesktopLeft >= nowPlayingWidth, $"Narrow DesktopLyricsButton overlaps NowPlayingButton: {narrowDesktopLeft} < {nowPlayingWidth}.");
        Assert.True(narrowLocateLeft >= narrowDesktopLeft + desktopWidth, $"Narrow LocateCurrentTrackButton overlaps DesktopLyricsButton: {narrowLocateLeft} < {narrowDesktopLeft + desktopWidth}.");

        // Mathematical 600px narrow-window clearance between LocateCurrentTrackButton right edge and centered TransportDockBorder left edge.
        double locateRightNarrow = narrowLocateLeft + locateWidth;
        double dockWidthCompact = dockBorderThickness + compactDockPadding + (5 * compactAuxSize) + playPauseWidth + (5 * compactGap);

        double gridWidthAt600 = 600.0 - outerPadding;
        double dockLeftAt600 = (gridWidthAt600 - dockWidthCompact) / 2.0;
        double clearanceAt600 = dockLeftAt600 - locateRightNarrow;
        Assert.True(clearanceAt600 >= 50.0, $"Expected >= 50px clearance at 600px width (actual: {clearanceAt600:0.##}px).");

        // Also stays >= 50px inside a 600px outer window accounting for ~14px non-client frame (586px inner width).
        double gridWidthAt586 = 586.0 - outerPadding;
        double dockLeftAt586 = (gridWidthAt586 - dockWidthCompact) / 2.0;
        double clearanceAt586 = dockLeftAt586 - locateRightNarrow;
        Assert.True(clearanceAt586 >= 50.0, $"Expected >= 50px clearance at 586px inner width (actual: {clearanceAt586:0.##}px).");
    }

    [Fact]
    public void PlayQueueDrawer_PreservesNowPlayingCardBorderAndExact588LocWatermark()
    {
        var doc = LoadViewDocument("Views/Controls/PlayQueueDrawer.xaml");
        var nowPlayingSection = doc.Descendants(PresentationNs + "StackPanel")
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "NowPlayingSection");
        Assert.NotNull(nowPlayingSection);

        var cardBorder = nowPlayingSection.Elements(PresentationNs + "Border")
            .SingleOrDefault(e => e.Attribute(XamlNs + "Name")?.Value == "NowPlayingCardBorder");
        Assert.NotNull(cardBorder);

        var codeBehindLines = File.ReadAllLines(ResolveRepoFile("Views/Controls/PlayQueueDrawer.xaml.cs")).Length;
        Assert.True(
            codeBehindLines <= 588,
            $"Views/Controls/PlayQueueDrawer.xaml.cs must stay <= 588 LOC (actual: {codeBehindLines}).");
    }

    private static double ParseThicknessLeft(string source, string controlName)
    {
        var match = Regex.Match(
            source,
            $@"{Regex.Escape(controlName)}\.Margin\s*=\s*new\s+Thickness\s*\(\s*(?<left>[0-9]+(?:\.[0-9]+)?)\s*,");
        Assert.True(match.Success, $"Expected Thickness margin assignment for {controlName}.");
        return ParseDouble(match.Groups["left"].Value);
    }

    private static double ParseConstDouble(string source, string constName)
    {
        var match = Regex.Match(
            source,
            $@"private\s+const\s+double\s+{Regex.Escape(constName)}\s*=\s*(?<val>[0-9]+(?:\.[0-9]+)?)\s*;");
        Assert.True(match.Success, $"Expected const double {constName}.");
        return ParseDouble(match.Groups["val"].Value);
    }

    private static double ParseStaticThicknessHorizontalSum(string source, string fieldName)
    {
        var match = Regex.Match(
            source,
            $@"private\s+static\s+readonly\s+Thickness\s+{Regex.Escape(fieldName)}\s*=\s*new\s*\(\s*(?<l>[0-9]+(?:\.[0-9]+)?)\s*,\s*[0-9]+(?:\.[0-9]+)?\s*,\s*(?<r>[0-9]+(?:\.[0-9]+)?)\s*,");
        Assert.True(match.Success, $"Expected static readonly Thickness {fieldName}.");
        return ParseDouble(match.Groups["l"].Value) + ParseDouble(match.Groups["r"].Value);
    }

    private static double ParseThicknessHorizontalSum(string? raw)
    {
        Assert.False(string.IsNullOrWhiteSpace(raw));
        var parts = raw.Split(',', StringSplitOptions.TrimEntries);
        Assert.Equal(4, parts.Length);
        return ParseDouble(parts[0]) + ParseDouble(parts[2]);
    }

    private static double ParseUniformOrHorizontalSum(string? raw)
    {
        Assert.False(string.IsNullOrWhiteSpace(raw));
        var parts = raw.Split(',', StringSplitOptions.TrimEntries);
        return parts.Length switch
        {
            1 => ParseDouble(parts[0]) * 2.0,
            2 or 4 => ParseDouble(parts[0]) + (parts.Length == 2 ? ParseDouble(parts[0]) : ParseDouble(parts[2])),
            _ => throw new FormatException($"Unexpected Thickness format: '{raw}'.")
        };
    }

    private static double ParseDouble(string? raw)
        => double.Parse(raw ?? throw new ArgumentNullException(nameof(raw)), CultureInfo.InvariantCulture);

    private static string ExtractMethodBody(string source, string methodName)
    {
        var declMatch = Regex.Match(
            source,
            $@"\b(?:private|internal|public|protected)\s+(?:static\s+)?[A-Za-z0-9_<>,\?\.\[\]]+\s+{Regex.Escape(methodName)}\s*\(");
        Assert.True(declMatch.Success, $"Expected method declaration '{methodName}'.");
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
