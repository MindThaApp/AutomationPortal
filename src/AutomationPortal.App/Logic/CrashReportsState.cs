using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>What the crash report switch in Settings and in the welcome shows. Pure, so every state can be tested.</summary>
/// <param name="IsOn">Where the switch stands.</param>
/// <param name="IsEnabled">Whether it can be used now.</param>
/// <param name="Reason">The line in Settings that says why reports are off without the user having chosen that; null when there is nothing to explain.</param>
/// <param name="DisabledReason">Tooltip and help text of the disabled switch.</param>
/// <param name="WelcomeDecides">Whether the welcome may tick the switch by itself and save it untouched, as on a normal first run.</param>
public sealed record CrashReportsState(bool IsOn, bool IsEnabled, string? Reason, string? DisabledReason, bool WelcomeDecides)
{
    public static CrashReportsState For(CrashChoiceProblem problem, bool sendCrashReports)
    {
        switch (problem)
        {
            case CrashChoiceProblem.CantOpen:
                var reason = Strings.Get("SettingsPage_CrashReports_Reason_CantOpen");
                return new(IsOn: false, IsEnabled: false, reason, reason, WelcomeDecides: false);
            case CrashChoiceProblem.DamagedOrMissing:
                return new(IsOn: false, IsEnabled: true, Strings.Get("SettingsPage_CrashReports_Reason_Damaged"), DisabledReason: null, WelcomeDecides: false);
            default:
                return new(sendCrashReports, IsEnabled: true, Reason: null, DisabledReason: null, WelcomeDecides: true);
        }
    }

    public static CrashReportsState For(AppSettings settings) => For(settings.CrashChoiceProblem, settings.SendCrashReports);
}
