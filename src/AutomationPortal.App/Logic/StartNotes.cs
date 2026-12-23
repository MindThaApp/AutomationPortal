using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>What the app notes in its settings by itself while it starts: the version What's new was shown for, and that the welcome was shown.</summary>
/// <param name="tell">Shows the user a message: once, when the first of these couldn't be saved.</param>
public sealed class StartNotes(ISettingsStore settings, Action<string> tell)
{
    private bool _told;

    public void Note(Action<AppSettings> change)
    {
        if (WaitingSettings.Note(settings, change) || _told) return;
        _told = true;
        tell(Strings.Get("SettingsPage_File_CantSave"));
    }

    /// <summary>Decides whether What's new opens, and records the version.</summary>
    public WhatsNewPlan AfterUpdate(Version current, bool welcomeShowing, bool background, bool customDataRoot, Func<Version, bool> hasContent)
    {
        var s = settings.Current;
        var plan = WhatsNew.Plan(s.WhatsNewSeenVersion, current, s.WelcomeShown, welcomeShowing, background, customDataRoot, hasContent);
        if (plan.ContentMissing) AppLog.Write("What's new: no content for version " + current + "; not shown");
        if (plan.RecordVersion is { } v) Note(x => x.WhatsNewSeenVersion = v);
        return plan;
    }
}
