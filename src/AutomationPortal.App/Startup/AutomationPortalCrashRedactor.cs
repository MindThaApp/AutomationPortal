using System.Buffers;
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

    private static readonly SearchValues<char> QuoteOpeners =
        SearchValues.Create("'\"\u2018\u201C\u201E\u201A\u201D\u00AB\u2039\u300C\u300E");

    // Bare extensions the app deals with that the shared document list does not include.
    private static readonly HashSet<string> ExtraExtensions = new(["ps1", "bat", "cmd", "autoportal", "flowmate", "py", "vbs", "psm1"], StringComparer.OrdinalIgnoreCase);

    public static IReadOnlySet<string> ExtraFileExtensions => ExtraExtensions;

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

    protected override bool IsDocumentExtension(string extension) =>
        base.IsDocumentExtension(extension) || ExtraExtensions.Contains(extension);

    protected override string PreprocessText(string text) => MaskQuoted(text);

    protected override void CleanLine(string line, bool identifier, StringBuilder result)
    {
        // Quoted values (shortcut names, user text, URLs or paths inside quotes) must be removed on the raw line first,
        // before the shared cleaner cuts at an embedded URL or drive path and eats the closing quote.
        var input = identifier ? line : MaskQuoted(line);
        var sb = new StringBuilder(input.Length);
        base.CleanLine(input, identifier, sb);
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
        var result = MaskQuoted(text);
        result = UrlPattern().Replace(result, UrlToken);
        result = ExtraBareFileName().Replace(result, static m => FileToken + m.Groups["ext"].Value);
        result = BearerSecret().Replace(result, "Bearer " + SecretToken);
        result = KeyedSecret().Replace(result, "${key}${sep}" + SecretToken);
        result = KnownKey().Replace(result, SecretToken);
        result = LongToken().Replace(result, SecretToken);
        return result;
    }

    /// <summary>
    /// Removes quoted text (shortcut names, values, script output). An apostrophe inside a word never opens a quote,
    /// and an opening quote without a closing one runs to the end of text.
    /// </summary>
    internal static string MaskQuoted(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        if (text.AsSpan().IndexOfAny(QuoteOpeners) < 0) return text;

        var sb = new StringBuilder(text.Length);
        var copied = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            char close;
            var altClose = '\0';
            if (c == '\'')
            {
                if (i > 0 && IsQuoteBarrier(text[i - 1], includeSingleQuote: true)) continue;
                close = '\'';
            }
            else if (c == '"')
            {
                if (i > 0 && IsQuoteBarrier(text[i - 1], includeSingleQuote: false)) continue;
                close = '"';
            }
            else if (c == '\u2018')
            {
                close = '\u2019';
            }
            else if (c == '\u201C')
            {
                close = '\u201D';
            }
            else if (c == '\u201E')
            {
                close = '\u201C';
                altClose = '\u201D';
            }
            else if (c == '\u201A')
            {
                close = '\u2018';
            }
            else if (c == '\u201D')
            {
                close = '\u201D';
            }
            else if (c == '\u00AB')
            {
                close = '\u00BB';
            }
            else if (c == '\u2039')
            {
                close = '\u203A';
            }
            else if (c == '\u300C')
            {
                close = '\u300D';
            }
            else if (c == '\u300E')
            {
                close = '\u300F';
            }
            else
            {
                continue;
            }

            var isApostropheOrAsciiDouble = close is '\'' or '\u2019' or '"';
            var isLowQuote = c is '\u201E' or '\u201A';
            var hasDistinctOpener = c != close && c != altClose;
            var depth = 1;
            var end = text.Length;
            for (var j = i + 1; j < text.Length; j++)
            {
                var ch = text[j];
                if (hasDistinctOpener && ch == c)
                {
                    depth++;
                    continue;
                }
                if (c == '"' && ch == '"' && !IsQuoteBarrier(text[j - 1], includeSingleQuote: false) && j + 1 < text.Length && IsWordChar(text[j + 1]))
                {
                    depth++;
                    continue;
                }
                if ((ch == '\u201D' || (isLowQuote && (ch == close || ch == altClose)))
                    && !IsWordChar(text[j - 1])
                    && j + 1 < text.Length
                    && (IsWordChar(text[j + 1]) || (isLowQuote && char.IsWhiteSpace(text[j + 1]))))
                {
                    if (isLowQuote || c == '\u201D') depth++;
                    continue;
                }
                if (ch != close && !(altClose != '\0' && ch == altClose)) continue;
                if (j + 1 < text.Length && ((isApostropheOrAsciiDouble && IsWordChar(text[j + 1])) || text[j + 1] == ch)) continue;
                if (--depth > 0) continue;
                end = j + 1;
                break;
            }

            sb.Append(text, copied, i - copied).Append(NameToken);
            copied = end;
            i = end - 1;
        }

        if (copied == 0) return text;
        sb.Append(text, copied, text.Length - copied);
        return sb.ToString();

        static bool IsWordChar(char ch) => char.IsLetterOrDigit(ch) || ch == '_';
        static bool IsQuoteBarrier(char prev, bool includeSingleQuote) =>
            IsWordChar(prev) || prev == '"' || (includeSingleQuote && prev == '\'');
    }

    private static string? ReadEnv(Func<string> reader)
    {
        try { return reader(); }
        catch (Exception) { return null; }
    }

    [GeneratedRegex(@"\b(?:https?|ftp|wss?|file|mailto)://(?:[^\s""'<>]|<path>)+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"(?<![\w.<>\\/\-])[\w\-()]+(?<ext>\.(?:ps1|bat|cmd|autoportal|flowmate|py|vbs|psm1))(?![\w])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExtraBareFileName();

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
