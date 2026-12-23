using System.Diagnostics;
using System.Text;
using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

internal enum ExitPromptChoice { Save, CloseWithoutSaving, Cancel }

internal enum ExitConfirmOutcome { Proceed, Cancelled, SaveFailed, CommitFailed }

internal sealed record ExitWorkItem(string Id, string Name);

internal sealed record ExitConfirmationPlan(
    bool NeedsPrompt,
    bool HasUnsavedWork,
    string Title,
    string Message,
    string PrimaryText,
    string? SecondaryText,
    string CancelText,
    bool HasRecording = false);

/// <summary>
/// Builds a single confirmation prompt when quitting the app with unsaved editors/snippets or active runs/recordings,
/// and coordinates stopping recordings, saving, or discarding without closing the app on a failed save.
/// </summary>
internal static class ExitConfirmationModel
{
    internal static ExitConfirmationPlan Evaluate(IReadOnlyList<string> unsavedItems, IReadOnlyList<string> runningItems, string? restartNote = null) =>
        Evaluate(
            ToWorkItems(unsavedItems),
            ToWorkItems(runningItems),
            Array.Empty<ExitWorkItem>(),
            Array.Empty<ExitWorkItem>(),
            restartNote);

    internal static ExitConfirmationPlan Evaluate(
        IReadOnlyList<ExitWorkItem> unsavedItems,
        IReadOnlyList<ExitWorkItem> runningItems,
        IReadOnlyList<ExitWorkItem> recordingItems,
        IReadOnlyList<ExitWorkItem> recordingReviewItems,
        string? restartNote = null)
    {
        var unsaved = DedupeById(unsavedItems);
        var running = DedupeById(runningItems);
        var recording = DedupeById(recordingItems);
        var recordingReview = DedupeById(recordingReviewItems);

        if (unsaved.Count == 0 && running.Count == 0 && recording.Count == 0 && recordingReview.Count == 0)
            return new ExitConfirmationPlan(false, false, "", "", "", null, "");

        var hasRecording = recording.Count > 0 || recordingReview.Count > 0;

        if (unsaved.Count > 0)
        {
            var sb = new StringBuilder();
            sb.Append(FormatSection(unsaved, "AppExit_UnsavedSingle", "AppExit_UnsavedMultiple"));
            if (running.Count > 0)
                sb.Append(FormatSection(running, "AppExit_RunningNoteSingle", "AppExit_RunningNoteMultiple"));
            if (recording.Count > 0)
                sb.Append(FormatSection(recording, "AppExit_RecordingNoteSingle", "AppExit_RecordingNoteMultiple"));
            if (recordingReview.Count > 0)
                sb.Append(FormatSection(recordingReview, "AppExit_RecordingReviewNoteSingle", "AppExit_RecordingReviewNoteMultiple"));
            if (!string.IsNullOrWhiteSpace(restartNote))
                sb.Append("\n\n").Append(restartNote);

            return new ExitConfirmationPlan(
                NeedsPrompt: true,
                HasUnsavedWork: true,
                Title: Strings.Get("AppExit_UnsavedTitle"),
                Message: sb.ToString(),
                PrimaryText: Strings.Get("AppExit_Save"),
                SecondaryText: Strings.Get("AppExit_CloseWithoutSaving"),
                CancelText: Strings.Get("AppExit_Cancel"),
                HasRecording: hasRecording);
        }

        if (recording.Count > 0)
        {
            var sb = new StringBuilder();
            sb.Append(FormatSection(recording, "AppExit_RecordingSingle", "AppExit_RecordingMultiple"));
            if (recordingReview.Count > 0)
                sb.Append(FormatSection(recordingReview, "AppExit_RecordingReviewNoteSingle", "AppExit_RecordingReviewNoteMultiple"));
            if (running.Count > 0)
                sb.Append(FormatSection(running, "AppExit_RunningNoteSingle", "AppExit_RunningNoteMultiple"));
            if (!string.IsNullOrWhiteSpace(restartNote))
                sb.Append("\n\n").Append(restartNote);

            return new ExitConfirmationPlan(
                NeedsPrompt: true,
                HasUnsavedWork: false,
                Title: Strings.Get("AppExit_RecordingTitle"),
                Message: sb.ToString(),
                PrimaryText: Strings.Get("AppExit_StopAndQuit"),
                SecondaryText: null,
                CancelText: Strings.Get("AppExit_Cancel"),
                HasRecording: true);
        }

        if (recordingReview.Count > 0)
        {
            var sb = new StringBuilder();
            sb.Append(FormatSection(recordingReview, "AppExit_RecordingReviewSingle", "AppExit_RecordingReviewMultiple"));
            if (running.Count > 0)
                sb.Append(FormatSection(running, "AppExit_RunningNoteSingle", "AppExit_RunningNoteMultiple"));
            if (!string.IsNullOrWhiteSpace(restartNote))
                sb.Append("\n\n").Append(restartNote);

            return new ExitConfirmationPlan(
                NeedsPrompt: true,
                HasUnsavedWork: false,
                Title: Strings.Get("AppExit_RecordingReviewTitle"),
                Message: sb.ToString(),
                PrimaryText: running.Count > 0 ? Strings.Get("AppExit_StopAndQuit") : Strings.Get("AppExit_SaveAndQuit"),
                SecondaryText: null,
                CancelText: Strings.Get("AppExit_Cancel"),
                HasRecording: true);
        }

        var runMsg = FormatSection(running, "AppExit_RunningSingle", "AppExit_RunningMultiple");
        if (!string.IsNullOrWhiteSpace(restartNote))
            runMsg += "\n\n" + restartNote;
        return new ExitConfirmationPlan(
            NeedsPrompt: true,
            HasUnsavedWork: false,
            Title: Strings.Get("AppExit_RunningTitle"),
            Message: runMsg,
            PrimaryText: Strings.Get("AppExit_StopAndQuit"),
            SecondaryText: null,
            CancelText: Strings.Get("AppExit_Cancel"),
            HasRecording: false);
    }

    internal static IReadOnlyList<ExitWorkItem> ToWorkItems(IReadOnlyList<string> names)
    {
        var list = new List<ExitWorkItem>(names.Count);
        var seen = new Dictionary<string, int>(StringComparer.CurrentCulture);
        foreach (var raw in names)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var n = seen.GetValueOrDefault(raw);
            seen[raw] = n + 1;
            list.Add(new ExitWorkItem($"{raw}#{n}", raw));
        }
        return list;
    }

    internal static List<ExitWorkItem> DedupeById(IReadOnlyList<ExitWorkItem> items)
    {
        var result = new List<ExitWorkItem>(items.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(item.Id)) continue;
            if (seen.Add(item.Id)) result.Add(item);
        }
        return result;
    }

    private static string FormatSection(IReadOnlyList<ExitWorkItem> items, string singleKey, string multipleKey)
    {
        var display = GroupDisplayNames(items);
        if (items.Count == 1)
            return Strings.Format(singleKey, display[0]);
        return Strings.Format(multipleKey, BulletList(display));
    }

    internal static IReadOnlyList<string> GroupDisplayNames(IReadOnlyList<ExitWorkItem> items)
    {
        var order = new List<string>();
        var counts = new Dictionary<string, int>(StringComparer.CurrentCulture);
        foreach (var item in items)
        {
            if (counts.TryGetValue(item.Name, out var c)) counts[item.Name] = c + 1;
            else { counts[item.Name] = 1; order.Add(item.Name); }
        }
        return order.Select(n => counts[n] > 1 ? Strings.Format("AppExit_DuplicateItemCount", n, counts[n]) : n).ToList();
    }

    internal static string FormatSaveFailures(IReadOnlyList<(string Name, string Error)> failures)
    {
        if (failures.Count == 1)
            return Strings.Format("AppExit_CouldntSaveSingle", failures[0].Name, failures[0].Error);
        var lines = string.Join("\n", failures.Select(f => $"• {f.Name}: {f.Error}"));
        return Strings.Format("AppExit_CouldntSaveMultiple", lines);
    }

    private static string BulletList(IReadOnlyList<string> items) =>
        string.Join("\n", items.Select(x => "• " + x));
}

internal static class AppExitCoordinator
{
    /// <summary>
    /// Checks unsaved work and active runs (and re-checks after each answer in case something changed while a prompt was open),
    /// prompts if needed, saves on Save, and keeps the app open if the user cancels or any save fails.
    /// </summary>
    internal static async Task<bool> ConfirmExitAsync(
        Func<IReadOnlyList<string>> getUnsavedNames,
        Func<IReadOnlyList<string>> getRunningNames,
        Func<ExitConfirmationPlan, Task<ExitPromptChoice>> promptAsync,
        Func<(bool Success, IReadOnlyList<(string Name, string Error)> Failures)> trySaveAll,
        Action discardAll,
        Func<string, Task> showSaveFailedAsync,
        Func<Task<bool>>? commitConfirmedExitAsync = null,
        string? restartNote = null,
        Action? onCancelled = null)
    {
        var outcome = await ConfirmExitWithOutcomeAsync(
            getUnsavedNames, getRunningNames, promptAsync, trySaveAll, discardAll, showSaveFailedAsync, commitConfirmedExitAsync, restartNote);
        if (outcome == ExitConfirmOutcome.Cancelled) onCancelled?.Invoke();
        return outcome == ExitConfirmOutcome.Proceed;
    }

    internal static Task<ExitConfirmOutcome> ConfirmExitWithOutcomeAsync(
        Func<IReadOnlyList<string>> getUnsavedNames,
        Func<IReadOnlyList<string>> getRunningNames,
        Func<ExitConfirmationPlan, Task<ExitPromptChoice>> promptAsync,
        Func<(bool Success, IReadOnlyList<(string Name, string Error)> Failures)> trySaveAll,
        Action discardAll,
        Func<string, Task> showSaveFailedAsync,
        Func<Task<bool>>? commitConfirmedExitAsync = null,
        string? restartNote = null) =>
        ConfirmExitWithOutcomeAsync(
            getUnsavedItems: () => ExitConfirmationModel.ToWorkItems(getUnsavedNames()),
            getRunningItems: () => ExitConfirmationModel.ToWorkItems(getRunningNames()),
            getRecordingItems: () => Array.Empty<ExitWorkItem>(),
            getRecordingReviewItems: () => Array.Empty<ExitWorkItem>(),
            promptAsync: promptAsync,
            stopRecordingsAndInsert: () => { },
            trySaveAll: _ => trySaveAll(),
            discardAll: discardAll,
            showSaveFailedAsync: showSaveFailedAsync,
            commitConfirmedExitAsync: commitConfirmedExitAsync,
            restartNote: restartNote);

    internal static async Task<bool> ConfirmExitAsync(
        Func<IReadOnlyList<ExitWorkItem>> getUnsavedItems,
        Func<IReadOnlyList<ExitWorkItem>> getRunningItems,
        Func<IReadOnlyList<ExitWorkItem>> getRecordingItems,
        Func<IReadOnlyList<ExitWorkItem>> getRecordingReviewItems,
        Func<ExitConfirmationPlan, Task<ExitPromptChoice>> promptAsync,
        Action stopRecordingsAndInsert,
        Func<IReadOnlySet<string>, (bool Success, IReadOnlyList<(string Name, string Error)> Failures)> trySaveAll,
        Action discardAll,
        Func<string, Task> showSaveFailedAsync,
        Func<Task<bool>>? commitConfirmedExitAsync = null,
        string? restartNote = null,
        Action? onCancelled = null)
    {
        var outcome = await ConfirmExitWithOutcomeAsync(
            getUnsavedItems,
            getRunningItems,
            getRecordingItems,
            getRecordingReviewItems,
            promptAsync,
            stopRecordingsAndInsert,
            trySaveAll,
            discardAll,
            showSaveFailedAsync,
            commitConfirmedExitAsync,
            restartNote);
        if (outcome == ExitConfirmOutcome.Cancelled) onCancelled?.Invoke();
        return outcome == ExitConfirmOutcome.Proceed;
    }

    internal static async Task<ExitConfirmOutcome> ConfirmExitWithOutcomeAsync(
        Func<IReadOnlyList<ExitWorkItem>> getUnsavedItems,
        Func<IReadOnlyList<ExitWorkItem>> getRunningItems,
        Func<IReadOnlyList<ExitWorkItem>> getRecordingItems,
        Func<IReadOnlyList<ExitWorkItem>> getRecordingReviewItems,
        Func<ExitConfirmationPlan, Task<ExitPromptChoice>> promptAsync,
        Action stopRecordingsAndInsert,
        Func<IReadOnlySet<string>, (bool Success, IReadOnlyList<(string Name, string Error)> Failures)> trySaveAll,
        Action discardAll,
        Func<string, Task> showSaveFailedAsync,
        Func<Task<bool>>? commitConfirmedExitAsync = null,
        string? restartNote = null)
    {
        var shouldDiscard = false;
        var acknowledgedUnsaved = new HashSet<string>(StringComparer.Ordinal);
        var acknowledgedRunning = new HashSet<string>(StringComparer.Ordinal);
        var acknowledgedRecording = new HashSet<string>(StringComparer.Ordinal);
        var acknowledgedReview = new HashSet<string>(StringComparer.Ordinal);

        while (true)
        {
            var currentUnsaved = ExitConfirmationModel.DedupeById(getUnsavedItems());
            var currentRunning = ExitConfirmationModel.DedupeById(getRunningItems());
            var currentRecording = ExitConfirmationModel.DedupeById(getRecordingItems());
            var currentReview = ExitConfirmationModel.DedupeById(getRecordingReviewItems());

            var remainingUnsaved = currentUnsaved.Where(u => !acknowledgedUnsaved.Contains(u.Id)).ToList();
            var remainingRunning = acknowledgedRunning.Count > 0
                ? currentRunning.Where(r => !acknowledgedRunning.Contains(r.Id)).ToList()
                : currentRunning;
            var remainingRecording = currentRecording.Where(r => !acknowledgedRecording.Contains(r.Id)).ToList();
            var remainingReview = currentReview.Where(r => !acknowledgedReview.Contains(r.Id)).ToList();

            if (remainingUnsaved.Count == 0 && remainingRunning.Count == 0 && remainingRecording.Count == 0 && remainingReview.Count == 0)
                break;

            var plan = ExitConfirmationModel.Evaluate(remainingUnsaved, remainingRunning, remainingRecording, remainingReview, restartNote);
            var choice = await promptAsync(plan);
            if (choice == ExitPromptChoice.Cancel) return ExitConfirmOutcome.Cancelled;

            foreach (var r in currentRunning) acknowledgedRunning.Add(r.Id);

            if (plan.HasUnsavedWork && choice == ExitPromptChoice.CloseWithoutSaving)
            {
                shouldDiscard = true;
                foreach (var u in remainingUnsaved) acknowledgedUnsaved.Add(u.Id);
                foreach (var r in remainingRecording) acknowledgedRecording.Add(r.Id);
                foreach (var rr in remainingReview) acknowledgedReview.Add(rr.Id);
                continue;
            }

            if (choice == ExitPromptChoice.Save || plan.HasRecording)
            {
                // Recordings must stop and insert BEFORE saving and BEFORE any library copy.
                if (plan.HasRecording) stopRecordingsAndInsert();
                var (saved, failures) = trySaveAll(acknowledgedUnsaved);
                if (!saved)
                {
                    await showSaveFailedAsync(ExitConfirmationModel.FormatSaveFailures(failures));
                    return ExitConfirmOutcome.SaveFailed;
                }
                // Do NOT acknowledge saved items: if they are edited again before exit finishes, ask again.
            }
        }

        if (commitConfirmedExitAsync is not null && !await commitConfirmedExitAsync())
            return ExitConfirmOutcome.CommitFailed;

        if (shouldDiscard) discardAll();
        return ExitConfirmOutcome.Proceed;
    }
}

internal static class RestartCommitHelper
{
    internal static async Task<(bool Ok, bool RestartStarted)> CommitAndStartAsync(
        ISettingsStore settings,
        Action? commit,
        string commitErrorTitle,
        ProcessStartInfo? restartInfo,
        Func<ProcessStartInfo, Process?> startProcess,
        Action<Exception> log,
        Func<string, string, Task> showError,
        Func<string?>? getLeftoverCopyFolder = null,
        Action<string>? onLeftoverCopy = null,
        Action? onCommittedAndRestarted = null)
    {
        var prevFolder = settings.Current.LibraryFolder;
        var prevUnknown = settings.Current.LibraryUnknown;
        var prevPaused = settings.Current.AutomationsPaused;
        var committed = false;

        bool SettingsChanged() =>
            !string.Equals(settings.Current.LibraryFolder, prevFolder, StringComparison.OrdinalIgnoreCase)
            || settings.Current.LibraryUnknown != prevUnknown
            || settings.Current.AutomationsPaused != prevPaused;

        bool TryRollback()
        {
            try
            {
                settings.Update(s =>
                {
                    s.LibraryFolder = prevFolder;
                    s.LibraryUnknown = prevUnknown;
                    s.AutomationsPaused = prevPaused;
                });
                return true;
            }
            catch (Exception rbEx)
            {
                log(rbEx);
                return false;
            }
        }

        void AppendLeftoverNote(string? leftover, StringBuilder msg, bool record)
        {
            if (string.IsNullOrWhiteSpace(leftover)) return;
            if (record)
            {
                try { onLeftoverCopy?.Invoke(leftover); } catch (Exception ex) { log(ex); }
            }
            msg.Append("\n\n").Append(Strings.Format("SettingsPage_LeftoverCopyNote", leftover));
        }

        if (commit is not null)
        {
            try
            {
                commit();
                committed = true;
            }
            catch (Exception ex)
            {
                log(ex);
                var leftover = getLeftoverCopyFolder?.Invoke();
                if (SettingsChanged())
                {
                    if (TryRollback())
                    {
                        var msg = new StringBuilder(ex.Message);
                        AppendLeftoverNote(leftover, msg, record: true);
                        await showError(commitErrorTitle, msg.ToString());
                    }
                    else
                    {
                        var msg = new StringBuilder(Strings.Format("AppExit_CommitRollbackFailedBody", ex.Message, settings.Current.LibraryFolder));
                        AppendLeftoverNote(leftover, msg, record: true);
                        await showError(commitErrorTitle, msg.ToString());
                    }
                    return (false, false);
                }

                var errMsg = new StringBuilder(ex.Message);
                AppendLeftoverNote(leftover, errMsg, record: true);
                await showError(commitErrorTitle, errMsg.ToString());
                return (false, false);
            }
        }

        if (restartInfo is not null)
        {
            try
            {
                startProcess(restartInfo);
                try { onCommittedAndRestarted?.Invoke(); } catch (Exception ex) { log(ex); }
                return (true, true);
            }
            catch (Exception ex)
            {
                log(ex);
                var leftover = getLeftoverCopyFolder?.Invoke();
                if (committed || SettingsChanged())
                {
                    if (TryRollback())
                    {
                        var msg = new StringBuilder(Strings.Format("AppExit_CouldntRestartBody", ex.Message));
                        AppendLeftoverNote(leftover, msg, record: true);
                        await showError(Strings.Get("AppExit_CouldntRestartTitle"), msg.ToString());
                    }
                    else
                    {
                        var msg = new StringBuilder(Strings.Format("AppExit_CouldntRestartRollbackFailedBody", ex.Message, settings.Current.LibraryFolder));
                        AppendLeftoverNote(leftover, msg, record: true);
                        await showError(Strings.Get("AppExit_CouldntRestartTitle"), msg.ToString());
                    }
                    return (false, false);
                }
                await showError(Strings.Get("AppExit_CouldntRestartTitle"), Strings.Format("AppExit_CouldntRestartBody", ex.Message));
                return (false, false);
            }
        }

        try { onCommittedAndRestarted?.Invoke(); } catch (Exception ex) { log(ex); }
        return (true, false);
    }
}
