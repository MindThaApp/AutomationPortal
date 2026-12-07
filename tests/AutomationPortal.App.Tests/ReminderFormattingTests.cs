using System.Globalization;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class ReminderFormattingTests
{
    private static readonly CultureInfo EnUs = CultureInfo.GetCultureInfo("en-US");

    [Theory]
    [InlineData(0, "Reminders")]
    [InlineData(-1, "Reminders")]
    [InlineData(1, "Reminders (1)")]
    [InlineData(7, "Reminders (7)")]
    public void ButtonLabel_FormatsCountCorrectly(int count, string expected)
    {
        Assert.Equal(expected, ReminderFormatting.ButtonLabel(count));
    }

    [Fact]
    public void FormatTitle_FallsBackWhenBlankOrWhitespace()
    {
        Assert.Equal("Reminder", ReminderFormatting.FormatTitle(new Reminder { Title = "" }));
        Assert.Equal("Reminder", ReminderFormatting.FormatTitle(new Reminder { Title = "   " }));
        Assert.Equal("Stand up", ReminderFormatting.FormatTitle(new Reminder { Title = "  Stand up  " }));
    }

    [Fact]
    public void FormatDueTime_CoversOverdueSubMinuteMinutesTodayTomorrowAndFuture()
    {
        var now = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero).ToLocalTime();

        Assert.Equal("Due now", ReminderFormatting.FormatDueTime(now, now, culture: EnUs));
        Assert.Equal("Due now", ReminderFormatting.FormatDueTime(now.AddMinutes(-3), now, culture: EnUs));
        Assert.Equal("In less than a minute", ReminderFormatting.FormatDueTime(now.AddSeconds(30), now, culture: EnUs));

        var inFifteen = ReminderFormatting.FormatDueTime(now.AddMinutes(15), now, culture: EnUs);
        Assert.StartsWith("In 15 min · ", inFifteen);

        var laterToday = ReminderFormatting.FormatDueTime(now.AddHours(3), now, culture: EnUs);
        Assert.StartsWith("Today at ", laterToday);

        var tomorrow = ReminderFormatting.FormatDueTime(now.AddDays(1).AddHours(2), now, culture: EnUs);
        Assert.StartsWith("Tomorrow at ", tomorrow);

        var nextWeek = ReminderFormatting.FormatDueTime(now.AddDays(5), now, culture: EnUs);
        Assert.DoesNotContain("Today", nextWeek);
        Assert.DoesNotContain("Tomorrow", nextWeek);
    }

    [Fact]
    public void BuildDetailLine_IncludesShortcutNameDeletedNoticeAndSilentFlag()
    {
        var now = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero).ToLocalTime();
        var linked = new Reminder
        {
            Title = "Focus done",
            When = now.AddMinutes(20),
            ShortcutIdToRun = Guid.NewGuid(),
            Sound = false,
        };

        var withName = ReminderFormatting.BuildDetailLine(linked, now, "End Focus", culture: EnUs);
        Assert.Contains("In 20 min · ", withName);
        Assert.Contains("Runs \"End Focus\"", withName);
        Assert.Contains("Silent", withName);

        var missing = ReminderFormatting.BuildDetailLine(linked, now, null, culture: EnUs);
        Assert.Contains("Linked shortcut was deleted", missing);
        Assert.Contains("Silent", missing);
    }

    [Fact]
    public void BuildRows_SortsSoonestFirst_AndMarksOverdueAndTrimsBody()
    {
        var now = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero).ToLocalTime();
        var sid = Guid.NewGuid();
        var rLate = new Reminder { Title = "Later", Body = "   ", When = now.AddHours(2), Sound = true };
        var rDue = new Reminder { Title = "Overdue", Body = "  Check oven  ", When = now.AddMinutes(-2), ShortcutIdToRun = sid, Sound = true };
        var rSoon = new Reminder { Title = "Soon", When = now.AddMinutes(5), Sound = false };

        var rows = ReminderFormatting.BuildRows(
            new[] { rLate, rDue, rSoon },
            now,
            id => id == sid ? "Timer Done" : null,
            culture: EnUs);

        Assert.Equal(3, rows.Count);
        Assert.Equal("Overdue", rows[0].Title);
        Assert.True(rows[0].IsOverdue);
        Assert.Equal("Check oven", rows[0].Body);
        Assert.Contains("Runs \"Timer Done\"", rows[0].Detail);

        Assert.Equal("Soon", rows[1].Title);
        Assert.False(rows[1].IsOverdue);
        Assert.Null(rows[1].Body);
        Assert.Contains("Silent", rows[1].Detail);

        Assert.Equal("Later", rows[2].Title);
        Assert.Null(rows[2].Body);
    }

    [Fact]
    public void CustomLocalizedStrings_AreHonored()
    {
        var custom = new ReminderFormatStrings(
            DefaultTitle: "Erinnerung",
            DueNow: "Jetzt fällig",
            ButtonEmpty: "Erinnerungen",
            ButtonCountFormat: "Erinnerungen ({0})");

        Assert.Equal("Erinnerungen", ReminderFormatting.ButtonLabel(0, custom));
        Assert.Equal("Erinnerungen (3)", ReminderFormatting.ButtonLabel(3, custom));
        Assert.Equal("Erinnerung", ReminderFormatting.FormatTitle(new Reminder { Title = "" }, custom));
        Assert.Equal("Jetzt fällig", ReminderFormatting.FormatDueTime(DateTimeOffset.Now.AddSeconds(-1), DateTimeOffset.Now, custom));
    }
}
