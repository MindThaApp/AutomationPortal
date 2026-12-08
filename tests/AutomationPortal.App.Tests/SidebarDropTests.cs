using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

public class SidebarDropTests
{
    [Fact]
    public void TryParseShortcutId_accepts_valid_guid_string_and_rejects_invalid_payloads()
    {
        var id = Guid.NewGuid();
        Assert.True(SidebarDrop.TryParseShortcutId(id.ToString(), out var parsed));
        Assert.Equal(id, parsed);

        Assert.False(SidebarDrop.TryParseShortcutId("not-a-guid", out _));
        Assert.False(SidebarDrop.TryParseShortcutId(null, out _));
        Assert.False(SidebarDrop.TryParseShortcutId(42, out _));
    }

    [Fact]
    public void Dropping_onto_all_shortcuts_unfiles_from_folder_and_preserves_pin()
    {
        var folderId = Guid.NewGuid();
        var original = new Shortcut { Name = "Daily", FolderId = folderId, Pinned = true };

        var updated = SidebarDrop.ApplyDrop(original, SidebarDropKind.AllShortcuts);

        Assert.NotNull(updated);
        Assert.Null(updated!.FolderId);
        Assert.True(updated.Pinned);
        Assert.Equal(folderId, original.FolderId);
    }

    [Fact]
    public void Dropping_already_unfiled_shortcut_onto_all_shortcuts_is_noop()
    {
        var original = new Shortcut { Name = "Root", FolderId = null };
        Assert.Null(SidebarDrop.ApplyDrop(original, SidebarDropKind.AllShortcuts));
    }

    [Fact]
    public void Dropping_onto_pinned_sets_pinned_without_clearing_folder()
    {
        var folderId = Guid.NewGuid();
        var original = new Shortcut { Name = "Desk", FolderId = folderId, Pinned = false };

        var updated = SidebarDrop.ApplyDrop(original, SidebarDropKind.Pinned);

        Assert.NotNull(updated);
        Assert.True(updated!.Pinned);
        Assert.Equal(folderId, updated.FolderId);
        Assert.False(original.Pinned);
    }

    [Fact]
    public void Dropping_already_pinned_shortcut_onto_pinned_is_noop()
    {
        var original = new Shortcut { Name = "Desk", Pinned = true };
        Assert.Null(SidebarDrop.ApplyDrop(original, SidebarDropKind.Pinned));
    }

    [Fact]
    public void Dropping_onto_folder_moves_shortcut_only_when_folder_differs()
    {
        var f1 = Guid.NewGuid();
        var f2 = Guid.NewGuid();
        var original = new Shortcut { Name = "Clean", FolderId = f1, Pinned = true };

        Assert.Null(SidebarDrop.ApplyDrop(original, SidebarDropKind.Folder, f1));

        var moved = SidebarDrop.ApplyDrop(original, SidebarDropKind.Folder, f2);
        Assert.NotNull(moved);
        Assert.Equal(f2, moved!.FolderId);
        Assert.True(moved.Pinned);
    }

    [Fact]
    public void Navigation_drop_tooltips_are_populated()
    {
        Assert.False(string.IsNullOrWhiteSpace(Strings.Get("MainWindow_AllShortcuts_Tip")));
        Assert.False(string.IsNullOrWhiteSpace(Strings.Get("MainWindow_Pinned_Tip")));
        Assert.False(string.IsNullOrWhiteSpace(Strings.Get("MainWindow_Folder_Tip")));
    }
}
