using System.Diagnostics;
using System.Text;
using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

internal enum ExitPromptChoice { Save, CloseWithoutSaving, Cancel }

internal enum ExitConfirmOutcome { Proceed, Cancelled, SaveFailed, CommitFailed }

internal sealed record ExitConfirmationPlan(
    bool NeedsPrompt,
    bool HasUnsavedWork,
    string Title,
    string Message,
    string PrimaryText,
    string? SecondaryText,
    string CancelText);

/// <summary>
/// Builds a single confirmation prompt when quitting the app with unsaved editors/snippets or active runs,
/// and coordinates saving or discarding without closing the app on a failed save.
/// </summary>
internal static class ExitConfirmationModel
{
    internal static ExitConfirmationPlan Evaluate(IReadOnlyList<string> unsavedItems, IReadOnlyList<string> runningItems, string? restartNote = null)
    {
        var unsaved = unsavedItems.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.CurrentCulture).ToList();
        var running = runningItems.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.CurrentCulture).ToList();
        if (unsaved.Count == 0 && running.Count == 0)
            return new ExitConfirmationPlan(false, false, "", "", "", null, "");

        if (unsaved.Count > 0)
        {
            var sb = new StringBuilder();
            sb.Append(unsaved.Count == 1
                ? Strings.Format("AppExit_UnsavedSingle", unsaved[0])
                : Strings.Format("AppExit_UnsavedMultiple", BulletList(unsaved)));
            if (running.Count == 1)
                sb.Append(Strings.Format("AppExit_RunningNoteSingle", running[0]));
            else if (running.Count > 1)
                sb.Append(Strings.Format("AppExit_RunningNoteMultiple", BulletList(running)));
            if (!string.IsNullOrWhiteSpace(restartNote))
                sb.Append("\n\n").Append(restartNote);

            return new ExitConfirmationPlan(
                NeedsPrompt: true,
                HasUnsavedWork: true,
                Title: Strings.Get("AppExit_UnsavedTitle"),
                Message: sb.ToString(),
                PrimaryText: Strings.Get("AppExit_Save"),
                SecondaryText: Strings.Get("AppExit_CloseWithoutSaving"),
                CancelText: Strings.Get("AppExit_Cancel"));
        }

        var runMsg = running.Count == 1
            ? Strings.Format("AppExit_RunningSingle", running[0])
            : Strings.Format("AppExit_RunningMultiple", BulletList(running));
        if (!string.IsNullOrWhiteSpace(restartNote))
            runMsg += "\n\n" + restartNote;
        return new ExitConfirmationPlan(
            NeedsPrompt: true,
            HasUnsavedWork: false,
            Title: Strings.Get("AppExit_RunningTitle"),
            Message: runMsg,
            PrimaryText: Strings.Get("AppExit_StopAndQuit"),
            SecondaryText: null,
            CancelText: Strings.Get("AppExit_Cancel"));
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

    internal static async Task<ExitConfirmOutcome> ConfirmExitWithOutcomeAsync(
        Func<IReadOnlyList<string>> getUnsavedNames,
        Func<IReadOnlyList<string>> getRunningNames,
        Func<ExitConfirmationPlan, Task<ExitPromptChoice>> promptAsync,
        Func<(bool Success, IReadOnlyList<(string Name, string Error)> Failures)> trySaveAll,
        Action discardAll,
        Func<string, Task> showSaveFailedAsync,
        Func<Task<bool>>? commitConfirmedExitAsync = null,
        string? restartNote = null)
    {
        var shouldDiscard = false;
        var acknowledgedUnsaved = new HashSet<string>(StringComparer.CurrentCulture);
        var acknowledgedRunning = new HashSet<string>(StringComparer.CurrentCulture);

        while (true)
        {
            var currentUnsaved = getUnsavedNames().Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.CurrentCulture).ToList();
            var currentRunning = getRunningNames().Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.CurrentCulture).ToList();

            var remainingUnsaved = currentUnsaved.Where(n => !acknowledgedUnsaved.Contains(n)).ToList();
            var remainingRunning = acknowledgedRunning.Count > 0
                ? currentRunning.Where(n => !acknowledgedRunning.Contains(n)).ToList()
                : currentRunning;

            if (remainingUnsaved.Count == 0 && remainingRunning.Count == 0)
                break;

            var plan = ExitConfirmationModel.Evaluate(remainingUnsaved, remainingRunning, restartNote);
            var choice = await promptAsync(plan);
            if (choice == ExitPromptChoice.Cancel) return ExitConfirmOutcome.Cancelled;

            foreach (var r in currentRunning) acknowledgedRunning.Add(r);

            if (plan.HasUnsavedWork)
            {
                if (choice == ExitPromptChoice.CloseWithoutSaving)
                {
                    shouldDiscard = true;
                    foreach (var u in remainingUnsaved) acknowledgedUnsaved.Add(u);
                }
                else
                {
                    var (saved, failures) = trySaveAll();
                    if (!saved)
                    {
                        await showSaveFailedAsync(ExitConfirmationModel.FormatSaveFailures(failures));
                        return ExitConfirmOutcome.SaveFailed;
                    }
                    foreach (var u in remainingUnsaved) acknowledgedUnsaved.Add(u);
                }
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
        Func<string, string, Task> showError)
    {
        var prevFolder = settings.Current.LibraryFolder;
        var prevUnknown = settings.Current.LibraryUnknown;
        var prevPaused = settings.Current.AutomationsPaused;
        var committed = false;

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
                await showError(commitErrorTitle, ex.Message);
                return (false, false);
            }
        }

        if (restartInfo is not null)
        {
            try
            {
                startProcess(restartInfo);
                return (true, true);
            }
            catch (Exception ex)
            {
                log(ex);
                if (committed)
                {
                    try
                    {
                        settings.Update(s =>
                        {
                            s.LibraryFolder = prevFolder;
                            s.LibraryUnknown = prevUnknown;
                            s.AutomationsPaused = prevPaused;
                        });
                    }
                    catch (Exception rbEx) { log(rbEx); }
                }
                await showError(Strings.Get("AppExit_CouldntRestartTitle"), Strings.Format("AppExit_CouldntRestartBody", ex.Message));
                return (false, false);
            }
        }

        return (true, false);
    }
}
