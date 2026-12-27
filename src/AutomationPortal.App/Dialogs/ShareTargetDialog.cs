using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using AutomationPortal.Editor;

namespace AutomationPortal.App.Dialogs;

/// <summary>The Share sheet picker: says what arrived, lists the shortcuts that fit it first, and returns the one the user picks, or null.</summary>
public static class ShareTargetDialog
{
    /// <summary>One friendly line about what was shared.</summary>
    public static string Describe(ShareItems items) => ShareTargetDialogStateModel.Describe(items);

    public static async Task<Shortcut?> ShowAsync(ShareItems items, IEnumerable<Shortcut> shortcuts)
    {
        var shortcutList = shortcuts.ToList();
        var initialRanked = items.IsEmpty ? Array.Empty<Shortcut>() : items.Rank(shortcutList);
        var state = ShareTargetDialogStateModel.Evaluate(new ShareTargetDialogInput(
            items,
            shortcutList,
            SelectedShortcut: initialRanked.Count > 0 ? initialRanked[0] : null));

        var body = new StackPanel();
        body.Children.Add(Ui.Text(state.IntroText));

        if (!string.IsNullOrEmpty(state.SharedSummaryText))
        {
            var summary = Ui.Text(state.SharedSummaryText, secondary: true, size: 12);
            summary.Margin = new Thickness(0, 6, 0, 0);
            body.Children.Add(summary);
        }

        var box = new ListBox { MaxHeight = 300, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var entry in state.Rows)
        {
            var row = new Grid { Margin = new Thickness(2, 4, 2, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Ui.Text(entry.Name, wrap: false));
            if (entry.BadgeText is not null)
            {
                var badge = Ui.Text(entry.BadgeText, size: 12, wrap: false);
                badge.SetResourceReference(TextBlock.ForegroundProperty, "DsAccentBrush");
                badge.Margin = new Thickness(12, 0, 0, 0);
                Grid.SetColumn(badge, 1);
                row.Children.Add(badge);
            }
            box.Items.Add(new ListBoxItem { Content = row, Tag = entry.Shortcut });
        }

        if (state.ShowEmptyMessage && state.EmptyMessage is not null)
        {
            var empty = Ui.SelectableText(state.EmptyMessage, size: 14, brush: "DsTextSecondaryBrush", isTabStop: false);
            empty.Margin = new Thickness(0, 12, 0, 0);
            body.Children.Add(empty);
        }
        else if (state.ShowShortcutList)
        {
            body.Children.Add(box);
            box.SelectedIndex = 0;
            // A gentle fade-in, skipped when the system has animations turned off.
            if (SystemParameters.ClientAreaAnimation)
            {
                box.Opacity = 0;
                box.Loaded += (_, _) => box.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)) { EasingFunction = Motion.Settle });
            }
        }

        var dlg = new FlowDialog(
            state.Title,
            body,
            state.ShowPrimaryButton ? state.PrimaryButtonText : null,
            state.SecondaryButtonText,
            width: 480);

        void RefreshPrimary()
        {
            var selected = (box.SelectedItem as ListBoxItem)?.Tag as Shortcut;
            var current = ShareTargetDialogStateModel.Evaluate(new ShareTargetDialogInput(items, shortcutList, selected));
            if (current.ShowPrimaryButton) dlg.SetPrimaryEnabled(current.CanRunShortcut);
        }

        RefreshPrimary();
        dlg.Validate = () =>
        {
            var selected = (box.SelectedItem as ListBoxItem)?.Tag as Shortcut;
            return ShareTargetDialogStateModel.Evaluate(new ShareTargetDialogInput(items, shortcutList, selected)).CanRunShortcut;
        };

        if (state.ShowShortcutList)
        {
            dlg.FocusWhenShown(box);
            box.SelectionChanged += (_, _) => RefreshPrimary();
            box.MouseDoubleClick += (_, _) =>
            {
                var selected = (box.SelectedItem as ListBoxItem)?.Tag as Shortcut;
                if (ShareTargetDialogStateModel.Evaluate(new ShareTargetDialogInput(items, shortcutList, selected)).CanRunShortcut)
                    dlg.Accept();
            };
        }

        return await dlg.ShowTopmostAsync(default, null) ? (box.SelectedItem as ListBoxItem)?.Tag as Shortcut : null;
    }
}
