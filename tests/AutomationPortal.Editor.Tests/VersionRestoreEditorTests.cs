using System.Windows.Threading;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using AutomationPortal.Editor;
using AutomationPortal.Editor.ViewModels;
using Xunit;

namespace AutomationPortal.Editor.Tests;

public class VersionRestoreEditorTests
{
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new System.Action(() => { }));

    private static (TestHost Host, Shortcut Saved, EditorViewModel Vm) Open()
    {
        var host = new TestHost();
        var s = new Shortcut { Name = "S" };
        s.Actions.Add(ActionInstance.Create("content.text", ("text", "x")));
        host.Library.Save(s);
        var vm = new EditorViewModel(new EditorContext(host.Services, ActionRegistry.CreateWithBuiltIns()), host.Library.GetById(s.Id)!.Clone(), isNew: false);
        return (host, s, vm);
    }

    private static void RestoreInLibrary(TestHost host, Guid id)
    {
        var restored = host.Library.GetById(id)!.Clone();
        restored.Actions.Add(ActionInstance.Create("content.text", ("text", "restored")));
        restored.Description = "restored";
        host.Library.Save(restored);
        Pump();
    }

    [Fact]
    public void ReloadFromLibrary_WithUnsavedChanges_AsksAndKeepsThemWhenDeclined()
    {
        var (host, s, vm) = Open();
        using var _ = host;
        vm.AutosavePaused = true;
        vm.Shortcut.Description = "unsaved edit";
        vm.MetadataEdited();
        RestoreInLibrary(host, s.Id);

        var asked = 0;
        Assert.False(vm.ReloadFromLibrary(() => { asked++; return false; }));
        Assert.Equal(1, asked);
        Assert.Equal("unsaved edit", vm.Shortcut.Description);
        Assert.Equal("restored", host.Library.GetById(s.Id)!.Description);

        Assert.True(vm.ReloadFromLibrary(() => { asked++; return true; }));
        Assert.Equal(2, asked);
        Assert.Equal("restored", vm.Shortcut.Description);
        Assert.Equal(2, vm.Doc.Actions.Count);

        vm.AutosavePaused = false;
        Assert.True(vm.SaveNow());
        Assert.Equal("restored", host.Library.GetById(s.Id)!.Description);
        vm.Detach();
    }

    [Fact]
    public void ReloadFromLibrary_WithoutChanges_DoesNotAsk()
    {
        var (host, s, vm) = Open();
        using var _ = host;
        RestoreInLibrary(host, s.Id);

        Assert.True(vm.ReloadFromLibrary(() => throw new InvalidOperationException("should not ask")));
        Assert.Equal("restored", vm.Shortcut.Description);
        vm.Detach();
    }

    [Fact]
    public void Saving_over_a_version_that_arrived_while_editing_puts_it_in_the_history()
    {
        using var host = new TestHost();
        using var lib = new JsonShortcutLibrary(host.Services.Paths, null, watch: false);
        host.Services.Library = lib;
        var s = new Shortcut { Name = "S" };
        lib.Save(s);
        s.Actions.Add(ActionInstance.Create("content.text", ("text", "x")));
        lib.Save(s);   // starts the merge window of the history
        var vm = new EditorViewModel(new EditorContext(host.Services, ActionRegistry.CreateWithBuiltIns()), lib.GetById(s.Id)!.Clone(), isNew: false);
        vm.AutosavePaused = true;
        vm.Shortcut.Description = "mine";
        vm.MetadataEdited();
        var theirs = lib.GetById(s.Id)!.Clone(); theirs.Description = "theirs";
        lib.Save(theirs);
        Pump();

        Assert.True(vm.SaveNow());
        Assert.Equal("mine", lib.GetById(s.Id)!.Description);
        Assert.Contains(lib.Versions.List(s.Id), v => lib.Versions.Read(v).Description == "theirs");
        var kept = lib.Versions.List(s.Id).Count;

        vm.Shortcut.Description = "mine again";
        vm.MetadataEdited();
        Assert.True(vm.SaveNow());
        Assert.Equal(kept, lib.Versions.List(s.Id).Count);   // its own edits don't fill the history
        vm.Detach();
    }

    [Fact]
    public void AutosavePaused_StopsTheTimerFromSaving()
    {
        var (host, s, vm) = Open();
        using var _ = host;
        vm.AutosavePaused = true;
        vm.Shortcut.Description = "stale";
        vm.MetadataEdited();

        var frame = new DispatcherFrame();
        var stop = new DispatcherTimer(TimeSpan.FromMilliseconds(800), DispatcherPriority.Normal, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        stop.Stop();

        Assert.NotEqual("stale", host.Library.GetById(s.Id)!.Description);
        vm.Detach();
    }
}
