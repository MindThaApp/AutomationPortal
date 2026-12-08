using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AutomationPortal.Core;

namespace AutomationPortal.Editor;

/// <summary>
/// Centralizes RTL layout propagation, directional glyph mirroring, and technical LTR islands across App and Editor.
/// </summary>
public static class RtlLayout
{
    private static bool _metadataApplied;

    public static bool IsRightToLeft => CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft;

    public static FlowDirection Direction => IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public static readonly DependencyProperty MirrorInRtlProperty =
        DependencyProperty.RegisterAttached(
            "MirrorInRtl",
            typeof(bool),
            typeof(RtlLayout),
            new PropertyMetadata(false, OnMirrorInRtlChanged));

    public static bool GetMirrorInRtl(DependencyObject obj) => (bool)obj.GetValue(MirrorInRtlProperty);

    public static void SetMirrorInRtl(DependencyObject obj, bool value) => obj.SetValue(MirrorInRtlProperty, value);

    private static void OnMirrorInRtlChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe) return;
        UpdateMirror(fe, e.NewValue is true);
        fe.Loaded -= OnElementLoadedForMirror;
        if (e.NewValue is true) fe.Loaded += OnElementLoadedForMirror;
    }

    private static void OnElementLoadedForMirror(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe) UpdateMirror(fe, GetMirrorInRtl(fe));
    }

    private static void UpdateMirror(FrameworkElement fe, bool mirror)
    {
        var effectiveRtl = IsRightToLeft || fe.FlowDirection == FlowDirection.RightToLeft;
        if (mirror && effectiveRtl)
        {
            fe.RenderTransformOrigin = new Point(0.5, 0.5);
            fe.RenderTransform = new ScaleTransform(-1, 1);
        }
        else if (fe.RenderTransform is ScaleTransform { ScaleX: -1, ScaleY: 1 })
        {
            fe.ClearValue(UIElement.RenderTransformProperty);
            fe.ClearValue(UIElement.RenderTransformOriginProperty);
        }
    }

    /// <summary>Applies a startup UI culture override (e.g. from --lang or AUTOMATIONPORTAL_LANG) before windows are constructed.</summary>
    public static void ApplyCultureOverride(string? cultureTag)
    {
        if (string.IsNullOrWhiteSpace(cultureTag)) return;
        try
        {
            var culture = CultureInfo.GetCultureInfo(cultureTag.Trim());
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            CultureInfo.DefaultThreadCurrentCulture = culture;
            Thread.CurrentThread.CurrentUICulture = culture;
            Thread.CurrentThread.CurrentCulture = culture;
        }
        catch (CultureNotFoundException) { }
    }

    /// <summary>Reads --lang &lt;tag&gt; from args or AUTOMATIONPORTAL_LANG from environment.</summary>
    public static string? CultureOverrideFromArgs(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count - 1; i++)
            if (args[i].Equals("--lang", StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_LANG");
    }

    /// <summary>Propagates RTL FlowDirection across all top-level windows, context menus, and tooltips when the UI culture is RTL.</summary>
    public static void ApplyToApplication()
    {
        if (_metadataApplied || !IsRightToLeft) return;
        _metadataApplied = true;
        // Register class handlers instead of FlowDirectionProperty.OverrideMetadata(typeof(Window), ...),
        // which throws ArgumentException once Window..cctor() runs.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
        {
            if (s is Window w && w.FlowDirection != FlowDirection.RightToLeft)
                Apply(w);
        }));
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((s, _) =>
        {
            if (s is ContextMenu cm) Apply(cm);
        }));
        EventManager.RegisterClassHandler(typeof(ToolTip), ToolTip.OpenedEvent, new RoutedEventHandler((s, _) =>
        {
            if (s is ToolTip tt) Apply(tt);
        }));
    }

    /// <summary>Explicitly sets FlowDirection on standalone popups or context menus that may not inherit from a Window.</summary>
    public static T Apply<T>(T element) where T : FrameworkElement
    {
        element.FlowDirection = Direction;
        return element;
    }

    /// <summary>Forces LTR on technical islands (paths, URLs, regex/patterns, cron, CLI commands, key caps, short codes, numeric inputs).</summary>
    public static T KeepLtr<T>(T element) where T : FrameworkElement
    {
        element.FlowDirection = FlowDirection.LeftToRight;
        return element;
    }

    /// <summary>True when a parameter editor holds technical syntax that should stay LTR even in RTL locales.</summary>
    public static bool IsTechnicalLtrParameter(ParameterDescriptor p) =>
        p.Type is ParamType.File or ParamType.Folder or ParamType.SaveFile or ParamType.Url or ParamType.Number or ParamType.Time or ParamType.Duration or ParamType.Color or ParamType.Hotkey
        || (p.Type == ParamType.Text && p.Key is "pattern" or "expression" or "cron" or "command" or "arguments" or "url");
}
