using AutomationPortal.Core;
using AutomationPortal.Triggers;

namespace AutomationPortal.App.Logic;

public enum AutomationEditOutcome { Saved, ChangedElsewhere, DeletedElsewhere }

/// <param name="Other">With <see cref="AutomationEditOutcome.ChangedElsewhere"/>: the automation as it is in the library now.</param>
/// <param name="CopyName">When another version was replaced: the name under which it was kept.</param>
public sealed record AutomationEditResult(AutomationEditOutcome Outcome, Automation? Other = null, string? CopyName = null);

/// <summary>
/// Saves what the automation sheet holds. The sheet can be open for minutes, so the automation may have changed or gone meanwhile: then
/// nothing is saved until the person has seen the other version, and that one is kept under its own name before it is replaced.
/// </summary>
public static class AutomationEdit
{
    /// <summary>
    /// True when nothing the sheet shows is different. Its last run, whether it is on, and a pause the app made by itself aren't edited there
    /// and come from the library's version.
    /// </summary>
    public static bool SameEdit(Automation a, Automation b) => Edited(a) == Edited(b);

    private static string Edited(Automation a)
    {
        var c = a.Clone();
        c.LastRun = null; c.PausedReason = null; c.Enabled = true;
        return AutomationPortalJson.Serialize(c);
    }

    /// <param name="overOther">True once the person has seen the other version and chose their own.</param>
    public static AutomationEditResult Save(IShortcutLibrary library, AutomationWizardState state, Guid shortcutId, Automation opened, bool overOther)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (library.Automations.FirstOrDefault(a => a.Id == opened.Id) is not { } latest) return new(AutomationEditOutcome.DeletedElsewhere);
            var same = SameEdit(latest, opened);
            if (!same && !overOther) return new(AutomationEditOutcome.ChangedElsewhere, latest);
            try
            {
                var edited = state.Build(shortcutId, latest);
                var replaced = same ? library.SaveAutomation(edited, latest, keepOther: false) : library.SaveAutomation(edited, opened, keepOther: true);
                return new(AutomationEditOutcome.Saved, CopyName: replaced?.CopyName);
            }
            catch (LibraryException ex) when (ex.ItemDeleted) { return new(AutomationEditOutcome.DeletedElsewhere); }
            catch (LibraryException ex) when (ex.ChangedMeanwhile && attempt < 3) { /* another PC's version was just read: look at that one */ }
        }
    }

    /// <summary>The automation in words, with everything the sheet can set, so two versions can be compared.</summary>
    public static string Describe(Automation a, TriggerRegistry triggers, ConditionRegistry conditions, IShortcutLibrary library)
    {
        var s = AutomationSentence.Build(a, triggers, conditions, library);
        var lines = new List<string> { string.Concat(s.Parts.Select(p => p.Text)).Trim() };
        if (s.ConditionsText.Length > 0) lines.Add(s.ConditionsText);
        lines.Add(Strings.Get(a.RunMode == RunMode.AskFirst ? "AutomationWizardWindow_AskMeFirstA" : "AutomationWizardWindow_RunItRightAway"));
        if (a.NotifyWhenRun) lines.Add(Strings.Get("AutomationWizardWindow_TellMeWhenIt"));
        if (a.CooldownSeconds > 0) lines.Add(PluralAgreement.Fix($"Don't run more than once every {a.CooldownSeconds / 60} minutes"));
        if (a.AllowFrequentRuns) lines.Add(Strings.Get("AutomationWizardWindow_DontPauseThisAutomation"));
        if (a.RunIfMissed) lines.Add(Strings.Get("AutomationWizardWindow_IfMissedRunWhen"));
        return string.Join("\n", lines.Select(l => "• " + l));
    }
}
