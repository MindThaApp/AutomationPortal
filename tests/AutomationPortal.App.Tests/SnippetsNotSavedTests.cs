using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>
/// While the text in the snippet editor couldn't be saved, a row's on/off switch saves the same file and can only fail: the switches are
/// off with that reason, and on again once Save again worked, the text was discarded, or the list can be saved.
/// </summary>
public class SnippetsNotSavedTests
{
    private const string NotSaved = "Not saved: snippets.json is open in another program.";

    private static SnippetsPageModel Page(string? readOnly = null, string? notSaved = null, bool unsaved = false) =>
        SnippetsPageStateModel.Evaluate(new SnippetsPageInput(3, 2, 3, false, true, readOnly, unsaved, notSaved));

    [Fact]
    public void Row_switches_work_when_nothing_is_wrong() => Assert.Null(Page().RowToggleReason);

    [Fact]
    public void After_a_failed_save_the_row_switches_are_off_with_its_reason()
    {
        var m = Page(notSaved: NotSaved, unsaved: true);
        Assert.Equal(NotSaved, m.RowToggleReason);
        Assert.True(m.EditorEnabled);   // the text itself stays in reach to save again or copy
    }

    [Fact]
    public void Save_again_that_works_or_discard_turns_them_on_again() =>
        // Both leave the page without the not-saved notice: what the page passes then.
        Assert.Null(Page(notSaved: null, unsaved: false).RowToggleReason);

    [Fact]
    public void A_library_that_can_not_be_saved_names_its_own_reason_first() =>
        Assert.Equal("locked", Page(readOnly: "locked", notSaved: NotSaved, unsaved: true).RowToggleReason);
}
