namespace AutomationPortal.Editor.Logic;

internal enum EditorUnsavedAction { Save, CloseWithoutSaving, Cancel }

/// <summary>
/// Decides whether closing a single editor window should prompt, save, discard, stop an active run, or stay open.
/// </summary>
internal static class EditorCloseCoordinator
{
    internal static bool ShouldCancelClose(
        bool forceClosing,
        bool isShuttingDown,
        Action commitName,
        Func<bool> hasUnkeptDraft,
        Func<bool> hasUnsavedChanges,
        bool isRunning,
        bool isRecording,
        Func<bool> saveNow,
        Action discardUnsaved,
        Action stopRun,
        Func<EditorUnsavedAction> askDraft,
        Func<EditorUnsavedAction> askSaveFailed,
        Action tellSaveFailed,
        Func<bool> askStopRunning)
    {
        commitName();
        var unkeptDraft = hasUnkeptDraft();
        var unsavedChanges = hasUnsavedChanges();
        if (forceClosing || isShuttingDown)
        {
            if (unkeptDraft) discardUnsaved();
            stopRun();
            if (unsavedChanges && !unkeptDraft) saveNow();
            return false;
        }

        var shouldDiscard = false;
        if (unkeptDraft)
        {
            switch (askDraft())
            {
                case EditorUnsavedAction.Cancel:
                    return true;
                case EditorUnsavedAction.CloseWithoutSaving:
                    shouldDiscard = true;
                    break;
                case EditorUnsavedAction.Save:
                    if (!saveNow())
                    {
                        tellSaveFailed();
                        return true;
                    }
                    break;
            }
        }
        else if (unsavedChanges && !saveNow())
        {
            if (askSaveFailed() != EditorUnsavedAction.CloseWithoutSaving) return true;
            shouldDiscard = true;
        }

        if ((isRunning || isRecording) && !askStopRunning()) return true;

        if (shouldDiscard) discardUnsaved();
        stopRun();
        return false;
    }
}
