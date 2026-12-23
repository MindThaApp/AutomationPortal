using System.Windows;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace AutomationPortal.Editor;

/// <summary>Follows the Windows high contrast setting: custom-coloured parts use system colours so text stays readable.</summary>
public static class HighContrast
{
    public static bool Active => Override ?? SystemParameters.HighContrast;

    /// <summary>For tests: treats high contrast as on or off without changing Windows. Null follows Windows.</summary>
    internal static bool? Override { get; set; }

    /// <summary>For tests: the system colours to use instead of the ones Windows uses now.</summary>
    internal static HighContrastColors? ColorsOverride { get; set; }

    /// <summary>The system colours high contrast is drawn with.</summary>
    public static HighContrastColors Colors => ColorsOverride ?? HighContrastColors.Current;

    /// <summary>Raised on the UI thread after the Windows high contrast setting changes.</summary>
    public static event Action? Changed;

    private static Application? _app;
    private static readonly ConditionalWeakTable<FluentWindow, object> MadeSolid = new();

    /// <summary>Where a high contrast problem is written (the app log); nothing when unset.</summary>
    public static Action<string>? Log { get; set; }

    /// <summary>The backdrop to use now: the one asked for, or none (a solid window) in high contrast.</summary>
    public static WindowBackdropType Backdrop(WindowBackdropType wanted) => Active ? WindowBackdropType.None : wanted;

    /// <summary>The resource the window background follows in high contrast: the system window colour (Tokens.HighContrast.xaml).</summary>
    public const string WindowBackgroundKey = "ApplicationBackgroundBrush";

    /// <summary>The resource the window border follows in high contrast: the system text colour.</summary>
    public const string WindowBorderKey = "DsStrokeBrush";

    /// <summary>
    /// Translucent materials (Mica, acrylic) go solid in high contrast and come back when it is switched off.
    /// The window's WindowBackdropType is never changed here: changing it rebuilds the window chrome, and in high contrast that
    /// failed on a loading or shown window ("not a context for this Freezable"), which left the window blank. The material is
    /// removed from the window instead, and the background follows the system window colour. A failure is logged, never thrown.
    /// </summary>
    public static void ApplyBackdrop(FluentWindow window)
    {
        try
        {
            if (Active)
            {
                var first = !MadeSolid.TryGetValue(window, out _);
                MadeSolid.AddOrUpdate(window, true);
                Solidify(window);
                if (first)
                {
                    // The library turns the background transparent when it applies the material (on SourceInitialized and later in
                    // the first layout pass); go solid again after those.
                    window.SourceInitialized += (_, _) => { if (Active) Solidify(window); };
                    window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () => { if (Active) Solidify(window); });
                }
            }
            else if (MadeSolid.TryGetValue(window, out _))
            {
                MadeSolid.Remove(window);
                window.ClearValue(System.Windows.Controls.Control.BorderBrushProperty);
                window.ClearValue(System.Windows.Controls.Control.BorderThicknessProperty);
                if (window.WindowBackdropType != WindowBackdropType.None && WindowBackdrop.RemoveBackground(window))
                    WindowBackdrop.ApplyBackdrop(window, window.WindowBackdropType);
                KeepMaterialVisible(window);
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke("High contrast: the window backdrop could not be changed; the window stays as it is. " + ex);
        }
    }

    /// <summary>
    /// The library makes a window see-through for its material only as a "current value" over a fixed light or dark background. Windows' own theme
    /// message, which arrives late when high contrast is switched off, drops current values, and the fixed colour then covers the material.
    /// A window that is see-through now is made so for good (until the library or high contrast sets its background again).
    /// </summary>
    public static void KeepMaterialVisible(FluentWindow window)
    {
        if (window.Background is SolidColorBrush { Color.A: 0 }) window.Background = Brushes.Transparent;
    }

    private static void Solidify(FluentWindow window)
    {
        try
        {
            if (window.WindowBackdropType != WindowBackdropType.None) WindowBackdrop.RemoveBackdrop(window);
            window.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, WindowBackgroundKey);
            // Shadows are off and every window is the same solid colour: a line in the text colour marks where a pop-up or dialog ends.
            window.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, WindowBorderKey);
            window.BorderThickness = new Thickness(1);
        }
        catch (Exception ex)
        {
            Log?.Invoke("High contrast: the window could not be made solid; it stays as it is. " + ex);
        }
    }

    /// <summary>Starts following the setting and keeps the app-wide chip resources in step with it.</summary>
    public static void Attach(Application app)
    {
        if (_app is not null) return;
        _app = app;
        EventManager.RegisterClassHandler(typeof(FluentWindow), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => { if (Active && s is FluentWindow w) ApplyBackdrop(w); }));
        Apply();
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SystemParameters.HighContrast)) return;
            app.Dispatcher.BeginInvoke(() => { Apply(); Changed?.Invoke(); });
        };
        // The system colours can arrive after the setting itself, and one contrast theme can be exchanged for another without the setting changing.
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility or UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle)
                app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, FollowColors);
        };
    }

    /// <summary>Fill behind a coloured chip: the category colour normally, the selection colour in high contrast.</summary>
    public static Brush ChipFill(Brush normal) => Active ? SystemColors.HighlightBrush : normal;

    /// <summary>Icon colour on a chip.</summary>
    public static Brush OnChip => Active ? SystemColors.HighlightTextBrush : Brushes.White;

    /// <summary>A drop shadow for a pop-up or card, or nothing in high contrast (shadows are off there).</summary>
    public static System.Windows.Media.Effects.Effect? Shadow(double blur, double depth, double opacity) =>
        Active ? null : new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = blur, ShadowDepth = depth, Opacity = opacity, Color = System.Windows.Media.Colors.Black };

    private static HighContrastColors? _applied;

    private static void FollowColors()
    {
        if (!Active || _applied == Colors) return;
        Apply();
        Changed?.Invoke();
    }

    private static void Apply()
    {
        if (_app is null) return;
        _applied = Active ? Colors : null;
        DesignTokens.Apply(_app);
        foreach (var w in _app.Windows) if (w is FluentWindow fw) ApplyBackdrop(fw);
        var r = _app.Resources;
        if (Active)
        {
            r["FlowEmptyGradient"] = SystemColors.HighlightBrush;
            r["FlowChipForeground"] = SystemColors.HighlightTextBrush;
            r["FlowSuccessBrush"] = SystemColors.HighlightBrush;
            r["FlowFailBrush"] = SystemColors.HighlightBrush;
            r["FlowHoverBorderBrush"] = SystemColors.HighlightBrush;
            r["FlowPressBorderBrush"] = SystemColors.WindowTextBrush;
            r["FlowSelectedBorderBrush"] = SystemColors.HighlightBrush;
        }
        else
        {
            r.Remove("FlowEmptyGradient"); r.Remove("FlowChipForeground"); r.Remove("FlowSuccessBrush"); r.Remove("FlowFailBrush"); r.Remove("FlowHoverBorderBrush"); r.Remove("FlowPressBorderBrush"); r.Remove("FlowSelectedBorderBrush");
        }
    }
}
