using System.IO;
using System.Xml.Linq;
using Xunit;

namespace AutomationPortal.Editor.Tests;

/// <summary>
/// In high contrast every launchpad and day stream colour is a Windows system colour. This checks each text-on-colour pair the
/// launchpad and the stream use (family square and its glyph, family tint and the text on it, the Now bubble, the identity colour as
/// text) against each Windows 11 contrast theme, so a token that maps to the wrong system colour fails here rather than on screen.
/// </summary>
public class HighContrastTokenContrastTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>The system colours of the four Windows 11 contrast themes (Settings &gt; Accessibility &gt; Contrast themes).</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Themes = new Dictionary<string, IReadOnlyDictionary<string, string>>
    {
        ["Aquatic"] = new Dictionary<string, string> { ["WindowColor"] = "#202020", ["WindowTextColor"] = "#FFFFFF", ["HotTrackColor"] = "#75E9FC", ["GrayTextColor"] = "#A6A6A6", ["HighlightColor"] = "#8EE3F0", ["HighlightTextColor"] = "#263B50" },
        ["Desert"] = new Dictionary<string, string> { ["WindowColor"] = "#FFFAEF", ["WindowTextColor"] = "#3D3D3D", ["HotTrackColor"] = "#1C5E75", ["GrayTextColor"] = "#676767", ["HighlightColor"] = "#903909", ["HighlightTextColor"] = "#FFF5E3" },
        ["Dusk"] = new Dictionary<string, string> { ["WindowColor"] = "#2D3236", ["WindowTextColor"] = "#B6F6F0", ["HotTrackColor"] = "#70EBDE", ["GrayTextColor"] = "#A6A6A6", ["HighlightColor"] = "#A1BFDE", ["HighlightTextColor"] = "#212D3B" },
        ["Night sky"] = new Dictionary<string, string> { ["WindowColor"] = "#000000", ["WindowTextColor"] = "#FFFFFF", ["HotTrackColor"] = "#8080FF", ["GrayTextColor"] = "#A6A6A6", ["HighlightColor"] = "#D6B4FD", ["HighlightTextColor"] = "#2B2B2B" },
    };

    /// <summary>(background, text): a transparent background shows the card under it.</summary>
    public static readonly (string Background, string Foreground)[] Pairs =
    {
        ("FlowFamilyFilesBrush", "FlowChipForeground"), ("FlowFamilyTextBrush", "FlowChipForeground"), ("FlowFamilyPcBrush", "FlowChipForeground"),
        ("FlowFamilyFilesTintBrush", "DsTextPrimaryBrush"), ("FlowFamilyTextTintBrush", "DsTextPrimaryBrush"), ("FlowFamilyPcTintBrush", "DsTextPrimaryBrush"),
        ("FlowFamilyFilesTintBrush", "DsTextSecondaryBrush"), ("FlowFamilyTextTintBrush", "DsTextSecondaryBrush"), ("FlowFamilyPcTintBrush", "DsTextSecondaryBrush"),
        ("FlowNowBubbleBrush", "FlowNowBubbleTextBrush"),
        ("DsCardBrush", "FlowIdentityBrush"),
        ("DsCardBrush", "FlowIdentityTextBrush"),
        ("DsCardBrush", "DsAccentTextBrush"),
        // Glyphs and state dots: the family colour and the status colours as a glyph or dot on the card, and the mark drawn on each state dot.
        ("DsCardBrush", "FlowFamilyFilesBrush"), ("DsCardBrush", "FlowFamilyTextBrush"), ("DsCardBrush", "FlowFamilyPcBrush"),
        ("DsCardBrush", "FlowSuccessBrush"), ("DsCardBrush", "FlowFailBrush"),
        ("FlowSuccessBrush", "FlowOnStatusBrush"), ("FlowFailBrush", "FlowOnStatusBrush"),
        // Text straight on the window (headings, page titles, hints, placeholder labels) and on the window's own layers.
        ("ApplicationBackgroundBrush", "DsTextPrimaryBrush"), ("ApplicationBackgroundBrush", "DsTextSecondaryBrush"), ("ApplicationBackgroundBrush", "DsTextTertiaryBrush"),
        ("ApplicationBackgroundBrush", "TextFillColorPrimaryBrush"), ("ApplicationBackgroundBrush", "TextFillColorSecondaryBrush"), ("ApplicationBackgroundBrush", "TextFillColorTertiaryBrush"),
        ("DsWindowBrush", "DsTextPrimaryBrush"), ("DsCanvasBrush", "DsTextPrimaryBrush"), ("DsLayerBrush", "DsTextSecondaryBrush"),
    };

    [Fact]
    public void The_window_background_and_its_layers_are_the_system_window_colour()
    {
        var map = Map();
        foreach (var key in new[] { "ApplicationBackgroundBrush", "DsWindowBrush", "DsCanvasBrush", "DsLayerBrush", "DsCardBrush", "SolidBackgroundFillColorBaseBrush" })
        {
            Assert.True(map.ContainsKey(key), key + " is missing from the high contrast dictionary");
            Assert.Equal("WindowColor", map[key]);
        }
        Assert.Equal("ApplicationBackgroundBrush", HighContrast.WindowBackgroundKey);
    }

    private static string HighContrastXaml()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "src", "AutomationPortal.Editor", "Resources", "Tokens.HighContrast.xaml");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("Tokens.HighContrast.xaml not found above " + AppContext.BaseDirectory);
    }

    /// <summary>Each brush key of the high contrast dictionary and the system colour (or "Transparent") it uses.</summary>
    private static Dictionary<string, string> Map()
    {
        var map = new Dictionary<string, string>();
        foreach (var e in XDocument.Load(HighContrastXaml()).Descendants().Where(e => e.Name.LocalName == "SolidColorBrush"))
        {
            var key = (string?)e.Attribute(X + "Key");
            var color = (string?)e.Attribute("Color");
            if (key is null || color is null) continue;
            var m = System.Text.RegularExpressions.Regex.Match(color, @"SystemColors\.(\w+)\}");
            map[key] = m.Success ? m.Groups[1].Value : color.Trim();
        }
        return map;
    }

    private static double Luminance(string hex)
    {
        static double C(int v) { var c = v / 255.0; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
        var h = hex.TrimStart('#');
        return 0.2126 * C(Convert.ToInt32(h[..2], 16)) + 0.7152 * C(Convert.ToInt32(h[2..4], 16)) + 0.0722 * C(Convert.ToInt32(h[4..6], 16));
    }

    public static double Contrast(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    [Fact]
    public void The_contrast_formula_matches_known_values()
    {
        Assert.Equal(21.0, Contrast("#000000", "#FFFFFF"), 1);
        Assert.InRange(Contrast("#0A7A5A", "#FFFFFF"), 5.3, 5.4);   // Flow Jade (light) on white, as the swatch sheet says
        Assert.InRange(Contrast("#1CA067", "#202020"), 4.8, 4.95);   // Flow Jade (dark) on the dark window
    }

    [Fact]
    public void Every_family_tint_and_foreground_pair_reaches_4_5_to_1_in_every_contrast_theme()
    {
        var map = Map();
        var problems = new List<string>();
        foreach (var (bgKey, fgKey) in Pairs)
        {
            Assert.True(map.ContainsKey(bgKey), bgKey + " is missing from the high contrast dictionary");
            Assert.True(map.ContainsKey(fgKey), fgKey + " is missing from the high contrast dictionary");
            foreach (var (theme, colors) in Themes)
            {
                // A transparent fill (no tints in high contrast) shows the card, which is the window colour.
                var bgName = map[bgKey] == "Transparent" ? map["DsCardBrush"] : map[bgKey];
                var fgName = map[fgKey];
                if (!colors.TryGetValue(bgName, out var bg) || !colors.TryGetValue(fgName, out var fg)) { problems.Add($"{bgKey}/{fgKey}: not a system colour ({bgName}, {fgName})"); continue; }
                var ratio = Contrast(bg, fg);
                if (ratio < 4.5) problems.Add($"{theme}: {fgKey} on {bgKey} is {ratio:0.00}:1");
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void High_contrast_has_no_tints_and_no_fixed_colours_for_the_launchpad()
    {
        var map = Map();
        foreach (var key in map.Keys.Where(k => k.StartsWith("Flow", StringComparison.Ordinal)))
            Assert.True(map[key] == "Transparent" || map[key].EndsWith("Color", StringComparison.Ordinal), key + " uses a fixed colour: " + map[key]);
        foreach (var tint in new[] { "FlowFamilyFilesTintBrush", "FlowFamilyTextTintBrush", "FlowFamilyPcTintBrush" })
            Assert.Equal("Transparent", map[tint]);
    }
}

public class AccentTextContrastTests
{
    [Fact]
    public void A_translucent_card_is_judged_by_the_colour_it_shows_over_the_window()
    {
        // Dark cards are #0DFFFFFF: over the #202020 window that is #2B2B2B, not white. Judging accent text against white made
        // dark-mode links dark blue on a dark card.
        var shown = AutomationPortal.Editor.DesignTokens.OverBase(System.Windows.Media.Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF), System.Windows.Media.Color.FromRgb(0x20, 0x20, 0x20));
        Assert.Equal(System.Windows.Media.Color.FromRgb(0x2B, 0x2B, 0x2B), shown);
        var light = System.Windows.Media.Color.FromRgb(0x99, 0xEB, 0xFF);
        var kept = AutomationPortal.Core.AppearanceMath.EnsureContrast((light.R, light.G, light.B), (shown.R, shown.G, shown.B));
        Assert.Equal((light.R, light.G, light.B), kept);
        Assert.Equal(System.Windows.Media.Colors.White, AutomationPortal.Editor.DesignTokens.OverBase(System.Windows.Media.Colors.White, System.Windows.Media.Colors.Black));
    }
}
