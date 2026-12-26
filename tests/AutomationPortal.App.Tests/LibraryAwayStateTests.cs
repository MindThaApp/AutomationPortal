using AutomationPortal.App.Logic;
using AutomationPortal.App.Pages;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>
/// With the library locked, missing or not ready, no surface says "nothing yet": each names the cause (or leaves the line to the page that
/// does), and "New automation" is off with the reason. One case per state and surface; healthy is the control.
/// </summary>
public class LibraryAwayStateTests
{
    public enum Away { Healthy, Locked, Missing, HalfFilled, EmptyFolder }

    private const string LockedText = "snippets.json is open in another program, so it can't be read.";

    /// <summary>What the pages pass: what the library says, else the folder's state, through the one helper they all use.</summary>
    private static string? Reason(Away a) => a switch
    {
        Away.Healthy => LibraryPageStateModel.AwayReason(null, false, LibraryFolderState.Ready),
        Away.Locked => LibraryPageStateModel.AwayReason(LockedText, false, LibraryFolderState.Ready),
        Away.Missing => LibraryPageStateModel.AwayReason(null, true, LibraryFolderState.NotFound),
        Away.HalfFilled => LibraryPageStateModel.AwayReason(null, true, LibraryFolderState.ComingBack),
        _ => LibraryPageStateModel.AwayReason(null, true, LibraryFolderState.NotInFolder),
    };

    private static readonly string[] EmptyWording =
    {
        Strings.Get("Launchpad_Status_SnippetsNone"), Strings.Get("Launchpad_Status_NoShortcuts"), Strings.Get("Launchpad_Status_PinnedEmpty"),
        Strings.Get("DayStream_Empty_Today"), Strings.Get("DayStream_Status_NothingToday"), Strings.Get("DayStream_Status_NoRunsYet"),
        Strings.Get("LibraryPage_State_LibraryEmpty"),
    };

    public static IEnumerable<object[]> States() => Enum.GetValues<Away>().Select(a => new object[] { a });

    [Fact]
    public void The_reason_is_what_the_library_says_else_the_folder_state()
    {
        Assert.Null(Reason(Away.Healthy));
        Assert.Equal(LockedText, Reason(Away.Locked));
        Assert.Equal(LibraryPageStateModel.MissingTitle(LibraryFolderState.NotFound), Reason(Away.Missing));
        Assert.Equal(LibraryPageStateModel.MissingTitle(LibraryFolderState.ComingBack), Reason(Away.HalfFilled));
        Assert.Equal(LibraryPageStateModel.MissingTitle(LibraryFolderState.NotInFolder), Reason(Away.EmptyFolder));
    }

    [Theory]
    [MemberData(nameof(States))]
    public void Launchpad_shelves_name_the_cause_never_nothing_yet(Away a)
    {
        var why = Reason(a);
        foreach (var shelf in new[] { LaunchpadShelf.Pinned, LaunchpadShelf.All, LaunchpadShelf.Snippets })
        {
            var m = LaunchpadStateModel.Evaluate(new LaunchpadInput(shelf, true, 0, 0, 0, null, null, true, ShortcutsAwayReason: why, SnippetsAwayReason: why));
            if (why is null)
            {
                Assert.NotEqual(LaunchpadState.LibraryAway, m.State);
                Assert.Contains(m.StatusLine, EmptyWording);   // healthy and empty: the empty wording is true then
            }
            else
            {
                Assert.Equal(LaunchpadState.LibraryAway, m.State);
                Assert.Equal(why, m.StatusLine);
                Assert.DoesNotContain(m.StatusLine, EmptyWording);
                Assert.Equal(LaunchpadAction.None, m.PrimaryAction);
            }
        }
    }

    [Theory]
    [MemberData(nameof(States))]
    public void Day_stream_today_names_the_cause_and_new_automation_is_off_with_it(Away a)
    {
        var why = Reason(a);
        foreach (var anyRuns in new[] { false, true })
        {
            var now = new DateTime(2026, 12, 22, 10, 0, 0);
            var m = DayStreamStateModel.Evaluate(new DayStreamInput(false, null, now.Date, now, 0, 0, 0, 0, anyRuns, false, null, false, false, AutomationsAwayReason: why));
            Assert.Equal(DayStreamAction.NewAutomation, m.Primary);
            if (why is null)
            {
                Assert.True(m.PrimaryEnabled);
                Assert.Equal(Strings.Get("DayStream_Empty_Today"), m.EmptyTitle);
            }
            else
            {
                Assert.False(m.PrimaryEnabled);
                Assert.Equal(why, m.PrimaryTip);
                Assert.Equal(why, m.StatusLine);
                Assert.Equal(why, m.EmptyTitle);
                Assert.DoesNotContain(m.StatusLine, EmptyWording);
            }
        }
    }

    [Fact]
    public void Day_stream_past_days_still_say_what_ran_from_the_history()
    {
        var now = new DateTime(2026, 12, 22, 10, 0, 0);
        var m = DayStreamStateModel.Evaluate(new DayStreamInput(false, null, now.Date.AddDays(-1), now, 0, 0, 0, 0, true, false, null, false, false, AutomationsAwayReason: "away"));
        Assert.Equal(DayStreamAction.AllHistory, m.Primary);
        Assert.True(m.PrimaryEnabled);
        Assert.NotEqual("away", m.StatusLine);
    }

    [Theory]
    [MemberData(nameof(States))]
    public void Snippets_and_automations_pages_name_the_cause(Away a)
    {
        var why = Reason(a);
        var s = SnippetsPageStateModel.Evaluate(new SnippetsPageInput(0, 0, 0, false, false, why));
        var au = AutomationsPageStateModel.Evaluate(new AutomationsPageInput(0, 0, 0, false, null, DateTimeOffset.Now, null, why));
        if (why is null)
        {
            Assert.True(s.CanChange);
            Assert.True(au.CanChange);
            return;
        }
        Assert.Equal(why, s.StatusLine);
        Assert.False(s.ShowEmptyState);
        Assert.False(s.CanChange);
        Assert.Equal(why, au.StatusLine);
        Assert.False(au.ShowEmptyState);
        Assert.False(au.CanChange);
    }

    [Theory]
    [MemberData(nameof(States))]
    public void Library_page_names_the_cause(Away a)
    {
        var why = Reason(a);
        var missing = a is Away.Missing or Away.HalfFilled or Away.EmptyFolder;
        var state = a switch { Away.Missing => LibraryFolderState.NotFound, Away.HalfFilled => LibraryFolderState.ComingBack, Away.EmptyFolder => LibraryFolderState.NotInFolder, _ => LibraryFolderState.Ready };
        foreach (var page in new[] { AppPage.Library, AppPage.Pinned })
        {
            var m = LibraryPageStateModel.Evaluate(new LibraryPageInput(page, null, 0, 0, 0, 0, true, null, 0, false,
                LibraryMissing: missing, ReadOnlyReason: a == Away.Locked ? LockedText : null, FolderState: state));
            if (why is null)
            {
                Assert.True(m.CanCreateShortcut);
                continue;
            }
            Assert.Equal(why, m.StatusLine);
            Assert.DoesNotContain(m.StatusLine, EmptyWording);
            Assert.False(m.CanCreateShortcut);
            Assert.Equal(why, m.CreateDisabledTooltip);
        }
    }
}
