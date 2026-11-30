using System.Windows;
using AutomationPortal.Core;

namespace AutomationPortal.Editor;

/// <summary>WPF side of <see cref="WindowActivation"/>: window helpers that honour the no-activate switch.</summary>
public static class WpfWindowActivation
{
    /// <summary>Activates the window unless activation is suppressed.</summary>
    public static void TryActivate(Window window) => WindowActivation.Run(() => window.Activate());

    /// <summary>
    /// Makes every Window show without activation while the switch is on, whatever sets ShowActivated.
    /// Call once at startup before any window exists.
    /// </summary>
    public static void Install()
    {
        // Window owns ShowActivated, so overriding it for typeof(Window) itself throws at startup: override it for each Window subclass instead.
        var meta = () => new FrameworkPropertyMetadata(true, null, (_, value) => WindowActivation.Suppressed ? false : value);
        foreach (var asm in new[] { typeof(WpfWindowActivation).Assembly, System.Reflection.Assembly.GetEntryAssembly() })
            foreach (var t in asm?.GetTypes() ?? Type.EmptyTypes)
                if (!t.IsAbstract && t.IsSubclassOf(typeof(Window)))
                    try { Window.ShowActivatedProperty.OverrideMetadata(t, meta()); } catch (ArgumentException) { }
    }
}
