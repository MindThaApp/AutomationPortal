namespace AutomationPortal.App.Logic;

/// <summary>What Enter does in Quick Run.</summary>
public enum QuickRunEnterAction
{
    /// <summary>Not an Enter this decision covers (the caller handles it).</summary>
    None,
    /// <summary>Run the selected shortcut.</summary>
    Run,
    /// <summary>Open the selected shortcut in the editor.</summary>
    Edit,
    /// <summary>Peek at the selected shortcut; nothing runs.</summary>
    Peek,
    /// <summary>The key is used up and nothing happens (Shift+Enter when there is nothing to peek at).</summary>
    Ignore,
}

/// <summary>The decision for Enter in Quick Run. Shift+Enter never runs anything, whatever the state.</summary>
public static class QuickRunEnterKey
{
    /// <param name="shift">Shift is held.</param>
    /// <param name="control">Ctrl is held.</param>
    /// <param name="hasShortcutRow">The selected row is a shortcut.</param>
    /// <param name="inputLocked">The row is locked to type input for it (Peek has no input to give it).</param>
    public static QuickRunEnterAction Decide(bool shift, bool control, bool hasShortcutRow, bool inputLocked)
    {
        if (shift) return !control && hasShortcutRow && !inputLocked ? QuickRunEnterAction.Peek : QuickRunEnterAction.Ignore;
        if (control && hasShortcutRow) return QuickRunEnterAction.Edit;
        return QuickRunEnterAction.Run;
    }
}
