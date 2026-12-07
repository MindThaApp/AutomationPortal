using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutomationPortal.Core;

// The first member of each enum is the default, so a missing or unknown value in settings.json falls back to it.
public enum AccentMode { Windows, Preset }
public enum MaterialSetting { Mica, Acrylic, Solid }
public enum CornerStyle { Rounded, Square, ExtraRound }
public enum Density { Dense, Compact, Comfortable, Spacious }

/// <summary>Toolbar, button, header, and layout sizing tokens for a <see cref="Density"/> preset.</summary>
public sealed record DensityTokens(
    double Factor,
    double TitleBarHeight,
    double ToolbarButtonHeight,
    double ToolbarButtonPaddingX,
    double ToolbarButtonPaddingY,
    double ToolbarCompactPaddingX,
    double ToolbarCompactPaddingY,
    double SplitChevronWidth,
    double IconButtonSize,
    double ButtonIconSize,
    double ButtonFontSize,
    double ButtonSpacing,
    double EditorHeaderMarginX,
    double EditorHeaderMarginTop,
    double EditorHeaderMarginBottom,
    double EditorIconChipSize,
    double EditorHeaderIconSize,
    double DrawerHeaderHeight,
    double InputControlHeight,
    double PagePaddingX,
    double PagePaddingTop,
    double PageHeaderMarginBottom,
    double TileActionButtonPaddingX,
    double TileActionButtonPaddingY);
public enum MotionSetting { FollowWindows, Reduced, Off }
public enum TileLook { Cards, Compact }

/// <summary>Reads an enum from its name (or number) and falls back to the first member for anything else, so a settings file written by another version still loads.</summary>
public sealed class TolerantEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    private static readonly T Fallback = typeof(T) == typeof(Density) ? (T)(object)Density.Compact : default;

    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && Enum.TryParse<T>(reader.GetString(), ignoreCase: true, out var named) && Enum.IsDefined(named)) return named;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var n) && Enum.IsDefined(typeof(T), n)) return (T)Enum.ToObject(typeof(T), n);
        reader.Skip();
        return Fallback;
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WriteStringValue(JsonNamingPolicy.CamelCase.ConvertName(value.ToString()));
}

/// <summary>The numbers behind the Appearance settings, kept apart from any window code so they can be checked on their own.</summary>
public static class AppearanceMath
{
    public const int MinTextScale = 90, MaxTextScale = 150, DefaultTextScale = 100;
    public static readonly IReadOnlyList<int> TextScaleSteps = new[] { 90, 100, 110, 125, 150 };

    /// <summary>Colour keys a preset accent can use: the ten category colours.</summary>
    public static readonly IReadOnlyList<string> CategoryColors =
        new[] { "Blue", "Indigo", "Violet", "Magenta", "Red", "Orange", "Amber", "Green", "Teal", "Slate" };

    public static int ClampTextScale(int percent) => Math.Clamp(percent, MinTextScale, MaxTextScale);

    /// <summary>Corner radius (control, card) in pixels.</summary>
    public static (double Control, double Card) Radii(CornerStyle style) => style switch
    {
        CornerStyle.Square => (0, 2),
        CornerStyle.ExtraRound => (8, 16),
        _ => (4, 8),
    };

    private static readonly DensityTokens DenseTokens = new(
        Factor: 0.72,
        TitleBarHeight: 36,
        ToolbarButtonHeight: 24,
        ToolbarButtonPaddingX: 8,
        ToolbarButtonPaddingY: 2,
        ToolbarCompactPaddingX: 8,
        ToolbarCompactPaddingY: 2,
        SplitChevronWidth: 24,
        IconButtonSize: 24,
        ButtonIconSize: 13,
        ButtonFontSize: 12,
        ButtonSpacing: 4,
        EditorHeaderMarginX: 16,
        EditorHeaderMarginTop: 2,
        EditorHeaderMarginBottom: 6,
        EditorIconChipSize: 38,
        EditorHeaderIconSize: 20,
        DrawerHeaderHeight: 32,
        InputControlHeight: 28,
        PagePaddingX: 20,
        PagePaddingTop: 12,
        PageHeaderMarginBottom: 6,
        TileActionButtonPaddingX: 4,
        TileActionButtonPaddingY: 1);

    private static readonly DensityTokens CompactTokens = new(
        Factor: 0.85,
        TitleBarHeight: 40,
        ToolbarButtonHeight: 27,
        ToolbarButtonPaddingX: 10,
        ToolbarButtonPaddingY: 3,
        ToolbarCompactPaddingX: 9,
        ToolbarCompactPaddingY: 2.5,
        SplitChevronWidth: 26,
        IconButtonSize: 28,
        ButtonIconSize: 14,
        ButtonFontSize: 13,
        ButtonSpacing: 6,
        EditorHeaderMarginX: 18,
        EditorHeaderMarginTop: 3,
        EditorHeaderMarginBottom: 8,
        EditorIconChipSize: 42,
        EditorHeaderIconSize: 22,
        DrawerHeaderHeight: 36,
        InputControlHeight: 30,
        PagePaddingX: 24,
        PagePaddingTop: 14,
        PageHeaderMarginBottom: 8,
        TileActionButtonPaddingX: 5,
        TileActionButtonPaddingY: 2);

    private static readonly DensityTokens ComfortableTokens = new(
        Factor: 1.00,
        TitleBarHeight: 46,
        ToolbarButtonHeight: 32,
        ToolbarButtonPaddingX: 13,
        ToolbarButtonPaddingY: 5,
        ToolbarCompactPaddingX: 12,
        ToolbarCompactPaddingY: 5,
        SplitChevronWidth: 32,
        IconButtonSize: 34,
        ButtonIconSize: 16,
        ButtonFontSize: 14,
        ButtonSpacing: 8,
        EditorHeaderMarginX: 22,
        EditorHeaderMarginTop: 4,
        EditorHeaderMarginBottom: 12,
        EditorIconChipSize: 50,
        EditorHeaderIconSize: 26,
        DrawerHeaderHeight: 42,
        InputControlHeight: 35,
        PagePaddingX: 32,
        PagePaddingTop: 20,
        PageHeaderMarginBottom: 12,
        TileActionButtonPaddingX: 6,
        TileActionButtonPaddingY: 3);

    private static readonly DensityTokens SpaciousTokens = new(
        Factor: 1.20,
        TitleBarHeight: 52,
        ToolbarButtonHeight: 38,
        ToolbarButtonPaddingX: 16,
        ToolbarButtonPaddingY: 8,
        ToolbarCompactPaddingX: 15,
        ToolbarCompactPaddingY: 7,
        SplitChevronWidth: 38,
        IconButtonSize: 40,
        ButtonIconSize: 18,
        ButtonFontSize: 15,
        ButtonSpacing: 12,
        EditorHeaderMarginX: 26,
        EditorHeaderMarginTop: 6,
        EditorHeaderMarginBottom: 14,
        EditorIconChipSize: 58,
        EditorHeaderIconSize: 30,
        DrawerHeaderHeight: 48,
        InputControlHeight: 40,
        PagePaddingX: 40,
        PagePaddingTop: 24,
        PageHeaderMarginBottom: 16,
        TileActionButtonPaddingX: 8,
        TileActionButtonPaddingY: 5);

    /// <summary>Toolbar, button, header, and layout sizing tokens for a density preset (strictly increasing Dense &lt; Compact &lt; Comfortable &lt; Spacious).</summary>
    public static DensityTokens Tokens(Density density) => density switch
    {
        Density.Dense => DenseTokens,
        Density.Comfortable => ComfortableTokens,
        Density.Spacious => SpaciousTokens,
        _ => CompactTokens,
    };

    /// <summary>Multiplier for paddings and row heights.</summary>
    public static double DensityFactor(Density density) => Tokens(density).Factor;

    public static double Scaled(double value, Density density) => Math.Round(value * DensityFactor(density), 1);

    /// <summary>A type-ramp size after the in-app step. It multiplies Windows text scaling and never drops below 12 x the step.</summary>
    public static double FontSize(double baseSize, int textScalePercent)
    {
        var scale = ClampTextScale(textScalePercent) / 100.0;
        return Math.Round(Math.Max(baseSize, 12) * scale, 1);
    }

    public static double RelativeLuminance(byte r, byte g, byte b)
    {
        static double Lin(byte c) { var s = c / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);
    }

    /// <summary>WCAG contrast ratio between two colours, 1 to 21.</summary>
    public static double ContrastRatio((byte R, byte G, byte B) a, (byte R, byte G, byte B) b)
    {
        var la = RelativeLuminance(a.R, a.G, a.B);
        var lb = RelativeLuminance(b.R, b.G, b.B);
        var hi = Math.Max(la, lb);
        var lo = Math.Min(la, lb);
        return (hi + 0.05) / (lo + 0.05);
    }

    /// <summary>
    /// Moves a colour towards black (on a lighter background) or white (on a darker one), a little at a time, until it reaches
    /// <paramref name="minRatio"/> against the background. A colour that already passes is returned unchanged.
    /// </summary>
    public static (byte R, byte G, byte B) EnsureContrast((byte R, byte G, byte B) color, (byte R, byte G, byte B) background, double minRatio = 4.5)
    {
        if (ContrastRatio(color, background) >= minRatio) return color;
        var towardsBlack = RelativeLuminance(background.R, background.G, background.B) > 0.18;
        var target = towardsBlack ? (byte)0 : (byte)255;
        for (var i = 1; i <= 100; i++)
        {
            var t = i / 100.0;
            var c = (Mix(color.R, target, t), Mix(color.G, target, t), Mix(color.B, target, t));
            if (ContrastRatio(c, background) >= minRatio) return c;
        }
        return (target, target, target);
    }

    private static byte Mix(byte from, byte to, double t) => (byte)Math.Round(from + (to - from) * t);
}
