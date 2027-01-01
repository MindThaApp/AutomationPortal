using System.Windows;
using System.Windows.Controls;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Microsoft.Win32;

namespace AutomationPortal.App.Dialogs;

/// <summary>
/// "Import…" and "Restore from a backup…". Both only add: every shortcut that comes in gets a new id and a free name
/// ("Name (2)"), so nothing in the library is replaced, and nothing in the file or the zip is changed.
/// </summary>
public static class ImportRestore
{
    public const string FileFilter = "Automation Portal shortcut (*.autoportal;*.flowmate)|*.autoportal;*.flowmate";

    /// <summary>Asks for a shortcut file and sends it through the usual review (what it does, then Add).</summary>
    public static async Task ImportFileAsync(AppHost host, Window? owner)
    {
        if (PickerHost.Current.PickPath(new PickRequest(PickKind.OpenFile, Strings.Get("ImportRestore_ImportAShortcut"), FileFilter, Owner: owner)) is not { } file) return;
        await host.ImportFromFileAsync(file, fromLink: false);
    }

    /// <summary>Picks a backup zip, lists the shortcuts in it with tick boxes, and adds the ticked ones as new shortcuts.</summary>
    public static async Task RestoreAsync(AppHost host, Window? owner)
    {
        if (PickerHost.Current.PickPath(new PickRequest(PickKind.OpenFile, Strings.Get("ImportRestore_ChooseABackup"), "Automation Portal backup (*.zip)|*.zip", ExistingFolder(LibraryBackup.DefaultFolder), Owner: owner)) is not { } backupFile) return;

        BackupReadResult readResult;
        try { readResult = await Task.Run(() => LibraryBackup.ReadShortcutsDetailed(backupFile)); }   // reading the zip must not freeze the window
        catch (LibraryException ex)
        {
            var errState = ImportRestoreStateModel.Evaluate(new ImportRestoreInput(HasBackup: true, ReadError: ex.Message));
            await Prompts.MessageAsync(owner, Strings.Get("ImportRestore_CouldntOpen"), errState.StatusLine);
            return;
        }
        var found = readResult.Shortcuts;
        var skipped = readResult.Skipped;
        if (found.Count == 0)
        {
            if (skipped.Count > 0)
            {
                var summary = FormatSkippedSummary(skipped);
                await Prompts.MessageAsync(owner, Strings.Get("ImportRestore_CouldntOpen"), summary);
                return;
            }
            var emptyState = ImportRestoreStateModel.Evaluate(new ImportRestoreInput(HasBackup: true, TotalCount: 0));
            await Prompts.MessageAsync(owner, Strings.Get("ImportRestore_NothingToRestore"), emptyState.StatusLine);
            return;
        }

        var body = new StackPanel();
        body.Children.Add(Ui.SelectableText("Ticked shortcuts are added next to the ones you have now. A name you already use gets a number, like \"Name (2)\". Nothing is replaced.", size: 13, brush: "DsTextSecondaryBrush", isTabStop: false));
        if (skipped.Count > 0)
        {
            var skippedText = Ui.SelectableText(FormatSkippedSummary(skipped), size: 12, brush: "DsTextSecondaryBrush", isTabStop: false);
            skippedText.Margin = new Thickness(0, 6, 0, 0);
            body.Children.Add(skippedText);
        }
        var statusText = Ui.SelectableText("", size: 12, brush: "DsTextSecondaryBrush", isTabStop: false);
        statusText.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(statusText);

        var boxes = new List<(CheckBox Box, Shortcut Shortcut)>();
        var list = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var s in found.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var cb = new CheckBox { Content = s.Name, IsChecked = true, Margin = new Thickness(0, 2, 0, 2) };
            boxes.Add((cb, s));
            list.Children.Add(cb);
        }
        body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var dlg = new FlowDialog(Strings.Get("ImportRestore_RestoreFromABackup"), body, Strings.Get("ImportRestore_AddThem"), "Cancel", width: 480);

        ImportRestoreViewState EvaluateSelection()
        {
            var ticked = boxes.Count(b => b.Box.IsChecked == true);
            return ImportRestoreStateModel.Evaluate(new ImportRestoreInput(HasBackup: true, TotalCount: boxes.Count, SelectedCount: ticked));
        }

        void RefreshSelectionState()
        {
            var view = EvaluateSelection();
            statusText.Text = view.StatusLine;
            dlg.SetPrimaryEnabled(view.CanAddSelected);
        }

        foreach (var (box, _) in boxes)
        {
            box.Checked += (_, _) => RefreshSelectionState();
            box.Unchecked += (_, _) => RefreshSelectionState();
        }
        dlg.Validate = () => EvaluateSelection().CanAddSelected;
        RefreshSelectionState();

        if (!await dlg.ShowTopmostAsync(default, owner)) return;

        var added = 0;
        var failed = 0;
        string? lastError = null;
        foreach (var (box, shortcut) in boxes)
        {
            if (box.IsChecked != true) continue;
            try
            {
                var result = host.Library.Import(shortcut);
                await host.FinishImportAsync(result, owner, warningsShown: false);
                added++;
            }
            catch (LibraryException ex)
            {
                failed++;
                lastError = ex.Message;
                await Prompts.MessageAsync(owner, Strings.Get("ImportRestore_CouldntAddOne"), Strings.Format("ImportRestore_NotAdded", shortcut.Name, ex.Message));
            }
        }
        if (added > 0 || failed > 0)
        {
            var doneState = ImportRestoreStateModel.Evaluate(new ImportRestoreInput(
                HasBackup: true,
                TotalCount: boxes.Count,
                RestoredCount: added,
                FailedCount: failed,
                LastError: lastError));
            if (added > 0) host.Notifications.Show(Strings.Get("ImportRestore_BackupRestored"), doneState.StatusLine);
        }
    }

    private static string FormatSkippedSummary(IReadOnlyList<SkippedBackupEntry> skipped)
    {
        var head = skipped.Count == 1
            ? "1 shortcut in this backup couldn't be opened and was skipped:"
            : $"{skipped.Count} shortcuts in this backup couldn't be opened and were skipped:";
        var lines = skipped.Take(5).Select(s => $"- {s.EntryName}: {s.Reason}");
        var more = skipped.Count > 5 ? $"\n… and {skipped.Count - 5} more." : "";
        return head + "\n" + string.Join("\n", lines) + more;
    }

    private static string? ExistingFolder(string folder) => Directory.Exists(folder) ? folder : null;
}
