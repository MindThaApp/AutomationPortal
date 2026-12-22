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
                    hasUnkeptDraft: vm.HasUnkeptDraft, hasUnsavedChanges: vm.HasUnsavedChanges,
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
                        hasUnkeptDraft: existingVm.HasUnkeptDraft, hasUnsavedChanges: existingVm.HasUnsavedChanges,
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
                        hasUnkeptDraft: vm.HasUnkeptDraft, hasUnsavedChanges: vm.HasUnsavedChanges,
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
                    hasUnkeptDraft: vm.HasUnkeptDraft, hasUnsavedChanges: vm.HasUnsavedChanges,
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
                    hasUnkeptDraft: vm.HasUnkeptDraft, hasUnsavedChanges: vm.HasUnsavedChanges,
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
                        hasUnkeptDraft: vm.HasUnkeptDraft, hasUnsavedChanges: vm.HasUnsavedChanges,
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
            hasUnkeptDraft: false, hasUnsavedChanges: false,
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
            hasUnkeptDraft: false, hasUnsavedChanges: false,
            isRunning: false, isRecording: true,
            saveNow: () => true, discardUnsaved: () => { }, stopRun: () => stopped = true,
            askDraft: () => throw new InvalidOperationException("not a draft"),
            askSaveFailed: () => throw new InvalidOperationException("not dirty"),
            tellSaveFailed: () => { },
            askStopRunning: () => true);
        Assert.False(allowStop);
        Assert.True(stopped);
    }

    [Fact]
    public void ShortcutEditor_open_window_registry_reports_unsaved_and_handles_locked_file_on_TrySaveAllEditors()
    {
        Exception? staError = null;
        var thread = new Thread(() =>
        {
            try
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
            }
            catch (Exception ex) { staError = ex; }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (staError is not null) throw new Xunit.Sdk.XunitException(staError.ToString());
    }
}
