using System.Windows;
using System.Windows.Controls;
using AutomationPortal.App.Logic;

namespace AutomationPortal.App.Controls;

/// <summary>A small "New" tag for a feature added in a recent release. It hides itself once the app is two releases past <see cref="Introduced"/>.</summary>
public sealed class NewBadge : Border
{
    /// <summary>The version the feature first shipped in, for example "1.0.9". Update this string only when a feature is added.</summary>
    public string Introduced { get; set; } = "";

    public NewBadge()
    {
        Padding = new Thickness(6, 1, 6, 1);
        CornerRadius = new CornerRadius(8);
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;
        SetResourceReference(BackgroundProperty, "DsAccentBrush");
        var text = new TextBlock { Text = Strings.Get("Common_New"), FontSize = 12, FontWeight = FontWeights.SemiBold };
        text.SetResourceReference(TextBlock.ForegroundProperty, "DsOnAccentTextBrush");
        Child = text;
        System.Windows.Automation.AutomationProperties.SetName(this, Strings.Get("Common_New"));
        Loaded += (_, _) => Visibility = ReleaseBadges.IsNew(ReleaseBadges.Running(), Introduced) ? Visibility.Visible : Visibility.Collapsed;
    }
}
