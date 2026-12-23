using System.IO;
using System.Runtime.InteropServices;
using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>
/// Edge guards for UI handlers that perform file or library operations:
/// catches operational failures at the boundary, leaves controls usable, and reports the real cause.
/// </summary>
internal static class PageActionGuards
{
    internal static bool IsOperationalFailure(Exception ex) =>
        ex is LibraryException or IOException or UnauthorizedAccessException or ActionException or InvalidDataException or ExternalException;

    internal static async Task<bool> RunBackupAsync(
        Func<string?> pickFolder,
        Func<string, string> createBackup,
        Func<string, Task> showSuccess,
        Func<string, Task> showError,
        Action<bool>? setBusy = null)
    {
        setBusy?.Invoke(true);
        try
        {
            if (pickFolder() is not { } backupFolder) return false;
            var zip = await Task.Run(() => createBackup(backupFolder));
            await showSuccess(zip);
            return true;
        }
        catch (Exception ex) when (IsOperationalFailure(ex))
        {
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
        Func<string, Task> reportError)
    {
        IReadOnlyList<string> files;
        try { files = getFiles(); }
        catch (Exception ex) when (IsOperationalFailure(ex))
        {
            await reportError(ex.Message);
            return;
        }
        foreach (var file in files)
        {
            try { await importFileAsync(file); }
            catch (Exception ex) when (IsOperationalFailure(ex))
            {
                await reportError(ex.Message);
            }
        }
    }

    internal static async Task<bool> DeleteAsync(
        Func<Task<bool>> confirmAsync,
        Action delete,
        Func<string, Task> showError)
    {
        if (!await confirmAsync()) return false;
        try
        {
            delete();
            return true;
        }
        catch (Exception ex) when (IsOperationalFailure(ex))
        {
            await showError(ex.Message);
            return false;
        }
    }

    internal static async Task<bool> ClearHistoryAsync(
        Func<Task<bool>> confirmAsync,
        Action clear,
        Action reload,
        Func<string, Task> showError)
    {
        if (!await confirmAsync()) return false;
        try
        {
            clear();
            return true;
        }
        catch (Exception ex) when (IsOperationalFailure(ex))
        {
            await showError(ex.Message);
            return false;
        }
        finally
        {
            try { reload(); }
            catch (Exception ex) when (IsOperationalFailure(ex)) { }
        }
    }

    internal static async Task ReportErrorAsync(Exception ex, Action<Exception> log, Func<string, Task> showError)
    {
        log(ex);
        await showError(ex.Message);
    }
}
