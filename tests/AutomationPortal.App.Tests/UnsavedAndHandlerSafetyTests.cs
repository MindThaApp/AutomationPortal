using System.IO;
using System.Runtime.InteropServices;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class UnsavedAndHandlerSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ap-unsaved-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public async Task Backup_handler_catches_real_locked_library_file_and_keeps_controls_usable()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        using var lib = new JsonShortcutLibrary(paths, ActionRegistry.CreateWithBuiltIns(), watch: false);
        var s = new Shortcut { Name = "Daily" };
        lib.Save(s);
        var backupDir = Path.Combine(_root, "backups");
        var shortcutFile = paths.ShortcutFile(s.Id);

        string? errorShown = null;
        var successShown = false;
        var busyHistory = new List<bool>();

        using (new FileStream(shortcutFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var ok = await PageActionGuards.RunBackupAsync(
                pickFolder: () => backupDir,
                createBackup: folder => LibraryBackup.Create(paths, folder, DateTime.Now),
                showSuccess: _ => { successShown = true; return Task.CompletedTask; },
                showError: msg => { errorShown = msg; return Task.CompletedTask; },
                setBusy: b => busyHistory.Add(b));

            Assert.False(ok);
            Assert.False(successShown);
            Assert.NotNull(errorShown);
            Assert.Contains(Path.GetFileName(shortcutFile), errorShown, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(new[] { true, false }, busyHistory);
        }

        // Also catches ActionException / IOException / UnauthorizedAccessException from TestRootGuard or IO
        errorShown = null;
        var failedGuard = await PageActionGuards.RunBackupAsync(
            pickFolder: () => backupDir,
            createBackup: _ => throw new ActionException("Blocked by test root"),
            showSuccess: _ => { successShown = true; return Task.CompletedTask; },
            showError: msg => { errorShown = msg; return Task.CompletedTask; },
            setBusy: b => busyHistory.Add(b));

        Assert.False(failedGuard);
        Assert.False(successShown);
        Assert.Equal("Blocked by test root", errorShown);
        Assert.False(busyHistory[^1]);
    }

    [Fact]
    public async Task Backup_handler_does_not_swallow_programming_errors()
    {
        await Assert.ThrowsAsync<NullReferenceException>(() => PageActionGuards.RunBackupAsync(
            pickFolder: () => _root,
            createBackup: _ => throw new NullReferenceException("bug"),
            showSuccess: _ => Task.CompletedTask,
            showError: _ => Task.CompletedTask));
    }

    [Fact]
    public async Task ListDrop_import_catches_real_locked_shortcut_file_and_reports_error()
    {
        var locked = Path.Combine(_root, "sample.autoportal");
        Directory.CreateDirectory(_root);
        File.WriteAllText(locked, "{}");
        var errors = new List<string>();

        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await PageActionGuards.ImportDroppedFilesAsync(
                getFiles: () => new[] { locked },
                importFileAsync: path => { File.ReadAllText(path); return Task.CompletedTask; },
                reportError: msg => { errors.Add(msg); return Task.CompletedTask; });
        }

        Assert.Single(errors);
        Assert.False(string.IsNullOrWhiteSpace(errors[0]));

        // Throwing COMException from broken drag data is also caught
        errors.Clear();
        await PageActionGuards.ImportDroppedFilesAsync(
            getFiles: () => throw new ExternalException("Clipboard/drag busy"),
            importFileAsync: _ => Task.CompletedTask,
            reportError: msg => { errors.Add(msg); return Task.CompletedTask; });
        Assert.Single(errors);
        Assert.Contains("Clipboard/drag busy", errors[0]);
    }

    [Fact]
    public async Task DeleteAutomation_catches_real_locked_automations_file_and_keeps_automation()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        using var lib = new JsonShortcutLibrary(paths, ActionRegistry.CreateWithBuiltIns(), watch: false);
        var s = new Shortcut { Name = "Auto Target" };
        lib.Save(s);
        var auto = new Automation { ShortcutId = s.Id, Trigger = new TriggerInstance { TriggerId = "time.daily" }, Enabled = true };
        lib.SaveAutomation(auto);

        string? error = null;
        using (new FileStream(paths.AutomationsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var deleted = await PageActionGuards.DeleteAsync(
                confirmAsync: () => Task.FromResult(true),
                delete: () => lib.DeleteAutomation(auto.Id),
                showError: msg => { error = msg; return Task.CompletedTask; });

            Assert.False(deleted);
            Assert.NotNull(error);
            Assert.Single(lib.Automations);
        }

        // Once unlocked, deleting succeeds cleanly
        var ok = await PageActionGuards.DeleteAsync(
            confirmAsync: () => Task.FromResult(true),
            delete: () => lib.DeleteAutomation(auto.Id),
            showError: _ => Task.CompletedTask);
        Assert.True(ok);
        Assert.Empty(lib.Automations);
    }

    [Fact]
    public async Task ClearHistory_catches_real_locked_history_file_reloads_and_reports_cause()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        var history = new JsonlRunHistory(paths);
        history.Add(new RunRecord { ShortcutId = Guid.NewGuid(), ShortcutName = "Tidy", Status = RunStatus.Succeeded, Started = DateTimeOffset.Now });

        var historyFile = Directory.EnumerateFiles(paths.HistoryFolder, "runs-*.jsonl").Single();
        var reloads = 0;
        string? error = null;

        using (new FileStream(historyFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var cleared = await PageActionGuards.ClearHistoryAsync(
                confirmAsync: () => Task.FromResult(true),
                clear: () => history.Clear(),
                reload: () => reloads++,
                showError: msg => { error = msg; return Task.CompletedTask; });

            Assert.False(cleared);
            Assert.Equal(1, reloads);
            Assert.NotNull(error);
        }

        Assert.Single(history.Query());

        var ok = await PageActionGuards.ClearHistoryAsync(
            confirmAsync: () => Task.FromResult(true),
            clear: () => history.Clear(),
            reload: () => reloads++,
            showError: _ => Task.CompletedTask);
        Assert.True(ok);
        Assert.Equal(2, reloads);
        Assert.Empty(history.Query());
    }

    [Fact]
    public async Task DeleteSnippet_catches_real_locked_snippets_file_and_keeps_snippet()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        using var lib = new JsonShortcutLibrary(paths, ActionRegistry.CreateWithBuiltIns(), watch: false);
        var snippet = new Snippet { Abbreviation = ";hi", Text = "Hello", Enabled = true };
        lib.SaveSnippet(snippet);

        string? error = null;
        var snippetsFile = Path.Combine(paths.LibraryFolder, "snippets.json");
        using (new FileStream(snippetsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var deleted = await PageActionGuards.DeleteAsync(
                confirmAsync: () => Task.FromResult(true),
                delete: () => lib.DeleteSnippet(snippet.Id),
                showError: msg => { error = msg; return Task.CompletedTask; });

            Assert.False(deleted);
            Assert.NotNull(error);
            Assert.Single(lib.Snippets);
        }

        var ok = await PageActionGuards.DeleteAsync(
            confirmAsync: () => Task.FromResult(true),
            delete: () => lib.DeleteSnippet(snippet.Id),
            showError: _ => Task.CompletedTask);
        Assert.True(ok);
        Assert.Empty(lib.Snippets);
    }

    [Fact]
    public void Locked_settings_file_throws_IOException_on_Update_which_operational_guard_catches()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        var store = new JsonSettingsStore(paths);
        store.Update(s => s.KeepRunningInTray = true);

        using (new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var ex = Assert.ThrowsAny<IOException>(() => store.Update(s => s.LibraryFolder = Path.Combine(_root, "Other")));
            Assert.True(PageActionGuards.IsOperationalFailure(ex));
        }
    }

    [Fact]
    public void ExitConfirmationModel_asks_once_names_items_and_skips_when_clean()
    {
        var clean = ExitConfirmationModel.Evaluate(Array.Empty<string>(), Array.Empty<string>());
        Assert.False(clean.NeedsPrompt);

        var single = ExitConfirmationModel.Evaluate(new[] { "Morning Brief" }, Array.Empty<string>());
        Assert.True(single.NeedsPrompt);
        Assert.True(single.HasUnsavedWork);
        Assert.Contains("Morning Brief", single.Message);
        Assert.Equal("Save", single.PrimaryText);
        Assert.Equal("Close without saving", single.SecondaryText);
        Assert.Equal("Cancel", single.CancelText);

        var multi = ExitConfirmationModel.Evaluate(new[] { "Morning Brief", "Tidy Downloads" }, new[] { "Nightly Backup" });
        Assert.True(multi.NeedsPrompt);
        Assert.Contains("Morning Brief", multi.Message);
        Assert.Contains("Tidy Downloads", multi.Message);
        Assert.Contains("Nightly Backup", multi.Message);

        var runningOnly = ExitConfirmationModel.Evaluate(Array.Empty<string>(), new[] { "Nightly Backup" });
        Assert.True(runningOnly.NeedsPrompt);
        Assert.False(runningOnly.HasUnsavedWork);
        Assert.Contains("Nightly Backup", runningOnly.Message);
        Assert.Equal("Stop and quit", runningOnly.PrimaryText);
    }

    [Fact]
    public async Task AppExitCoordinator_prompts_once_for_unsaved_work_keeps_app_open_on_failed_save_and_allows_discard_or_clean_exit()
    {
        // 1. Clean state: asks nothing
        var prompted = 0;
        var cleanProceed = await AppExitCoordinator.ConfirmExitAsync(
            () => Array.Empty<string>(),
            () => Array.Empty<string>(),
            _ => { prompted++; return Task.FromResult(ExitPromptChoice.Cancel); },
            () => (true, Array.Empty<(string, string)>()),
            () => { },
            _ => Task.CompletedTask);
        Assert.True(cleanProceed);
        Assert.Equal(0, prompted);

        // 2. Unsaved editor + Cancel: keeps app open
        var cancelProceed = await AppExitCoordinator.ConfirmExitAsync(
            () => new[] { "Open Editor" },
            () => Array.Empty<string>(),
            plan => { prompted++; Assert.Contains("Open Editor", plan.Message); return Task.FromResult(ExitPromptChoice.Cancel); },
            () => throw new InvalidOperationException("should not save on Cancel"),
            () => throw new InvalidOperationException("should not discard on Cancel"),
            _ => Task.CompletedTask);
        Assert.False(cancelProceed);
        Assert.Equal(1, prompted);

        // 3. Unsaved editor + Save with real locked file: Save fails, keeps app open and says why
        var paths = AutomationPortalPaths.ForRoot(_root);
        using var lib = new JsonShortcutLibrary(paths, ActionRegistry.CreateWithBuiltIns(), watch: false);
        var s = new Shortcut { Name = "Open Editor" };
        lib.Save(s);
        var edited = lib.GetById(s.Id)!.Clone();
        edited.Description = "unsaved edit";
        string? shownFailure = null;
        using (new FileStream(paths.ShortcutFile(s.Id), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var saveFailedProceed = await AppExitCoordinator.ConfirmExitAsync(
                () => new[] { edited.Name },
                () => Array.Empty<string>(),
                _ => Task.FromResult(ExitPromptChoice.Save),
                () =>
                {
                    try { lib.Save(edited); return (true, Array.Empty<(string, string)>()); }
                    catch (LibraryException ex) { return (false, new[] { (edited.Name, ex.Message) }); }
                },
                () => throw new InvalidOperationException("should not discard on Save"),
                msg => { shownFailure = msg; return Task.CompletedTask; });

            Assert.False(saveFailedProceed);
            Assert.NotNull(shownFailure);
            Assert.Contains("Open Editor", shownFailure);
            Assert.NotEqual("unsaved edit", lib.GetById(s.Id)!.Description);
        }

        // 4. After unlocking file, Save succeeds and allows exit
        var savedProceed = await AppExitCoordinator.ConfirmExitAsync(
            () => new[] { edited.Name },
            () => Array.Empty<string>(),
            _ => Task.FromResult(ExitPromptChoice.Save),
            () =>
            {
                try { lib.Save(edited); return (true, Array.Empty<(string, string)>()); }
                catch (LibraryException ex) { return (false, new[] { (edited.Name, ex.Message) }); }
            },
            () => { },
            _ => Task.CompletedTask);
        Assert.True(savedProceed);
        Assert.Equal("unsaved edit", lib.GetById(s.Id)!.Description);

        // 5. Close without saving discards and allows exit without saving
        var discarded = false;
        var discardProceed = await AppExitCoordinator.ConfirmExitAsync(
            () => new[] { "AI Draft" },
            () => new[] { "Nightly Backup" },
            plan =>
            {
                Assert.Contains("AI Draft", plan.Message);
                Assert.Contains("Nightly Backup", plan.Message);
                return Task.FromResult(ExitPromptChoice.CloseWithoutSaving);
            },
            () => throw new InvalidOperationException("should not save on Close without saving"),
            () => discarded = true,
            _ => Task.CompletedTask);
        Assert.True(discardProceed);
        Assert.True(discarded);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "AutomationPortal.App"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found.");
    }

    [Fact]
    public void Library_folder_change_and_recovery_defer_settings_update_until_restart_confirmed()
    {
        var root = RepoRoot();
        var settingsPage = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "Pages", "SettingsPage.xaml.cs"));
        var recovery = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "Services", "LibraryRecovery.cs"));

        var changeIdx = settingsPage.IndexOf("private async Task ChangeLibraryAsync", StringComparison.Ordinal);
        Assert.True(changeIdx >= 0);
        var changeBody = settingsPage[changeIdx..settingsPage.IndexOf("internal enum LibraryTarget", changeIdx, StringComparison.Ordinal)];
        Assert.DoesNotContain("_host.Settings.Update(", changeBody[..changeBody.IndexOf("_host.Restart(", StringComparison.Ordinal)]);
        Assert.Contains("beforeRestart:", changeBody);

        var useIdx = recovery.IndexOf("public static async Task UseFolderAsync", StringComparison.Ordinal);
        var useEnd = recovery.IndexOf("public static async Task UseAnywayAsync", useIdx, StringComparison.Ordinal);
        var useBody = recovery[useIdx..useEnd];
        Assert.DoesNotContain("host.Settings.Update(", useBody[..useBody.IndexOf("host.Restart(", StringComparison.Ordinal)]);
        Assert.Contains("beforeRestart:", useBody);

        var newIdx = recovery.IndexOf("public static async Task StartNewAsync", StringComparison.Ordinal);
        var newEnd = recovery.IndexOf("private static async Task<bool> CantSaveSettingsAsync", newIdx, StringComparison.Ordinal);
        var newBody = recovery[newIdx..newEnd];
        Assert.DoesNotContain("host.Settings.Update(", newBody[..newBody.IndexOf("host.Restart(", StringComparison.Ordinal)]);
        Assert.Contains("beforeRestart:", newBody);
    }

    [Fact]
    public void AppHost_launch_and_RequestExitAsync_catch_log_and_show_every_error()
    {
        var root = RepoRoot();
        var launch = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "AppHost.Launch.cs"));
        var importIdx = launch.IndexOf("internal async Task ImportFromFileAsync", StringComparison.Ordinal);
        var importEnd = launch.IndexOf("private Task<ImportResult?> ReviewPipeImportAsync", importIdx, StringComparison.Ordinal);
        var importBody = launch[importIdx..importEnd];
        Assert.DoesNotContain("IsOperationalFailure", importBody);
        Assert.Contains("catch (Exception ex)", importBody);

        var host = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "AppHost.cs"));
        var reqIdx = host.IndexOf("private async Task RequestExitAsync", StringComparison.Ordinal);
        var reqEnd = host.IndexOf("private static async Task<ExitPromptChoice> ConfirmStopAndQuitAsync", reqIdx, StringComparison.Ordinal);
        var reqBody = host[reqIdx..reqEnd];
        Assert.Contains("catch (Exception ex)", reqBody);
    }

    [Fact]
    public void SnippetsPage_OnDelete_does_not_stop_pending_save_timer_before_delete_succeeds()
    {
        var root = RepoRoot();
        var snippets = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "Pages", "SnippetsPage.xaml.cs"));
        var onDeleteIdx = snippets.IndexOf("private async void OnDelete", StringComparison.Ordinal);
        var onDeleteEnd = snippets.IndexOf("private void ShowEditor", onDeleteIdx, StringComparison.Ordinal);
        var onDeleteBody = snippets[onDeleteIdx..onDeleteEnd];
        Assert.DoesNotContain("delete: () => { _saveTimer.Stop();", onDeleteBody);
        Assert.Contains("DeleteWithPendingEditAsync", onDeleteBody);
    }

    [Fact]
    public async Task Restart_library_folder_change_commits_only_after_exit_is_confirmed()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        var oldFolder = Path.Combine(_root, "OldLib");
        var newFolder = Path.Combine(_root, "NewLib");
        var store = new JsonSettingsStore(paths);
        store.Update(s => s.LibraryFolder = oldFolder);

        // 1. Cancel on exit prompt leaves old folder in memory and on disk
        var cancelProceed = await AppExitCoordinator.ConfirmExitAsync(
            () => new[] { "Open Editor" },
            () => Array.Empty<string>(),
            _ => Task.FromResult(ExitPromptChoice.Cancel),
            () => (true, Array.Empty<(string, string)>()),
            () => { },
            _ => Task.CompletedTask,
            commitConfirmedExitAsync: () =>
            {
                store.Update(s => s.LibraryFolder = newFolder);
                return Task.FromResult(true);
            });
        Assert.False(cancelProceed);
        Assert.Equal(oldFolder, store.Current.LibraryFolder);
        Assert.Equal(oldFolder, new JsonSettingsStore(paths).Current.LibraryFolder);

        // 2. Failed save on exit also leaves old folder in memory and on disk
        var saveFailProceed = await AppExitCoordinator.ConfirmExitAsync(
            () => new[] { "Open Editor" },
            () => Array.Empty<string>(),
            _ => Task.FromResult(ExitPromptChoice.Save),
            () => (false, new[] { ("Open Editor", "locked") }),
            () => { },
            _ => Task.CompletedTask,
            commitConfirmedExitAsync: () =>
            {
                store.Update(s => s.LibraryFolder = newFolder);
                return Task.FromResult(true);
            });
        Assert.False(saveFailProceed);
        Assert.Equal(oldFolder, store.Current.LibraryFolder);
        Assert.Equal(oldFolder, new JsonSettingsStore(paths).Current.LibraryFolder);

        // 3. Locked settings file during commit fails cleanly and does not discard or proceed
        var discarded = false;
        using (new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var commitFailProceed = await AppExitCoordinator.ConfirmExitAsync(
                () => new[] { "Open Editor" },
                () => Array.Empty<string>(),
                _ => Task.FromResult(ExitPromptChoice.CloseWithoutSaving),
                () => (true, Array.Empty<(string, string)>()),
                () => discarded = true,
                _ => Task.CompletedTask,
                commitConfirmedExitAsync: () =>
                {
                    try { store.Update(s => s.LibraryFolder = newFolder); return Task.FromResult(true); }
                    catch (IOException) { return Task.FromResult(false); }
                });
            Assert.False(commitFailProceed);
            Assert.False(discarded);
        }
        Assert.Equal(oldFolder, store.Current.LibraryFolder);
        Assert.Equal(oldFolder, new JsonSettingsStore(paths).Current.LibraryFolder);

        // 4. Confirmed exit writes the new library folder and discards unsaved work when chosen
        var confirmedProceed = await AppExitCoordinator.ConfirmExitAsync(
            () => new[] { "Open Editor" },
            () => Array.Empty<string>(),
            _ => Task.FromResult(ExitPromptChoice.CloseWithoutSaving),
            () => (true, Array.Empty<(string, string)>()),
            () => discarded = true,
            _ => Task.CompletedTask,
            commitConfirmedExitAsync: () =>
            {
                store.Update(s => s.LibraryFolder = newFolder);
                return Task.FromResult(true);
            });
        Assert.True(confirmedProceed);
        Assert.True(discarded);
        Assert.Equal(newFolder, store.Current.LibraryFolder);
        Assert.Equal(newFolder, new JsonSettingsStore(paths).Current.LibraryFolder);
    }

    [Fact]
    public async Task ReportErrorAsync_logs_and_shows_every_exception_type()
    {
        var logged = new List<Exception>();
        var shown = new List<string>();
        foreach (var ex in new Exception[]
        {
            new LibraryException("library failure"),
            new InvalidOperationException("unexpected state"),
            new System.Text.Json.JsonException("bad json"),
        })
        {
            await PageActionGuards.ReportErrorAsync(
                ex,
                e => logged.Add(e),
                msg => { shown.Add(msg); return Task.CompletedTask; });
        }

        Assert.Equal(3, logged.Count);
        Assert.Equal(new[] { "library failure", "unexpected state", "bad json" }, shown);
    }

    [Fact]
    public async Task SnippetsPage_DeleteWithPendingEditAsync_keeps_pending_edit_when_delete_fails()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        using var lib = new JsonShortcutLibrary(paths, ActionRegistry.CreateWithBuiltIns(), watch: false);
        var snippet = new Snippet { Abbreviation = ";keep", Text = "Original", Enabled = true };
        lib.SaveSnippet(snippet);

        var pendingSaveTimerRunning = true;
        var sessionCleared = false;
        string? shownError = null;
        var snippetsFile = Path.Combine(paths.LibraryFolder, "snippets.json");

        using (new FileStream(snippetsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var deleted = await AutomationPortal.App.Pages.SnippetsPage.DeleteWithPendingEditAsync(
                confirmAsync: () => Task.FromResult(true),
                delete: () => lib.DeleteSnippet(snippet.Id),
                stopPendingSave: () => pendingSaveTimerRunning = false,
                clearSessionAndReload: () => sessionCleared = true,
                showError: msg => { shownError = msg; return Task.CompletedTask; });

            Assert.False(deleted);
            Assert.NotNull(shownError);
            Assert.True(pendingSaveTimerRunning);
            Assert.False(sessionCleared);
            Assert.Single(lib.Snippets);
        }

        var deletedOk = await AutomationPortal.App.Pages.SnippetsPage.DeleteWithPendingEditAsync(
            confirmAsync: () => Task.FromResult(true),
            delete: () => lib.DeleteSnippet(snippet.Id),
            stopPendingSave: () => pendingSaveTimerRunning = false,
            clearSessionAndReload: () => sessionCleared = true,
            showError: _ => Task.CompletedTask);

        Assert.True(deletedOk);
        Assert.False(pendingSaveTimerRunning);
        Assert.True(sessionCleared);
        Assert.Empty(lib.Snippets);
    }
}
