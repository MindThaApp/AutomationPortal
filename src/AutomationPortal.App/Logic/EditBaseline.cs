namespace AutomationPortal.App.Logic;

/// <summary>
/// What a kept text box last showed from the store. Only text that differs from it was typed by the person: that is saved when the box
/// is left and never replaced while it is being typed. Anything else follows the store, so an old value is never saved over a newer one.
/// </summary>
public sealed class EditBaseline(string? shown)
{
    private string _shown = shown ?? "";

    public bool IsEdited(string? text) => !string.Equals(text ?? "", _shown, StringComparison.Ordinal);

    /// <summary>True when the box may be given the stored value: always, except while the person's own text is in it.</summary>
    public bool MayFollowStore(string? text, bool beingEdited) => !beingEdited || !IsEdited(text);

    /// <summary>The box now shows a stored value, or its text has just been saved.</summary>
    public void Set(string? shown) => _shown = shown ?? "";
}
