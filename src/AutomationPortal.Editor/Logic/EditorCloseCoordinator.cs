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
        bool hasUnkeptDraft,
        bool hasUnsavedChanges,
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
        if (forceClosing || isShuttingDown)
        {
            if (hasUnkeptDraft) discardUnsaved();
            stopRun();
            if (hasUnsavedChanges && !hasUnkeptDraft) saveNow();
            return false;
        }

        if (hasUnkeptDraft)
        {
            switch (askDraft())
            {
                case EditorUnsavedAction.Cancel:
                    return true;
                case EditorUnsavedAction.CloseWithoutSaving:
                    discardUnsaved();
                    if ((isRunning || isRecording) && !askStopRunning()) return true;
                    stopRun();
                    return false;
                case EditorUnsavedAction.Save:
                    if (!saveNow())
                    {
                        tellSaveFailed();
                        return true;
                    }
                    if ((isRunning || isRecording) && !askStopRunning()) return true;
                    stopRun();
                    return false;
            }
        }

        if (hasUnsavedChanges && !saveNow())
        {
            if (askSaveFailed() != EditorUnsavedAction.CloseWithoutSaving) return true;
            discardUnsaved();
        }

        if ((isRunning || isRecording) && !askStopRunning()) return true;

        stopRun();
        return false;
    }
}
