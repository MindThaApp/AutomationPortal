using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;

namespace AutomationPortal.App.Dialogs;

/// <summary>Recently deleted: restore shortcuts, delete them for good, or empty the list.</summary>
public static class RecentlyDeletedDialog
{
    public static Task ShowAsync(Window? owner, JsonShortcutLibrary library)
    {
        var trash = library.RecentlyDeleted;
        var days = RecentlyDeleted.KeepFor.Days;
        var body = new StackPanel();
        var statusLine = Ui.SelectableText("", size: 14, brush: "DsTextSecondaryBrush");
        statusLine.Margin = new Thickness(0, 0, 0, 6);
        body.Children.Add(statusLine);
        body.Children.Add(Ui.Text($"Shortcuts you delete are kept on this PC for {days} days. After that they're removed for good. If your library is synced, other PCs don't have these copies."));
        var list = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        body.Children.Add(list);

        var dlg = new FlowDialog(Strings.Get("RecentlyDeletedDialog_RecentlyDeleted"), body, Strings.Get("RecentlyDeletedDialog_Back"), null, width: 580);
        Wpf.Ui.Controls.Button? emptyButton = null;
        var isBusy = false;

        // A small friendly header over the line: a soft tinted square with a glyph, then the existing sentence.
        static FrameworkElement EmptyNote()
        {
            var chip = new System.Windows.Controls.Border { Width = 56, Height = 56, CornerRadius = new CornerRadius(16), HorizontalAlignment = HorizontalAlignment.Center };
            chip.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "FlowEmptyGradient");
            var glyph = Ui.Icon("Delete24", 28);
            glyph.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "FlowChipForeground");
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            glyph.VerticalAlignment = VerticalAlignment.Center;
            chip.Child = glyph;
            var text = Ui.Text(Strings.Get("RecentlyDeletedDialog_Empty"), secondary: true);
            text.TextAlignment = TextAlignment.Center;
            text.Margin = new Thickness(0, 12, 0, 0);
            var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 8) };
            panel.Children.Add(chip);
            panel.Children.Add(text);
            Loaded_Reveal(panel);
            return panel;
        }

        static void Loaded_Reveal(FrameworkElement panel)
        {
            panel.Visibility = Visibility.Collapsed;
            panel.Dispatcher.BeginInvoke(() => EmptyReveal.Set(panel, true));
        }

        void Refresh()
        {
            list.Children.Clear();
            var items = trash.List();
            var restorableCount = items.Count(i => i.CanRestore);
            var damagedCount = items.Count(i => i.Damaged);
            var model = RecentlyDeletedStateModel.Evaluate(new RecentlyDeletedInput(
                TotalCount: items.Count,
                RestorableCount: restorableCount,
                DamagedCount: damagedCount,
                RetentionDays: days,
                IsBusy: isBusy));

            statusLine.Text = model.StatusLine;
            statusLine.FontWeight = model.IsCautionStatus ? FontWeights.SemiBold : FontWeights.Normal;
            if (emptyButton is not null)
            {
                emptyButton.IsEnabled = model.CanEmptyAll;
                emptyButton.ToolTip = model.EmptyAllTooltip;
                AutomationProperties.SetHelpText(emptyButton, model.EmptyAllTooltip);
            }

            if (model.ShowEmptyState) { list.Children.Add(EmptyNote()); return; }
            foreach (var item in items) list.Children.Add(Row(item, isBusy));
        }

        FrameworkElement Row(DeletedShortcut item, bool busy)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Ui.Text(item.Name, weight: FontWeights.SemiBold));
            var detail = item.Damaged
                ? $"Its details are damaged ({item.Key}), so it's never removed automatically."
                  + (item.CanRestore ? "" : " Its saved copy can't be read as a shortcut, so it can't be restored.")
                : $"Deleted {item.DeletedAt.LocalDateTime:g}. Removed for good after {item.RemovedAt.LocalDateTime:d}.";
            if (item.AutomationCount > 0)
                detail += $" {(item.AutomationCount == 1 ? "An automation used" : item.AutomationCount + " automations used")} it.";
            text.Children.Add(Ui.Text(detail, secondary: true, size: 12));
            grid.Children.Add(text);

            var itemModel = RecentlyDeletedStateModel.EvaluateItem(item.CanRestore, item.Damaged, busy);
            var buttons = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            var restore = new Wpf.Ui.Controls.Button { Content = "Restore", MinWidth = 80, IsEnabled = itemModel.CanRestore, ToolTip = itemModel.RestoreTooltip };
            AutomationProperties.SetHelpText(restore, itemModel.RestoreTooltip);
            restore.Click += async (_, _) => await RestoreAsync(item);
            var remove = new Wpf.Ui.Controls.Button { Content = Strings.Get("RecentlyDeletedDialog_DeletePermanently"), Margin = new Thickness(8, 0, 0, 0), IsEnabled = itemModel.CanDeletePermanently, ToolTip = itemModel.DeletePermanentlyTooltip };
            AutomationProperties.SetHelpText(remove, itemModel.DeletePermanentlyTooltip);
            remove.Click += async (_, _) => await DeleteAsync(item);
            AutomationPortal.Editor.UI.AccessKeys.Apply(new[] { restore, remove });
            buttons.Children.Add(restore);
            buttons.Children.Add(remove);
            Grid.SetColumn(buttons, 1);
            grid.Children.Add(buttons);
            return grid;
        }

        async Task RestoreAsync(DeletedShortcut item)
        {
            isBusy = true;
            Refresh();
            RestoreResult r;
            try { r = library.Restore(item); }
            catch (Exception ex) when (ex is LibraryException or IOException or UnauthorizedAccessException)
            {
                isBusy = false;
                if (ex is not LibraryException) AppLog.Write("Restore from Recently deleted failed: " + ex);
                await Prompts.MessageAsync(dlg, "Couldn't restore the shortcut", ex is LibraryException ? ex.Message : Strings.Get("Error_SomethingWentWrong"));
                Refresh();
                return;
            }
            isBusy = false;
            Refresh();
            var notes = new List<string>();
            if (r.AsCopy)
                notes.Add($"A shortcut with the same ID is already in your library, so \"{r.Shortcut.Name}\" came back as a copy. Its hotkey, Quick Run name and Send To entry were left off. Automations that used the deleted shortcut stay linked to the one already in your library.");
            else if (library.Automations.Any(a => a.ShortcutId == r.Shortcut.Id))
                notes.Add(Strings.Get("RecentlyDeletedDialog_AutomationsThatUseThis"));
            if (r.ClearedHotkey is not null)
                notes.Add($"Another shortcut now uses the hotkey {r.ClearedHotkey}, so it was left off the restored one.");
            if (r.ClearedAlias is not null)
                notes.Add($"Another shortcut now uses the Quick Run name \"{r.ClearedAlias}\", so it was left off the restored one.");
            if (r.RenamedFrom is not null)
                notes.Add($"A shortcut named \"{r.RenamedFrom}\" already exists, so the restored one is called \"{r.Shortcut.Name}\".");
            if (!r.RemovedFromDeleted)
                notes.Add(Strings.Get("RecentlyDeletedDialog_ItsCopyInRecently"));
            if (notes.Count > 0) await Prompts.MessageAsync(dlg, $"\"{r.Shortcut.Name}\" is back", string.Join("\n\n", notes));
        }

        async Task DeleteAsync(DeletedShortcut item)
        {
            if (!await Prompts.ConfirmAsync(dlg, Strings.Get("RecentlyDeletedDialog_DeletePermanently"),
                    $"Delete \"{item.Name}\" permanently? 1 shortcut will be removed for good. This can't be undone.", Strings.Get("RecentlyDeletedDialog_DeletePermanently"), danger: true)) return;
            isBusy = true;
            Refresh();
            try { trash.DeletePermanently(item); }
            catch (LibraryException ex) { isBusy = false; await Prompts.MessageAsync(dlg, "Couldn't delete it", ex.Message); }
            finally { isBusy = false; }
            Refresh();
        }

        // Bound to a button as an Action, so it must be async void: nothing may escape it or the app goes down.
        async void EmptyAll()
        {
            try
            {
                var items = trash.List();
                var count = items.Count;
                if (count == 0) return;
                var what = count == 1 ? "1 shortcut" : $"{count} shortcuts";
                if (!await Prompts.ConfirmAsync(dlg, Strings.Get("RecentlyDeletedDialog_EmptyRecentlyDeleted"),
                        $"Delete {what} permanently? {(count == 1 ? "It" : "They")} will be removed for good. This can't be undone.", "Empty", danger: true)) return;
                isBusy = true;
                Refresh();
                var removed = trash.Empty(items);
                isBusy = false;
                Refresh();
                if (removed < count)
                    await Prompts.MessageAsync(dlg, Strings.Get("RecentlyDeletedDialog_SomeShortcutsAreStill"), $"{count - removed} couldn't be removed. They may be open in another program, or changed since you confirmed. Try again in a moment.");
            }
            catch (Exception ex)
            {
                isBusy = false;
                try
                {
                    if (ex is not LibraryException) AppLog.Write("Empty Recently deleted failed: " + ex);
                    Refresh();
                    await Prompts.MessageAsync(dlg, "Couldn't empty Recently deleted", ex is LibraryException ? ex.Message : Strings.Get("Error_SomethingWentWrong"));
                }
                catch (Exception) { }
            }
        }

        emptyButton = dlg.AddLeftButton("Empty", EmptyAll);
        Refresh();
        return dlg.ShowTopmostAsync(default, owner);
    }
}
