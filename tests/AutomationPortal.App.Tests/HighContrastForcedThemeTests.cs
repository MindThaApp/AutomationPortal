using System.Reflection;
using System.Windows;
using System.Windows.Media;
using AutomationPortal.App.Services;
using AutomationPortal.Core;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>
/// An app theme forced to Light or Dark in Settings must not win over the Windows high contrast colours: while high contrast is on,
/// the window background and the text resolve to the system window and text colours, in any order of "theme applied" and "high
/// contrast switched", and the forced theme comes back when high contrast is switched off.
/// </summary>
[Collection("Wpf application")]
public class HighContrastForcedThemeTests
{
    private const string Editor = "pack://application:,,,/AutomationPortal.Editor;component/Resources/";

    private static readonly PropertyInfo Override = typeof(AutomationPortal.Editor.HighContrast)
        .GetProperty("Override", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static Application NewApp()
    {
        _ = typeof(ThemeService).Assembly;
        _ = typeof(AutomationPortal.Editor.Motion).Assembly;
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var d = new ResourceDictionary();
        d.MergedDictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Light });
        d.MergedDictionaries.Add(new ControlsDictionary());
        d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(Editor + "Tokens.xaml", UriKind.Absolute) });
        d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(Editor + "Tokens.Light.xaml", UriKind.Absolute) });
        d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/AutomationPortal;component/Resources/Styles.xaml", UriKind.Absolute) });
        app.Resources = d;
        return app;
    }

    private static Color Of(Application app, string key) => ((SolidColorBrush)app.FindResource(key)).Color;

    private static readonly string[] TextKeys = { "DsTextPrimaryBrush", "DsTextSecondaryBrush", "DsTextTertiaryBrush", "TextFillColorPrimaryBrush", "TextFillColorSecondaryBrush", "TextFillColorTertiaryBrush" };
    private static readonly string[] BackgroundKeys = { "ApplicationBackgroundBrush", "DsWindowBrush", "DsCanvasBrush", "DsLayerBrush", "DsCardBrush" };

    private static void AssertSystemColours(Application app, string what)
    {
        foreach (var k in BackgroundKeys) Assert.True(SystemColors.WindowColor == Of(app, k), $"{what}: {k} is {Of(app, k)}, not the system window colour");
        foreach (var k in TextKeys) Assert.True(SystemColors.WindowTextColor == Of(app, k), $"{what}: {k} is {Of(app, k)}, not the system text colour");
    }

    [Theory]
    [InlineData(ThemeSetting.Light, false)]
    [InlineData(ThemeSetting.Light, true)]
    [InlineData(ThemeSetting.Dark, false)]
    [InlineData(ThemeSetting.Dark, true)]
    public void A_forced_theme_never_overrides_the_system_colours_in_high_contrast_and_returns_when_it_is_off(ThemeSetting forced, bool highContrastFirst)
    {
        SharedSta.Run(() =>
        {
            var app = NewApp();
            var service = new ThemeService();
            var settings = new AppSettings { Theme = forced };
            try
            {
                AutomationPortal.Editor.DesignTokens.Attach(app);
                if (highContrastFirst) Override.SetValue(null, true);
                service.Apply(settings, force: true);
                if (!highContrastFirst)
                {
                    // High contrast is switched on live, after the forced theme was applied: what HighContrast.Apply() then ThemeService do.
                    Assert.NotEqual(SystemColors.WindowTextColor, Of(app, "TextFillColorPrimaryBrush"));
                    Override.SetValue(null, true);
                    AutomationPortal.Editor.DesignTokens.Apply(app);
                    service.Apply(settings, force: true);
                }
                AssertSystemColours(app, $"{forced}, high contrast on");

                // Switched off live: the forced theme is back.
                Override.SetValue(null, false);
                AutomationPortal.Editor.DesignTokens.Apply(app);
                service.Apply(settings, force: true);
                var expected = forced == ThemeSetting.Dark ? Colors.White : Color.FromArgb(0xE6, 0, 0, 0);
                Assert.Equal(expected, Of(app, "DsTextPrimaryBrush"));
                Assert.Equal(forced == ThemeSetting.Dark ? ApplicationTheme.Dark : ApplicationTheme.Light, ApplicationThemeManager.GetAppTheme());
            }
            finally { Override.SetValue(null, null); }
        });
    }

    private static void RaiseChanged() =>
        ((Action?)typeof(AutomationPortal.Editor.HighContrast).GetField("Changed", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null))?.Invoke();

    private static Color Shown(System.Windows.Controls.TextBlock t) => ((SolidColorBrush)t.Foreground).Color;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tour_and_whats_new_secondary_text_follows_the_system_text_colour_in_high_contrast_live(bool dark)
    {
        SharedSta.Run(() =>
        {
            var app = NewApp();
            try
            {
                AutomationPortal.Editor.DesignTokens.Attach(app);
                Override.SetValue(null, true);
                AutomationPortal.Editor.DesignTokens.Apply(app);
                var t = AutomationPortal.App.Dialogs.WelcomeWindow.SecondaryText("sample", 14, dark);
                Assert.Equal(SystemColors.WindowTextColor, Shown(t));

                // High contrast switched off live: the theme colour is back.
                Override.SetValue(null, false);
                AutomationPortal.Editor.DesignTokens.Apply(app);
                RaiseChanged();
                Assert.Equal(AutomationPortal.App.Dialogs.WelcomeWindow.SecondaryColor(dark), Shown(t));

                // ... and on again.
                Override.SetValue(null, true);
                AutomationPortal.Editor.DesignTokens.Apply(app);
                RaiseChanged();
                Assert.Equal(SystemColors.WindowTextColor, Shown(t));
            }
            finally { Override.SetValue(null, null); }
        });
    }
}
