namespace AutomationPortal.App.Logic;

/// <summary>Which shelf chips show their label.</summary>
public enum ShelfLabels
{
    /// <summary>Every chip: icon, label and count.</summary>
    All,
    /// <summary>Only the lit shelf names itself; the others are icon and count (their names stay in the tooltip and for screen readers).</summary>
    SelectedOnly,
    /// <summary>Icons and counts only.</summary>
    None,
}

/// <summary>
/// The shelf switcher in a narrow window: it keeps every label while they fit, then only the lit shelf's label, then icons and counts,
/// so a name is never cut off mid-word ("Galle").
/// </summary>
public static class ShelfPillFit
{
    /// <param name="available">Width the switcher may take (the header's width).</param>
    /// <param name="widthAll">Its width with every label.</param>
    /// <param name="widthSelectedOnly">Its width with only the lit shelf's label.</param>
    public static ShelfLabels Fit(double available, double widthAll, double widthSelectedOnly)
    {
        if (available <= 0 || widthAll <= available) return ShelfLabels.All;   // not laid out yet, or it all fits
        return widthSelectedOnly <= available ? ShelfLabels.SelectedOnly : ShelfLabels.None;
    }
}
