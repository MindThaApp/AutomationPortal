using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace AutomationPortal.App.Logic;

/// <summary>
/// How wide the title bar strip is when its three buttons carry labels, in the current language. The strip's buttons are an icon (16) and a gap (8),
/// the label, the button's own padding (11 each side), its border (1 each side) and a 2 px margin on each side; labels in German, Spanish, French and
/// a few other languages are far longer than English, so the width is measured from the real strings rather than assumed.
/// </summary>
public static class NavStripFit
{
    /// <summary>The strip buttons' font size (the title bar font is not scaled by the app text size).</summary>
    public const double FontSize = 14;

    private static readonly object Gate = new();
    private static string? _cachedFor;
    private static double _cached;

    /// <summary>One labelled strip button.</summary>
    public static double ButtonWidth(string label) => 16 + 8 + TextWidth(label) + 22 + 2 + 2;

    /// <summary>The three strip buttons (Automations, Run history, Settings) with their labels in the current UI language.</summary>
    public static double LabelsWidth()
    {
        var culture = CultureInfo.CurrentUICulture.Name;
        lock (Gate)
        {
            if (_cachedFor == culture) return _cached;
            _cached = LabelsWidth(new[] { "AutomationsPage_Automations", "MainWindow_RunHistory", "SettingsPage_Settings" }.Select(Strings.Get));
            _cachedFor = culture;
            return _cached;
        }
    }

    public static double LabelsWidth(IEnumerable<string> labels) => labels.Sum(ButtonWidth);

    private static double TextWidth(string text)
    {
        var face = new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, FontSize, Brushes.Black, 1.0).WidthIncludingTrailingWhitespace;
    }
}
