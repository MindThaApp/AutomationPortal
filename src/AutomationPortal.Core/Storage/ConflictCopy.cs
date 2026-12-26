using System.Text.RegularExpressions;

namespace AutomationPortal.Core;

/// <summary>
/// Recognises the copy a sync app makes when one of the library's files was changed on two PCs before they synced. It is only told to the
/// person: such a copy is never merged, renamed or deleted here.
/// </summary>
internal static class ConflictCopy
{
    private static readonly string[] Lists = { "folders", "automations", "snippets" };
    /// <summary>OneDrive: "automations-LAPTOP-7QK2.json", then "automations-LAPTOP-7QK2-2.json". A PC's name is in capitals.</summary>
    private static readonly Regex PcName = new(@"^-[A-Z0-9][A-Z0-9-]{0,18}$", RegexOptions.CultureInvariant);
    /// <summary>Google Drive: "automations (1).json", "[Conflict]". Dropbox: "(Sam's conflicted copy 2026-12-22)", in the person's language but always with the date.</summary>
    private static readonly Regex Marked = new(@"^ (\(\d{1,3}\)|\(.*(conflict|\d{4}-\d{2}-\d{2}).*\)|\[.*conflict.*\])$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static bool Is(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        var of = Lists.FirstOrDefault(l => name.StartsWith(l, StringComparison.OrdinalIgnoreCase))?.Length ?? (name.Length > 36 && Guid.TryParseExact(name[..36], "D", out _) ? 36 : 0);
        if (of == 0) return false;
        var rest = name[of..];
        return PcName.IsMatch(rest) || Marked.IsMatch(rest) || rest.Equals("-" + Environment.MachineName, StringComparison.OrdinalIgnoreCase);
    }
}
