using System.Globalization;
using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>The nine appearance controls handled by <c>SettingsPage.OnAppearanceChanged</c>.</summary>
public enum AppearanceControl
{
    Accent,
    Material,
    Corners,
    Density,
    TextSize,
    Motion,
    TileLook,
    TileSize,
    TileColouring,
}

/// <summary>Pure decision logic for appearance ComboBox display tags and single-setting updates.</summary>
public static class AppearanceSelection
{
    /// <summary>The tag the Accent box shows for <paramref name="settings"/>.</summary>
    public static string DisplayedAccentTag(AppSettings settings) =>
        settings.AccentMode == AccentMode.Preset
            ? (AutomationPortal.Editor.Palette.CategoryNameOrNull(settings.AccentPreset) ?? "Windows")
            : "Windows";

    /// <summary>The tag the Text size box shows for <paramref name="settings"/> (never snapped to a preset step).</summary>
    public static string DisplayedTextSizeTag(AppSettings settings) =>
        settings.TextScale.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Checks whether selecting <paramref name="tag"/> on <paramref name="control"/> is valid and differs from <paramref name="settings"/>.
    /// When <paramref name="apply"/> is true and it differs, invokes <paramref name="beforeChange"/> and writes only that control's setting.
    /// </summary>
    public static bool TryApply(
        AppearanceControl control,
        string? tag,
        AppSettings settings,
        bool apply = true,
        Action? beforeChange = null)
    {
        if (string.IsNullOrWhiteSpace(tag)) return false;

        switch (control)
        {
            case AppearanceControl.Accent:
                if (tag == "Windows")
                {
                    if (DisplayedAccentTag(settings) == "Windows") return false;
                    if (!apply) return true;
                    beforeChange?.Invoke();
                    settings.AccentMode = AccentMode.Windows;
                    return true;
                }
                if (!AppearanceMath.CategoryColors.Contains(tag, StringComparer.Ordinal)) return false;
                if (DisplayedAccentTag(settings) == tag) return false;
                if (!apply) return true;
                beforeChange?.Invoke();
                settings.AccentMode = AccentMode.Preset;
                settings.AccentPreset = tag;
                return true;

            case AppearanceControl.Material:
                return TryApplyEnum(tag, settings.Material, v => settings.Material = v, apply, beforeChange);

            case AppearanceControl.Corners:
                return TryApplyEnum(tag, settings.CornerStyle, v => settings.CornerStyle = v, apply, beforeChange);

            case AppearanceControl.Density:
                return TryApplyEnum(tag, settings.Density, v => settings.Density = v, apply, beforeChange);

            case AppearanceControl.TextSize:
                if (!int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pct)) return false;
                if (pct == settings.TextScale) return false;
                if (pct < AppearanceMath.MinTextScale || pct > AppearanceMath.MaxTextScale) return false;
                if (!apply) return true;
                beforeChange?.Invoke();
                settings.TextScale = pct;
                return true;

            case AppearanceControl.Motion:
                return TryApplyEnum(tag, settings.MotionMode, v => settings.MotionMode = v, apply, beforeChange);

            case AppearanceControl.TileLook:
                return TryApplyEnum(tag, settings.TileLook, v => settings.TileLook = v, apply, beforeChange);

            case AppearanceControl.TileSize:
                return TryApplyEnum(tag, settings.TileSize, v => settings.TileSize = v, apply, beforeChange);

            case AppearanceControl.TileColouring:
                return TryApplyEnum(tag, settings.TileColouring, v => settings.TileColouring = v, apply, beforeChange);

            default:
                return false;
        }
    }

    private static bool TryApplyEnum<T>(string tag, T current, Action<T> assign, bool apply, Action? beforeChange)
        where T : struct, Enum
    {
        if (!Array.Exists(Enum.GetNames<T>(), n => string.Equals(n, tag, StringComparison.Ordinal))) return false;
        var chosen = Enum.Parse<T>(tag, ignoreCase: false);
        if (EqualityComparer<T>.Default.Equals(chosen, current)) return false;
        if (!apply) return true;
        beforeChange?.Invoke();
        assign(chosen);
        return true;
    }
}
