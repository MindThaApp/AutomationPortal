using System.Globalization;
using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>Localized wording used to format upcoming reminders and timers.</summary>
public sealed record ReminderFormatStrings(
    string DefaultTitle = "Reminder",
    string DueNow = "Due now",
    string InLessThanMinute = "In less than a minute",
    string InMinutesFormat = "In {0} min · {1}",
    string TodayAtFormat = "Today at {0}",
    string TomorrowAtFormat = "Tomorrow at {0}",
    string RunsShortcutFormat = "Runs \"{0}\"",
    string ShortcutDeleted = "Linked shortcut was deleted",
    string Silent = "Silent",
    string ButtonEmpty = "Reminders",
    string ButtonCountFormat = "Reminders ({0})")
{
    public static ReminderFormatStrings FromResources() => new(
        DefaultTitle: Strings.Get("RemindersDialog_DefaultTitle"),
        DueNow: Strings.Get("RemindersDialog_DueNow"),
        InLessThanMinute: Strings.Get("RemindersDialog_InLessThanMinute"),
        InMinutesFormat: Strings.Get("RemindersDialog_InMinutes"),
        TodayAtFormat: Strings.Get("RemindersDialog_TodayAt"),
        TomorrowAtFormat: Strings.Get("RemindersDialog_TomorrowAt"),
        RunsShortcutFormat: Strings.Get("RemindersDialog_RunsShortcut"),
        ShortcutDeleted: Strings.Get("RemindersDialog_ShortcutDeleted"),
        Silent: Strings.Get("RemindersDialog_Silent"),
        ButtonEmpty: Strings.Get("AutomationsPage_Reminders"),
        ButtonCountFormat: Strings.Get("AutomationsPage_RemindersCount"));
}

/// <summary>Display-ready row for a scheduled reminder or timer.</summary>
public sealed record ReminderRowModel(
    Guid Id,
    string Title,
    string? Body,
    string Detail,
    bool IsOverdue,
    DateTimeOffset When);

/// <summary>Pure formatting and sorting logic for upcoming reminders and timers.</summary>
public static class ReminderFormatting
{
    public static string ButtonLabel(int count, ReminderFormatStrings? strings = null)
    {
        var s = strings ?? new ReminderFormatStrings();
        return count > 0 ? string.Format(CultureInfo.CurrentCulture, s.ButtonCountFormat, count) : s.ButtonEmpty;
    }

    public static string FormatTitle(Reminder reminder, ReminderFormatStrings? strings = null)
    {
        var s = strings ?? new ReminderFormatStrings();
        var title = reminder.Title?.Trim();
        return string.IsNullOrEmpty(title) ? s.DefaultTitle : title;
    }

    public static string FormatDueTime(
        DateTimeOffset when,
        DateTimeOffset now,
        ReminderFormatStrings? strings = null,
        CultureInfo? culture = null)
    {
        var s = strings ?? new ReminderFormatStrings();
        var ci = culture ?? CultureInfo.CurrentCulture;
        var remaining = when - now;
        if (remaining <= TimeSpan.Zero) return s.DueNow;

        var localWhen = when.ToLocalTime();
        var localNow = now.ToLocalTime();
        var timeText = localWhen.ToString("t", ci);

        if (remaining < TimeSpan.FromMinutes(1)) return s.InLessThanMinute;
        if (remaining < TimeSpan.FromHours(1))
        {
            var minutes = Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes));
            return string.Format(ci, s.InMinutesFormat, minutes, timeText);
        }

        if (localWhen.Date == localNow.Date)
            return string.Format(ci, s.TodayAtFormat, timeText);
        if (localWhen.Date == localNow.Date.AddDays(1))
            return string.Format(ci, s.TomorrowAtFormat, timeText);

        return localWhen.ToString("g", ci);
    }

    public static string BuildDetailLine(
        Reminder reminder,
        DateTimeOffset now,
        string? shortcutName,
        ReminderFormatStrings? strings = null,
        CultureInfo? culture = null)
    {
        var s = strings ?? new ReminderFormatStrings();
        var ci = culture ?? CultureInfo.CurrentCulture;
        var parts = new List<string> { FormatDueTime(reminder.When, now, s, ci) };

        if (reminder.ShortcutIdToRun is not null)
        {
            parts.Add(!string.IsNullOrWhiteSpace(shortcutName)
                ? string.Format(ci, s.RunsShortcutFormat, shortcutName.Trim())
                : s.ShortcutDeleted);
        }

        if (!reminder.Sound) parts.Add(s.Silent);
        return string.Join(" · ", parts);
    }

    public static IReadOnlyList<ReminderRowModel> BuildRows(
        IEnumerable<Reminder> reminders,
        DateTimeOffset now,
        Func<Guid, string?> resolveShortcutName,
        ReminderFormatStrings? strings = null,
        CultureInfo? culture = null)
    {
        var s = strings ?? new ReminderFormatStrings();
        var ci = culture ?? CultureInfo.CurrentCulture;
        return reminders
            .OrderBy(r => r.When)
            .ThenBy(r => r.Title ?? "", StringComparer.CurrentCultureIgnoreCase)
            .Select(r =>
            {
                var body = string.IsNullOrWhiteSpace(r.Body) ? null : r.Body.Trim();
                var shortcutName = r.ShortcutIdToRun is { } sid ? resolveShortcutName(sid) : null;
                return new ReminderRowModel(
                    Id: r.Id,
                    Title: FormatTitle(r, s),
                    Body: body,
                    Detail: BuildDetailLine(r, now, shortcutName, s, ci),
                    IsOverdue: r.When <= now,
                    When: r.When);
            })
            .ToList();
    }
}
