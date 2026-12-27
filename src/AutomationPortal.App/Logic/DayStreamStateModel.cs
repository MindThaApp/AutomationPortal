using System.Globalization;

namespace AutomationPortal.App.Logic;

/// <summary>What the day stream beside the launchpad is showing.</summary>
public enum DayStreamState
{
    /// <summary>The day's runs are being read.</summary>
    Loading,
    /// <summary>Nothing has ever run and nothing is scheduled for the day.</summary>
    NoRunsYet,
    /// <summary>Nothing ran on the day and nothing is scheduled for it.</summary>
    NothingScheduled,
    /// <summary>Runs on the day, nothing still to come.</summary>
    RunsOnly,
    /// <summary>Automations still to come, no runs yet on the day.</summary>
    UpcomingOnly,
    /// <summary>Runs and automations still to come.</summary>
    Both,
    /// <summary>The run history couldn't be read.</summary>
    HistoryUnavailable,
    /// <summary>The window is narrow: the stream is a 48 px rail of dots until it is opened.</summary>
    NarrowRail,
}

/// <summary>The one action that moves the stream on from its state.</summary>
public enum DayStreamAction { None, Retry, NewAutomation, AllHistory, Automations, Resume, OpenStream }

public sealed record DayStreamInput(
    bool Loading,
    /// <summary>Why the run history couldn't be read; null when it could.</summary>
    string? HistoryError,
    DateTime Day,
    DateTime Now,
    int Ran,
    int Upcoming,
    int Events,
    int EventsOn,
    bool AnyRunsEver,
    bool Paused,
    /// <summary>"Paused until 14:30", when paused.</summary>
    string? PauseText,
    bool Narrow,
    bool OverlayOpen,
    /// <summary>Why the automations can't be read or changed now (<see cref="LibraryPageStateModel.AwayReason"/>), or null.</summary>
    string? AutomationsAwayReason = null);

public sealed record DayStreamModel(
    DayStreamState State,
    string StatusLine,
    DayStreamAction Primary,
    string PrimaryLabel,
    string PrimaryTip,
    bool ShowList,
    bool ShowNowLine,
    bool ShowEmpty,
    string EmptyTitle,
    bool ShowErrorDetails,
    bool ShowEvents,
    bool ShowRail,
    bool ShowClose,
    bool CanGoBack,
    string BackTip,
    bool CanGoForward,
    string ForwardTip,
    string DayTitle,
    string DaySubtitle,
    /// <summary>False when the primary action can't work now; <see cref="PrimaryTip"/> then says why.</summary>
    bool PrimaryEnabled = true);

/// <summary>
/// The one state model of the day stream: each state has one status line naming its real cause, one primary action, and only the
/// controls that work in it. Pure, so every state is unit tested.
/// </summary>
public static class DayStreamStateModel
{
    /// <summary>How far the day arrows go back and ahead.</summary>
    public const int MaxDaysBack = 7, MaxDaysAhead = 7;

    /// <summary>Below this window width the stream folds into the rail.</summary>
    public const double NarrowBelow = 900;

    public static DayStreamModel Evaluate(DayStreamInput i)
    {
        var day = i.Day.Date;
        var today = i.Now.Date;
        var offset = (day - today).Days;
        var isToday = offset == 0;
        var isPast = offset < 0;
        var dayText = day.ToString("dddd d MMMM", CultureInfo.CurrentCulture);

        DayStreamState state;
        string status;
        if (i.Loading) { state = DayStreamState.Loading; status = Strings.Get(isToday ? "DayStream_Status_Loading" : "DayStream_Status_LoadingDay"); }
        else if (i.HistoryError is not null && !(offset > 0)) { state = DayStreamState.HistoryUnavailable; status = Strings.Get("DayStream_Status_HistoryUnavailable"); }
        else if (i.Ran > 0 && i.Upcoming > 0) { state = DayStreamState.Both; status = Strings.Format("DayStream_Status_Both", i.Ran, i.Upcoming); }
        else if (i.Ran > 0) { state = DayStreamState.RunsOnly; status = isToday ? Strings.Format("DayStream_Status_RunsOnly", i.Ran) : Strings.Format("DayStream_Status_PastRuns", i.Ran, dayText); }
        else if (i.Upcoming > 0) { state = DayStreamState.UpcomingOnly; status = isToday ? Strings.Format("DayStream_Status_UpcomingOnly", i.Upcoming) : Strings.Format("DayStream_Status_FutureSome", i.Upcoming, dayText); }
        else if (!i.AnyRunsEver && !isPast) { state = DayStreamState.NoRunsYet; status = Strings.Get("DayStream_Status_NoRunsYet"); }
        else
        {
            state = DayStreamState.NothingScheduled;
            status = isToday ? Strings.Get("DayStream_Status_NothingToday")
                : isPast ? Strings.Format("DayStream_Status_PastNone", dayText)
                : Strings.Format("DayStream_Status_FutureNone", dayText);
        }

        // A pause is the real reason nothing to come will run: it names itself and its fix wins.
        var pausedMatters = i.Paused && !isPast && state is DayStreamState.UpcomingOnly or DayStreamState.Both;
        if (pausedMatters) status = Strings.Format("DayStream_Status_Paused", i.PauseText ?? "");

        var primary = state switch
        {
            DayStreamState.Loading => DayStreamAction.None,
            DayStreamState.HistoryUnavailable => DayStreamAction.Retry,
            DayStreamState.NoRunsYet => DayStreamAction.NewAutomation,
            DayStreamState.NothingScheduled => isPast ? DayStreamAction.AllHistory : DayStreamAction.NewAutomation,
            DayStreamState.UpcomingOnly => DayStreamAction.Automations,
            _ => DayStreamAction.AllHistory,
        };
        if (pausedMatters) primary = DayStreamAction.Resume;

        var listable = !i.Loading && (i.Ran > 0 || i.Upcoming > 0);
        var showEmpty = !i.Loading && !listable && state != DayStreamState.HistoryUnavailable;
        var emptyTitle = isToday ? Strings.Get("DayStream_Empty_Today")
            : isPast ? Strings.Format("DayStream_Status_PastNone", dayText)
            : Strings.Format("DayStream_Status_FutureNone", dayText);

        // Narrow window: the rail carries the same honest line, and its one action opens the stream.
        var rail = i.Narrow && !i.OverlayOpen;
        if (rail)
        {
            state = DayStreamState.NarrowRail;
            primary = DayStreamAction.OpenStream;
        }

        var (label, tip) = Labels(primary);
        // With the automations unreadable, "nothing scheduled" isn't known: the cause is the line and the empty title, and "New automation" is off with it.
        var away = i.AutomationsAwayReason;
        if (away is not null && !isPast && state is DayStreamState.NothingScheduled or DayStreamState.NoRunsYet or DayStreamState.NarrowRail
            && !(i.Ran > 0 || i.Upcoming > 0) && !i.Loading && !(i.HistoryError is not null))
        {
            status = away;
            emptyTitle = away;
        }
        var primaryEnabled = !(away is not null && primary == DayStreamAction.NewAutomation);
        if (!primaryEnabled) tip = away!;
        return new DayStreamModel(
            state, status, primary, label, tip,
            ShowList: !rail && (listable || (state == DayStreamState.HistoryUnavailable && i.Upcoming > 0)),
            ShowNowLine: !rail && isToday && listable,
            ShowEmpty: !rail && showEmpty,
            EmptyTitle: emptyTitle,
            ShowErrorDetails: !rail && state == DayStreamState.HistoryUnavailable,
            ShowEvents: !rail && isToday && i.Events > 0,
            ShowRail: rail,
            ShowClose: i.Narrow && i.OverlayOpen,
            CanGoBack: !rail && offset > -MaxDaysBack,
            BackTip: Strings.Get(offset > -MaxDaysBack ? "DayStream_Back_Tip" : "DayStream_BackLimit_Tip"),
            CanGoForward: !rail && offset < MaxDaysAhead,
            ForwardTip: Strings.Get(offset < MaxDaysAhead ? "DayStream_Forward_Tip" : "DayStream_ForwardLimit_Tip"),
            DayTitle: offset switch
            {
                0 => Strings.Get("DayStream_Today"),
                -1 => Strings.Get("DayStream_Yesterday"),
                1 => Strings.Get("DayStream_Tomorrow"),
                _ => day.ToString("dddd", CultureInfo.CurrentCulture),
            },
            DaySubtitle: dayText,
            PrimaryEnabled: primaryEnabled);
    }

    public static (string Label, string Tip) Labels(DayStreamAction a) => a switch
    {
        DayStreamAction.Retry => (Strings.Get("DayStream_Action_Retry"), Strings.Get("DayStream_Action_Retry_Tip")),
        DayStreamAction.NewAutomation => (Strings.Get("DayStream_Action_New"), Strings.Get("DayStream_Action_New_Tip")),
        DayStreamAction.AllHistory => (Strings.Get("DayStream_Action_History"), Strings.Get("DayStream_Action_History_Tip")),
        DayStreamAction.Automations => (Strings.Get("DayStream_Action_Automations"), Strings.Get("DayStream_Action_Automations_Tip")),
        DayStreamAction.Resume => (Strings.Get("DayStream_Action_Resume"), Strings.Get("DayStream_Action_Resume_Tip")),
        DayStreamAction.OpenStream => (Strings.Get("DayStream_Action_Open"), Strings.Get("DayStream_Action_Open_Tip")),
        _ => ("", ""),
    };

    /// <summary>Change-detection key for an event automation row in the day stream.</summary>
    public static string EventRowSignature(string when, string shortcutName, ShortcutFamily? family, string? readOnlyReason)
        => string.Join("\u001f", when, shortcutName, family, readOnlyReason);
}
