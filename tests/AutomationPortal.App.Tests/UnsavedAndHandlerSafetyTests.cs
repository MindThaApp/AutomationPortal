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
    public async Task Backup_handler_catches_unexpected_errors_logs_and_keeps_controls_usable()
    {
        string? shown = null;
        var busyHistory = new List<bool>();
        var ok = await PageActionGuards.RunBackupAsync(
            pickFolder: () => _root,
            createBackup: _ => throw new InvalidOperationException("unexpected failure"),
            showSuccess: _ => Task.CompletedTask,
            showError: msg => { shown = msg; return Task.CompletedTask; },
            setBusy: b => busyHistory.Add(b));

        Assert.False(ok);
        Assert.Equal("unexpected failure", shown);
        Assert.Equal(new[] { true, false }, busyHistory);
    }

    [Fact]
    public async Task ClearHistory_reports_reload_errors_instead_of_swallowing()
    {
        string? shown = null;
        var cleared = await PageActionGuards.ClearHistoryAsync(
            confirmAsync: () => Task.FromResult(true),
            clear: () => { },
            reload: () => throw new IOException("disk error during reload"),
            showError: msg => { shown = msg; return Task.CompletedTask; });

        Assert.True(cleared);
        Assert.NotNull(shown);
        Assert.Contains("disk error during reload", shown);
    }

    [Fact]
    public async Task AppExitCoordinator_rechecks_after_answer_when_new_unsaved_work_appears()
    {
        var unsaved = new List<string>();
        var running = new List<string> { "Long Run" };
        var prompts = 0;

        var proceed = await AppExitCoordinator.ConfirmExitAsync(
            () => unsaved,
            () => running,
            plan =>
            {
                prompts++;
                if (prompts == 1)
                {
                    Assert.False(plan.HasUnsavedWork);
                    // Simulate editing another shortcut while the "X is running" prompt is open
                    unsaved.Add("Late Edit");
                }
                else
                {
                    Assert.True(plan.HasUnsavedWork);
                    Assert.Contains("Late Edit", plan.Message);
                    return Task.FromResult(ExitPromptChoice.Cancel);
                }
                return Task.FromResult(ExitPromptChoice.CloseWithoutSaving);
            },
            () => (true, Array.Empty<(string, string)>()),
            () => { },
            _ => Task.CompletedTask);

        Assert.False(proceed);
        Assert.Equal(2, prompts);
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
    public async Task Locked_settings_file_throws_IOException_on_Update_and_PageActionGuards_catches_it()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        var store = new JsonSettingsStore(paths);
        store.Update(s => s.KeepRunningInTray = true);

        using (new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var ex = Assert.ThrowsAny<IOException>(() => store.Update(s => s.LibraryFolder = Path.Combine(_root, "Other")));
            string? shown = null;
            var ok = await PageActionGuards.RunBackupAsync(
                pickFolder: () => _root,
                createBackup: _ => throw ex,
                showSuccess: _ => Task.CompletedTask,
                showError: msg => { shown = msg; return Task.CompletedTask; });
            Assert.False(ok);
            Assert.Equal(ex.Message, shown);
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

    [Fact]
    public async Task Library_change_saves_unsaved_work_before_copying_and_never_copies_on_cancel_or_save_failure()
    {
        var oldLib = Path.Combine(_root, "OldLib");
        var newLib = Path.Combine(_root, "NewLib");
        var appPaths = AutomationPortalPaths.ForRoot(Path.Combine(_root, "AppData")).WithLibrary(oldLib);
        var settings = new JsonSettingsStore(appPaths);
        settings.Update(s => s.LibraryFolder = oldLib);
        using var lib = new JsonShortcutLibrary(appPaths, ActionRegistry.CreateWithBuiltIns(), watch: false);
        var s = new Shortcut { Name = "Work" };
        lib.Save(s);
        var edited = lib.GetById(s.Id)!.Clone();
        edited.Description = "saved right before copy";

        // 1. Cancel at quit prompt: nothing copied to NewLib, old library stays in settings, retry still sees EmptyOrNew
        var cancelOutcome = await AppExitCoordinator.ConfirmExitWithOutcomeAsync(
            () => new[] { edited.Name },
            () => Array.Empty<string>(),
            plan =>
            {
                Assert.Contains("switch to the new library", plan.Message);
                return Task.FromResult(ExitPromptChoice.Cancel);
            },
            () => (true, Array.Empty<(string, string)>()),
            () => { },
            _ => Task.CompletedTask,
            commitConfirmedExitAsync: () =>
            {
                AutomationPortal.App.Pages.SettingsPage.CommitLibraryChange(oldLib, newLib, expectedExistingLibrary: false, settings);
                return Task.FromResult(true);
            },
            restartNote: Strings.Get("AppExit_RestartForLibraryNote"));

        Assert.Equal(ExitConfirmOutcome.Cancelled, cancelOutcome);
        Assert.False(Directory.Exists(newLib));
        Assert.Equal(oldLib, settings.Current.LibraryFolder);
        Assert.Equal(AutomationPortal.App.Pages.SettingsPage.LibraryTarget.EmptyOrNew,
            AutomationPortal.App.Pages.SettingsPage.ClassifyLibraryTarget(oldLib, newLib));

        // 2. Save fails on locked shortcut: nothing copied to NewLib, old library stays
        using (new FileStream(appPaths.ShortcutFile(s.Id), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var saveFailOutcome = await AppExitCoordinator.ConfirmExitWithOutcomeAsync(
                () => new[] { edited.Name },
                () => Array.Empty<string>(),
                _ => Task.FromResult(ExitPromptChoice.Save),
                () =>
                {
                    try { lib.Save(edited); return (true, Array.Empty<(string, string)>()); }
                    catch (LibraryException ex) { return (false, new[] { (edited.Name, ex.Message) }); }
                },
                () => { },
                _ => Task.CompletedTask,
                commitConfirmedExitAsync: () =>
                {
                    AutomationPortal.App.Pages.SettingsPage.CommitLibraryChange(oldLib, newLib, expectedExistingLibrary: false, settings);
                    return Task.FromResult(true);
                },
                restartNote: Strings.Get("AppExit_RestartForLibraryNote"));

            Assert.Equal(ExitConfirmOutcome.SaveFailed, saveFailOutcome);
            Assert.False(Directory.Exists(newLib));
            Assert.Equal(oldLib, settings.Current.LibraryFolder);
        }

        // 3. Target folder becomes non-empty while prompts are open: CommitLibraryChange refuses without deleting or adopting
        Directory.CreateDirectory(newLib);
        var foreignFile = Path.Combine(newLib, "keep-me.txt");
        File.WriteAllText(foreignFile, "do not delete");
        string? commitError = null;
        var changedTargetOutcome = await AppExitCoordinator.ConfirmExitWithOutcomeAsync(
            () => new[] { edited.Name },
            () => Array.Empty<string>(),
            _ => Task.FromResult(ExitPromptChoice.Save),
            () => { lib.Save(edited); return (true, Array.Empty<(string, string)>()); },
            () => { },
            _ => Task.CompletedTask,
            commitConfirmedExitAsync: () =>
            {
                try
                {
                    AutomationPortal.App.Pages.SettingsPage.CommitLibraryChange(oldLib, newLib, expectedExistingLibrary: false, settings);
                    return Task.FromResult(true);
                }
                catch (LibraryException ex) { commitError = ex.Message; return Task.FromResult(false); }
            });
        Assert.Equal(ExitConfirmOutcome.CommitFailed, changedTargetOutcome);
        Assert.NotNull(commitError);
        Assert.Equal("do not delete", File.ReadAllText(foreignFile));
        Assert.Equal(oldLib, settings.Current.LibraryFolder);

        // 4. Clean new folder + Save succeeds: save happens BEFORE copy, so NewLib receives the newly saved edit
        var cleanNew = Path.Combine(_root, "CleanNew");
        edited.Description = "freshly saved for copy";
        var okOutcome = await AppExitCoordinator.ConfirmExitWithOutcomeAsync(
            () => new[] { edited.Name },
            () => Array.Empty<string>(),
            _ => Task.FromResult(ExitPromptChoice.Save),
            () => { lib.Save(edited); return (true, Array.Empty<(string, string)>()); },
            () => { },
            _ => Task.CompletedTask,
            commitConfirmedExitAsync: () =>
            {
                AutomationPortal.App.Pages.SettingsPage.CommitLibraryChange(oldLib, cleanNew, expectedExistingLibrary: false, settings);
                return Task.FromResult(true);
            });
        Assert.Equal(ExitConfirmOutcome.Proceed, okOutcome);
        Assert.Equal(cleanNew, settings.Current.LibraryFolder);
        using var newReader = new JsonShortcutLibrary(appPaths.WithLibrary(cleanNew), ActionRegistry.CreateWithBuiltIns(), watch: false);
        Assert.Equal("freshly saved for copy", newReader.GetById(s.Id)!.Description);
    }

    [Fact]
    public void SnippetEditSession_tracks_invalid_short_code_edits_for_exit_prompt_and_preserves_text_on_shutdown()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        using var lib = new JsonShortcutLibrary(paths, ActionRegistry.CreateWithBuiltIns(), watch: false);
        var s1 = new Snippet { Abbreviation = ";first", Text = "One", Enabled = true };
        var s2 = new Snippet { Abbreviation = ";second", Text = "Two", Enabled = true };
        lib.SaveSnippet(s1);
        lib.SaveSnippet(s2);

        var session = new SnippetEditSession(s2);
        var typedInvalid = session.With(";first", "Long unsaved body text", matchCase: false, folder: null);
        var err = SnippetEditSession.ValidateAbbreviation(";first", session.Id, lib.Snippets);
        Assert.NotNull(err);
        session.UpdateEditState(typedInvalid, err);

        // M2: Unsaved work is reported with the snippet name even when short code is invalid
        Assert.True(session.HasUnsavedWork);
        Assert.Equal(";first", session.GetUnsavedDisplayName(";first"));
        Assert.Equal(";second", session.GetUnsavedDisplayName(""));

        // Shutdown fallback saves the edited body under the valid original short code
        Assert.True(session.TryPrepareShutdownSave(typedInvalid, lib.Snippets, out var shutdownCopy));
        Assert.Equal(";second", shutdownCopy.Abbreviation);
        Assert.True(session.Save(lib, shutdownCopy));
        Assert.Equal("Long unsaved body text", lib.Snippets.Single(x => x.Id == s2.Id).Text);
    }

    [Fact]
    public void Dialog_selectable_text_and_LibraryRecovery_defer_shortcuts_folder_creation()
    {
        SharedSta.Run(() =>
        {
            var tb = AutomationPortal.App.Infrastructure.Ui.SelectableText("Copyable error text");
            Assert.IsType<System.Windows.Controls.TextBox>(tb);
            Assert.True(tb.IsReadOnly);
            Assert.Equal("Copyable error text", tb.Text);
        });

        var root = RepoRoot();
        var recovery = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "Services", "LibraryRecovery.cs"));
        var useIdx = recovery.IndexOf("public static async Task UseFolderAsync", StringComparison.Ordinal);
        var useEnd = recovery.IndexOf("public static async Task UseAnywayAsync", useIdx, StringComparison.Ordinal);
        var useBody = recovery[useIdx..useEnd];
        var restartIdx = useBody.IndexOf("host.Restart(", StringComparison.Ordinal);
        Assert.DoesNotContain("Directory.CreateDirectory", useBody[..restartIdx]);
        Assert.Contains("Directory.CreateDirectory", useBody[restartIdx..]);

        // S9: Post-import follow-up failure title & RequestExitAsync general failure title
        var launch = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "AppHost.Launch.cs"));
        var finishIdx = launch.IndexOf("private async Task FinishAndShowAsync", StringComparison.Ordinal);
        var finishEnd = launch.IndexOf("private async Task<ImportResult?> ReviewImportAsync", finishIdx, StringComparison.Ordinal);
        Assert.Contains("AppHost_CouldntFinishSetupTitle", launch[finishIdx..finishEnd]);

        var host = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "AppHost.cs"));
        var reqIdx = host.IndexOf("private async Task RequestExitAsync", StringComparison.Ordinal);
        var reqEnd = host.IndexOf("private async Task<bool> CommitConfirmedRestartAsync", reqIdx, StringComparison.Ordinal);
        Assert.Contains("AppExit_CouldntQuitTitle", host[reqIdx..reqEnd]);
    }

    [Fact]
    public async Task Failed_restart_process_rolls_back_library_setting_logs_and_shows_error()
    {
        var oldLib = Path.Combine(_root, "OldRestartLib");
        var newLib = Path.Combine(_root, "NewRestartLib");
        var paths = AutomationPortalPaths.ForRoot(Path.Combine(_root, "SettingsRoot")).WithLibrary(oldLib);
        var store = new JsonSettingsStore(paths);
        store.Update(s => s.LibraryFolder = oldLib);

        var logged = new List<Exception>();
        string? shownTitle = null;
        string? shownBody = null;

        var (ok, started) = await RestartCommitHelper.CommitAndStartAsync(
            store,
            commit: () => store.Update(s => { s.LibraryFolder = newLib; s.AutomationsPaused = true; }),
            commitErrorTitle: "Couldn't change",
            restartInfo: new System.Diagnostics.ProcessStartInfo("cmd.exe"),
            startProcess: _ => throw new System.ComponentModel.Win32Exception("Blocked by policy"),
            log: ex => logged.Add(ex),
            showError: (t, m) => { shownTitle = t; shownBody = m; return Task.CompletedTask; });

        Assert.False(ok);
        Assert.False(started);
        Assert.Single(logged);
        Assert.Equal(Strings.Get("AppExit_CouldntRestartTitle"), shownTitle);
        Assert.Contains("Blocked by policy", shownBody);
        Assert.Equal(oldLib, store.Current.LibraryFolder);
        Assert.False(store.Current.AutomationsPaused);
        Assert.Equal(oldLib, new JsonSettingsStore(paths).Current.LibraryFolder);
    }

    [Fact]
    public async Task Quit_coordinator_with_recording_and_review_says_recording_and_saves_to_old_and_copied_library()
    {
        var oldLib = Path.Combine(_root, "OldRecLib");
        var newLib = Path.Combine(_root, "NewRecLib");
        var appPaths = AutomationPortalPaths.ForRoot(Path.Combine(_root, "RecAppData")).WithLibrary(oldLib);
        var settings = new JsonSettingsStore(appPaths);
        settings.Update(s => s.LibraryFolder = oldLib);
        using var lib = new JsonShortcutLibrary(appPaths, ActionRegistry.CreateWithBuiltIns(), watch: false);
        var shortcut = new Shortcut { Name = "Daily Clicks" };
        lib.Save(shortcut);

        var working = lib.GetById(shortcut.Id)!.Clone();
        var hasUnsaved = false;
        var isRecording = true;
        var recorded = new[] { ActionInstance.Create("content.text", ("text", "recorded step")).WithUid("rec-quit-1") };

        // 1. Locked file keeps app open and never copies to NewLib
        using (new FileStream(appPaths.ShortcutFile(shortcut.Id), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            string? saveErr = null;
            var failedOutcome = await AppExitCoordinator.ConfirmExitWithOutcomeAsync(
                getUnsavedItems: () => hasUnsaved ? new[] { new ExitWorkItem("ed:" + shortcut.Id, working.Name) } : Array.Empty<ExitWorkItem>(),
                getRunningItems: () => Array.Empty<ExitWorkItem>(),
                getRecordingItems: () => isRecording ? new[] { new ExitWorkItem("rec:" + shortcut.Id, working.Name) } : Array.Empty<ExitWorkItem>(),
                getRecordingReviewItems: () => Array.Empty<ExitWorkItem>(),
                promptAsync: plan =>
                {
                    Assert.False(plan.HasUnsavedWork);
                    Assert.True(plan.HasRecording);
                    Assert.Contains("recording", plan.Message, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("is still running", plan.Message, StringComparison.OrdinalIgnoreCase);
                    return Task.FromResult(ExitPromptChoice.Save);
                },
                stopRecordingsAndInsert: () =>
                {
                    if (!isRecording) return;
                    isRecording = false;
                    working.Actions.AddRange(recorded.Select(a => a.Clone()));
                    hasUnsaved = true;
                },
                trySaveAll: _ =>
                {
                    if (!hasUnsaved) return (true, Array.Empty<(string, string)>());
                    try { lib.Save(working); hasUnsaved = false; return (true, Array.Empty<(string, string)>()); }
                    catch (LibraryException ex) { return (false, new[] { (working.Name, ex.Message) }); }
                },
                discardAll: () => hasUnsaved = false,
                showSaveFailedAsync: msg => { saveErr = msg; return Task.CompletedTask; },
                commitConfirmedExitAsync: () =>
                {
                    AutomationPortal.App.Pages.SettingsPage.CommitLibraryChange(oldLib, newLib, expectedExistingLibrary: false, settings);
                    return Task.FromResult(true);
                });

            Assert.Equal(ExitConfirmOutcome.SaveFailed, failedOutcome);
            Assert.NotNull(saveErr);
            Assert.False(Directory.Exists(newLib));
            Assert.False(isRecording);
            Assert.True(hasUnsaved);
        }

        // 2. Restart recording and confirm quit with library change: steps save to OldLib BEFORE copy, so NewLib receives them
        isRecording = true;
        var secondStep = new[] { ActionInstance.Create("content.text", ("text", "after unlock")).WithUid("rec-quit-2") };
        var okOutcome = await AppExitCoordinator.ConfirmExitWithOutcomeAsync(
            getUnsavedItems: () => hasUnsaved ? new[] { new ExitWorkItem("ed:" + shortcut.Id, working.Name) } : Array.Empty<ExitWorkItem>(),
            getRunningItems: () => Array.Empty<ExitWorkItem>(),
            getRecordingItems: () => isRecording ? new[] { new ExitWorkItem("rec:" + shortcut.Id, working.Name) } : Array.Empty<ExitWorkItem>(),
            getRecordingReviewItems: () => Array.Empty<ExitWorkItem>(),
            promptAsync: plan =>
            {
                Assert.True(plan.HasRecording);
                Assert.Contains("recording", plan.Message, StringComparison.OrdinalIgnoreCase);
                return Task.FromResult(ExitPromptChoice.Save);
            },
            stopRecordingsAndInsert: () =>
            {
                if (!isRecording) return;
                isRecording = false;
                working.Actions.AddRange(secondStep.Select(a => a.Clone()));
                hasUnsaved = true;
            },
            trySaveAll: _ =>
            {
                if (!hasUnsaved) return (true, Array.Empty<(string, string)>());
                try { lib.Save(working); hasUnsaved = false; return (true, Array.Empty<(string, string)>()); }
                catch (LibraryException ex) { return (false, new[] { (working.Name, ex.Message) }); }
            },
            discardAll: () => hasUnsaved = false,
            showSaveFailedAsync: _ => Task.CompletedTask,
            commitConfirmedExitAsync: () =>
            {
                AutomationPortal.App.Pages.SettingsPage.CommitLibraryChange(oldLib, newLib, expectedExistingLibrary: false, settings);
                return Task.FromResult(true);
            });

        Assert.Equal(ExitConfirmOutcome.Proceed, okOutcome);
        Assert.Contains(lib.GetById(shortcut.Id)!.Actions, a => a.Uid == "rec-quit-2");
        using var copiedLib = new JsonShortcutLibrary(appPaths.WithLibrary(newLib), ActionRegistry.CreateWithBuiltIns(), watch: false);
        Assert.Contains(copiedLib.GetById(shortcut.Id)!.Actions, a => a.Uid == "rec-quit-2");

        // 3. Review-waiting state uses its own review text and also saves before copy
        var waitingReview = true;
        var newLib2 = Path.Combine(_root, "NewRecLib2");
        var reviewStep = new[] { ActionInstance.Create("content.text", ("text", "from review")).WithUid("rec-rev-1") };
        var revOutcome = await AppExitCoordinator.ConfirmExitWithOutcomeAsync(
            getUnsavedItems: () => Array.Empty<ExitWorkItem>(),
            getRunningItems: () => Array.Empty<ExitWorkItem>(),
            getRecordingItems: () => Array.Empty<ExitWorkItem>(),
            getRecordingReviewItems: () => waitingReview ? new[] { new ExitWorkItem("rec:" + shortcut.Id, working.Name) } : Array.Empty<ExitWorkItem>(),
            promptAsync: plan =>
            {
                Assert.True(plan.HasRecording);
                Assert.Equal(Strings.Get("AppExit_RecordingReviewTitle"), plan.Title);
                Assert.Contains("review window", plan.Message, StringComparison.OrdinalIgnoreCase);
                return Task.FromResult(ExitPromptChoice.Save);
            },
            stopRecordingsAndInsert: () =>
            {
                if (!waitingReview) return;
                waitingReview = false;
                working.Actions.AddRange(reviewStep.Select(a => a.Clone()));
                hasUnsaved = true;
            },
            trySaveAll: _ =>
            {
                if (!hasUnsaved) return (true, Array.Empty<(string, string)>());
                try { lib.Save(working); hasUnsaved = false; return (true, Array.Empty<(string, string)>()); }
                catch (LibraryException ex) { return (false, new[] { (working.Name, ex.Message) }); }
            },
            discardAll: () => hasUnsaved = false,
            showSaveFailedAsync: _ => Task.CompletedTask,
            commitConfirmedExitAsync: () =>
            {
                AutomationPortal.App.Pages.SettingsPage.CommitLibraryChange(newLib, newLib2, expectedExistingLibrary: false, settings);
                return Task.FromResult(true);
            });

        Assert.Equal(ExitConfirmOutcome.Proceed, revOutcome);
        using var copiedLib2 = new JsonShortcutLibrary(appPaths.WithLibrary(newLib2), ActionRegistry.CreateWithBuiltIns(), watch: false);
        Assert.Contains(copiedLib2.GetById(shortcut.Id)!.Actions, a => a.Uid == "rec-rev-1");
    }

    [Fact]
    public void ExitConfirmationModel_uses_ids_and_shows_count_for_duplicate_names()
    {
        var d1 = new ExitWorkItem("id-1", "New Shortcut");
        var d2 = new ExitWorkItem("id-2", "New Shortcut");

        var plan = ExitConfirmationModel.Evaluate(
            new[] { d1, d2 },
            Array.Empty<ExitWorkItem>(),
            Array.Empty<ExitWorkItem>(),
            Array.Empty<ExitWorkItem>());

        Assert.True(plan.NeedsPrompt);
        Assert.True(plan.HasUnsavedWork);
        Assert.Contains("New Shortcut (2)", plan.Message);
    }

    [Fact]
    public async Task AppExitCoordinator_forgets_save_acknowledgement_when_saved_item_is_edited_again()
    {
        var unsaved = new List<ExitWorkItem> { new("id-a", "A") };
        var running = new List<ExitWorkItem> { new("run-1", "Long Run") };
        var prompts = 0;

        var outcome = await AppExitCoordinator.ConfirmExitWithOutcomeAsync(
            getUnsavedItems: () => unsaved,
            getRunningItems: () => running,
            getRecordingItems: () => Array.Empty<ExitWorkItem>(),
            getRecordingReviewItems: () => Array.Empty<ExitWorkItem>(),
            promptAsync: plan =>
            {
                prompts++;
                if (prompts == 1)
                {
                    Assert.True(plan.HasUnsavedWork);
                    return Task.FromResult(ExitPromptChoice.Save);
                }
                if (prompts == 2)
                {
                    // Simulate A getting a new unsaved edit while the second prompt (or run stop) happens
                    unsaved.Add(new ExitWorkItem("id-a", "A"));
                    running.Clear();
                    return Task.FromResult(ExitPromptChoice.CloseWithoutSaving);
                }
                // A MUST be asked again instead of being skipped because it was saved in prompt 1
                Assert.True(plan.HasUnsavedWork);
                Assert.Contains("A", plan.Message);
                return Task.FromResult(ExitPromptChoice.Cancel);
            },
            stopRecordingsAndInsert: () => { },
            trySaveAll: _ => { unsaved.Clear(); return (true, Array.Empty<(string, string)>()); },
            discardAll: () => { },
            showSaveFailedAsync: _ => Task.CompletedTask);

        Assert.Equal(ExitConfirmOutcome.Cancelled, outcome);
        Assert.Equal(3, prompts);
    }

    [Fact]
    public async Task Failed_settings_write_or_restart_notes_leftover_copy_and_records_copy_date()
    {
        var oldLib = Path.Combine(_root, "OldCopyLib");
        var newLib = Path.Combine(_root, "NewCopyLib");
        var paths = AutomationPortalPaths.ForRoot(Path.Combine(_root, "CopySettingsRoot")).WithLibrary(oldLib);
        Directory.CreateDirectory(Path.Combine(oldLib, "shortcuts"));
        File.WriteAllText(Path.Combine(oldLib, "shortcuts", "s1.json"), "{}");
        var store = new JsonSettingsStore(paths);
        store.Update(s => s.LibraryFolder = oldLib);
        var ui = new AutomationPortal.App.Services.LocalUiSettings(paths);

        string? copied = null;
        string? errBody = null;
        var (ok, _) = await RestartCommitHelper.CommitAndStartAsync(
            store,
            commit: () => AutomationPortal.App.Pages.SettingsPage.CommitLibraryChange(oldLib, newLib, expectedExistingLibrary: false, store, () => copied = newLib),
            commitErrorTitle: "Couldn't change",
            restartInfo: new System.Diagnostics.ProcessStartInfo("cmd.exe"),
            startProcess: _ => throw new System.ComponentModel.Win32Exception("Blocked"),
            log: _ => { },
            showError: (_, m) => { errBody = m; return Task.CompletedTask; },
            getLeftoverCopyFolder: () => copied,
            onLeftoverCopy: folder => ui.RecordLeftoverLibraryCopy(folder, new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero)));

        Assert.False(ok);
        Assert.NotNull(errBody);
        Assert.Contains(newLib, errBody);
        Assert.NotNull(ui.FindLeftoverLibraryCopy(newLib));
    }

    [Fact]
    public async Task Exception_from_Settings_Changed_rolls_back_and_failed_rollback_reports_actual_folder()
    {
        var oldLib = Path.Combine(_root, "OldChangedLib");
        var newLib = Path.Combine(_root, "NewChangedLib");
        var paths = AutomationPortalPaths.ForRoot(Path.Combine(_root, "ChangedRoot")).WithLibrary(oldLib);
        var store = new JsonSettingsStore(paths);
        store.Update(s => s.LibraryFolder = oldLib);

        var throwOnNextChange = true;
        store.Changed += (_, _) =>
        {
            if (throwOnNextChange)
            {
                throwOnNextChange = false;
                throw new InvalidOperationException("Changed handler failed");
            }
        };

        string? shown = null;
        var (ok, _) = await RestartCommitHelper.CommitAndStartAsync(
            store,
            commit: () => store.Update(s => s.LibraryFolder = newLib),
            commitErrorTitle: "Couldn't change",
            restartInfo: null,
            startProcess: _ => null,
            log: _ => { },
            showError: (_, m) => { shown = m; return Task.CompletedTask; });

        Assert.False(ok);
        Assert.Equal(oldLib, store.Current.LibraryFolder);
        Assert.Contains("Changed handler failed", shown);

        // Failed rollback during restart reports that settings still point to newLib
        store.Changed += (_, s) => { if (s.LibraryFolder == oldLib) throw new IOException("rollback blocked"); };
        string? rbMsg = null;
        var (ok2, _) = await RestartCommitHelper.CommitAndStartAsync(
            store,
            commit: () => store.Update(s => s.LibraryFolder = newLib),
            commitErrorTitle: "Couldn't change",
            restartInfo: new System.Diagnostics.ProcessStartInfo("cmd.exe"),
            startProcess: _ => throw new System.ComponentModel.Win32Exception("No restart"),
            log: _ => { },
            showError: (_, m) => { rbMsg = m; return Task.CompletedTask; });

        Assert.False(ok2);
        Assert.NotNull(rbMsg);
        Assert.Contains(newLib, rbMsg);
        Assert.DoesNotContain("Your current library stays open", rbMsg);
    }

    [Fact]
    public void CommitLibraryChange_throws_when_current_library_disappeared_and_Snippets_guards_clean_shutdown()
    {
        var missingCurrent = Path.Combine(_root, "MissingCurrent");
        var target = Path.Combine(_root, "EmptyTarget");
        var paths = AutomationPortalPaths.ForRoot(Path.Combine(_root, "MissingRoot"));
        var store = new JsonSettingsStore(paths);

        Assert.Throws<LibraryException>(() =>
            AutomationPortal.App.Pages.SettingsPage.CommitLibraryChange(missingCurrent, target, expectedExistingLibrary: false, store));
        Assert.False(Directory.Exists(target));

        Assert.False(AutomationPortal.App.Pages.SnippetsPage.ShouldFlushOnShutdown(timerRunning: false, hasUnsavedWork: false));
        Assert.True(AutomationPortal.App.Pages.SnippetsPage.ShouldFlushOnShutdown(timerRunning: true, hasUnsavedWork: false));
        Assert.True(AutomationPortal.App.Pages.SnippetsPage.ShouldFlushOnShutdown(timerRunning: false, hasUnsavedWork: true));
    }
}
