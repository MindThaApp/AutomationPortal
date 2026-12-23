using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AutomationPortal.App.Services;
using AutomationPortal.Core;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Wpf.Ui.Markup;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>
/// High contrast on the library's own controls, not only on the app's tokens: the real dictionaries are loaded and themed the way the app does it, then
/// every state of every library control style is read for the text colour and the fill under it. Text needs 4.5:1 in a dark and in a light contrast theme.
/// </summary>
[Collection("Wpf application")]
public class HighContrastLibraryContrastTests
{
    private const string Editor = "pack://application:,,,/AutomationPortal.Editor;component/Resources/";
    private static readonly Type HighContrastType = typeof(AutomationPortal.Editor.HighContrast);
    private static readonly PropertyInfo Override = HighContrastType.GetProperty("Override", BindingFlags.Static | BindingFlags.NonPublic)!;

    private sealed record Colours(string Window, string Text, string Selection, string OnSelection, string Disabled, string Link);

    private static readonly Dictionary<string, Colours> Schemes = new()
    {
        ["Black"] = new("#202020", "#FFFFFF", "#8EE3F0", "#263B50", "#A6A6A6", "#75E9FC"),
        ["White"] = new("#FFFFFF", "#000000", "#37006E", "#FFFFFF", "#600000", "#00009F"),
        ["Desert"] = new("#FFFAEF", "#3D3D3D", "#903909", "#FFF5E3", "#676767", "#1C5E75"),
        ["Dusk"] = new("#2D3236", "#FFFFFF", "#A1BFDE", "#212D3B", "#A6A6A6", "#70EBDE"),
        ["Night sky"] = new("#000000", "#FFFFFF", "#D6B4FD", "#2B2B2B", "#A6A6A6", "#8080FF"),
    };

    public static TheoryData<string, ThemeSetting> Cases()
    {
        var d = new TheoryData<string, ThemeSetting>();
        foreach (var s in Schemes.Keys) foreach (var t in new[] { ThemeSetting.Light, ThemeSetting.Dark }) d.Add(s, t);
        return d;
    }

    private static Color Rgb(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    /// <summary>Uses the scheme's colours in place of the ones Windows has now, and says which colours are in force.</summary>
    private static Color[] UseScheme(string? name)
    {
        var p = HighContrastType.GetProperty("ColorsOverride", BindingFlags.Static | BindingFlags.NonPublic);
        if (name is null || p is null)
        {
            p?.SetValue(null, null);
            return new[] { SystemColors.WindowColor, SystemColors.WindowTextColor, SystemColors.HighlightColor, SystemColors.HighlightTextColor, SystemColors.GrayTextColor, SystemColors.HotTrackColor };
        }
        var s = Schemes[name];
        var c = new[] { s.Window, s.Text, s.Selection, s.OnSelection, s.Disabled, s.Link }.Select(Rgb).ToArray();
        p.SetValue(null, Activator.CreateInstance(p.PropertyType, c.Cast<object>().ToArray()));
        return c;
    }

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
        // The library picks its application once. When another test made it do so before any library dictionary was loaded, it writes its accent
        // to a dictionary nobody sees; in the app the dictionaries are always there first.
        typeof(Wpf.Ui.UiApplication).GetField("_uiApplication", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, null);
        Assert.Same(d, Wpf.Ui.UiApplication.Current.Resources);
        return app;
    }

    private static void InHighContrast(string scheme, ThemeSetting theme, Action<Application, Color[], ThemeService, AppSettings> body) => SharedSta.Run(() =>
    {
        var app = NewApp();
        var settings = new AppSettings { Theme = theme };
        var service = new ThemeService();
        try
        {
            AutomationPortal.Editor.DesignTokens.Attach(app);
            service.Apply(settings, force: true);
            Assert.True(app.Resources.Keys.OfType<string>().Contains("AccentFillColorDefaultBrush"), "the library did not write its accent over the dictionaries");
            var colours = UseScheme(scheme);
            Override.SetValue(null, true);
            service.Apply(settings, force: true);
            body(app, colours, service, settings);
        }
        finally
        {
            Override.SetValue(null, null);
            UseScheme(null);
            AutomationPortal.Editor.DesignTokens.Apply(app);
        }
    });

    // ---- keys ----

    private static readonly string[] AccentKeys =
    {
        "SystemAccentBrush", "SystemFillColorAttentionBrush", "AccentTextFillColorPrimaryBrush", "AccentTextFillColorSecondaryBrush", "AccentTextFillColorTertiaryBrush",
        "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush", "AccentFillColorSelectedTextBackgroundBrush",
    };

    /// <summary>The dimmer behind a dialog is not a surface for text, and the snow is artwork.</summary>
    private static bool Fixed(string key) => key.Contains("Smoke") || key.Contains("Snowflake");

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_brush_key_of_the_library_theme_is_a_system_colour(string scheme, ThemeSetting theme) => InHighContrast(scheme, theme, (app, colours, _, _) =>
    {
        var library = app.Resources.MergedDictionaries.First(d => d.Source?.OriginalString.Contains("Resources/Theme/") == true);
        var keys = library.Keys.OfType<string>().Where(k => library[k] is Brush).Concat(AccentKeys).Where(k => !Fixed(k)).Distinct().OrderBy(k => k).ToList();
        Assert.True(keys.Count > 250, "the library theme was not read");
        var wrong = new List<string>();
        foreach (var k in keys)
        {
            var value = app.FindResource(k);
            if (value is not SolidColorBrush b) wrong.Add($"{k} is a {value.GetType().Name}");
            else if (b.Color.A != 0 && (b.Color.A != 255 || !colours.Contains(b.Color))) wrong.Add($"{k} {b.Color}");
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {keys.Count} keys are not system colours: " + string.Join(", ", wrong.Take(25)));
        // A colour key stays a colour and a brush key stays a brush.
        foreach (var k in library.Keys.OfType<string>().Where(k => !Fixed(k))) Assert.True(library[k] is Color == app.FindResource(k) is Color, k + " changed type");
    });

    // ---- control styles ----

    private sealed class State : Dictionary<(string Target, string Property), object?>
    {
        public string Name = "rest";
        public State With(State other)
        {
            var s = new State { Name = Name == "rest" ? other.Name : other.Name == "rest" ? Name : Name + " + " + other.Name };
            foreach (var (k, v) in this) s[k] = v;
            foreach (var (k, v) in other) s[k] = v;
            return s;
        }
    }

    private static State Read(IEnumerable<SetterBase> setters, string name)
    {
        var s = new State { Name = name };
        foreach (var x in setters.OfType<Setter>()) s[(x.TargetName ?? "", x.Property.Name)] = x.Value;
        return s;
    }

    private static List<State> Read(TriggerCollection triggers)
    {
        var list = new List<State>();
        foreach (var t in triggers)
            if (t is Trigger a) list.Add(Read(a.Setters, $"{a.Property.Name}={a.Value ?? "null"}"));
            else if (t is MultiTrigger m) list.Add(Read(m.Setters, string.Join("&", m.Conditions.Select(c => $"{c.Property?.Name}={c.Value ?? "null"}"))));
        return list;
    }

    private static readonly Type[] TextTypes = { typeof(System.Windows.Controls.TextBlock), typeof(ContentPresenter), typeof(IconElement), typeof(ContentControl), typeof(AccessText), typeof(ScrollViewer) };

    private static object? Local(DependencyObject o, DependencyProperty p)
    {
        var v = o.ReadLocalValue(p);
        if (v == DependencyProperty.UnsetValue) return null;
        if (v is TemplateBindingExpression tb) return new Binding(tb.TemplateBindingExtension.Property.Name);
        var key = v.GetType().Name == "ResourceReferenceExpression" ? v.GetType().GetProperty("ResourceKey", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(v) : null;
        return key is not null ? new DynamicResourceExtension(key) : v;
    }

    private static Color? Resolve(Application app, object? value, State state)
    {
        for (var i = 0; i < 4 && value is Binding b; i++) value = state.GetValueOrDefault(("", b.Path?.Path ?? ""));
        if (value is DynamicResourceExtension d) value = app.TryFindResource(d.ResourceKey);
        return value is SolidColorBrush s ? s.Color : value is GradientBrush g ? g.GradientStops[0].Color : null;
    }

    private static Color Over(Color top, Color under)
    {
        var a = top.A / 255.0;
        byte Mix(byte t, byte u) => (byte)Math.Round(t * a + u * (1 - a));
        return Color.FromRgb(Mix(top.R, under.R), Mix(top.G, under.G), Mix(top.B, under.B));
    }

    private static double Contrast(Color a, Color b)
    {
        static double L(Color c)
        {
            static double C(byte v) { var x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            return 0.2126 * C(c.R) + 0.7152 * C(c.G) + 0.0722 * C(c.B);
        }
        var (la, lb) = (L(a), L(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static void Walk(Application app, DependencyObject o, State state, Color under, Color inherited, Action<string, Color, Color> text)
    {
        var name = (o as FrameworkElement)?.Name ?? "";
        object? Value(string property, DependencyProperty dp) => name.Length > 0 && state.TryGetValue((name, property), out var v) ? v : Local(o, dp);
        if (o is UIElement && (Value("Visibility", UIElement.VisibilityProperty) is Visibility.Collapsed or Visibility.Hidden || Value("Opacity", UIElement.OpacityProperty) is 0.0)) return;   // not shown in this state
        var backProperty = o is Border ? Border.BackgroundProperty : o is Panel ? Panel.BackgroundProperty : Control.BackgroundProperty;
        if (o is Border or Panel or Control && Resolve(app, Value("Background", backProperty), state) is { } fill) under = Over(fill, under);
        if (Resolve(app, Value("Foreground", TextElement.ForegroundProperty), state) is { } fore) inherited = fore;
        if (TextTypes.Any(t => t.IsInstanceOfType(o))) text($"{o.GetType().Name} {name}".Trim(), Over(inherited, under), under);
        var children = LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>().ToList();
        if (o is Visual) for (var i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) if (VisualTreeHelper.GetChild(o, i) is { } c && !children.Contains(c)) children.Add(c);
        foreach (var c in children) Walk(app, c, state, under, inherited, text);
    }

    /// <summary>Library controls the app never shows (their fixed palette colours are left alone).</summary>
    private static readonly string[] NotUsed = { "Snackbar", "Badge", "StatusBar", "ToolBar", "ToolBarTray", "TreeGrid", "DataGrid", "LoadingScreen", "GridViewColumnHeader",
        "Anchor", "InfoBadge", "TreeView", "TreeViewItem", "DropDownButton", "SplitButton", "CardColor" };

    /// <summary>Looks with fixed palette colours. The app gives them to buttons only, which have a high contrast look of their own; the date picker always has the standard look.</summary>
    private static readonly string[] ColouredLooks = { "Info", "Dark", "Light", "Danger", "Success", "Caution" };

    private static List<string> ProblemsOf(Application app, Style style, Color window, ref int pairs)
    {
        var chain = new List<Style>();
        for (var s = style; s is not null; s = s.BasedOn) chain.Insert(0, s);
        var start = chain.Aggregate(new State(), (a, s) => a.With(Read(s.Setters, "rest")));
        var styleStates = chain.SelectMany(s => Read(s.Triggers)).ToList();
        var problems = new List<string>();
        var count = 0;
        foreach (var outer in styleStates.Prepend(new State()))
        {
            var based = start.With(outer);
            if (based.GetValueOrDefault(("", "Template")) is not ControlTemplate template) continue;
            DependencyObject root;
            try { root = template.LoadContent(); } catch (Exception) { continue; }   // a template that only loads inside its control
            var states = Read(template.Triggers);
            var looks = states.Where(s => s.Name.StartsWith("Appearance=")).Prepend(new State()).ToList();
            if (style.TargetType == typeof(CalendarDatePicker))
            {
                states.RemoveAll(s => ColouredLooks.Any(c => s.Name == "Appearance=" + c));
                looks.RemoveAll(s => ColouredLooks.Any(c => s.Name == "Appearance=" + c));
            }
            foreach (var look in looks)
                foreach (var other in states.Except(looks).Prepend(new State()))
                {
                    // Every trigger that is also true in this state, in the template's order: a checked button under the pointer is still checked.
                    var on = $"{look.Name}&{other.Name}".Split('&').ToHashSet();
                    if (!on.Contains("IsEnabled=False")) on.Add("IsEnabled=True");
                    var state = states.Where(s => s.Name != "" && s.Name.Split('&').All(on.Contains)).Aggregate(based, (a, s) => a.With(s));
                    var fore = Resolve(app, state.GetValueOrDefault(("", "Foreground")), state);
                    if (fore is null) continue;   // takes its colour from what it sits in
                    Walk(app, root, state, window, fore.Value, (what, fg, bg) =>
                    {
                        count++;
                        var ratio = Contrast(fg, bg);
                        if (ratio < 4.5) problems.Add($"{style.TargetType.Name} [{state.Name}] {what}: {fg} on {bg} = {ratio:0.00}");
                    });
                }
        }
        pairs += count;
        return problems;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Text_in_every_state_of_every_library_control_reaches_4_5_to_1(string scheme, ThemeSetting theme) => InHighContrast(scheme, theme, (app, colours, _, _) =>
    {
        static IEnumerable<ResourceDictionary> All(ResourceDictionary d) => d.MergedDictionaries.SelectMany(All).Prepend(d);
        var types = app.Resources.MergedDictionaries.OfType<ControlsDictionary>().SelectMany(All).SelectMany(d => d.Keys.OfType<Type>())
            .Concat(new[] { typeof(ListBoxItem), typeof(ComboBoxItem) }).Distinct().Where(t => !NotUsed.Contains(t.Name)).OrderBy(t => t.FullName).ToList();
        Assert.Contains(typeof(Wpf.Ui.Controls.Button), types);
        Assert.Contains(typeof(System.Windows.Controls.MenuItem), types);
        var problems = new List<string>();
        var pairs = 0;
        foreach (var t in types)
            if (app.TryFindResource(t) is Style style) problems.AddRange(ProblemsOf(app, style, colours[0], ref pairs));
        problems.AddRange(ProblemsOf(app, ((Style)app.FindResource("ChoiceBox")).Resources[typeof(ComboBoxItem)] as Style ?? throw new InvalidOperationException(), colours[0], ref pairs));
        Assert.True(pairs > 400, $"only {pairs} text and fill pairs were read");
        problems = problems.Distinct().ToList();
        Assert.True(problems.Count == 0, $"{problems.Count} of {pairs} pairs are below 4.5:1:\n" + string.Join("\n", problems.Take(40)));
    });

    /// <summary>Marks drawn as shapes beside each other, which the walk over the templates cannot pair.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void Marks_on_switches_boxes_and_calendar_days_stand_out(string scheme, ThemeSetting theme) => InHighContrast(scheme, theme, (app, colours, _, _) =>
    {
        var problems = new List<string>();
        foreach (var (mark, fill) in new[]
        {
            ("CheckBoxCheckGlyphForeground", "CheckBoxCheckBackgroundFillChecked"), ("CheckBoxCheckGlyphForeground", "CheckBoxCheckBackgroundFillCheckedPointerOver"), ("CheckBoxCheckGlyphForeground", "CheckBoxCheckBackgroundFillCheckedPressed"),
            ("RadioButtonCheckGlyphFill", "RadioButtonOuterEllipseCheckedStroke"), ("RadioButtonOuterEllipseStroke", "RadioButtonOuterEllipseFill"), ("CheckBoxBorderBrush", "CheckBoxBackground"),
            ("ToggleSwitchKnobFillOn", "ToggleSwitchFillOn"), ("ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchFillOnPointerOver"), ("ToggleSwitchKnobFillOnPressed", "ToggleSwitchFillOnPressed"), ("ToggleSwitchKnobFillOnDisabled", "ToggleSwitchFillOnDisabled"),
            ("ToggleSwitchKnobFillOff", "ToggleSwitchFillOff"), ("ToggleSwitchKnobFillOffPointerOver", "ToggleSwitchFillOffPointerOver"), ("ToggleSwitchKnobFillOffDisabled", "ToggleSwitchFillOffDisabled"), ("ToggleSwitchStrokeOff", "ToggleSwitchFillOff"),
            ("CalendarViewTodayForeground", "CalendarViewTodayBackground"), ("CalendarViewTodayForeground", "CalendarViewSelectedBackgroundPointerOver"), ("CalendarViewForeground", "CalendarViewItemBackgroundPointerOver"), ("CalendarViewSelectedBorderBrush", "CalendarViewBackground"),
            ("TextControlPlaceholderForeground", "TextControlBackgroundFocused"), ("TextControlForeground", "TextControlBackgroundFocused"), ("ScrollBarThumbFill", "ScrollBarTrackFillPointerOver"), ("FlyoutBorderBrush", "FlyoutBackground"), ("ContextMenuBorderBrush", "ContextMenuBackground"),
            ("ToolTipBorderBrush", "ToolTipBackground"), ("ComboBoxDropDownBorderBrush", "ComboBoxDropDownBackground"), ("WindowForeground", "WindowBackground"),
        })
        {
            var under = Over(((SolidColorBrush)app.FindResource(fill)).Color, colours[0]);
            var value = (app.FindResource(mark) as SolidColorBrush)?.Color ?? Colors.Transparent;
            var ratio = Contrast(Over(value, under), under);
            if (ratio < 4.5) problems.Add($"{mark} on {fill} = {ratio:0.00}");
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    });

    // ---- switching ----

    private static void Raise() => ((Action?)HighContrastType.GetField("Changed", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null))?.Invoke();

    private static void Drain()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    [Fact]
    public void Another_contrast_theme_and_switching_off_both_take_effect_and_the_accent_comes_back() => InHighContrast("Black", ThemeSetting.Light, (app, _, service, settings) =>
    {
        Color Of(string key) => ((SolidColorBrush)app.FindResource(key)).Color;
        Assert.Equal(Rgb("#FFFFFF"), Of("ButtonForeground"));
        Assert.Equal(Rgb("#8EE3F0"), Of("AccentFillColorDefaultBrush"));
        UseScheme("White");
        AutomationPortal.Editor.DesignTokens.Apply(app);
        Assert.Equal(Rgb("#000000"), Of("ButtonForeground"));
        Assert.Equal(Rgb("#37006E"), Of("AccentFillColorDefaultBrush"));
        Override.SetValue(null, false);
        AutomationPortal.Editor.DesignTokens.Apply(app);
        Assert.True(app.Resources.Keys.OfType<string>().Contains("AccentFillColorDefaultBrush"), "the library accent did not come back");
        Assert.NotEqual(Rgb("#37006E"), Of("AccentFillColorDefaultBrush"));
        service.Apply(settings, force: true);
        Assert.Equal(Color.FromArgb(0xE4, 0, 0, 0), Of("ButtonForeground"));
        Assert.Null(app.TryFindResource("HcTextBrush"));
    });

    [Fact]
    public void A_category_square_on_screen_follows_the_setting_both_ways() => InHighContrast("Black", ThemeSetting.Light, (app, _, service, settings) =>
    {
        var chip = AutomationPortal.App.Infrastructure.Ui.Chip("Link24", "purple");
        var window = new Window { Content = chip };   // never shown; a chip follows the resources once it is in a window
        Assert.Equal(Rgb("#8EE3F0"), ((SolidColorBrush)chip.Background).Color);
        Override.SetValue(null, false);
        service.Apply(settings, force: true);
        Drain();
        Assert.Equal(Rgb("#7A3FD1"), ((SolidColorBrush)chip.Background).Color);
        Assert.Equal(Colors.White, ((SolidColorBrush)((SymbolIcon)chip.Child).Foreground).Color);
        window.Close();
    });

    [Fact]
    public void A_window_gets_a_border_in_high_contrast_and_its_material_back_afterwards() => InHighContrast("Black", ThemeSetting.Light, (app, _, service, settings) =>
    {
        var window = new FluentWindow { WindowBackdropType = WindowBackdropType.Mica, ExtendsContentIntoTitleBar = true, ShowInTaskbar = false };
        try
        {
            Override.SetValue(null, false);
            new WindowInteropHelper(window).EnsureHandle();   // never shown
            service.Refresh(window);
            Assert.Equal(0, ((SolidColorBrush)window.Background).Color.A);

            Override.SetValue(null, true);
            service.Apply(settings, force: true);
            service.Refresh(window);
            Drain();
            Assert.Equal(255, ((SolidColorBrush)window.Background).Color.A);
            Assert.Equal(new Thickness(1), window.BorderThickness);
            Assert.Equal(((SolidColorBrush)app.FindResource("DsStrokeBrush")).Color, ((SolidColorBrush)window.BorderBrush).Color);

            Override.SetValue(null, false);
            AutomationPortal.Editor.DesignTokens.Apply(app);
            AutomationPortal.Editor.HighContrast.ApplyBackdrop(window);
            Raise();
            service.Refresh(window);
            Drain();
            // What Windows' late theme message does to every property that a style also sets.
            window.InvalidateProperty(Control.BackgroundProperty);
            Assert.Equal(0, ((SolidColorBrush)window.Background).Color.A);
            Assert.Equal(new Thickness(0), window.BorderThickness);
            Assert.Equal(WindowBackdropType.Mica, window.WindowBackdropType);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Caption_buttons_and_the_window_title_use_the_system_text_colour(bool switchedLive) => InHighContrast("Black", ThemeSetting.Light, (app, _, service, settings) =>
    {
        if (switchedLive) { Override.SetValue(null, false); service.Apply(settings, force: true); }
        var bar = new TitleBar { Title = "Title" };
        var window = new Window { Content = bar };   // never shown
        bar.Measure(new Size(600, 60));
        bar.Arrange(new Rect(0, 0, 600, 60));
        var buttons = new[] { "PART_MinimizeButton", "PART_MaximizeButton", "PART_CloseButton" }.Select(n => (TitleBarButton)bar.Template.FindName(n, bar)).ToList();
        Drain();   // the buttons take their colour from the title bar through a binding
        foreach (var b in buttons) b.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        if (switchedLive)
        {
            foreach (var b in buttons) Assert.NotEqual(Rgb("#FFFFFF"), ((SolidColorBrush)b.RenderButtonsForeground).Color);
            Override.SetValue(null, true);
            service.Apply(settings, force: true);
            Drain();
        }
        Assert.Equal(Rgb("#FFFFFF"), ((SolidColorBrush)bar.Foreground).Color);
        foreach (var b in buttons) Assert.Equal(Rgb("#FFFFFF"), ((SolidColorBrush)b.RenderButtonsForeground).Color);
        window.Close();
    });

    [Fact]
    public void A_disabled_control_shows_its_tooltip() => SharedSta.Run(() =>
    {
        AutomationPortal.Editor.DesignTokens.Attach(NewApp());
        Assert.True(ToolTipService.GetShowOnDisabled(new Wpf.Ui.Controls.Button { IsEnabled = false, ToolTip = "why" }));
        Assert.True(ToolTipService.GetShowOnDisabled(new ToggleButton { IsEnabled = false, ToolTip = "why" }));
    });
}
