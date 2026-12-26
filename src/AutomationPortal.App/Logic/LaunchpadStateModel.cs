namespace AutomationPortal.App.Logic;

/// <summary>The four shelves of the launchpad, in the order of the switcher (Ctrl+1 to Ctrl+4).</summary>
public enum LaunchpadShelf { Pinned, All, Snippets, Gallery }

public enum LaunchpadState
{
    /// <summary>The library hasn't been read yet.</summary>
    Loading,
    /// <summary>A search is active on a shelf of shortcuts.</summary>
    Searching,
    /// <summary>No shortcuts at all.</summary>
    NoShortcuts,
    /// <summary>Pinned shelf, shortcuts exist but none is pinned.</summary>
    PinnedEmpty,
    /// <summary>Pinned or All with shortcuts to show, nothing selected.</summary>
    Ready,
    /// <summary>Pinned or All with a shortcut selected.</summary>
    Selected,
    SnippetsShelf,
    GalleryShelf,
    /// <summary>The shelf's part of the library can't be read or changed now (locked, missing, not ready): the line names the cause.</summary>
    LibraryAway,
}

/// <summary>The one action that fixes the state. The hosted page shows its button (its empty state or header), so the launchpad doesn't draw a second one; None on Snippets and Gallery, which keep their own.</summary>
public enum LaunchpadAction { None, ClearSearch, ShowAll, BrowseGallery }

public sealed record LaunchpadInput(
    LaunchpadShelf Shelf,
    bool LibraryLoaded,
    int TotalCount,
    int PinnedCount,
    int SnippetCount,
    string? SearchQuery,
    string? SelectedName,
    bool AiReady,
    /// <summary>Why the shortcuts can't be shown or changed now (<see cref="LibraryPageStateModel.AwayReason"/>), or null.</summary>
    string? ShortcutsAwayReason = null,
    /// <summary>The same for the snippets.</summary>
    string? SnippetsAwayReason = null);

public sealed record LaunchpadModel(
    LaunchpadState State,
    string StatusLine,
    LaunchpadAction PrimaryAction,
    bool DescribeAvailable,
    string? DescribeDisabledReason,
    bool ShelfHoldsShortcuts);

/// <summary>
/// The launchpad's one state model: which shelf, what is selected, whether a search is on, whether AI is set up. Every state has one honest
/// status line, one primary action that fixes it, and only the controls that work in it (the rest carry a reason).
/// </summary>
public static class LaunchpadStateModel
{
    public static LaunchpadModel Evaluate(LaunchpadInput i)
    {
        var holds = i.Shelf is LaunchpadShelf.Pinned or LaunchpadShelf.All;
        var query = i.SearchQuery?.Trim();
        var searching = holds && !string.IsNullOrEmpty(query);
        var hasSelection = holds && !string.IsNullOrWhiteSpace(i.SelectedName);

        // The ask bar: Describe it needs AI. When it isn't set up the suggestion stays, with its reason, and opens the set-up sheet.
        var (describeAvailable, describeReason) = Describe(i.AiReady);

        LaunchpadState state;
        string status;
        var action = LaunchpadAction.None;

        if (!i.LibraryLoaded)
        {
            state = LaunchpadState.Loading;
            status = Strings.Get("Launchpad_Status_Loading");
        }
        else if (i.Shelf == LaunchpadShelf.Snippets && i.SnippetsAwayReason is { } snippetsAway)
        {
            state = LaunchpadState.LibraryAway;
            status = snippetsAway;
        }
        else if (holds && i.ShortcutsAwayReason is { } shortcutsAway)
        {
            // Never "no shortcuts yet" or "nothing pinned" when the library couldn't be read: the cause, and the page's banner, say what helps.
            state = LaunchpadState.LibraryAway;
            status = shortcutsAway;
        }
        else if (i.Shelf == LaunchpadShelf.Snippets)
        {
            state = LaunchpadState.SnippetsShelf;
            status = i.SnippetCount == 0
                ? Strings.Get("Launchpad_Status_SnippetsNone")
                : Strings.Format("Launchpad_Status_Snippets", i.SnippetCount);
        }
        else if (i.Shelf == LaunchpadShelf.Gallery)
        {
            state = LaunchpadState.GalleryShelf;
            status = Strings.Get("Launchpad_Status_Gallery");
        }
        else if (searching)
        {
            state = LaunchpadState.Searching;
            status = Strings.Format("Launchpad_Status_Searching", query!);
            action = LaunchpadAction.ClearSearch;
        }
        else if (i.TotalCount == 0)
        {
            state = LaunchpadState.NoShortcuts;
            status = Strings.Get("Launchpad_Status_NoShortcuts");
            action = LaunchpadAction.BrowseGallery;
        }
        else if (i.Shelf == LaunchpadShelf.Pinned && i.PinnedCount == 0)
        {
            state = LaunchpadState.PinnedEmpty;
            status = Strings.Get("Launchpad_Status_PinnedEmpty");
            action = LaunchpadAction.ShowAll;
        }
        else if (hasSelection)
        {
            state = LaunchpadState.Selected;
            status = Strings.Format("Launchpad_Status_Selected", i.SelectedName!);
        }
        else
        {
            state = LaunchpadState.Ready;
            status = Strings.Get("Launchpad_Status_Ready");
        }

        return new LaunchpadModel(state, status, action, describeAvailable, describeReason, holds);
    }

    /// <summary>Whether the ask bar's "Describe it" works now, and if not, why (it then opens the AI set-up sheet instead).</summary>
    public static (bool Available, string? Reason) Describe(bool aiReady) =>
        aiReady ? (true, null) : (false, Strings.Get("Launchpad_DescribeNeedsAi_Tip"));

    /// <summary>The shelf for Ctrl+1 to Ctrl+4 (digit 1 to 4), or null.</summary>
    public static LaunchpadShelf? ShelfForDigit(int digit) => digit is >= 1 and <= 4 ? (LaunchpadShelf)(digit - 1) : null;

    public static int DigitFor(LaunchpadShelf shelf) => (int)shelf + 1;
}
