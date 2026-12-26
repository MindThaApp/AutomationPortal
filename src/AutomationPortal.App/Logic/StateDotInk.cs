namespace AutomationPortal.App.Logic;

/// <summary>
/// The mark drawn on a state dot (Day Stream rows and rail, Peek steps, tile result badges) depends on the dot's fill: the status colours are light in Dark,
/// so their tick is dark there; the secondary-text fill is near white in Dark, so its mark takes the window colour; the identity fill pairs with the
/// Now bubble's text. Every other fill (family squares, category colours) keeps the chip foreground.
/// </summary>
public static class StateDotInk
{
    public static string ForFill(string fillKey) => fillKey switch
    {
        "FlowSuccessBrush" or "FlowFailBrush" or "DsCautionBrush" => "FlowOnStatusBrush",
        "FlowIdentityBrush" => "FlowNowBubbleTextBrush",
        "DsTextSecondaryBrush" => "DsWindowBrush",
        _ => "FlowChipForeground",
    };
}
