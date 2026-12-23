using System.IO;
using System.Runtime.InteropServices;
using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>
/// Edge guards for UI handlers that perform file or library operations:
/// catches all exceptions at the boundary, logs them, leaves controls usable, and reports the real cause.
/// </summary>
internal static class PageActionGuards
{
    internal static async Task<bool> RunBackupAsync(
        Func<string?> pickFolder,
        Func<string, string> createBackup,
        Func<string, Task> showSuccess,
        Func<string, Task> showError,
        Action<bool>? setBusy = null,
        Action<Exception>? log = null)
    {
        setBusy?.Invoke(true);
        try
        {
            if (pickFolder() is not { } backupFolder) return false;
            var zip = await Task.Run(() => createBackup(backupFolder));
            await showSuccess(zip);
            return true;
        }
        catch (Exception ex)
        {
            (log ?? DefaultLog)(ex);
            await showError(ex.Message);
            return false;
        }
        finally
        {
            setBusy?.Invoke(false);
        }
    }

    internal static async Task ImportDroppedFilesAsync(
        Func<IReadOnlyList<string>> getFiles,
        Func<string, Task> importFileAsync,
        Func<string, Task> reportError,
        Action<Exception>? log = null)
    {
        IReadOnlyList<string> files;
        try { files = getFiles(); }
        catch (Exception ex)
        {
            (log ?? DefaultLog)(ex);
            await reportError(ex.Message);
            return;
        }
        foreach (var file in files)
        {
            try { await importFileAsync(file); }
            catch (Exception ex)
            {
                (log ?? DefaultLog)(ex);
                await reportError(ex.Message);
            }
        }
    }

    internal static async Task<bool> DeleteAsync(
        Func<Task<bool>> confirmAsync,
        Action delete,
        Func<string, Task> showError,
        Action<Exception>? log = null)
    {
        if (!await confirmAsync()) return false;
        try
        {
            delete();
            return true;
        }
        catch (Exception ex)
        {
            (log ?? DefaultLog)(ex);
            await showError(ex.Message);
            return false;
        }
    }

    internal static async Task<bool> ClearHistoryAsync(
        Func<Task<bool>> confirmAsync,
        Action clear,
        Action reload,
        Func<string, Task> showError,
        Action<Exception>? log = null)
    {
        if (!await confirmAsync()) return false;
        var cleared = false;
        string? clearError = null;
        try
        {
            clear();
            cleared = true;
        }
        catch (Exception ex)
        {
            (log ?? DefaultLog)(ex);
            clearError = ex.Message;
        }

        string? reloadError = null;
        try { reload(); }
        catch (Exception ex)
        {
            (log ?? DefaultLog)(ex);
            reloadError = ex.Message;
        }

        if (clearError is not null && reloadError is not null)
            await showError(clearError + "\n\n" + reloadError);
        else if (clearError is not null)
            await showError(clearError);
        else if (reloadError is not null)
            await showError(reloadError);

        return cleared;
    }

    internal static async Task ReportErrorAsync(Exception ex, Action<Exception> log, Func<string, Task> showError)
    {
        log(ex);
        await showError(ex.Message);
    }

    private static void DefaultLog(Exception ex) => AppLog.Write("Action failed: " + ex);
}
