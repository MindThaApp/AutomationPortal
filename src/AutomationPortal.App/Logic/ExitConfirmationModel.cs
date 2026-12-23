using System.Text;

namespace AutomationPortal.App.Logic;

internal enum ExitPromptChoice { Save, CloseWithoutSaving, Cancel }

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
    internal static ExitConfirmationPlan Evaluate(IReadOnlyList<string> unsavedItems, IReadOnlyList<string> runningItems)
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
    /// Checks unsaved work and active runs once, prompts if needed, saves on Save, and keeps the app open
    /// if the user cancels or any save fails. Returns true only when exit should proceed.
    /// </summary>
    internal static async Task<bool> ConfirmExitAsync(
        Func<IReadOnlyList<string>> getUnsavedNames,
        Func<IReadOnlyList<string>> getRunningNames,
        Func<ExitConfirmationPlan, Task<ExitPromptChoice>> promptAsync,
        Func<(bool Success, IReadOnlyList<(string Name, string Error)> Failures)> trySaveAll,
        Action discardAll,
        Func<string, Task> showSaveFailedAsync,
        Func<Task<bool>>? commitConfirmedExitAsync = null)
    {
        var plan = ExitConfirmationModel.Evaluate(getUnsavedNames(), getRunningNames());
        var shouldDiscard = false;
        if (plan.NeedsPrompt)
        {
            var choice = await promptAsync(plan);
            if (choice == ExitPromptChoice.Cancel) return false;

            if (plan.HasUnsavedWork)
            {
                if (choice == ExitPromptChoice.CloseWithoutSaving) shouldDiscard = true;
                else
                {
                    var (saved, failures) = trySaveAll();
                    if (!saved)
                    {
                        await showSaveFailedAsync(ExitConfirmationModel.FormatSaveFailures(failures));
                        return false;
                    }
                }
            }
        }

        if (commitConfirmedExitAsync is not null && !await commitConfirmedExitAsync()) return false;

        if (shouldDiscard) discardAll();
        return true;
    }
}
