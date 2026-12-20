namespace AutomationPortal.App.Logic;

/// <summary>Whether the UI Automation route that hands a shortcut to the day stream's drop exists.</summary>
public static class AutomationRoute
{
    /// <summary>Only with a throwaway data root together with <c>--show</c> (developer and test mode); a normal launch never has it.</summary>
    public static bool IsEnabled(bool customDataRoot, string? showArg) => customDataRoot && showArg is not null;
}
