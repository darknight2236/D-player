using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace DPlayer.Tests.Theming;

public sealed class ThemePaletteParityTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static readonly string[] RequiredKeys =
    [
        // Existing legacy compatible aliases
        "BackgroundPrimary",
        "BackgroundSecondary",
        "BackgroundTertiary",
        "ForegroundPrimary",
        "ForegroundSecondary",
        "ForegroundDisabled",
        "AccentPrimary",
        "AccentHover",
        "AccentPressed",
        "AccentForeground",
        "SliderTrack",
        "SliderThumb",
        "DangerHover",

        // Glass and surface layers
        "ShellGlassOverlayBrush",
        "ShellFallbackBackground",
        "AeroSheenBrush",
        "TitleBarBackground",
        "SidebarBackground",
        "ContentRegionBackground",
        "RightPaneBackground",
        "PlayerBarBackground",
        "SurfaceCardBackground",
        "SurfaceElevatedBackground",
        "SurfaceInputBackground",
        "SurfacePopupBackground",
        "TransportDockBackground",
        "DrawerScrimBrush",
        "DefaultAmbientGlowBrush",
        "NowPlayingBackdropScrimBrush",
        "NowPlayingDockBackground",

        // Borders and dividers
        "BorderElevationBrush",
        "BorderSubtleBrush",
        "BorderInteractiveBrush",
        "BorderAccentBrush",
        "WindowBorderColor",

        // Interaction states
        "HoverFillBrush",
        "PressedFillBrush",
        "SelectionFillBrush",
        "SelectionBorderBrush",
        "PlayingRowFillBrush",
        "PlayingRowBorderBrush",
        "NavIndicatorBrush",
        "PlayOrbFillBrush",
        "PlayOrbHoverFillBrush",
        "PlayOrbBorderBrush",
        "SeekFillBrush",
        "SliderThumbBrush",
        "CloseButtonHoverBrush",

        // Pills and lyrics
        "PillAccentFillBrush",
        "PillAccentBorderBrush",
        "PillAccentForeground",
        "PillNeutralFillBrush",
        "PillNeutralBorderBrush",
        "PillNeutralForeground",
        "LyricActivePrimaryBrush",
        "LyricActiveSecondaryBrush",
        "LyricInactivePrimaryBrush",
        "LyricInactiveSecondaryBrush",
        "LyricUnsyncedPrimaryBrush",
        "LyricUnsyncedSecondaryBrush",

        // Desktop lyrics
        "DesktopLyricsHoverSurfaceBrush",
        "DesktopLyricsHoverBorderBrush",
        "DesktopLyricsToolbarBackground",
        "DesktopLyricsToolbarBorderBrush",
        "DesktopLyricsUnlockHoverBrush",

        // Mini player
        "MiniPlayerSurfaceBackground",
        "MiniPlayerBorderBrush",
        "MiniPlayerOuterShadowBrush",
        "MiniPlayerInnerShadowBrush",
        "MiniPlayerHudBackground"
    ];

    private static readonly Regex StaticResourceRegex = new(
        @"\{StaticResource\s+(?:ResourceKey\s*=\s*)?(?<key>[A-Za-z0-9_\.]+)\s*\}",
        RegexOptions.Compiled);

    private static readonly Regex DynamicResourceRegex = new(
        @"\{DynamicResource\s+",
        RegexOptions.Compiled);

    private static readonly Regex XmlCommentRegex = new(
        @"<!--.*?-->",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex ClearTypeEnabledRegex = new(
        @"ClearTypeHint\s*=\s*""Enabled""",
        RegexOptions.Compiled);

    [Fact]
    public void DarkAndLightPalettes_HaveIdenticalResourceKeys()
    {
        var darkKeys = LoadPaletteKeys("Themes/Palettes/DarkTwilight.xaml");
        var lightKeys = LoadPaletteKeys("Themes/Palettes/LightFrost.xaml");

        var darkDuplicates = FindDuplicates(darkKeys);
        var lightDuplicates = FindDuplicates(lightKeys);

        Assert.True(darkDuplicates.Count == 0,
            $"DarkTwilight.xaml contains duplicate x:Key entries: {string.Join(", ", darkDuplicates)}");
        Assert.True(lightDuplicates.Count == 0,
            $"LightFrost.xaml contains duplicate x:Key entries: {string.Join(", ", lightDuplicates)}");

        var darkSet = darkKeys.ToHashSet(StringComparer.Ordinal);
        var lightSet = lightKeys.ToHashSet(StringComparer.Ordinal);

        var onlyInDark = darkSet.Except(lightSet, StringComparer.Ordinal).OrderBy(k => k).ToList();
        var onlyInLight = lightSet.Except(darkSet, StringComparer.Ordinal).OrderBy(k => k).ToList();

        Assert.True(onlyInDark.Count == 0 && onlyInLight.Count == 0,
            $"Palette key mismatch. Only in DarkTwilight: [{string.Join(", ", onlyInDark)}]; " +
            $"Only in LightFrost: [{string.Join(", ", onlyInLight)}]");
    }

    [Fact]
    public void BothPalettes_ContainAllRequiredSemanticAndLegacyKeys()
    {
        var darkDoc = LoadPaletteDocument("Themes/Palettes/DarkTwilight.xaml");
        var lightDoc = LoadPaletteDocument("Themes/Palettes/LightFrost.xaml");

        AssertContainsRequiredKeys("DarkTwilight.xaml", darkDoc);
        AssertContainsRequiredKeys("LightFrost.xaml", lightDoc);
    }

    [Fact]
    public void FontsAndControls_UseDynamicResourceForPaletteBrushes()
    {
        var repoRoot = FindRepoRoot();
        var paletteKeys = LoadPaletteKeys("Themes/Palettes/DarkTwilight.xaml")
            .Concat(LoadPaletteKeys("Themes/Palettes/LightFrost.xaml"))
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(paletteKeys);

        var targetFiles = new[]
        {
            "Themes/Fonts.xaml",
            "Themes/Controls.xaml",
            "Themes/ListStyles.xaml"
        };

        var violations = new List<string>();
        foreach (var relativePath in targetFiles)
        {
            var fullPath = Path.Combine(repoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(fullPath), $"Expected theme dictionary file does not exist: {relativePath}");

            var content = File.ReadAllText(fullPath);
            var lines = content.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                foreach (Match match in StaticResourceRegex.Matches(line))
                {
                    var key = match.Groups["key"].Value;
                    if (paletteKeys.Contains(key))
                    {
                        violations.Add($"{relativePath}:{i + 1} uses StaticResource for palette key '{key}'");
                    }
                }
            }

            var doc = XDocument.Parse(content);
            foreach (var stop in doc.Descendants(PresentationNs + "GradientStop"))
            {
                var colorValue = stop.Attribute("Color")?.Value ?? string.Empty;
                if (DynamicResourceRegex.IsMatch(colorValue))
                {
                    violations.Add($"{relativePath} uses DynamicResource inside GradientStop.Color ('{colorValue}')");
                }
            }
        }

        Assert.True(violations.Count == 0,
            $"Found palette resource binding violations:{Environment.NewLine}{string.Join(Environment.NewLine, violations)}");
    }

    [Fact]
    public void AllViews_UseDynamicResourceForPaletteBrushes()
    {
        var repoRoot = FindRepoRoot();
        var paletteKeys = LoadPaletteKeys("Themes/Palettes/DarkTwilight.xaml")
            .Concat(LoadPaletteKeys("Themes/Palettes/LightFrost.xaml"))
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(paletteKeys);

        var viewsDir = Path.Combine(repoRoot, "Views");
        var themesDir = Path.Combine(repoRoot, "Themes");
        Assert.True(Directory.Exists(viewsDir), "Expected Views directory to exist.");
        Assert.True(Directory.Exists(themesDir), "Expected Themes directory to exist.");

        var viewFiles = Directory.GetFiles(viewsDir, "*.xaml", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var themeFiles = Directory.GetFiles(themesDir, "*.xaml", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Assert.NotEmpty(viewFiles);
        Assert.NotEmpty(themeFiles);

        var violations = new List<string>();

        foreach (var fullPath in viewFiles)
        {
            var relativePath = Path.GetRelativePath(repoRoot, fullPath).Replace('\\', '/');
            var rawContent = File.ReadAllText(fullPath);
            var strippedContent = StripXmlCommentsPreservingLines(rawContent);
            var lines = strippedContent.Split('\n');

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                foreach (Match match in StaticResourceRegex.Matches(line))
                {
                    var key = match.Groups["key"].Value;
                    if (paletteKeys.Contains(key))
                    {
                        violations.Add($"{relativePath}:{i + 1} uses StaticResource for palette key '{key}'");
                    }
                }

                if (ClearTypeEnabledRegex.IsMatch(line))
                {
                    violations.Add($"{relativePath}:{i + 1} sets ClearTypeHint=\"Enabled\"");
                }
            }

            var doc = XDocument.Parse(strippedContent);
            foreach (var stop in doc.Descendants(PresentationNs + "GradientStop"))
            {
                var colorValue = stop.Attribute("Color")?.Value ?? string.Empty;
                if (DynamicResourceRegex.IsMatch(colorValue))
                {
                    violations.Add($"{relativePath} uses DynamicResource inside GradientStop.Color ('{colorValue}')");
                }
            }
        }

        foreach (var fullPath in themeFiles)
        {
            var relativePath = Path.GetRelativePath(repoRoot, fullPath).Replace('\\', '/');
            var rawContent = File.ReadAllText(fullPath);
            var strippedContent = StripXmlCommentsPreservingLines(rawContent);
            var lines = strippedContent.Split('\n');

            for (var i = 0; i < lines.Length; i++)
            {
                if (ClearTypeEnabledRegex.IsMatch(lines[i]))
                {
                    violations.Add($"{relativePath}:{i + 1} sets ClearTypeHint=\"Enabled\"");
                }
            }
        }

        Assert.True(violations.Count == 0,
            $"Found view/theme dynamic resource or ClearTypeHint violations:{Environment.NewLine}{string.Join(Environment.NewLine, violations)}");
    }

    private static string StripXmlCommentsPreservingLines(string content)
    {
        return XmlCommentRegex.Replace(content, static match =>
            string.Concat(match.Value.Select(c => c == '\n' ? '\n' : ' ')));
    }

    private static void AssertContainsRequiredKeys(string fileName, XDocument doc)
    {
        var root = doc.Root ?? throw new InvalidOperationException($"{fileName} has no root element.");
        var entries = root.Elements()
            .Where(e => e.Attribute(XamlNs + "Key") is not null)
            .ToList();

        var keys = entries
            .Select(e => e.Attribute(XamlNs + "Key")!.Value)
            .ToHashSet(StringComparer.Ordinal);

        var missing = RequiredKeys.Where(k => !keys.Contains(k)).ToList();
        Assert.True(missing.Count == 0,
            $"{fileName} is missing required keys: {string.Join(", ", missing)}");

        var windowBorderElement = entries.Single(e => e.Attribute(XamlNs + "Key")!.Value == "WindowBorderColor");
        Assert.Equal("Color", windowBorderElement.Name.LocalName);
    }

    private static XDocument LoadPaletteDocument(string relativePath)
    {
        var repoRoot = FindRepoRoot();
        var fullPath = Path.Combine(repoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(fullPath), $"Expected palette file does not exist: {relativePath}");
        return XDocument.Load(fullPath);
    }

    private static List<string> LoadPaletteKeys(string relativePath)
    {
        var doc = LoadPaletteDocument(relativePath);
        var root = doc.Root ?? throw new InvalidOperationException($"{relativePath} has no root element.");
        return root.Elements()
            .Select(e => e.Attribute(XamlNs + "Key")?.Value)
            .Where(k => !string.IsNullOrEmpty(k))
            .Cast<string>()
            .ToList();
    }

    private static List<string> FindDuplicates(IEnumerable<string> keys)
    {
        return keys
            .GroupBy(k => k, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .OrderBy(k => k)
            .ToList();
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "D-player.slnf")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate repository root containing D-player.slnf starting from {AppContext.BaseDirectory}");
    }
}
