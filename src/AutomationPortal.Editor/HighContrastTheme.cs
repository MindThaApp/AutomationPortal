using System.Windows;
using System.Windows.Media;

namespace AutomationPortal.Editor;

/// <summary>The Windows system colours high contrast is drawn with.</summary>
public sealed record HighContrastColors(Color Window, Color WindowText, Color Highlight, Color HighlightText, Color GrayText, Color HotTrack)
{
    /// <summary>The colours of the contrast theme Windows uses now.</summary>
    public static HighContrastColors Current => new(SystemColors.WindowColor, SystemColors.WindowTextColor, SystemColors.HighlightColor,
        SystemColors.HighlightTextColor, SystemColors.GrayTextColor, SystemColors.HotTrackColor);
}

/// <summary>
/// The WPF-UI library in high contrast. Every library control paints with keys of its own (ButtonForeground, ComboBoxDropDownBackground,
/// NavigationViewItemForeground ...). Those brushes copy a light or dark colour when the library's theme dictionary loads, so changing the
/// general keys (TextFillColorPrimaryBrush ...) does not reach them. This builds one dictionary that gives every brush and colour key of the
/// library a system colour; it goes on top of the library's theme, which itself is never changed.
/// </summary>
public static class HighContrastTheme
{
    /// <summary>What a library key is used for.</summary>
    public enum Role { Surface, Clear, Text, Disabled, Selection, OnSelection, Link }

    private const string LibraryTheme = "/Wpf.Ui;component/Resources/Theme/";
    private const string ControlStyles = "pack://application:,,,/AutomationPortal.Editor;component/Resources/HighContrastControls.xaml";

    /// <summary>The accent keys: the library writes most of them straight into the application's resources, where they win over any merged dictionary.</summary>
    public static readonly IReadOnlyList<string> AccentKeys = new[]
    {
        "SystemAccentColor", "SystemAccentColorPrimary", "SystemAccentColorSecondary", "SystemAccentColorTertiary",
        "SystemAccentBrush", "SystemAccentColorBrush", "SystemAccentColorPrimaryBrush", "SystemAccentColorSecondaryBrush", "SystemAccentColorTertiaryBrush",
        "SystemFillColorAttentionBrush", "AccentTextFillColorDisabled", "AccentTextFillColorPrimaryBrush", "AccentTextFillColorSecondaryBrush", "AccentTextFillColorTertiaryBrush",
        "AccentFillColorSelectedTextBackgroundBrush", "AccentFillColorDefault", "AccentFillColorDefaultBrush", "AccentFillColorSecondary", "AccentFillColorSecondaryBrush",
        "AccentFillColorTertiary", "AccentFillColorTertiaryBrush", "AccentFillColorDisabledBrush",
        "TextOnAccentFillColorPrimary", "TextOnAccentFillColorSecondary", "TextOnAccentFillColorDisabled", "TextOnAccentFillColorSelectedText",
    };

    /// <summary>Keys whose name does not say how the library uses them.</summary>
    private static readonly Dictionary<string, Role> Named = new(StringComparer.Ordinal)
    {
        ["ToggleButtonForegroundCheckedPointerOver"] = Role.Selection,            // the library uses it as the fill of a checked button under the pointer
        ["ListBoxItemSelectedBackgroundThemeBrush"] = Role.Surface,               // a selected row has a selection border (HighContrastControls.xaml):
        ["ListBoxItemSelectedForegroundThemeBrush"] = Role.Text,                  // rows hold text with colours of their own
        ["AccentButtonBorderBrushPressed"] = Role.Text,
        ["GrayTextBrush"] = Role.Disabled,
        ["SystemFillColorNeutralBrush"] = Role.Text, ["SystemFillColorNeutral"] = Role.Text,
        ["FocusStrokeColorOuterBrush"] = Role.Text, ["FocusStrokeColorOuter"] = Role.Text,
        ["FocusStrokeColorInnerBrush"] = Role.Surface, ["FocusStrokeColorInner"] = Role.Surface,
        ["AccentControlElevationBorderBrush"] = Role.Selection,
        ["TextFillColorInverseBrush"] = Role.OnSelection, ["TextFillColorInverse"] = Role.OnSelection,
        ["CalendarViewSelectedBackground"] = Role.Selection, ["CalendarViewSelectedBackgroundPointerOver"] = Role.Selection,   // the fill of today, also under the pointer
    };

    /// <summary>The role of a library key. Null for the fixed colours that must stay as they are (the dimmer behind a dialog, artwork).</summary>
    public static Role? RoleOf(string key)
    {
        if (Named.TryGetValue(key, out var named)) return named;
        if (Has(key, "Smoke", "Snowflake")) return null;

        var knob = Has(key, "KnobFill", "Glyph");
        var surface = !knob && (key is "ScrollBarTrackFillPointerOver" || Has(key, "Background", "FillOff", "Layer", "Overlay", "AltFill") || (Has(key, "FillColor") && !Has(key, "TextFill", "Strong", "SystemFill", "AccentFill", "OnAccentFill"))
            || key.StartsWith("RadioButtonOuterEllipseFill", StringComparison.Ordinal));
        var stroke = Has(key, "Stroke", "Border", "Separator", "Divider");

        if (Has(key, "Disabled"))
            return !stroke && !knob && (surface || Has(key, "AccentFillColorDisabled", "FillOnDisabled") && !key.StartsWith("TextOn", StringComparison.Ordinal)) ? Role.Surface : Role.Disabled;
        if (Has(key, "Hyperlink") && Has(key, "Foreground")) return Role.Link;
        if (key.StartsWith("AccentText", StringComparison.Ordinal)) return Role.Link;
        if (key.StartsWith("TextOnAccent", StringComparison.Ordinal) || key.StartsWith("AccentButtonForeground", StringComparison.Ordinal) || Has(key, "BadgeForeground", "BadgeValueForeground", "TodayForeground", "ForegroundChecked", "KnobFillOn")
            && !Has(key, "KnobFillOff") || key is "CheckBoxCheckGlyphForeground" or "RadioButtonCheckGlyphFill") return Role.OnSelection;
        if (key is "BadgeBackground" || key.StartsWith("InfoBadge", StringComparison.Ordinal) || Has(key, "SeverityIconBackground", "SystemAccent", "AccentFillColor", "AccentButtonBackground", "BackgroundFillChecked", "BackgroundChecked", "FillOn", "StrokeOn", "Pill", "SelectionIndicator",
                "CheckedStroke", "ProgressBarForeground", "ProgressRingForeground", "SliderThumbBackground", "SelectedForeground", "ThumbRate", "FocusedBorder", "BorderBrushFocused", "TodayBackground", "SelectedBorder", "ToggleButtonBorderBrushChecked")
            && !Has(key, "FillOnImage", "TabViewSelected", "StrokeColorOnAccent", "ForegroundSelected")) return Role.Selection;
        if (stroke) return Role.Text;
        // Fills that lie on another surface: nothing to paint in high contrast.
        if (Has(key, "Transparent", "Subtle") || key.StartsWith("Hyperlink", StringComparison.Ordinal) || key.StartsWith("MenuBar", StringComparison.Ordinal) && Has(key, "Background")
            || key.StartsWith("NavigationViewItemBackground", StringComparison.Ordinal) || key.StartsWith("TreeViewItemBackground", StringComparison.Ordinal) || key.StartsWith("ListViewItemBackground", StringComparison.Ordinal)
            || key is "ProgressRingBackgroundThemeBrush" or "ProgressBarIndeterminateBackground" or "ScrollBarButtonBackground") return Role.Clear;
        if (key is "ProgressBarBackground") return Role.Surface;
        return surface ? Role.Surface : Role.Text;
    }

    private static bool Has(string key, params string[] parts) => parts.Any(p => key.Contains(p, StringComparison.Ordinal));

    /// <summary>A library key without "Brush" that names a colour, not a brush (TextFillColorPrimary; ButtonBackground is a brush).</summary>
    public static bool IsColorKey(string key) => !key.EndsWith("Brush", StringComparison.Ordinal) && key.Contains("Color", StringComparison.Ordinal);

    public static Color ColorOf(Role role, HighContrastColors c) => role switch
    {
        Role.Surface => c.Window,
        Role.Clear => Color.FromArgb(0, c.Window.R, c.Window.G, c.Window.B),
        Role.Disabled => c.GrayText,
        Role.Selection => c.Highlight,
        Role.OnSelection => c.HighlightText,
        Role.Link => c.HotTrack,
        _ => c.WindowText,
    };

    /// <summary>Fills the app's high contrast dictionary for the library: its theme and accent keys, the app's category colours and the controls that need a system-colour look of their own.</summary>
    public static void AddTo(ResourceDictionary d, Application app, HighContrastColors colors)
    {
        var theme = app.Resources.MergedDictionaries.LastOrDefault(m => m.Source is { } s && s.OriginalString.Contains(LibraryTheme, StringComparison.OrdinalIgnoreCase));
        foreach (var key in (theme?.Keys.OfType<string>() ?? Enumerable.Empty<string>()).Concat(AccentKeys).Append("GrayTextBrush").Distinct())
            if (RoleOf(key) is { } role)
                d[key] = IsColorKey(key) ? ColorOf(role, colors) : Solid(ColorOf(role, colors));
        // The fill of the title bar's close button under the pointer: its glyph is always white.
        d["PaletteRedBrush"] = Solid(Color.FromRgb(0xC4, 0x2B, 0x1C));

        // A category square is the selection pair (FlowChipForeground is the glyph on it).
        foreach (var name in Core.AppearanceMath.CategoryColors) d["DsCategory" + name + "Brush"] = Solid(colors.Highlight);

        // The names the high contrast control styles use.
        d["HcWindowBrush"] = Solid(colors.Window);
        d["HcTextBrush"] = Solid(colors.WindowText);
        d["HcDisabledBrush"] = Solid(colors.GrayText);
        d["HcSelectionBrush"] = Solid(colors.Highlight);
        d["HcOnSelectionBrush"] = Solid(colors.HighlightText);
        if (app.TryFindResource("DefaultUiButtonStyle") is Style)
            d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(ControlStyles, UriKind.Absolute) });
    }

    private static SolidColorBrush Solid(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
