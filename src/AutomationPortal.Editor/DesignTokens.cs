using System.Windows;
using System.Windows.Media;
using AutomationPortal.Core;
using Wpf.Ui.Appearance;

namespace AutomationPortal.Editor;

/// <summary>
/// Keeps the shared design tokens (Resources/Tokens*.xaml) in step with the theme: the light, dark or high contrast
/// dictionary is swapped in when the theme or the Windows high contrast setting changes, and the accent tokens follow the Windows accent.
/// </summary>
public static class DesignTokens
{
    private const string Folder = "pack://application:,,,/AutomationPortal.Editor;component/Resources/";

    private static bool _attached;
    private static (ResourceDictionary? Resources, string Set, Color? Override, Color? Accent)? _lastApplied;

    /// <summary>Merges the token dictionaries and follows theme changes. Safe to call more than once.</summary>
    public static void Attach(Application app)
    {
        if (_attached) return;
        _attached = true;
        var merged = app.Resources.MergedDictionaries;
        if (!merged.Any(d => IsNamed(d, "Tokens")))
            merged.Add(new ResourceDictionary { Source = new Uri(Folder + "Tokens.xaml", UriKind.Absolute) });
        Apply(app);
        ApplicationThemeManager.Changed += (_, _) => Apply(app);
    }

    /// <summary>Which token set is in force right now.</summary>
    public static string CurrentSet =>
        HighContrast.Active ? "HighContrast" : ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Dark ? "Dark" : "Light";

    /// <summary>Swaps in the token set for the current theme and refreshes the accent tokens.</summary>
    public static void Apply(Application app)
    {
        var merged = app.Resources.MergedDictionaries;
        var set = CurrentSet;
        var accent = set == "HighContrast" ? null : app.TryFindResource("AccentFillColorDefaultBrush") as SolidColorBrush;
        var key = (app.Resources, set, AccentOverride, accent?.Color);
        if (_lastApplied == key) return;
        _lastApplied = key;
        var current = merged.FirstOrDefault(d => d.Source is { } s && s.OriginalString.Contains("/Tokens.", StringComparison.Ordinal) && !IsNamed(d, "Tokens"));
        if (current is null || !IsNamed(current, "Tokens." + set))
        {
            if (current is not null) merged.Remove(current);
            merged.Add(new ResourceDictionary { Source = new Uri(Folder + "Tokens." + set + ".xaml", UriKind.Absolute) });
        }
        ApplyAccent(app, set == "HighContrast", accent);
    }

    private static bool IsNamed(ResourceDictionary d, string name) =>
        d.Source is { } s && s.OriginalString.EndsWith("/" + name + ".xaml", StringComparison.Ordinal);

    private static readonly string[] AccentKeys = { "DsAccentBrush", "DsAccentTextBrush", "DsFocusRingBrush", "DsSelectionFillBrush", "DsSelectionHoverFillBrush" };

    private static void ApplyAccent(Application app, bool highContrast, SolidColorBrush? accent)
    {
        var r = app.Resources;
        if (highContrast)
        {
            foreach (var k in AccentKeys) r.Remove(k);
            return;
        }
        if (accent is null) return;
        var dark = ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Dark;
        if (AccentOverride is { } preset) accent = Frozen(preset);
        var textColor = AccentOverride ?? (app.TryFindResource("AccentTextFillColorPrimaryBrush") as SolidColorBrush)?.Color ?? accent.Color;
        var card = (app.TryFindResource("DsCardBrush") as SolidColorBrush)?.Color ?? (dark ? Color.FromRgb(0x2B, 0x2B, 0x2B) : Colors.White);
        var (tr, tg, tb) = AppearanceMath.EnsureContrast((textColor.R, textColor.G, textColor.B), (card.R, card.G, card.B));
        r["DsAccentBrush"] = accent;
        r["DsFocusRingBrush"] = accent;
        r["DsAccentTextBrush"] = Frozen(Color.FromRgb(tr, tg, tb));
        r["DsSelectionFillBrush"] = Tint(accent.Color, dark ? 0.22 : 0.14);
        r["DsSelectionHoverFillBrush"] = Tint(accent.Color, dark ? 0.28 : 0.18);
    }

    /// <summary>The colour of a preset accent chosen in Settings, or null to follow the Windows accent.</summary>
    public static Color? AccentOverride { get; set; }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static SolidColorBrush Tint(Color c, double alpha)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)Math.Round(alpha * 255), c.R, c.G, c.B));
        b.Freeze();
        return b;
    }
}
