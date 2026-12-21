using System.IO;
using System.Xml.Linq;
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

        // Family tints (files orange, text teal, PC magenta): text on the tint, the family colour as a glyph on it, white text on the solid family colour.
        var white = new Rgb(255, 255, 255);
        foreach (var fam in new[] { "Files", "Text", "Pc" })
        {
            var tint = Over(t[$"FlowFamily{fam}TintBrush"], card);
            foreach (var k in new[] { "DsTextPrimaryBrush", "DsTextSecondaryBrush" })
                Check($"{k} on {fam} tint", Ink(k, tint), tint, Text);
            var solid = Parse(t[$"FlowFamily{fam}Brush"]).Rgb;
            Check($"{fam} glyph on its tint", solid, tint, Glyph);
            Check($"{fam} glyph on card", solid, card, Glyph);
            Check($"chip text on {fam} solid", Parse(t["FlowChipForeground"]).Rgb, solid, Text);
        }

        // Flow violet identity: the lit shelf's label (on its 16 % tint over the pill), the Now line and bubble.
        var identity = Parse(t["FlowIdentityBrush"]).Rgb;
        Check("identity text on card", identity, card, Text);
        var litShelf = Over("#29" + t["FlowIdentityBrush"].TrimStart('#')[^6..], card);   // opacity 0.16 of the identity colour
        Check("identity text on the lit shelf", identity, litShelf, Text);
        Check("Now bubble text", Parse(t["FlowNowBubbleTextBrush"]).Rgb, Parse(t["FlowNowBubbleBrush"]).Rgb, Text);

        // Status ticks and crosses: white mark on the success and fail fills (glyph), the same colours as dots on the card (non-text).
        var ok = Parse(t["DsCategoryGreenColor"]).Rgb;
        var fail = Parse(t["DsCategoryRedColor"]).Rgb;
        Check("tick on success fill", white, ok, Glyph);
        Check("cross on fail fill", white, fail, Glyph);
        Check("success dot on card", ok, card, Glyph);
        Check("fail dot on card", fail, card, Glyph);

        // Switch and accent states: the knob and label on the accent fill, accent text on the card, and the card's own edge for the off state.
        Check("on-accent text on accent fill", Parse(t["DsOnAccentTextBrush"]).Rgb, Parse(t["DsAccentBrush"]).Rgb, Text);
        Check("accent text on card", Parse(t["DsAccentTextBrush"]).Rgb, card, Text);
        Check("accent fill (switch on) on card", Parse(t["DsAccentBrush"]).Rgb, card, Glyph);
        Check("focus ring on card", Parse(t["DsFocusRingBrush"]).Rgb, card, Glyph);
        Check("critical text on card", Parse(t["DsCriticalBrush"]).Rgb, card, Text);
        Check("success text on card", Parse(t["DsSuccessBrush"]).Rgb, card, Text);
        return bad;
    }

    /// <summary>
    /// OPEN gaps in Dark (listed in the audit, colours not changed here): the family colours and the success and fail colours are one value in both themes,
    /// tuned for white text on the solid colour, so as a glyph or dot on the dark card they fall under 3:1. The test pins exactly this list: a new failure
    /// turns it red, and so does a fix (remove the line then).
    /// </summary>
    private static readonly string[] KnownDarkGlyphGaps =
    {
        "Files glyph on its tint", "Text glyph on its tint", "Text glyph on card", "Pc glyph on its tint", "Pc glyph on card", "success dot on card", "fail dot on card",
    };

    private static string[] Names(IEnumerable<string> failures) => failures.Select(f => f[..f.IndexOf(':')]).OrderBy(n => n).ToArray();

    [Fact]
    public void Every_launchpad_and_day_stream_pair_reaches_AA_in_light()
    {
        var bad = Failures(Tokens(false));
        Assert.True(bad.Count == 0, "Light:\n" + string.Join("\n", bad));
    }

    [Fact]
    public void In_dark_every_text_pair_reaches_4_5_and_only_the_known_glyph_gaps_remain()
    {
        var bad = Failures(Tokens(true));
        Assert.Equal(KnownDarkGlyphGaps.OrderBy(n => n).ToArray(), Names(bad));
        Assert.DoesNotContain(bad, f => f.EndsWith("< 4.5:1"));
    }

    [Fact]
    public void The_checker_goes_red_for_a_known_bad_token()
    {
        // The same check that guards the real tokens fails when the teal family colour is too pale for white chip text, and when the
        // identity violet is the dark theme's pale value on the light card: a test that cannot fail on a wrong token is worth nothing.
        var light = Tokens(false);
        Assert.Empty(Failures(light));
        light["FlowFamilyTextBrush"] = "#4FD1C5";
        Assert.Contains(Failures(light), f => f.StartsWith("chip text on Text solid"));
        light = Tokens(false);
        light["FlowIdentityBrush"] = Tokens(true)["FlowIdentityBrush"];
        Assert.Contains(Failures(light), f => f.StartsWith("identity text on card"));
        var dark = Tokens(true);
        dark["FlowNowBubbleBrush"] = "#3A2A66";
        Assert.Contains(Failures(dark), f => f.StartsWith("Now bubble text"));
    }

    [Fact]
    public void Light_and_dark_define_the_same_launchpad_tokens()
    {
        var light = Tokens(false);
        var dark = Tokens(true);
        foreach (var k in light.Keys.Where(k => k.StartsWith("Flow", StringComparison.Ordinal)))
            Assert.True(dark.ContainsKey(k), k + " is missing in Dark");
    }
}
