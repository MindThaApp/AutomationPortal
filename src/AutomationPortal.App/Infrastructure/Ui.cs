using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Wpf.Ui.Controls;
using TextBox = System.Windows.Controls.TextBox;

namespace AutomationPortal.App.Infrastructure;

/// <summary>Tiny helpers for building Fluent UI in code.</summary>
public static class Ui
{
    public static System.Windows.Controls.TextBlock Text(string text, bool secondary = false, double size = 14, FontWeight? weight = null, bool wrap = true)
    {
        var t = new System.Windows.Controls.TextBlock
        {
            Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        };
        t.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, secondary ? "DsTextSecondaryBrush" : "DsTextPrimaryBrush");
        return t;
    }

    /// <summary>Read-only text box styled like a TextBlock so text can be selected and copied.</summary>
    public static TextBox Selectable(string text, bool secondary = false, double size = 14, FontWeight? weight = null, bool wrap = true, string? fgKey = null, bool tabStop = false, string? sizeKey = null)
    {
        var t = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            IsTabStop = tabStop,
            IsUndoEnabled = false,
            FontWeight = weight ?? FontWeights.Normal,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            FocusVisualStyle = null,
        };
        t.Style = Application.Current?.TryFindResource("SelectableText") as Style;
        if (sizeKey is not null) t.SetResourceReference(Control.FontSizeProperty, sizeKey);
        else t.FontSize = size;
        t.SetResourceReference(Control.ForegroundProperty, fgKey ?? (secondary ? "DsTextSecondaryBrush" : "DsTextPrimaryBrush"));
        return t;
    }

    /// <summary>Action button that copies error or status details to the clipboard.</summary>
    public static Wpf.Ui.Controls.Button CopyDetailsButton(Func<string> getText, string? label = null, string? tip = null)
    {
        var text = label ?? Strings.Get("SettingsPage_CopyDetails");
        var help = tip ?? Strings.Get("SettingsPage_CopyDetails_Tip");
        var b = new Wpf.Ui.Controls.Button
        {
            Content = text,
            Icon = new SymbolIcon(SymbolRegular.Copy16),
            Appearance = ControlAppearance.Secondary,
            Padding = new Thickness(10, 4, 10, 4),
            ToolTip = help,
        };
        AutomationProperties.SetName(b, text);
        AutomationProperties.SetHelpText(b, help);
        b.Click += (_, _) =>
        {
            try { Clipboard.SetText(getText()); }
            catch (Exception ex) { AppLog.Write("Copy details failed: " + ex.Message); }
        };
        return b;
    }

    /// <summary>Theme-aware error/status banner with selectable text, a Copy details button, and an optional dismiss button.</summary>
    public static (Border Banner, TextBox MessageBox, Wpf.Ui.Controls.Button CopyButton) ProblemBanner(
        Func<string>? getCopyText = null,
        Action? onDismiss = null,
        bool critical = true)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var icon = new SymbolIcon(critical ? SymbolRegular.ErrorCircle20 : SymbolRegular.Info20)
        {
            FontSize = 20,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        icon.SetResourceReference(Control.ForegroundProperty, critical ? "DsCriticalBrush" : "DsTextSecondaryBrush");
        grid.Children.Add(icon);

        var msg = Selectable("", size: 13);
        msg.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(msg, AutomationLiveSetting.Polite);
        Grid.SetColumn(msg, 1);
        grid.Children.Add(msg);

        if (onDismiss is not null)
        {
            var dismiss = new Wpf.Ui.Controls.Button
            {
                Appearance = ControlAppearance.Transparent,
                Icon = new SymbolIcon(SymbolRegular.Dismiss16),
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Top,
                ToolTip = Strings.Get("LibraryPage_Dismiss_Tip"),
            };
            AutomationProperties.SetName(dismiss, Strings.Get("LibraryPage_Dismiss_Name"));
            AutomationProperties.SetHelpText(dismiss, Strings.Get("LibraryPage_Dismiss_Tip"));
            dismiss.Click += (_, _) => onDismiss();
            Grid.SetColumn(dismiss, 2);
            grid.Children.Add(dismiss);
        }

        var copy = CopyDetailsButton(getCopyText ?? (() => msg.Text));
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        copy.Margin = new Thickness(0, 8, 0, 0);
        Grid.SetRow(copy, 1);
        Grid.SetColumn(copy, 1);
        Grid.SetColumnSpan(copy, 2);
        grid.Children.Add(copy);

        var banner = new Border
        {
            CornerRadius = AutomationPortal.Editor.Radius.Card,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Visibility = Visibility.Collapsed,
            Child = grid,
        };
        banner.SetResourceReference(Border.BackgroundProperty, critical ? "DsCriticalBackgroundBrush" : "DsCardBrush");
        banner.SetResourceReference(Border.BorderBrushProperty, "DsStrokeBrush");
        return (banner, msg, copy);
    }

    public static StackPanel Labeled(string label, FrameworkElement field, double bottom = 12)
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 0, bottom) };
        var l = Text(label, secondary: true, size: 12);
        l.Margin = new Thickness(0, 0, 0, 4);
        p.Children.Add(l);
        p.Children.Add(field);
        return p;
    }

    public static SymbolIcon Icon(string name, double size = 20, Brush? foreground = null)
    {
        var i = new SymbolIcon(Icons.Parse(name)) { FontSize = size };
        if (foreground is not null) i.Foreground = foreground;
        return i;
    }

    /// <summary>A solid category-colour square with a white glyph (high contrast: the system highlight).</summary>
    public static Border Chip(string iconName, string colorKey, double size = 34, double iconSize = 18)
    {
        var chip = new Border
        {
            Width = size, Height = size, CornerRadius = AutomationPortal.Editor.Radius.Card,
            Child = new SymbolIcon(Icons.Parse(iconName)) { FontSize = iconSize, Foreground = AutomationPortal.Editor.HighContrast.OnChip, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        chip.SetResourceReference(Border.CornerRadiusProperty, "DsRadiusCard");
        if (AutomationPortal.Editor.HighContrast.Active) chip.Background = SystemColors.HighlightBrush;
        else chip.SetResourceReference(Border.BackgroundProperty, Palette.CategoryResourceKey(colorKey));
        return chip;
    }

    public static T? FindAncestor<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child is not null)
        {
            if (child is T t) return t;
            child = child is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(child) : LogicalTreeHelper.GetParent(child);
        }
        return null;
    }
}
