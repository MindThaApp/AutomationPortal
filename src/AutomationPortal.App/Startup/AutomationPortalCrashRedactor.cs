using System.Buffers;
using System.Globalization;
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
        SearchValues.Create("'\"\u2018\u2019\u201C\u201D\u201E\u201A\u00AB\u00BB\u2039\u203A\u300C\u300E");

    private static readonly SearchValues<char> AllQuotes =
        SearchValues.Create("'\"\u2018\u2019\u201A\u201C\u201D\u201E\u00AB\u00BB\u2039\u203A\u300C\u300D\u300E\u300F");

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
            if (!TryGetQuotePair(c, out var close, out var altClose)) continue;
            if (!CanOpenAtOuter(text, i, c, close, altClose)) continue;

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
                if (IsNestedOpener(text, j, c, close, altClose, isLowQuote, ch))
                {
                    depth++;
                    continue;
                }
                if (ch != close && !(altClose != '\0' && ch == altClose)) continue;
                if (j + 1 < text.Length && ((isApostropheOrAsciiDouble && IsApostropheWordChar(text[j + 1])) || text[j + 1] == ch)) continue;
                if (depth == 1 && isApostropheOrAsciiDouble && IsWordChar(text[j - 1])
                    && HasFollowingUnmatchedClose(text, j, c, close, altClose, isApostropheOrAsciiDouble))
                {
                    continue;
                }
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

        static bool TryGetQuotePair(char c, out char close, out char altClose)
        {
            altClose = '\0';
            switch (c)
            {
                case '\'': close = '\''; return true;
                case '"': close = '"'; return true;
                case '\u2018': close = '\u2019'; return true;
                case '\u2019': close = '\u2019'; return true;
                case '\u201C': close = '\u201D'; return true;
                case '\u201D': close = '\u201D'; return true;
                case '\u201E': close = '\u201C'; altClose = '\u201D'; return true;
                case '\u201A': close = '\u2018'; altClose = '\u2019'; return true;
                case '\u00AB': close = '\u00BB'; return true;
                case '\u00BB': close = '\u00AB'; return true;
                case '\u2039': close = '\u203A'; return true;
                case '\u203A': close = '\u2039'; return true;
                case '\u300C': close = '\u300D'; return true;
                case '\u300E': close = '\u300F'; return true;
                default: close = '\0'; return false;
            }
        }

        static bool CanOpenAtOuter(string s, int pos, char c, char close, char altClose)
        {
            if (c is '\u300C' or '\u300E') return true;
            if (pos > 0 && (IsApostropheWordChar(s[pos - 1]) || AllQuotes.Contains(s[pos - 1]))) return false;
            if (pos + 1 >= s.Length) return false;
            var next = s[pos + 1];
            if (c is '\u00AB' or '\u2039')
                return next is not ('\r' or '\n') && !IsClosingPunctuation(s, pos + 1) && next != close && next != altClose && !AllQuotes.Contains(next);
            return !char.IsWhiteSpace(next) && !IsClosingPunctuation(s, pos + 1) && !AllQuotes.Contains(next);
        }

        static bool IsNestedOpener(string s, int pos, char outer, char close, char altClose, bool isLowQuote, char ch)
        {
            var canNest = (outer == '"' && ch == '"')
                || (outer == '\'' && ch == '\'')
                || (ch == '\u201D' && outer is '\u201C' or '\u201D' or '\u201E')
                || (ch == '\u2019' && outer is '\u2018' or '\u2019' or '\u201A')
                || (isLowQuote && (ch == close || (altClose != '\0' && ch == altClose)))
                || (outer == '\u00BB' && ch == '\u00AB')
                || (outer == '\u00AB' && ch == '\u00BB')
                || (outer == '\u203A' && ch == '\u2039')
                || (outer == '\u2039' && ch == '\u203A');
            if (!canNest || pos + 1 >= s.Length) return false;
            var prev = s[pos - 1];
            var next = s[pos + 1];
            if (AllQuotes.Contains(prev)) return false;
            if (IsWordChar(prev) && !(IsNoSpaceScript(prev) && !IsNoSpaceScript(next))) return false;
            if ((outer == '\u00BB' && ch == '\u00AB') || (outer == '\u203A' && ch == '\u2039'))
                return next is not ('\r' or '\n') && !IsClosingPunctuation(s, pos + 1) && !AllQuotes.Contains(next);
            if (isLowQuote && ch == close && char.IsWhiteSpace(prev) && char.IsWhiteSpace(next))
                return true;
            return !char.IsWhiteSpace(next) && !IsClosingPunctuation(s, pos + 1) && !AllQuotes.Contains(next);
        }

        static bool HasFollowingUnmatchedClose(string s, int pos, char outer, char close, char altClose, bool isApostropheOrAsciiDouble)
        {
            for (var k = pos + 1; k < s.Length; k++)
            {
                var q = s[k];
                if (q != outer && q != close && !(altClose != '\0' && q == altClose)) continue;
                if (k + 1 < s.Length && ((isApostropheOrAsciiDouble && IsApostropheWordChar(s[k + 1])) || s[k + 1] == q)) continue;
                if (TryGetQuotePair(q, out var qClose, out var qAlt) && CanOpenAtOuter(s, k, q, qClose, qAlt)) return false;
                return true;
            }
            return false;
        }

        static bool IsClosingPunctuation(string s, int pos)
        {
            var ch = s[pos];
            if (ch == '.')
                return pos + 1 >= s.Length || !IsWordChar(s[pos + 1]);
            return ch is ')' or ']' or '}' or ',' or ';' or ':' or '!' or '?' or '\u2026'
                or '\u3001' or '\u3002' or '\uFF0C' or '\uFF0E' or '\uFF1B' or '\uFF1A' or '\uFF01' or '\uFF1F'
                || char.GetUnicodeCategory(ch) == UnicodeCategory.ClosePunctuation;
        }

        static bool IsWordChar(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

        static bool IsApostropheWordChar(char ch) => IsWordChar(ch) && !IsNoSpaceScript(ch);

        static bool IsNoSpaceScript(char ch) => ch is
            (>= '\u0E00' and <= '\u0EFF') or
            (>= '\u0F00' and <= '\u0FFF') or
            (>= '\u1000' and <= '\u109F') or
            (>= '\u1780' and <= '\u17FF') or
            (>= '\u2E80' and <= '\u2FDF') or
            (>= '\u3040' and <= '\u312F') or
            (>= '\u31A0' and <= '\u31FF') or
            (>= '\u3400' and <= '\u4DBF') or
            (>= '\u4E00' and <= '\u9FFF') or
            (>= '\uF900' and <= '\uFAFF') or
            (>= '\uFF65' and <= '\uFF9F');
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
