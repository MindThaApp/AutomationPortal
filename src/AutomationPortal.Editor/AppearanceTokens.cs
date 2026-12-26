using System.Windows;
using AutomationPortal.Core;

namespace AutomationPortal.Editor;

/// <summary>
/// Turns the Appearance settings into design-token values (radii, paddings, type sizes, tile size) and motion, and writes them over
/// the defaults in Tokens.xaml. Views read the tokens with DynamicResource, so a change shows at once with no restart.
/// </summary>
public static class AppearanceTokens
{
    private static readonly (string Key, double Size)[] Ramp =
    {
        ("DsFontSizeCaption", TypeRamp.Caption), ("DsFontSizeReadable", TypeRamp.Readable), ("DsFontSizeBody", TypeRamp.Body),
        ("DsFontSizePanelTitle", TypeRamp.PanelTitle), ("DsFontSizeSubtitle", TypeRamp.Subtitle), ("DsFontSizeTitle", TypeRamp.Title),
    };

    private static readonly (string Key, double Space)[] Spacing =
    {
        ("DsSpace4", 4), ("DsSpace8", 8), ("DsSpace12", 12), ("DsSpace16", 16), ("DsSpace20", 20), ("DsSpace24", 24), ("DsSpace32", 32), ("DsSpace48", 48),
    };

    /// <summary>Each tile keeps this much space on every side (its own margin), so the card inside a slot is the slot less twice this.</summary>
    public const double TileMargin = 6;

    // Tile slots (card plus margin), before the text scale. Large is the size the app had before tile sizes existed.
    public const double CardTileWidth = 182, CardTileHeight = 176, CompactTileWidth = 182, CompactTileHeight = 128;
    /// <summary>Medium, the default: a 132 x 130 card (icon on top, up to two lines of title, the family chip and hotkey below).</summary>
    public const double MediumTileWidth = 132 + 2 * TileMargin, MediumTileHeight = 130 + 2 * TileMargin;
    public const double MediumCompactTileWidth = 168, MediumCompactTileHeight = 104;
    /// <summary>Small: the name sits beside the icon whatever the tile look, so the card can be short.</summary>
    public const double SmallTileWidth = 156, SmallTileHeight = 100;

    /// <summary>The tile slot (card plus margin) for a size and look, before the text scale.</summary>
    public static (double Width, double Height) TileSlot(TileSize size, TileLook look) => (size, look) switch
    {
        (TileSize.Large, TileLook.Compact) => (CompactTileWidth, CompactTileHeight),
        (TileSize.Large, _) => (CardTileWidth, CardTileHeight),
        (TileSize.Small, _) => (SmallTileWidth, SmallTileHeight),
        (_, TileLook.Compact) => (MediumCompactTileWidth, MediumCompactTileHeight),
        _ => (MediumTileWidth, MediumTileHeight),
    };

    /// <summary>Quick Panel tile: 144 px wide (scaled with the text), at least 108 px high; <see cref="QuickTileFixedHeight"/> is everything except the name box.</summary>
    public const double QuickTileWidth = 144, QuickTileMinHeight = 108, QuickTileFixedHeight = 12 + 22 + 34 + 6 + 8;

    /// <summary>The name sits beside the icon (rather than under it) for the compact look and for small tiles.</summary>
    public static bool NameBesideIcon(TileSize size, TileLook look) => look == TileLook.Compact || size == TileSize.Small;

    /// <summary>Raised after <see cref="Apply"/> wrote new token values, for views that read a token in code (the tile colouring).</summary>
    public static event Action? Applied;

    /// <summary>Every token the settings change, by resource key.</summary>
    public static IReadOnlyDictionary<string, object> Tokens(AppSettings s)
    {
        var t = new Dictionary<string, object>();
        var (control, card) = AppearanceMath.Radii(s.CornerStyle);
        t["DsRadiusControl"] = new CornerRadius(control);
        t["DsRadiusCard"] = new CornerRadius(card);
        t["DsRadiusControlValue"] = control;
        t["DsRadiusCardValue"] = card;
        t["ControlCornerRadius"] = new CornerRadius(control);   // WPF-UI controls read these two keys
        t["OverlayCornerRadius"] = new CornerRadius(card);

        var d = s.Density;
        t["DsCardPadding"] = new Thickness(AppearanceMath.Scaled(16, d), AppearanceMath.Scaled(12, d), AppearanceMath.Scaled(16, d), AppearanceMath.Scaled(12, d));
        t["DsCardGap"] = new Thickness(0, 0, 0, AppearanceMath.Scaled(6, d));
        t["DsListItemMargin"] = new Thickness(0, 0, 8, AppearanceMath.Scaled(3, d));
        foreach (var (key, space) in Spacing) t[key] = AppearanceMath.Scaled(space, d);

        foreach (var (key, size) in Ramp) t[key] = AppearanceMath.FontSize(size, s.TextScale);

        // Tile size grows with the text scale so the title and the Run and Edit buttons always fit.
        var compact = NameBesideIcon(s.TileSize, s.TileLook);
        var scale = AppearanceMath.ClampTextScale(s.TextScale) / 100.0;
        var (slotWidth, slotHeight) = TileSlot(s.TileSize, s.TileLook);
        t["DsTileWidth"] = Math.Round(slotWidth * scale, 1);
        t["DsTileHeight"] = Math.Round(slotHeight * scale, 1);
        // Family colours by default; "My colours" keeps the colour picked for each shortcut.
        t["DsTileColourByFamily"] = s.TileColouring == TileColouring.Family;
        // Cards: icon on top, title below. Compact: icon and title on one row, title to the right of the icon.
        t["DsTileNameRow"] = compact ? 0 : 1;
        t["DsTileNameColumn"] = compact ? 1 : 0;
        t["DsTileNameColumnSpan"] = compact ? 1 : 4;
        t["DsTileNameMargin"] = compact ? new Thickness(AppearanceMath.Scaled(12, d), 0, AppearanceMath.Scaled(4, d), 0) : new Thickness(0, AppearanceMath.Scaled(8, d), 0, 0);
        t["DsTileNameVerticalAlignment"] = compact ? VerticalAlignment.Center : VerticalAlignment.Top;
        var lineHeight = Math.Round(AppearanceMath.FontSize(TypeRamp.Body, s.TextScale) * 1.3, 1);
        t["DsTileTitleLineHeight"] = lineHeight;
        // Two lines, then an ellipsis (the full name is always in the tooltip): a title is never cut where a second line would show it.
        // The window rounds layout to whole pixels (UseLayoutRounding), which would round 2 x 18.2 down to 36 and cut the second line, so the box gets one pixel more.
        t["DsTileTitleMaxHeight"] = lineHeight * 2 + 1;
        // The Quick Panel tile: its own width and height so the name always gets two lines (it never uses the compact layout, see QuickPanelTile.xaml). Height = the
        // tile's fixed parts (6 px margin each side, 12 / 10 px padding, the 34 px icon, a 6 px gap and the 8 px above the name) + the two-line name box + a pixel for rounding.
        t["DsQuickTileWidth"] = Math.Round(QuickTileWidth * scale, 1);
        t["DsQuickTileHeight"] = Math.Max(QuickTileMinHeight, Math.Round(QuickTileFixedHeight + lineHeight * 2 + 1 + 1, 1));
        // The medium card has no room under two title lines for the effect pill (it is in the tooltip and the automation name); the other sizes show it.
        t["DsTileEffectPillVisibility"] = s.TileSize == TileSize.Medium && !compact ? Visibility.Collapsed : Visibility.Visible;
        return t;
    }

    public static MotionMode ToMotion(MotionSetting m) => m switch
    {
        MotionSetting.Reduced => MotionMode.Reduced,
        MotionSetting.Off => MotionMode.Off,
        _ => MotionMode.FollowWindows,
    };

    /// <summary>Applies the token values and the motion mode now.</summary>
    public static void Apply(Application app, AppSettings s)
    {
        foreach (var (key, value) in Tokens(s)) app.Resources[key] = value;
        Motion.Mode = ToMotion(s.MotionMode);
        MenuMotion.Register();
        Applied?.Invoke();
    }
}

/// <summary>The current corner radii, for views built in code. Views that must follow a settings change live also bind the Ds radius tokens with a resource reference.</summary>
public static class Radius
{
    public static CornerRadius Card => Read("DsRadiusCard", 8);
    public static CornerRadius Control => Read("DsRadiusControl", 4);

    private static CornerRadius Read(string key, double fallback) =>
        System.Windows.Application.Current?.TryFindResource(key) is CornerRadius r ? r : new CornerRadius(fallback);
}
