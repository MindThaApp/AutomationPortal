using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

public enum SnippetNoticeKind
{
    /// <summary>The text couldn't be saved; it is still in the editor.</summary>
    NotSaved,
    /// <summary>The snippet was deleted elsewhere. It comes back only when the person adds it again.</summary>
    Deleted,
    /// <summary>Saved, after another version of it was kept.</summary>
    OtherKept,
}

/// <summary>The note above the snippet editor: one sentence, the other version's text when there is one, and what can be done.</summary>
public sealed record SnippetNotice(SnippetNoticeKind Kind, string Text, string PrimaryLabel, bool ShowDiscard, string? OtherText = null);

/// <summary>
/// One snippet being edited: what the edit began from, and whether what was typed is saved. What a person typed is never dropped: while it
/// can't be saved it stays here, with the reason.
/// </summary>
public sealed class SnippetEditSession
{
    private Snippet _basedOn;

    public SnippetEditSession(Snippet snippet) { _basedOn = snippet.Clone(); }

    public Guid Id => _basedOn.Id;
    public string OriginalAbbreviation => _basedOn.Abbreviation;
    /// <summary>True while the editor holds text that couldn't be saved to the library.</summary>
    public bool Unsaved { get; private set; }
    /// <summary>True while the editor holds unpersisted edits (including when the short code is currently invalid).</summary>
    public bool HasPendingEdit { get; private set; }
    public string? InvalidAbbreviationError { get; private set; }
    public bool HasUnsavedWork => Unsaved || HasPendingEdit;
    public SnippetNotice? Notice { get; private set; }

    public static string? ValidateAbbreviation(string abbreviation, Guid currentId, IReadOnlyList<Snippet> existing)
    {
        var abbr = abbreviation.Trim();
        if (abbr.Length == 0) return Strings.Get("SnippetsPage_AbbrEmpty");
        if (abbr.Any(char.IsWhiteSpace)) return Strings.Get("SnippetsPage_AbbrNoSpaces");
        if (existing.Any(x => x.Id != currentId && x.Abbreviation.Equals(abbr, StringComparison.CurrentCultureIgnoreCase)))
            return Strings.Format("SnippetsPage_AbbrDuplicate", abbr);
        return null;
    }

    public void UpdateEditState(Snippet typed, string? abbreviationError)
    {
        InvalidAbbreviationError = abbreviationError;
        HasPendingEdit = abbreviationError is not null || !IsBasedOn(typed);
    }

    public string GetUnsavedDisplayName(string typedAbbreviation)
    {
        var abbr = typedAbbreviation.Trim();
        if (string.IsNullOrWhiteSpace(abbr)) abbr = OriginalAbbreviation;
        return string.IsNullOrWhiteSpace(abbr) ? Strings.Get("SnippetsPage_Snippet") : abbr;
    }

    public bool TryPrepareShutdownSave(Snippet typed, IReadOnlyList<Snippet> existing, out Snippet toSave)
    {
        if (ValidateAbbreviation(typed.Abbreviation, Id, existing) is null)
        {
            toSave = typed;
            return true;
        }
        if (ValidateAbbreviation(OriginalAbbreviation, Id, existing) is null)
        {
            var fallback = typed.Clone();
            fallback.Abbreviation = OriginalAbbreviation;
            toSave = fallback;
            return true;
        }
        toSave = typed;
        return false;
    }

    /// <summary>True when the library's snippet is the one this edit began from, so showing it again would change nothing.</summary>
    public bool IsBasedOn(Snippet snippet) => AutomationPortalJson.Serialize(snippet) == AutomationPortalJson.Serialize(_basedOn);

    /// <summary>The snippet to save: the one the edit began from, with what was typed.</summary>
    public Snippet With(string abbreviation, string text, bool matchCase, string? folder)
    {
        var s = _basedOn.Clone();
        s.Abbreviation = abbreviation; s.Text = text; s.MatchCase = matchCase; s.Folder = folder;
        return s;
    }

    /// <summary>The switch in the list changed the same snippet: go on from there.</summary>
    public void Switched(bool enabled) => _basedOn.Enabled = enabled;

    /// <summary>Saves what was typed. False when it couldn't be saved: then <see cref="Notice"/> says why.</summary>
    public bool Save(IShortcutLibrary library, Snippet typed)
    {
        try
        {
            var replaced = library.SaveSnippet(typed, _basedOn, keepOther: true);
            Saved(typed);
            if (replaced is not null) _basedOn.Enabled = replaced.Other.Enabled;   // the switch in the list isn't part of the edit
            // Stays until the person closes it: the next pause in typing saves again.
            if (replaced is not null)
                Notice = new(SnippetNoticeKind.OtherKept, Strings.Format("SnippetsPage_OtherKept", replaced.CopyName), Strings.Get("SnippetsPage_GotIt"), ShowDiscard: false, replaced.Other.Text);
            else if (Notice?.Kind != SnippetNoticeKind.OtherKept) Notice = null;
            return true;
        }
        catch (LibraryException ex)
        {
            Unsaved = true;
            Notice = ex.ItemDeleted
                ? new(SnippetNoticeKind.Deleted, Strings.Get("SnippetsPage_DeletedElsewhere"), Strings.Get("SnippetsPage_AddAgain"), ShowDiscard: true)
                : new(SnippetNoticeKind.NotSaved, Strings.Format("SnippetsPage_NotSaved", ex.Message), Strings.Get("SnippetsPage_SaveAgain"), ShowDiscard: true);
            return false;
        }
    }

    /// <summary>The person wants a snippet that was deleted elsewhere after all: it is added as a new one.</summary>
    public bool AddAgain(IShortcutLibrary library, Snippet typed)
    {
        typed.Id = Guid.NewGuid();
        try { library.SaveSnippet(typed); }
        catch (LibraryException ex)
        {
            Notice = new(SnippetNoticeKind.Deleted, Strings.Format("SnippetsPage_NotSaved", ex.Message), Strings.Get("SnippetsPage_AddAgain"), ShowDiscard: true);
            return false;
        }
        Saved(typed);
        Notice = null;
        return true;
    }

    public void CloseNotice() { if (!Unsaved) Notice = null; }

    private void Saved(Snippet typed) { _basedOn = typed.Clone(); Unsaved = false; HasPendingEdit = false; InvalidAbbreviationError = null; }
}
