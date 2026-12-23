using AutomationPortal.Core;

namespace AutomationPortal.Editor.Logic;

internal enum EditorUnsavedAction { Save, CloseWithoutSaving, Cancel }

/// <summary>
/// Decides whether closing a single editor window should prompt, save, discard, stop an active run or recording, or stay open.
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
        Func<bool> askStopRunning) =>
        ShouldCancelClose(
            forceClosing,
            isShuttingDown,
            commitName,
            hasUnkeptDraft,
            hasUnsavedChanges,
            () => isRunning,
            () => isRecording,
            saveNow,
            discardUnsaved,
            stopRun,
            stopRecording: null,
            insertRecorded: null,
            askDraft,
            askSaveFailed,
            tellSaveFailed,
            askStopRunning,
            onShutdownSaveFailed: null);

    internal static bool ShouldCancelClose(
        bool forceClosing,
        bool isShuttingDown,
        Action commitName,
        Func<bool> hasUnkeptDraft,
        Func<bool> hasUnsavedChanges,
        Func<bool> isRunning,
        Func<bool> isRecording,
        Func<bool> saveNow,
        Action discardUnsaved,
        Action stopRun,
        Func<IReadOnlyList<ActionInstance>>? stopRecording,
        Action<IReadOnlyList<ActionInstance>>? insertRecorded,
        Func<EditorUnsavedAction> askDraft,
        Func<EditorUnsavedAction> askSaveFailed,
        Action tellSaveFailed,
        Func<bool> askStopRunning,
        Action? onShutdownSaveFailed = null)
    {
        commitName();
        var unkeptDraft = hasUnkeptDraft();
        var unsavedChanges = hasUnsavedChanges();
        if (isShuttingDown)
        {
            stopRun();
            var recorded = isRecording() && stopRecording is not null ? stopRecording() : Array.Empty<ActionInstance>();
            if (recorded.Count > 0) insertRecorded?.Invoke(recorded);
            if ((unkeptDraft || unsavedChanges || recorded.Count > 0) && !saveNow()) onShutdownSaveFailed?.Invoke();
            return false;
        }
        if (forceClosing)
        {
            stopRun();
            if (isRecording()) _ = stopRecording?.Invoke();
            if (unkeptDraft) discardUnsaved();
            if (unsavedChanges && !unkeptDraft && !saveNow()) onShutdownSaveFailed?.Invoke();
            return false;
        }

        var shouldDiscard = false;
        var acknowledgedUnsaved = false;
        var acknowledgedStop = false;
        while (true)
        {
            unkeptDraft = hasUnkeptDraft();
            unsavedChanges = hasUnsavedChanges();
            if (!acknowledgedUnsaved)
            {
                if (unkeptDraft)
                {
                    switch (askDraft())
                    {
                        case EditorUnsavedAction.Cancel:
                            return true;
                        case EditorUnsavedAction.CloseWithoutSaving:
                            shouldDiscard = true;
                            acknowledgedUnsaved = true;
                            break;
                        case EditorUnsavedAction.Save:
                            if (!saveNow())
                            {
                                tellSaveFailed();
                                return true;
                            }
                            acknowledgedUnsaved = true;
                            break;
                    }
                }
                else if (unsavedChanges && !saveNow())
                {
                    if (askSaveFailed() != EditorUnsavedAction.CloseWithoutSaving) return true;
                    shouldDiscard = true;
                    acknowledgedUnsaved = true;
                }
            }

            var runningNow = isRunning();
            var recordingNow = isRecording();
            if ((runningNow || recordingNow) && !acknowledgedStop)
            {
                var hadUnsavedBeforeStopPrompt = acknowledgedUnsaved || hasUnkeptDraft() || hasUnsavedChanges();
                if (!askStopRunning()) return true;
                acknowledgedStop = true;
                stopRun();
                if (recordingNow && stopRecording is not null)
                {
                    var recorded = stopRecording();
                    if (!shouldDiscard && recorded.Count > 0)
                    {
                        insertRecorded?.Invoke(recorded);
                        if (!saveNow())
                        {
                            if (askSaveFailed() != EditorUnsavedAction.CloseWithoutSaving) return true;
                            shouldDiscard = true;
                        }
                        acknowledgedUnsaved = true;
                    }
                }
                if (!hadUnsavedBeforeStopPrompt && (hasUnkeptDraft() || hasUnsavedChanges()))
                    acknowledgedUnsaved = false;
            }

            if ((!acknowledgedUnsaved && (hasUnkeptDraft() || hasUnsavedChanges()))
                || (!acknowledgedStop && (isRunning() || isRecording())))
                continue;

            break;
        }

        if (shouldDiscard) discardUnsaved();
        stopRun();
        return false;
    }
}
