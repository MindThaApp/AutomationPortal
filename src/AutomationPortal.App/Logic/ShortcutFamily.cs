using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>The three colour families of the launchpad: what a shortcut touches.</summary>
public enum ShortcutFamily
{
    /// <summary>Files and documents: some step creates or changes files (the same rule as the "Changes files" badge).</summary>
    Files,
    /// <summary>Text and clipboard: only works on text, the clipboard or AI answers.</summary>
    Text,
    /// <summary>The PC, apps and the web: everything else.</summary>
    Pc,
}

/// <summary>Works out a shortcut's family from the steps it has. Colour carries meaning here, so it follows the file-change classification.</summary>
public static class ShortcutFamilies
{
    private static readonly HashSet<string> TextCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        ActionCategories.Text, ActionCategories.Clipboard, ActionCategories.Ai,
    };

    // Steps in these groups work with files and documents; a step that changes files only makes a "Files" shortcut when it is one of these (or unknown).
    private static readonly HashSet<string> FileCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        ActionCategories.FilesAndFolders, ActionCategories.Images, ActionCategories.Pdf, ActionCategories.Spreadsheets,
    };

    // Steps in these groups act on the PC, other apps or the world around them (the web alone is neutral: cleaning a link is text work), so they pull a shortcut out of the text family.
    private static readonly HashSet<string> PcCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        ActionCategories.AppsAndWindows, ActionCategories.DeviceAndSettings, ActionCategories.KeyboardAndMouse, ActionCategories.Screen,
        ActionCategories.SoundAndMedia, ActionCategories.WeatherAndLocation, ActionCategories.EmailAndSharing,
    };

    /// <param name="steps">One entry per counted step: what it does to files and its action group (null when the action is unknown).</param>
    public static ShortcutFamily Of(IEnumerable<(StepEffect Effect, string? Category)> steps)
    {
        var anyText = false;
        var anyPc = false;
        foreach (var (effect, category) in steps)
        {
            // Writes files, and isn't a step on the PC itself: unknown actions count as file work, as the badge does.
            if (effect is StepEffect.ChangesFiles or StepEffect.MakesCopies && (category is null || FileCategories.Contains(category)))
                return ShortcutFamily.Files;
            if (category is null) continue;
            if (TextCategories.Contains(category)) anyText = true;
            else if (PcCategories.Contains(category)) anyPc = true;
        }
        return anyText && !anyPc ? ShortcutFamily.Text : ShortcutFamily.Pc;
    }

    public static ShortcutFamily Of(Shortcut shortcut, ActionRegistry? actions) =>
        Of(ShortcutEffects.CountedSteps(shortcut).Select(s => (ShortcutEffects.Of(s, actions), actions?.Describe(s.ActionId)?.Category)));

    /// <summary>The token brush (solid square) and tint keys for a family; all defined in the theme dictionaries.</summary>
    public static string BrushKey(ShortcutFamily f) => f switch
    {
        ShortcutFamily.Files => "FlowFamilyFilesBrush",
        ShortcutFamily.Text => "FlowFamilyTextBrush",
        _ => "FlowFamilyPcBrush",
    };

    public static string TintKey(ShortcutFamily f) => f switch
    {
        ShortcutFamily.Files => "FlowFamilyFilesTintBrush",
        ShortcutFamily.Text => "FlowFamilyTextTintBrush",
        _ => "FlowFamilyPcTintBrush",
    };

    public static string NameKey(ShortcutFamily f) => f switch
    {
        ShortcutFamily.Files => "Launchpad_Family_Files",
        ShortcutFamily.Text => "Launchpad_Family_Text",
        _ => "Launchpad_Family_Pc",
    };

    public static string TipKey(ShortcutFamily f) => f switch
    {
        ShortcutFamily.Files => "Launchpad_FamilyTip_Files",
        ShortcutFamily.Text => "Launchpad_FamilyTip_Text",
        _ => "Launchpad_FamilyTip_Pc",
    };

    /// <summary>The glyph beside the family word: one per family, so the families can be told apart without colour.</summary>
    public static Wpf.Ui.Controls.SymbolRegular GlyphOf(ShortcutFamily f) => f switch
    {
        ShortcutFamily.Files => Wpf.Ui.Controls.SymbolRegular.Document16,
        ShortcutFamily.Text => Wpf.Ui.Controls.SymbolRegular.TextT16,
        _ => Wpf.Ui.Controls.SymbolRegular.Desktop16,
    };

    /// <summary>The ink of the family word on its chip: the Text family has no colour, so it uses the standard secondary text ink; the others the primary ink.</summary>
    public static string WordInkKey(ShortcutFamily f) => f == ShortcutFamily.Text ? "DsTextSecondaryBrush" : "DsTextPrimaryBrush";
}
