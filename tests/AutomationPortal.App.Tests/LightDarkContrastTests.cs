using System.IO;
using System.Xml.Linq;
using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>
/// Contrast is a test, not an eyeball, in Light and Dark (the four High Contrast themes are asserted in the Editor tests). Every identity and
/// tint pair the launchpad and the day stream draw is composed over the window and card the way WPF paints it, then held to WCAG AA:
/// 4.5:1 for text, 3:1 for glyphs and marks. Reads the token dictionaries themselves, so a changed token turns a test red.
/// </summary>
public class LightDarkContrastTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string Repo()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "AutomationPortal.sln"))) dir = Path.GetDirectoryName(dir);
        return dir!;
    }

    private static Dictionary<string, string> Read(params string[] relative)
    {
        var map = new Dictionary<string, string>();
        foreach (var rel in relative)
            foreach (var e in XDocument.Load(Path.Combine(new[] { Repo() }.Concat(rel.Split('/')).ToArray())).Descendants())
            {
                var key = (string?)e.Attribute(X + "Key");
                var color = e.Name.LocalName == "Color" ? e.Value : (string?)e.Attribute("Color");
                if (key is null || color is null) continue;
                var staticRef = System.Text.RegularExpressions.Regex.Match(color, @"StaticResource (\w+)");
                if (staticRef.Success && map.TryGetValue(staticRef.Groups[1].Value, out var target)) color = target;
                if (color == "White") color = "#FFFFFF";
                if (color.StartsWith('#')) map[key] = color.Trim();
            }
        return map;
    }

    public static Dictionary<string, string> Tokens(bool dark) => Read("src/AutomationPortal.Editor/Resources/Tokens.xaml",
        dark ? "src/AutomationPortal.Editor/Resources/Tokens.Dark.xaml" : "src/AutomationPortal.Editor/Resources/Tokens.Light.xaml",
        "src/AutomationPortal.App/Resources/Styles.xaml");

    private readonly record struct Rgb(double R, double G, double B);

    private static (Rgb Rgb, double A) Parse(string hex)
    {
        var h = hex.TrimStart('#');
        double A(int i) => Convert.ToInt32(h.Substring(i, 2), 16);
        return h.Length == 8 ? (new Rgb(A(2), A(4), A(6)), A(0) / 255.0) : (new Rgb(A(0), A(2), A(4)), 1.0);
    }

    private static Rgb Over(string top, Rgb under)
    {
        var (c, a) = Parse(top);
        return new Rgb(c.R * a + under.R * (1 - a), c.G * a + under.G * (1 - a), c.B * a + under.B * (1 - a));
    }

    private static double Lum(Rgb c)
    {
        static double L(double v) { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
    }

    private static double Ratio(Rgb a, Rgb b)
    {
        var (la, lb) = (Lum(a), Lum(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private const double Text = 4.5, Glyph = 3.0;

    /// <summary>True when the colour carries no hue (red, green and blue within 2 steps).</summary>
    private static bool IsNeutral(string hex)
    {
        var c = Parse(hex).Rgb;
        return Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) <= 2;
    }

    /// <summary>The colour keys with the colour a pill is tinted with and their token category, read from the source: the class itself needs WPF.</summary>
    private static List<(string Key, string Bottom, string Category)> ShortcutColours()
    {
        var source = File.ReadAllText(Path.Combine(Repo(), "src", "AutomationPortal.Editor", "Palette.cs"));
        var category = System.Text.RegularExpressions.Regex.Matches(source, @"\[""(\w+)""\] = ""(\w+)""").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        var all = System.Text.RegularExpressions.Regex.Matches(source, @"\(""(\w+)"", ""#\w{6}"", ""#(\w{6})""\)")
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value, category[m.Groups[1].Value])).ToList();
        Assert.Equal(15, all.Count);
        return all;
    }

    /// <summary>Every pair with its ratio; the ones below their threshold are returned as readable lines.</summary>
    public static List<string> Failures(IReadOnlyDictionary<string, string> t)
    {
        var window = Parse(t["DsWindowBrush"]).Rgb;
        var card = Over(t["DsCardBrush"], window);
        var bad = new List<string>();
        void Check(string what, Rgb fg, Rgb bg, double min)
        {
            var r = Ratio(fg, bg);
            if (r < min) bad.Add($"{what}: {r:0.00}:1 < {min}:1");
        }
        // Text drawn on a surface already composed: its own alpha is mixed in.
        Rgb Ink(string key, Rgb bg) => Over(t[key], bg);

        // Body text on the window and the card.
        foreach (var k in new[] { "DsTextPrimaryBrush", "DsTextSecondaryBrush" })
        {
            Check($"{k} on window", Ink(k, window), window, Text);
            Check($"{k} on card", Ink(k, card), card, Text);
        }

        // Family tints (files orange, text neutral grey, PC magenta): the family word (its own ink) on the tint at 4.5:1, the family colour as a glyph on it and on the card at 3:1, the white chip glyph on the solid family colour.
        var white = new Rgb(255, 255, 255);
        foreach (var fam in new[] { "Files", "Text", "Pc" })
        {
            var tint = Over(t[$"FlowFamily{fam}TintBrush"], card);
            foreach (var k in new[] { "DsTextPrimaryBrush", "DsTextSecondaryBrush" })
                Check($"{k} on {fam} tint", Ink(k, tint), tint, Text);
            var family = fam == "Pc" ? ShortcutFamily.Pc : Enum.Parse<ShortcutFamily>(fam);
            Check($"{fam} family word on its tile", Ink(ShortcutFamilies.WordInkKey(family), tint), tint, Text);
            Check($"{fam} family word glyph on its tile", Ink(ShortcutFamilies.WordInkKey(family), tint), tint, Glyph);
            if (fam == "Text" && !IsNeutral(t["FlowFamilyTextBrush"])) bad.Add("Text family colour is not neutral: " + t["FlowFamilyTextBrush"]);
            if (fam == "Text" && !IsNeutral(t["FlowFamilyTextTintBrush"])) bad.Add("Text family tint is not neutral: " + t["FlowFamilyTextTintBrush"]);
            var solid = Parse(t[$"FlowFamily{fam}Brush"]).Rgb;
            Check($"{fam} glyph on its tint", solid, tint, Glyph);
            Check($"{fam} glyph on card", solid, card, Glyph);
            Check($"chip glyph on {fam} solid", Parse(t["FlowChipForeground"]).Rgb, solid, Glyph);   // the chip carries an icon only, never text
        }

        // Flow Jade identity. As text (the lit shelf's label on its 16 % tint over the pill, the current title-strip button) it is the deeper or lighter
        // FlowIdentityTextBrush; as a glyph, rule, line or fill it is FlowIdentityBrush itself (3:1 on the card, the Now line and the dots).
        var identity = Parse(t["FlowIdentityBrush"]).Rgb;
        var identityText = Parse(t["FlowIdentityTextBrush"]).Rgb;
        var litShelf = Over("#29" + t["FlowIdentityBrush"].TrimStart('#')[^6..], card);   // opacity 0.16 of the identity colour
        Check("identity text on card", identityText, card, Text);
        Check("identity text on window", identityText, window, Text);
        Check("identity text on the lit shelf", identityText, litShelf, Text);
        Check("identity glyph on card", identity, card, Glyph);
        Check("identity glyph on the lit shelf", identity, litShelf, Glyph);
        Check("Now bubble text", Parse(t["FlowNowBubbleTextBrush"]).Rgb, Parse(t["FlowNowBubbleBrush"]).Rgb, Text);
        Check("Now line on card", Parse(t["FlowNowBubbleBrush"]).Rgb, card, Glyph);

        // State dots: each is a fill with a mark drawn on it (glyph) and sits on the card (non-text, 3:1). The mark's colour is chosen by StateDotInk.
        var onStatus = Parse(t["FlowOnStatusBrush"]).Rgb;
        var ok = Parse(t["FlowSuccessBrush"]).Rgb;
        var fail = Parse(t["FlowFailBrush"]).Rgb;
        var caution = Parse(t["DsCautionBrush"]).Rgb;
        Check("tick on success fill", onStatus, ok, Glyph);
        Check("cross on fail fill", onStatus, fail, Glyph);
        Check("mark on caution fill", onStatus, caution, Glyph);
        Check("mark on identity fill", Parse(t["FlowNowBubbleTextBrush"]).Rgb, identity, Glyph);
        Check("mark on stopped fill", window, Over(t["DsTextSecondaryBrush"], card), Glyph);
        Check("success dot on card", ok, card, Glyph);
        Check("fail dot on card", fail, card, Glyph);
        Check("caution dot on card", caution, card, Glyph);
        Check("stopped dot on card", Over(t["DsTextSecondaryBrush"], card), card, Glyph);

        // Switch and accent states: the knob and label on the accent fill, accent text on the card, and the card's own edge for the off state.
        Check("on-accent text on accent fill", Parse(t["DsOnAccentTextBrush"]).Rgb, Parse(t["DsAccentBrush"]).Rgb, Text);
        Check("accent text on card", Parse(t["DsAccentTextBrush"]).Rgb, card, Text);
        Check("accent fill (switch on) on card", Parse(t["DsAccentBrush"]).Rgb, card, Glyph);
        Check("focus ring on card", Parse(t["DsFocusRingBrush"]).Rgb, card, Glyph);
        Check("critical text on card", Parse(t["DsCriticalBrush"]).Rgb, card, Text);
        Check("success text on card", Parse(t["DsSuccessBrush"]).Rgb, card, Text);
        Check("caution text on card", Parse(t["DsCautionBrush"]).Rgb, card, Text);

        // Hints and placeholders are text too, and fields and colour choices are found by their outline, on every surface they sit on.
        var flyout = Parse(t["DsFlyoutBrush"]).Rgb;
        var canvas = Parse(t["DsCanvasBrush"]).Rgb;
        foreach (var (name, bg) in new[] { ("window", window), ("card", card), ("flyout", flyout), ("canvas", canvas) })
        {
            Check("DsTextTertiaryBrush on " + name, Ink("DsTextTertiaryBrush", bg), bg, Text);
            Check("DsControlStrokeBrush on " + name, Ink("DsControlStrokeBrush", bg), bg, Glyph);
        }

        // Shortcut and step colours: the glyph on the card, in a menu and on its own tint (a pill), and the white glyph on the solid square.
        foreach (var (key, bottom, category) in ShortcutColours())
        {
            var ink = Parse(t[$"DsCategoryInk{category}Brush"]).Rgb;
            var pill = Over("#30" + bottom, card);
            Check(key + " glyph on card", ink, card, Glyph);
            Check(key + " glyph in a menu", ink, flyout, Glyph);
            Check(key + " glyph on its pill", ink, pill, Glyph);
            Check("white glyph on " + key, white, Parse(t[$"DsCategory{category}Color"]).Rgb, Glyph);
        }
        return bad;
    }

    // History: on the previous tip the family colours and the success and fail colours were one value in both themes, tuned for white text on the solid
    // colour, so in Dark seven glyph and dot pairs were under 3:1 (Files 2.63, Text 2.34, Pc 2.20 on their tints; Text 2.72 and Pc 2.46 on the card; success dot
    // 2.77, fail dot 2.70). Dark now has its own family and status colours, so the Dark test below holds every pair, with no known gaps.

    [Fact]
    public void Every_launchpad_and_day_stream_pair_reaches_AA_in_light()
    {
        var bad = Failures(Tokens(false));
        Assert.True(bad.Count == 0, "Light:\n" + string.Join("\n", bad));
    }

    [Fact]
    public void Every_launchpad_and_day_stream_pair_reaches_AA_in_dark()
    {
        var bad = Failures(Tokens(true));
        Assert.True(bad.Count == 0, "Dark:\n" + string.Join("\n", bad));
    }

    [Theory]
    [InlineData(AutomationPortal.Core.RunStatus.Succeeded, "DsSuccessBrush")]
    [InlineData(AutomationPortal.Core.RunStatus.Failed, "DsCriticalBrush")]
    [InlineData(AutomationPortal.Core.RunStatus.Cancelled, "DsTextSecondaryBrush")]
    [InlineData(AutomationPortal.Core.RunStatus.Stopped, "DsCautionBrush")]
    public void The_status_marks_in_the_history_use_the_colours_of_the_theme(AutomationPortal.Core.RunStatus status, string key) =>
        Assert.Equal(key, new AutomationPortal.App.Pages.HistoryRowVm(new AutomationPortal.Core.RunRecord { Status = status }).StatusBrushKey);

    [Fact]
    public void The_checker_goes_red_for_a_known_bad_token()
    {
        // The same check that guards the real tokens fails when a family colour is too pale for the white chip glyph, when the identity text is the dark
        // theme's value on the light card, when the Dark theme falls back to the old shared family colour, and when a dot keeps a white tick on a light fill:
        // a test that cannot fail on a wrong token is worth nothing.
        var light = Tokens(false);
        Assert.Empty(Failures(light));
        light["FlowFamilyTextBrush"] = "#4FD1C5";
        Assert.Contains(Failures(light), f => f.StartsWith("chip glyph on Text solid"));
        // The previous tip's coloured Text family (blue glyph square and blue tint) is caught as not neutral, in both themes.
        light = Tokens(false);
        light["FlowFamilyTextBrush"] = "#0A77DA"; light["FlowFamilyTextTintBrush"] = "#1F0A77DA";
        Assert.Contains(Failures(light), f => f.StartsWith("Text family colour is not neutral"));
        Assert.Contains(Failures(light), f => f.StartsWith("Text family tint is not neutral"));
        var darkOld = Tokens(true);
        darkOld["FlowFamilyTextBrush"] = "#1B8CFC"; darkOld["FlowFamilyTextTintBrush"] = "#2E1B8CFC";
        Assert.Contains(Failures(darkOld), f => f.StartsWith("Text family colour is not neutral"));
        light = Tokens(false);
        light["FlowIdentityTextBrush"] = Tokens(true)["FlowIdentityTextBrush"];
        Assert.Contains(Failures(light), f => f.StartsWith("identity text on card"));
        var dark = Tokens(true);
        Assert.Empty(Failures(dark));
        dark["FlowNowBubbleBrush"] = "#3A2A66";
        Assert.Contains(Failures(dark), f => f.StartsWith("Now bubble text"));
        dark = Tokens(true);
        dark["FlowFamilyPcBrush"] = "#B82D74";   // the previous shared value
        Assert.Contains(Failures(dark), f => f.StartsWith("Pc glyph on card"));
        dark = Tokens(true);
        dark["FlowOnStatusBrush"] = "#FFFFFF";   // white tick on the light success fill
        Assert.Contains(Failures(dark), f => f.StartsWith("tick on success fill"));
    }

    // ---- identity: Flow Jade, and the colours that must stay apart from it ----

    private static (double L, double A, double B) Lab(Rgb c)
    {
        static double Lin(double v) { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        double r = Lin(c.R), g = Lin(c.G), b = Lin(c.B);
        double x = (0.4124 * r + 0.3576 * g + 0.1805 * b) / 0.95047, y = 0.2126 * r + 0.7152 * g + 0.0722 * b, z = (0.0193 * r + 0.1192 * g + 0.9505 * b) / 1.08883;
        static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : 7.787 * t + 16.0 / 116;
        double fx = F(x), fy = F(y), fz = F(z);
        return (116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));
    }

    /// <summary>CIE76 colour difference between two #RRGGBB colours.</summary>
    public static double DeltaE(string a, string b)
    {
        var (l1, a1, b1) = Lab(Parse(a).Rgb);
        var (l2, a2, b2) = Lab(Parse(b).Rgb);
        return Math.Sqrt((l1 - l2) * (l1 - l2) + (a1 - a2) * (a1 - a2) + (b1 - b2) * (b1 - b2));
    }

    [Theory]
    [InlineData(false, "#0A7A5A", "#0E7490")]
    [InlineData(true, "#1CA067", "#2DD4BF")]
    public void Identity_is_Flow_Jade_and_the_families_stay_25_CIE76_from_it_from_each_other_and_from_the_status_and_AI_Host_colours(bool dark, string jade, string aiHost)
    {
        var t = Tokens(dark);
        Assert.Equal(jade, t["FlowIdentityBrush"], ignoreCase: true);
        Assert.Equal(jade, t["FlowNowBubbleBrush"], ignoreCase: true);
        var fam = new[] { "Files", "Text", "Pc" }.ToDictionary(f => f, f => t[$"FlowFamily{f}Brush"]);
        var success = t["DsSuccessBrush"];
        foreach (var (name, hex) in fam)
        {
            Assert.True(DeltaE(hex, jade) >= 25, $"{name} family is only {DeltaE(hex, jade):0.0} from jade");
            foreach (var (other, otherHex) in fam.Where(o => o.Key != name))
                Assert.True(DeltaE(hex, otherHex) >= 25, $"{name} and {other} families are only {DeltaE(hex, otherHex):0.0} apart");
        }
        // The Text family is neutral grey: it keeps its distance from the green and teal semantics too.
        Assert.True(DeltaE(fam["Text"], success) >= 25, $"Text family is {DeltaE(fam["Text"], success):0.0} from the success green");
        Assert.True(DeltaE(fam["Text"], aiHost) >= 25, $"Text family is {DeltaE(fam["Text"], aiHost):0.0} from AI Host teal");
        Assert.True(DeltaE(success, jade) >= 25, $"success green is {DeltaE(success, jade):0.0} from jade");
        Assert.True(DeltaE(t["FlowSuccessBrush"], jade) >= 25, $"success dot is {DeltaE(t["FlowSuccessBrush"], jade):0.0} from jade");
    }

    [Fact]
    public void The_old_identity_violet_is_gone_from_the_app_and_only_the_shortcut_colour_Violet_keeps_its_value()
    {
        var src = Path.Combine(Repo(), "src");
        var hits = new List<string>();
        foreach (var file in Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories).Where(f => (f.EndsWith(".xaml") || f.EndsWith(".cs")) && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)))
        {
            var text = File.ReadAllText(file);
            if (text.Contains("B69CFF", StringComparison.OrdinalIgnoreCase)) hits.Add(file + " has the dark violet B69CFF");
            if (text.Contains("7A3FD1", StringComparison.OrdinalIgnoreCase) && !file.EndsWith("Tokens.xaml")) hits.Add(file + " has the light violet 7A3FD1");
            if (text.Contains("Flow violet", StringComparison.OrdinalIgnoreCase)) hits.Add(file + " still says Flow violet");
        }
        Assert.True(hits.Count == 0, string.Join("\n", hits));
        Assert.Contains("#7A3FD1", File.ReadAllText(Path.Combine(src, "AutomationPortal.Editor", "Resources", "Tokens.xaml")));   // the Violet shortcut colour
    }

    [Fact]
    public void The_empty_state_art_gradient_carries_a_white_glyph_at_both_ends()
    {
        var t = Tokens(false);
        foreach (var k in new[] { "DsFlowArtStartColor", "DsFlowArtEndColor" })
            Assert.True(Ratio(Parse(t[k]).Rgb, new Rgb(255, 255, 255)) >= Glyph, k + " is too light for the white glyph");
    }

    [Theory]
    [InlineData("FlowSuccessBrush", "FlowOnStatusBrush")]
    [InlineData("FlowFailBrush", "FlowOnStatusBrush")]
    [InlineData("DsCautionBrush", "FlowOnStatusBrush")]
    [InlineData("FlowIdentityBrush", "FlowNowBubbleTextBrush")]
    [InlineData("DsTextSecondaryBrush", "DsWindowBrush")]
    [InlineData("FlowFamilyFilesBrush", "FlowChipForeground")]
    [InlineData("SomethingElse", "FlowChipForeground")]
    public void A_state_dot_draws_the_mark_that_suits_its_fill(string fill, string ink) =>
        Assert.Equal(ink, AutomationPortal.App.Logic.StateDotInk.ForFill(fill));

    [Fact]
    public void Light_and_dark_define_the_same_launchpad_tokens()
    {
        var light = Tokens(false);
        var dark = Tokens(true);
        foreach (var k in light.Keys.Where(k => k.StartsWith("Flow", StringComparison.Ordinal)))
            Assert.True(dark.ContainsKey(k), k + " is missing in Dark");
    }
}
