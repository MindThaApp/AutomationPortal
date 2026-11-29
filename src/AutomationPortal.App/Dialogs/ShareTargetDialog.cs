using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.Core;

namespace AutomationPortal.App.Dialogs;

/// <summary>The Share sheet picker: says what arrived, lists the shortcuts that fit it first, and returns the one the user picks, or null.</summary>
public static class ShareTargetDialog
{
    private const int NamesShown = 4;
    private const int TextPreview = 80;

    /// <summary>One friendly line about what was shared.</summary>
    public static string Describe(ShareItems items)
    {
        if (items.Files.Count > 0)
        {
            var names = items.Files.Take(NamesShown).Select(p => Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } n ? n : p);
            var text = string.Join(", ", names);
            if (items.Files.Count > NamesShown) text += " " + string.Format(Strings.Get("Share_More"), items.Files.Count - NamesShown);
            return string.Format(Strings.Get("Share_SharedFiles"), text);
        }
        var oneLine = (items.Text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (oneLine.Length > TextPreview) oneLine = oneLine[..TextPreview] + "…";
        return string.Format(Strings.Get(items.IsLink ? "Share_SharedLink" : "Share_SharedText"), oneLine);
    }

    public static async Task<Shortcut?> ShowAsync(ShareItems items, IEnumerable<Shortcut> shortcuts)
    {
        var ranked = items.Rank(shortcuts);
        var body = new StackPanel();
        body.Children.Add(Ui.Text(Strings.Get("Share_Intro")));
        var summary = Ui.Text(Describe(items), secondary: true, size: 12);
        summary.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(summary);

        var box = new ListBox { MaxHeight = 300, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var s in ranked)
        {
            var row = new Grid { Margin = new Thickness(2, 4, 2, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Ui.Text(s.Name, wrap: false));
            if (items.Fits(s))
            {
                var badge = Ui.Text("✓ " + Strings.Get("Share_GoodFit"), size: 12, wrap: false);
                badge.SetResourceReference(TextBlock.ForegroundProperty, "DsAccentBrush");
                badge.Margin = new Thickness(12, 0, 0, 0);
                Grid.SetColumn(badge, 1);
                row.Children.Add(badge);
            }
            box.Items.Add(new ListBoxItem { Content = row, Tag = s });
        }
        if (ranked.Count == 0) body.Children.Add(Ui.Text(Strings.Get("Share_NoShortcuts"), secondary: true));
        else
        {
            body.Children.Add(box);
            box.SelectedIndex = 0;
            // A gentle fade-in, skipped when the system has animations turned off.
            if (SystemParameters.ClientAreaAnimation)
            {
                box.Opacity = 0;
                box.Loaded += (_, _) => box.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
        }

        var dlg = new FlowDialog(Strings.Get("Share_Title"), body, Strings.Get("Share_Run"), Strings.Get("Share_Cancel"), width: 480);
        dlg.Validate = () => box.SelectedItem is not null;
        dlg.FocusWhenShown(box);
        box.MouseDoubleClick += (_, _) => { if (box.SelectedItem is not null) dlg.Accept(); };
        return await dlg.ShowTopmostAsync(default, null) ? (box.SelectedItem as ListBoxItem)?.Tag as Shortcut : null;
    }
}
