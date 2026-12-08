using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>Navigation-pane drop destinations that accept dragged shortcuts.</summary>
public enum SidebarDropKind
{
    AllShortcuts,
    Pinned,
    Folder,
}

/// <summary>Parses shortcut drag payloads and computes folder/pin updates for navigation-pane drops.</summary>
public static class SidebarDrop
{
    /// <summary>Parses a dragged shortcut ID string into a <see cref="Guid"/>.</summary>
    public static bool TryParseShortcutId(object? payload, out Guid shortcutId)
    {
        if (payload is string id && Guid.TryParse(id, out shortcutId)) return true;
        shortcutId = Guid.Empty;
        return false;
    }

    /// <summary>
    /// Returns a cloned shortcut updated for a drop onto All Shortcuts (unfiles from folders),
    /// Pinned (pins without changing its folder), or a folder; or null when already in that state.
    /// </summary>
    public static Shortcut? ApplyDrop(Shortcut shortcut, SidebarDropKind kind, Guid? folderId = null)
    {
        ArgumentNullException.ThrowIfNull(shortcut);
        var changed = kind switch
        {
            SidebarDropKind.AllShortcuts => shortcut.FolderId is not null,
            SidebarDropKind.Pinned => !shortcut.Pinned,
            SidebarDropKind.Folder => shortcut.FolderId != folderId,
            _ => false,
        };
        if (!changed) return null;

        var copy = shortcut.Clone();
        switch (kind)
        {
            case SidebarDropKind.AllShortcuts:
                copy.FolderId = null;
                break;
            case SidebarDropKind.Pinned:
                copy.Pinned = true;
                break;
            case SidebarDropKind.Folder:
                copy.FolderId = folderId;
                break;
        }
        return copy;
    }
}
