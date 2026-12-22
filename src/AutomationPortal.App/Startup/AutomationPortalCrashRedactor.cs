using System.Text;
using System.Text.RegularExpressions;
using CrashPrivacy;

namespace AutomationPortal.App.Startup;

/// <summary>
/// Layers Automation Portal's extra scrubber rules on top of the shared <see cref="CrashReportRedactor"/>:
/// removes all quoted text (shortcut names, user-typed values, script output), whole web addresses, keyed secrets
/// (<c>password</c>/<c>api_key</c>), <c>Bearer</c> tokens, known API key prefixes (<c>sk-</c>, <c>ghp_</c>, ...),
/// and long mixed tokens.
/// </summary>
internal sealed partial class AutomationPortalCrashRedactor : CrashReportRedactor
{
    public const string UrlToken = "<url>";
    public const string NameToken = "<name>";
    public new const string SecretToken = "<secret>";

    public AutomationPortalCrashRedactor(
        string? userName,
        string? machineName,
        string? domainName = null,
        string? profileFolder = null,
        int maxTextLength = MaxTextLength)
        : base(userName, machineName, domainName, profileFolder, maxTextLength)
    {
    }

    public static new AutomationPortalCrashRedactor ForThisPc() =>
        new(
            ReadEnv(static () => Environment.UserName),
            ReadEnv(static () => Environment.MachineName),
            ReadEnv(static () => Environment.UserDomainName),
            ReadEnv(static () => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));

    protected override void CleanLine(string line, bool identifier, StringBuilder result)
    {
        var sb = new StringBuilder(line.Length);
        base.CleanLine(line, identifier, sb);
        var cleaned = sb.ToString();
        if (!identifier)
        {
            cleaned = ScrubExtras(cleaned);
        }
        result.Append(cleaned);
    }

    internal static string ScrubExtras(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var result = UrlPattern().Replace(text, UrlToken);
        result = Quoted().Replace(result, NameToken);
        result = BearerSecret().Replace(result, "Bearer " + SecretToken);
        result = KeyedSecret().Replace(result, "${key}${sep}" + SecretToken);
        result = KnownKey().Replace(result, SecretToken);
        result = LongToken().Replace(result, SecretToken);
        return result;
    }

    private static string? ReadEnv(Func<string> reader)
    {
        try { return reader(); }
        catch (Exception) { return null; }
    }

    [GeneratedRegex(@"\b(?:https?|ftp|wss?|file|mailto)://(?:[^\s""'<>]|<path>)+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlPattern();

    // Text a person typed or named (shortcut names, values, script output) is quoted in messages. An apostrophe inside a word never opens a quote.
    [GeneratedRegex(@"(?<![\w'""])'[^'\r\n]{1,2000}'(?![\w'])|(?<![\w""])""[^""\r\n]{1,2000}""(?![\w""])|[‘“][^’”\r\n]{1,2000}[’”]", RegexOptions.CultureInvariant)]
    private static partial Regex Quoted();

    [GeneratedRegex(@"\bBearer\s+(?!<secret>)(?:<token>|[A-Za-z0-9._~+/\-]+=*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerSecret();

    [GeneratedRegex(@"(?<key>\b(?:api[_\- ]?key|apikey|access[_\- ]?token|auth[_\- ]?token|token|secret|password|passwd|pwd|authorization)\b)(?<sep>\s*[:=]\s*|\s+)(?!<secret>|<cut>|<removed>|Bearer\b)[^\s,;""'&]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeyedSecret();

    [GeneratedRegex(@"\b(?:sk|pk|rk)-[A-Za-z0-9_\-]{12,}|\b(?:ghp|gho|ghu|ghs|github_pat)_[A-Za-z0-9_]{12,}|\bxox[abprs]-[A-Za-z0-9\-]{10,}|\bAKIA[0-9A-Z]{12,}|\bAIza[0-9A-Za-z_\-]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex KnownKey();

    // A long run of letters and digits mixed (a key, a hash); plain long words are left alone.
    [GeneratedRegex(@"\b(?=[A-Za-z0-9_\-]*\d)(?=[A-Za-z0-9_\-]*[A-Za-z])[A-Za-z0-9_\-]{32,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex LongToken();
}
