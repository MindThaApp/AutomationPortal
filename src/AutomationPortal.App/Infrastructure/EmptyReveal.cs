using System.Windows;
using System.Windows.Media;
using AutomationPortal.Editor;

namespace AutomationPortal.App.Infrastructure;

/// <summary>
/// Shows or hides an empty-state panel. When it appears (it was hidden before) it fades in and rises a few pixels with the settle curve;
/// with reduced motion or motion off it simply appears, in the same final state. Refreshes that leave it showing do not replay it.
/// </summary>
public static class EmptyReveal
{
    public const double Rise = 12;

    /// <summary>The entrance plays only on the change from hidden to shown.</summary>
    public static bool ShouldPlay(bool wasVisible, bool show) => show && !wasVisible;

    public static void Set(FrameworkElement panel, bool show)
    {
        var was = panel.Visibility == Visibility.Visible;
        if (!show)
        {
            panel.BeginAnimation(UIElement.OpacityProperty, null);
            panel.Opacity = 1;
            if (panel.RenderTransform is TranslateTransform existing)
            {
                existing.BeginAnimation(TranslateTransform.YProperty, null);
                existing.Y = 0;
            }
            panel.Visibility = Visibility.Collapsed;
            return;
        }
        panel.Visibility = Visibility.Visible;
        if (Motion.Reduced)
        {
            panel.BeginAnimation(UIElement.OpacityProperty, null);
            panel.Opacity = 1;
            if (panel.RenderTransform is TranslateTransform existing)
            {
                existing.BeginAnimation(TranslateTransform.YProperty, null);
                existing.Y = 0;
            }
            return;
        }
        if (!ShouldPlay(was, show)) return;
        if (panel.RenderTransform is not TranslateTransform move)
        {
            move = new TranslateTransform();
            panel.RenderTransform = move;
        }
        Motion.Animate(panel, UIElement.OpacityProperty, 0, 1, MotionRole.EnterLong, Motion.Settle);
        Motion.Animate(move, TranslateTransform.YProperty, Rise, 0, MotionRole.EnterLong, Motion.Settle);
    }
}
