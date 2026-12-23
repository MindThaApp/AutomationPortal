using System.IO;
using System.Windows;
using System.Windows.Threading;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using AutomationPortal.Editor.Logic;
using AutomationPortal.Editor.ViewModels;
using Xunit;

namespace AutomationPortal.Editor.Tests;

public sealed class EditorCloseTests : IDisposable
{
    private readonly TestHost _host = new();
    private readonly ActionRegistry _registry = ActionRegistry.CreateWithBuiltIns();
    private readonly List<EditorViewModel> _vms = new();

    public void Dispose()
    {
        foreach (var vm in _vms) vm.Detach();
        _host.Dispose();
    }

    private static AiDraftResult Draft(string name = "Morning Brief")
    {
        var s = new Shortcut { Name = name };
        s.Actions.Add(ActionInstance.Create("content.text", ("text", "hi")).WithUid("a1"));
        return new AiDraftResult { Shortcut = s, Summary = "Says hi." };
    }

    private static (string Root, JsonShortcutLibrary Lib, Shortcut Saved, string ShortcutFile) RealLibraryWithShortcut(string name = "Locked Test")
    {
        var root = Path.Combine(Path.GetTempPath(), "ap-edclose-" + Guid.NewGuid().ToString("N"));
        var paths = AutomationPortalPaths.ForRoot(root);
        var lib = new JsonShortcutLibrary(paths, ActionRegistry.CreateWithBuiltIns(), watch: false);
        var s = new Shortcut { Name = name };
        s.Actions.Add(ActionInstance.Create("content.text", ("text", "hello")).WithUid("s1"));
        lib.Save(s);
        return (root, lib, lib.GetById(s.Id)!.Clone(), paths.ShortcutFile(s.Id));
    }

    [Fact]
    public void Locked_shortcut_file_causes_SaveNow_to_fail_and_keeps_HasUnsavedChanges_true()
    {
        var (root, lib, saved, file) = RealLibraryWithShortcut();
        try
        {
            using var th = new TestHost();
            th.Services.Library = lib;
            using (lib)
            {
                var vm = new EditorViewModel(new EditorContext(th.Services, _registry), saved, isNew: false);
                _vms.Add(vm);
                vm.AutosavePaused = true;
                vm.Shortcut.Description = "changed";
                vm.MetadataEdited();

                Assert.True(vm.HasUnsavedChanges);
                Assert.True(vm.HasUnsavedWork);

                using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Assert.False(vm.SaveNow());
                    Assert.True(vm.HasUnsavedChanges);
                    Assert.False(string.IsNullOrWhiteSpace(vm.SaveError));
                }

                Assert.True(vm.SaveNow());
                Assert.False(vm.HasUnsavedChanges);
                Assert.False(vm.HasUnsavedWork);
                Assert.Null(vm.SaveError);
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Unkept_draft_asks_once_and_failed_save_on_locked_file_keeps_editor_open()
    {
        var (root, lib, saved, file) = RealLibraryWithShortcut("Existing");
        try
        {
            using var th = new TestHost();
            th.Services.Library = lib;
            using (lib)
            {
                var draft = new Shortcut { Name = "New Draft" };
                var ctx = new EditorContext(th.Services, _registry);
                var vm = new EditorViewModel(ctx, draft, isNew: true);
                _vms.Add(vm);
                vm.ApplyAiResult(Draft("Morning Brief"), isChange: false);
                Assert.True(vm.HasUnkeptDraft);

                // Cancel keeps editor open without saving or discarding
                var cancelled = EditorCloseCoordinator.ShouldCancelClose(
                    forceClosing: false, isShuttingDown: false, commitName: () => { },
                    hasUnkeptDraft: () => vm.HasUnkeptDraft, hasUnsavedChanges: () => vm.HasUnsavedChanges,
                    isRunning: false, isRecording: false,
                    saveNow: vm.SaveNow, discardUnsaved: vm.DiscardUnsavedChanges, stopRun: vm.Stop,
                    askDraft: () => EditorUnsavedAction.Cancel,
                    askSaveFailed: () => throw new InvalidOperationException("should not ask save failed"),
                    tellSaveFailed: () => throw new InvalidOperationException("should not tell save failed"),
                    askStopRunning: () => throw new InvalidOperationException("should not ask stop running"));
                Assert.True(cancelled);
                Assert.True(vm.HasUnkeptDraft);

                // Make the real library folder unavailable (and lock existing file) so SaveNow() fails with a real LibraryException
                var shortcutsFolder = Path.GetDirectoryName(file)!;
                var hiddenFolder = Path.Combine(Path.GetDirectoryName(shortcutsFolder)!, "shortcuts-away");
                var toldSaveFailed = 0;
                using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    // Existing shortcut edit fails on real locked file
                    var existingVm = new EditorViewModel(ctx, saved, isNew: false);
                    _vms.Add(existingVm);
                    existingVm.AutosavePaused = true;
                    existingVm.Shortcut.Description = "edited while locked";
                    existingVm.MetadataEdited();
                    var existingFailed = EditorCloseCoordinator.ShouldCancelClose(
                        forceClosing: false, isShuttingDown: false, commitName: () => { },
                        hasUnkeptDraft: () => existingVm.HasUnkeptDraft, hasUnsavedChanges: () => existingVm.HasUnsavedChanges,
                        isRunning: false, isRecording: false,
                        saveNow: existingVm.SaveNow, discardUnsaved: existingVm.DiscardUnsavedChanges, stopRun: existingVm.Stop,
                        askDraft: () => throw new InvalidOperationException("not a draft"),
                        askSaveFailed: () => { toldSaveFailed++; return EditorUnsavedAction.Cancel; },
                        tellSaveFailed: () => { },
                        askStopRunning: () => true);
                    Assert.True(existingFailed);
                    Assert.Equal(1, toldSaveFailed);
                    Assert.NotNull(existingVm.SaveError);
                }

                // Unkept draft: move shortcuts folder away so SaveNow() fails, keeping editor open and telling why
                Directory.Move(shortcutsFolder, hiddenFolder);
                try
                {
                    var draftTellCount = 0;
                    var failedCancel = EditorCloseCoordinator.ShouldCancelClose(
                        forceClosing: false, isShuttingDown: false, commitName: () => { },
                        hasUnkeptDraft: () => vm.HasUnkeptDraft, hasUnsavedChanges: () => vm.HasUnsavedChanges,
                        isRunning: false, isRecording: false,
                        saveNow: vm.SaveNow, discardUnsaved: vm.DiscardUnsavedChanges, stopRun: vm.Stop,
                        askDraft: () => EditorUnsavedAction.Save,
                        askSaveFailed: () => throw new InvalidOperationException("should not ask second dialog"),
                        tellSaveFailed: () => draftTellCount++,
                        askStopRunning: () => true);
                    Assert.True(failedCancel);
                    Assert.Equal(1, draftTellCount);
                    Assert.NotNull(vm.SaveError);
                }
                finally
                {
                    Directory.Move(hiddenFolder, shortcutsFolder);
                }

                // Close without saving discards and allows close
                var discardedClose = EditorCloseCoordinator.ShouldCancelClose(
                    forceClosing: false, isShuttingDown: false, commitName: () => { },
                    hasUnkeptDraft: () => vm.HasUnkeptDraft, hasUnsavedChanges: () => vm.HasUnsavedChanges,
                    isRunning: false, isRecording: false,
                    saveNow: vm.SaveNow, discardUnsaved: vm.DiscardUnsavedChanges, stopRun: vm.Stop,
                    askDraft: () => EditorUnsavedAction.CloseWithoutSaving,
                    askSaveFailed: () => EditorUnsavedAction.Cancel,
                    tellSaveFailed: () => { },
                    askStopRunning: () => true);
                Assert.False(discardedClose);
                Assert.False(vm.HasUnkeptDraft);
                Assert.False(vm.HasUnsavedChanges);
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Clean_editor_closes_without_asking_and_shutdown_never_prompts_even_on_locked_file()
    {
        var (root, lib, saved, file) = RealLibraryWithShortcut("Shutdown Safe");
        try
        {
            using var th = new TestHost();
            th.Services.Library = lib;
            using (lib)
            {
                var vm = new EditorViewModel(new EditorContext(th.Services, _registry), saved, isNew: false);
                _vms.Add(vm);

                // Clean editor: zero questions asked
                Assert.False(EditorCloseCoordinator.ShouldCancelClose(
                    forceClosing: false, isShuttingDown: false, commitName: () => { },
                    hasUnkeptDraft: () => vm.HasUnkeptDraft, hasUnsavedChanges: () => vm.HasUnsavedChanges,
                    isRunning: false, isRecording: false,
                    saveNow: vm.SaveNow, discardUnsaved: vm.DiscardUnsavedChanges, stopRun: vm.Stop,
                    askDraft: () => throw new InvalidOperationException("clean should not ask"),
                    askSaveFailed: () => throw new InvalidOperationException("clean should not ask"),
                    tellSaveFailed: () => throw new InvalidOperationException("clean should not ask"),
                    askStopRunning: () => throw new InvalidOperationException("clean should not ask")));

                // Dirty editor + locked file during Windows shutdown: never prompts or hangs
                vm.AutosavePaused = true;
                vm.Shortcut.Description = "unsaved";
                vm.MetadataEdited();
                using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var stopped = false;
                    var cancel = EditorCloseCoordinator.ShouldCancelClose(
                        forceClosing: false, isShuttingDown: true, commitName: () => { },
                        hasUnkeptDraft: () => vm.HasUnkeptDraft, hasUnsavedChanges: () => vm.HasUnsavedChanges,
                        isRunning: true, isRecording: false,
                        saveNow: vm.SaveNow, discardUnsaved: vm.DiscardUnsavedChanges, stopRun: () => stopped = true,
                        askDraft: () => throw new InvalidOperationException("shutdown must not prompt"),
                        askSaveFailed: () => throw new InvalidOperationException("shutdown must not prompt"),
                        tellSaveFailed: () => throw new InvalidOperationException("shutdown must not prompt"),
                        askStopRunning: () => throw new InvalidOperationException("shutdown must not prompt"));
                    Assert.False(cancel);
                    Assert.True(stopped);
                }
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Running_or_recording_editor_asks_before_stopping_and_keeps_running_on_cancel()
    {
        var stopped = false;
        var cancelRun = EditorCloseCoordinator.ShouldCancelClose(
            forceClosing: false, isShuttingDown: false, commitName: () => { },
            hasUnkeptDraft: () => false, hasUnsavedChanges: () => false,
            isRunning: true, isRecording: false,
            saveNow: () => true, discardUnsaved: () => { }, stopRun: () => stopped = true,
            askDraft: () => throw new InvalidOperationException("not a draft"),
            askSaveFailed: () => throw new InvalidOperationException("not dirty"),
            tellSaveFailed: () => { },
            askStopRunning: () => false);
        Assert.True(cancelRun);
        Assert.False(stopped);

        var allowStop = EditorCloseCoordinator.ShouldCancelClose(
            forceClosing: false, isShuttingDown: false, commitName: () => { },
            hasUnkeptDraft: () => false, hasUnsavedChanges: () => false,
            isRunning: false, isRecording: true,
            saveNow: () => true, discardUnsaved: () => { }, stopRun: () => stopped = true,
            askDraft: () => throw new InvalidOperationException("not a draft"),
            askSaveFailed: () => throw new InvalidOperationException("not dirty"),
            tellSaveFailed: () => { },
            askStopRunning: () => true);
        Assert.False(allowStop);
        Assert.True(stopped);
    }

    private static readonly Lazy<Dispatcher> SharedUi = new(() =>
    {
        Dispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "EditorCloseTests UI thread",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return dispatcher!;
    });

    private static void RunOnUi(Action body)
    {
        Exception? error = null;
        SharedUi.Value.Invoke(() => { try { body(); } catch (Exception ex) { error = ex; } });
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    [Fact]
    public void ShortcutEditor_open_window_registry_reports_unsaved_and_handles_locked_file_on_TrySaveAllEditors() => RunOnUi(() =>
    {
        var (root, lib, saved, file) = RealLibraryWithShortcut("Tray Check");
        try
        {
            _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            EditorResources.Ensure();
            using var th = new TestHost();
            th.Services.Library = lib;
            using (lib)
            {
                var ctx = new EditorContext(th.Services, _registry);
                var vm = new EditorViewModel(ctx, saved, isNew: false);
                var win = new ShortcutEditorWindow(vm);
                win.Register();
                try
                {
                    Assert.Empty(ShortcutEditor.GetUnsavedEditors());

                    vm.AutosavePaused = true;
                    vm.Shortcut.Description = "edited";
                    vm.MetadataEdited();

                    var unsaved = ShortcutEditor.GetUnsavedEditors();
                    var entry = Assert.Single(unsaved);
                    Assert.Equal("Tray Check", entry.Name);
                    Assert.False(entry.IsUnkeptDraft);

                    using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        Assert.False(ShortcutEditor.TrySaveAllEditors(out var failures));
                        var failure = Assert.Single(failures);
                        Assert.Equal("Tray Check", failure.Name);
                        Assert.False(string.IsNullOrWhiteSpace(failure.Error));
                    }

                    Assert.True(ShortcutEditor.TrySaveAllEditors(out var okFailures));
                    Assert.Empty(okFailures);
                    Assert.Empty(ShortcutEditor.GetUnsavedEditors());
                    Assert.Equal("edited", lib.GetById(saved.Id)!.Description);
                }
                finally
                {
                    ShortcutEditor.CloseAllForExit();
                }
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    });

    [Fact]
    public void Rename_while_NameBox_has_focus_commits_name_before_reading_unsaved_flags_on_close() => RunOnUi(() =>
    {
        var (root, lib, saved, _) = RealLibraryWithShortcut("Before Rename");
        try
        {
            _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            EditorResources.Ensure();
            using var th = new TestHost();
            th.Services.Library = lib;
            using (lib)
            {
                var ctx = new EditorContext(th.Services, _registry);
                var vm = new EditorViewModel(ctx, saved, isNew: false);
                var win = new ShortcutEditorWindow(vm);
                win.Register();
                try
                {
                    Assert.False(vm.HasUnsavedChanges);
                    win.NameBox.Text = "Renamed While Focused";
                    var cancel = win.HandleClosing(isShuttingDown: false);
                    Assert.False(cancel);
                    Assert.Equal("Renamed While Focused", lib.GetById(saved.Id)!.Name);
                }
                finally
                {
                    ShortcutEditor.CloseAllForExit();
                }
            }

            // Also exercise EditorCloseCoordinator directly with a real commitName that flips HasUnsavedChanges from false to true
            var (root2, lib2, saved2, file2) = RealLibraryWithShortcut("Before Direct Rename");
            try
            {
                using var th2 = new TestHost();
                th2.Services.Library = lib2;
                using (lib2)
                {
                    var renameVm = new EditorViewModel(new EditorContext(th2.Services, _registry), saved2, isNew: false);
                    _vms.Add(renameVm);
                    Assert.False(renameVm.HasUnsavedChanges);

                    using (new FileStream(file2, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        var askedSaveFailed = 0;
                        var cancelLocked = EditorCloseCoordinator.ShouldCancelClose(
                            forceClosing: false, isShuttingDown: false,
                            commitName: () => renameVm.TryRename("Renamed Directly"),
                            hasUnkeptDraft: () => renameVm.HasUnkeptDraft,
                            hasUnsavedChanges: () => renameVm.HasUnsavedChanges,
                            isRunning: false, isRecording: false,
                            saveNow: renameVm.SaveNow, discardUnsaved: renameVm.DiscardUnsavedChanges, stopRun: renameVm.Stop,
                            askDraft: () => throw new InvalidOperationException("not a draft"),
                            askSaveFailed: () => { askedSaveFailed++; return EditorUnsavedAction.Cancel; },
                            tellSaveFailed: () => { },
                            askStopRunning: () => true);
                        Assert.True(cancelLocked);
                        Assert.Equal(1, askedSaveFailed);
                        Assert.True(renameVm.HasUnsavedChanges);
                    }

                    var allowUnlocked = EditorCloseCoordinator.ShouldCancelClose(
                        forceClosing: false, isShuttingDown: false,
                        commitName: () => renameVm.TryRename("Renamed Directly"),
                        hasUnkeptDraft: () => renameVm.HasUnkeptDraft,
                        hasUnsavedChanges: () => renameVm.HasUnsavedChanges,
                        isRunning: false, isRecording: false,
                        saveNow: renameVm.SaveNow, discardUnsaved: renameVm.DiscardUnsavedChanges, stopRun: renameVm.Stop,
                        askDraft: () => throw new InvalidOperationException("not a draft"),
                        askSaveFailed: () => throw new InvalidOperationException("save should succeed"),
                        tellSaveFailed: () => { },
                        askStopRunning: () => true);
                    Assert.False(allowUnlocked);
                    Assert.Equal("Renamed Directly", lib2.GetById(saved2.Id)!.Name);
                }
            }
            finally
            {
                try { Directory.Delete(root2, true); } catch (IOException) { }
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    });

    [Fact]
    public void Keep_open_on_running_draft_or_running_unsaved_edit_leaves_unsaved_state_intact()
    {
        var (root, lib, saved, file) = RealLibraryWithShortcut("Running Draft");
        try
        {
            using var th = new TestHost();
            th.Services.Library = lib;
            using (lib)
            {
                var ctx = new EditorContext(th.Services, _registry);

                // Case 1: unkept draft + recording + Close without saving + Keep open
                var draftVm = new EditorViewModel(ctx, new Shortcut { Name = "New Draft" }, isNew: true);
                _vms.Add(draftVm);
                draftVm.ApplyAiResult(Draft("Morning Brief"), isChange: false);
                Assert.True(draftVm.HasUnkeptDraft);
                var stoppedDraft = false;
                var cancelDraft = EditorCloseCoordinator.ShouldCancelClose(
                    forceClosing: false, isShuttingDown: false, commitName: () => { },
                    hasUnkeptDraft: () => draftVm.HasUnkeptDraft, hasUnsavedChanges: () => draftVm.HasUnsavedChanges,
                    isRunning: false, isRecording: true,
                    saveNow: draftVm.SaveNow, discardUnsaved: draftVm.DiscardUnsavedChanges, stopRun: () => stoppedDraft = true,
                    askDraft: () => EditorUnsavedAction.CloseWithoutSaving,
                    askSaveFailed: () => throw new InvalidOperationException("not expected"),
                    tellSaveFailed: () => throw new InvalidOperationException("not expected"),
                    askStopRunning: () => false);
                Assert.True(cancelDraft);
                Assert.False(stoppedDraft);
                Assert.True(draftVm.HasUnkeptDraft);
                Assert.True(draftVm.HasUnsavedChanges);

                // Case 2: unsaved edit + locked file + Close and lose them + Keep open
                var editVm = new EditorViewModel(ctx, saved, isNew: false);
                _vms.Add(editVm);
                editVm.AutosavePaused = true;
                editVm.Shortcut.Description = "edited while running";
                editVm.MetadataEdited();
                using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var stoppedEdit = false;
                    var cancelEdit = EditorCloseCoordinator.ShouldCancelClose(
                        forceClosing: false, isShuttingDown: false, commitName: () => { },
                        hasUnkeptDraft: () => editVm.HasUnkeptDraft, hasUnsavedChanges: () => editVm.HasUnsavedChanges,
                        isRunning: true, isRecording: false,
                        saveNow: editVm.SaveNow, discardUnsaved: editVm.DiscardUnsavedChanges, stopRun: () => stoppedEdit = true,
                        askDraft: () => throw new InvalidOperationException("not a draft"),
                        askSaveFailed: () => EditorUnsavedAction.CloseWithoutSaving,
                        tellSaveFailed: () => throw new InvalidOperationException("not expected"),
                        askStopRunning: () => false);
                    Assert.True(cancelEdit);
                    Assert.False(stoppedEdit);
                    Assert.True(editVm.HasUnsavedChanges);
                }
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Shutdown_saves_unkept_draft_instead_of_discarding_without_prompting()
    {
        var (root, lib, _, _) = RealLibraryWithShortcut("Existing");
        try
        {
            using var th = new TestHost();
            th.Services.Library = lib;
            using (lib)
            {
                var draft = new Shortcut { Name = "Shutdown Draft" };
                var vm = new EditorViewModel(new EditorContext(th.Services, _registry), draft, isNew: true);
                _vms.Add(vm);
                vm.ApplyAiResult(Draft("Shutdown Draft"), isChange: false);
                Assert.True(vm.HasUnkeptDraft);

                var cancel = EditorCloseCoordinator.ShouldCancelClose(
                    forceClosing: false, isShuttingDown: true, commitName: () => { },
                    hasUnkeptDraft: () => vm.HasUnkeptDraft, hasUnsavedChanges: () => vm.HasUnsavedChanges,
                    isRunning: false, isRecording: false,
                    saveNow: vm.SaveNow, discardUnsaved: vm.DiscardUnsavedChanges, stopRun: vm.Stop,
                    askDraft: () => throw new InvalidOperationException("shutdown must not prompt"),
                    askSaveFailed: () => throw new InvalidOperationException("shutdown must not prompt"),
                    tellSaveFailed: () => throw new InvalidOperationException("shutdown must not prompt"),
                    askStopRunning: () => throw new InvalidOperationException("shutdown must not prompt"));

                Assert.False(cancel);
                Assert.NotNull(lib.GetById(draft.Id));
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void EditorDialog_body_uses_selectable_read_only_textbox() => RunOnUi(() =>
    {
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        EditorResources.Ensure();
        var body = AutomationPortal.Editor.UI.EditorDialog.CreateSelectableBody("Selectable error text");
        Assert.IsType<System.Windows.Controls.TextBox>(body);
        var tb = (System.Windows.Controls.TextBox)body;
        Assert.True(tb.IsReadOnly);
        Assert.Equal("Selectable error text", tb.Text);
    });

    [Fact]
    public void Stop_and_close_while_recording_stops_recorder_and_keeps_recorded_steps()
    {
        var (root, lib, saved, _) = RealLibraryWithShortcut("Recording Target");
        try
        {
            using var th = new TestHost();
            th.Services.Library = lib;
            using (lib)
            {
                var vm = new EditorViewModel(new EditorContext(th.Services, _registry), saved, isNew: false);
                _vms.Add(vm);
                var isRecording = true;
                var stopCalled = 0;
                var recorded = new[] { ActionInstance.Create("content.text", ("text", "captured step")).WithUid("rec1") };

                // Keep open leaves recording active
                var keepOpen = EditorCloseCoordinator.ShouldCancelClose(
                    forceClosing: false, isShuttingDown: false, commitName: () => { },
                    hasUnkeptDraft: () => vm.HasUnkeptDraft, hasUnsavedChanges: () => vm.HasUnsavedChanges,
                    isRunning: () => false, isRecording: () => isRecording,
                    saveNow: vm.SaveNow, discardUnsaved: vm.DiscardUnsavedChanges, stopRun: vm.Stop,
                    stopRecording: () => { stopCalled++; isRecording = false; return recorded; },
                    insertRecorded: steps => vm.InsertRecorded(steps),
                    askDraft: () => throw new InvalidOperationException("not a draft"),
                    askSaveFailed: () => throw new InvalidOperationException("save not reached"),
                    tellSaveFailed: () => throw new InvalidOperationException("not a draft"),
                    askStopRunning: () => false);
                Assert.True(keepOpen);
                Assert.True(isRecording);
                Assert.Equal(0, stopCalled);

                // Stop and close stops recording, inserts steps, and saves them to the library
                var closeAllowed = EditorCloseCoordinator.ShouldCancelClose(
                    forceClosing: false, isShuttingDown: false, commitName: () => { },
                    hasUnkeptDraft: () => vm.HasUnkeptDraft, hasUnsavedChanges: () => vm.HasUnsavedChanges,
                    isRunning: () => false, isRecording: () => isRecording,
                    saveNow: vm.SaveNow, discardUnsaved: vm.DiscardUnsavedChanges, stopRun: vm.Stop,
                    stopRecording: () => { stopCalled++; isRecording = false; return recorded; },
                    insertRecorded: steps => vm.InsertRecorded(steps),
                    askDraft: () => throw new InvalidOperationException("not a draft"),
                    askSaveFailed: () => throw new InvalidOperationException("save should succeed"),
                    tellSaveFailed: () => throw new InvalidOperationException("not a draft"),
                    askStopRunning: () => true);

                Assert.False(closeAllowed);
                Assert.False(isRecording);
                Assert.Equal(1, stopCalled);
                var reloaded = lib.GetById(saved.Id)!;
                Assert.Contains(reloaded.Actions, a => a.Uid == "rec1");
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Close_rechecks_dynamic_running_and_unsaved_state_after_prompts()
    {
        var running = false;
        var hasDraft = false;
        var stopAsked = 0;
        var draftAsked = 0;

        // Starts with draft only; while draft prompt is open, run starts; after stop prompt, keep open if another draft appears
        var cancel = EditorCloseCoordinator.ShouldCancelClose(
            forceClosing: false, isShuttingDown: false, commitName: () => { },
            hasUnkeptDraft: () => hasDraft, hasUnsavedChanges: () => false,
            isRunning: () => running, isRecording: () => false,
            saveNow: () => true, discardUnsaved: () => hasDraft = false, stopRun: () => running = false,
            stopRecording: null, insertRecorded: null,
            askDraft: () =>
            {
                draftAsked++;
                if (draftAsked == 1) { running = true; hasDraft = false; return EditorUnsavedAction.Save; }
                return EditorUnsavedAction.Cancel;
            },
            askSaveFailed: () => EditorUnsavedAction.Cancel,
            tellSaveFailed: () => { },
            askStopRunning: () => { stopAsked++; hasDraft = true; return true; });

        // First draft became true after stop prompt -> looped back and asked draft again -> user cancelled
        hasDraft = true;
        draftAsked = 0; stopAsked = 0; running = false;
        var cancel2 = EditorCloseCoordinator.ShouldCancelClose(
            forceClosing: false, isShuttingDown: false, commitName: () => { },
            hasUnkeptDraft: () => hasDraft, hasUnsavedChanges: () => false,
            isRunning: () => running, isRecording: () => false,
            saveNow: () => true, discardUnsaved: () => hasDraft = false, stopRun: () => running = false,
            stopRecording: null, insertRecorded: null,
            askDraft: () =>
            {
                draftAsked++;
                if (draftAsked == 1) { running = true; hasDraft = false; return EditorUnsavedAction.Save; }
                return EditorUnsavedAction.Cancel;
            },
            askSaveFailed: () => EditorUnsavedAction.Cancel,
            tellSaveFailed: () => { },
            askStopRunning: () => { stopAsked++; hasDraft = true; return true; });

        Assert.True(cancel2);
        Assert.Equal(2, draftAsked);
        Assert.Equal(1, stopAsked);
    }

    [Fact]
    public void Shutdown_reports_failed_save_without_prompting()
    {
        var (root, lib, saved, file) = RealLibraryWithShortcut("Shutdown Fail");
        try
        {
            using var th = new TestHost();
            th.Services.Library = lib;
            using (lib)
            {
                var vm = new EditorViewModel(new EditorContext(th.Services, _registry), saved, isNew: false);
                _vms.Add(vm);
                vm.AutosavePaused = true;
                vm.Shortcut.Description = "locked shutdown edit";
                vm.MetadataEdited();
                var reported = 0;
                using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var cancel = EditorCloseCoordinator.ShouldCancelClose(
                        forceClosing: false, isShuttingDown: true, commitName: () => { },
                        hasUnkeptDraft: () => vm.HasUnkeptDraft, hasUnsavedChanges: () => vm.HasUnsavedChanges,
                        isRunning: () => false, isRecording: () => false,
                        saveNow: vm.SaveNow, discardUnsaved: vm.DiscardUnsavedChanges, stopRun: vm.Stop,
                        stopRecording: null, insertRecorded: null,
                        askDraft: () => throw new InvalidOperationException("must not prompt"),
                        askSaveFailed: () => throw new InvalidOperationException("must not prompt"),
                        tellSaveFailed: () => throw new InvalidOperationException("must not prompt"),
                        askStopRunning: () => throw new InvalidOperationException("must not prompt"),
                        onShutdownSaveFailed: () => reported++);
                    Assert.False(cancel);
                    Assert.Equal(1, reported);
                }
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    private sealed class StubRecordingHost : IEditorHost
    {
        private readonly Dictionary<Window, TaskCompletionSource<IReadOnlyList<ActionInstance>?>> _pending = new();
        public IReadOnlyList<ActionInstance> StepsToReturn { get; set; } = Array.Empty<ActionInstance>();
        public bool ReviewOpen { get; set; }
        public int StopCalls { get; private set; }

        public IReadOnlyList<AutomationSummary> GetAutomationsFor(Guid shortcutId) => Array.Empty<AutomationSummary>();
        public void AddTrigger(Guid shortcutId) { }
        public void EditAutomation(Guid id) { }
        public void AddToDesktop(Shortcut shortcut) { }
        public void AddToStartMenu(Shortcut shortcut) { }
        public void Export(Shortcut shortcut) { }
        public bool CanDescribeWithAi => false;
        public Task<AiDraftResult> DescribeWithAiAsync(string description, Shortcut? current, CancellationToken ct = default) =>
            Task.FromResult(AiDraftResult.Failed("Not available"));
        public void ShowRunDetails(string runId) { }
        public bool CanRecord => true;
        public bool IsRecordingReviewOpen(Window editor) => _pending.ContainsKey(editor) && ReviewOpen;

        public Task<IReadOnlyList<ActionInstance>?> RecordMacroAsync(Window editor)
        {
            var tcs = new TaskCompletionSource<IReadOnlyList<ActionInstance>?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[editor] = tcs;
            return tcs.Task;
        }

        public IReadOnlyList<ActionInstance> StopRecording(Window editor)
        {
            StopCalls++;
            if (_pending.Remove(editor, out var tcs))
                tcs.TrySetResult(null);
            return StepsToReturn;
        }
    }

    private static void PrepareOffscreenForClose(ShortcutEditorWindow win)
    {
        win.WindowStartupLocation = WindowStartupLocation.Manual;
        win.Left = -32000;
        win.Top = -32000;
        win.ShowActivated = false;
        win.ShowInTaskbar = false;
        win.Register();
        win.Show();
    }

    [Fact]
    public void CloseAllForExit_with_isShuttingDown_true_saves_unkept_draft_and_recorded_steps() => RunOnUi(() =>
    {
        var (root, lib, saved, _) = RealLibraryWithShortcut("Shutdown Recording");
        var prevSuppressed = WindowActivation.Suppressed;
        WindowActivation.Set(true);
        try
        {
            _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            EditorResources.Ensure();
            using var th = new TestHost();
            th.Services.Library = lib;
            using (lib)
            {
                var stubHost = new StubRecordingHost
                {
                    StepsToReturn = new[] { ActionInstance.Create("content.text", ("text", "captured at shutdown")).WithUid("shutrec1") },
                };
                var ctx = new EditorContext(th.Services, _registry, stubHost);

                var draft = new Shortcut { Name = "Shutdown Unkept Draft" };
                var draftVm = new EditorViewModel(ctx, draft, isNew: true);
                draftVm.ApplyAiResult(Draft("Shutdown Unkept Draft"), isChange: false);
                var draftWin = new ShortcutEditorWindow(draftVm);
                PrepareOffscreenForClose(draftWin);

                var recVm = new EditorViewModel(ctx, saved, isNew: false);
                var recWin = new ShortcutEditorWindow(recVm);
                PrepareOffscreenForClose(recWin);
                var recordTask = recWin.RecordAsync();

                try
                {
                    Assert.Single(ShortcutEditor.GetRecordingEditors());

                    ShortcutEditor.CloseAllForExit(isShuttingDown: true);

                    Assert.NotNull(lib.GetById(draft.Id));
                    var savedAfter = lib.GetById(saved.Id)!;
                    Assert.Contains(savedAfter.Actions, a => a.Uid == "shutrec1");
                    Assert.Equal(1, stubHost.StopCalls);
                    Assert.Empty(ShortcutEditor.GetRecordingEditors());
                }
                finally
                {
                    ShortcutEditor.CloseAllForExit();
                    _ = recordTask;
                }
            }
        }
        finally
        {
            WindowActivation.Set(prevSuppressed);
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    });

    [Fact]
    public void Stop_during_recording_review_reports_review_state_keeps_steps_and_saves_them() => RunOnUi(() =>
    {
        var (root, lib, saved, _) = RealLibraryWithShortcut("Review Target");
        try
        {
            _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            EditorResources.Ensure();
            using var th = new TestHost();
            th.Services.Library = lib;
            using (lib)
            {
                var stubHost = new StubRecordingHost
                {
                    ReviewOpen = true,
                    StepsToReturn = new[] { ActionInstance.Create("content.text", ("text", "reviewed step")).WithUid("rev1") },
                };
                var ctx = new EditorContext(th.Services, _registry, stubHost);
                var vm = new EditorViewModel(ctx, saved, isNew: false);
                var win = new ShortcutEditorWindow(vm);
                win.Register();
                var recordTask = win.RecordAsync();

                try
                {
                    Assert.Empty(ShortcutEditor.GetRunningEditorItems());
                    var recEntry = Assert.Single(ShortcutEditor.GetRecordingEditors());
                    Assert.Equal(saved.Id, recEntry.ShortcutId);
                    Assert.True(recEntry.WaitingForReview);

                    ShortcutEditor.StopAndInsertAllRecordings();
                    Assert.Equal(1, stubHost.StopCalls);
                    Assert.Empty(ShortcutEditor.GetRecordingEditors());
                    Assert.True(ShortcutEditor.TrySaveAllEditors(out var failures));
                    Assert.Empty(failures);

                    var reloaded = lib.GetById(saved.Id)!;
                    Assert.Contains(reloaded.Actions, a => a.Uid == "rev1");
                }
                finally
                {
                    ShortcutEditor.CloseAllForExit();
                    _ = recordTask;
                }
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    });

    [Fact]
    public void Shutdown_branch_wins_over_forceClosing_in_EditorCloseCoordinator()
    {
        var (root, lib, saved, _) = RealLibraryWithShortcut("Force Shutdown");
        try
        {
            using var th = new TestHost();
            th.Services.Library = lib;
            using (lib)
            {
                var draft = new Shortcut { Name = "Draft With ForceClosing" };
                var draftVm = new EditorViewModel(new EditorContext(th.Services, _registry), draft, isNew: true);
                _vms.Add(draftVm);
                draftVm.ApplyAiResult(Draft("Draft With ForceClosing"), isChange: false);

                var cancel = EditorCloseCoordinator.ShouldCancelClose(
                    forceClosing: true, isShuttingDown: true, commitName: () => { },
                    hasUnkeptDraft: () => draftVm.HasUnkeptDraft, hasUnsavedChanges: () => draftVm.HasUnsavedChanges,
                    isRunning: () => false, isRecording: () => false,
                    saveNow: draftVm.SaveNow, discardUnsaved: draftVm.DiscardUnsavedChanges, stopRun: draftVm.Stop,
                    stopRecording: null, insertRecorded: null,
                    askDraft: () => throw new InvalidOperationException("shutdown must not prompt"),
                    askSaveFailed: () => throw new InvalidOperationException("shutdown must not prompt"),
                    tellSaveFailed: () => throw new InvalidOperationException("shutdown must not prompt"),
                    askStopRunning: () => throw new InvalidOperationException("shutdown must not prompt"));

                Assert.False(cancel);
                Assert.NotNull(lib.GetById(draft.Id));
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }
}
