using System.Text;
using System.Text.RegularExpressions;

namespace AutomationPortal.App.Startup;

/// <summary>
/// Takes personal and automation-related text out of crash-report strings before they leave the PC: web addresses, e-mail addresses,
/// file system paths (names become <c>&lt;path&gt;</c>, only a short extension stays), keys and tokens, IP addresses, the Windows user name and the PC name.
/// The Windows folder, Program Files and the app's own folder keep their paths, since they say nothing about the user.
/// Running it again over its own output changes nothing.
/// </summary>
public sealed partial class CrashReportRedactor
{
    public const string UrlToken = "<url>";
    public const string EmailToken = "<email>";
    public const string PathToken = "<path>";
    public const string SecretToken = "<secret>";
    public const string UserToken = "<user>";
    public const string MachineToken = "<machine>";
    public const string AppToken = "<app>";
    public const string FileToken = "<file>";
    public const string FolderToken = "<folder>";
    public const string ServerToken = "<server>";
    public const string ShareToken = "<share>";
    public const string NameToken = "<name>";
    public const string SidToken = "<sid>";
    public const string AccountToken = "<account>";
    public const string IpToken = "<ip>";

    private static readonly string EscapedSeparator = new('\\', 4);
    private static readonly string EscapedPart = new('\\', 2);

    private readonly string[] _keptRoots;
    private readonly string? _appDirectory;
    private readonly Regex? _user;
    private readonly Regex? _machine;

    public CrashReportRedactor(string? userName, string? machineName, string? appDirectory = null, IEnumerable<string>? keptRoots = null)
    {
        _appDirectory = Trim(appDirectory);
        _keptRoots = [.. (keptRoots ?? []).Select(Trim).Where(static r => r is { Length: > 3 })!];
        _user = Word(userName);
        _machine = Word(machineName);
    }

    public static CrashReportRedactor ForThisPc(string? appDirectory) =>
        new(Environment.UserName, Environment.MachineName, appDirectory,
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        ]);

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(text))]
    public string? Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var result = FileUriPattern().Replace(text, UrlToken);
        result = UrlPattern().Replace(result, UrlToken);
        result = EmailPattern().Replace(result, EmailToken);
        result = RedactEscapedUncPaths(result);
        result = DrivePath().Replace(result, m => RedactPath(m.Value));
        result = UncPath().Replace(result, m => RedactPath(m.Value));
        result = UnixPath().Replace(result, PathToken);
        result = RelativeFilePath().Replace(result, m => FolderToken + "\\" + FileToken + "." + m.Groups["ext"].Value);
        result = BearerSecret().Replace(result, "Bearer " + SecretToken);
        result = KeyedSecret().Replace(result, "${key}${sep}" + SecretToken);
        result = KnownKey().Replace(result, SecretToken);
        result = LongToken().Replace(result, SecretToken);
        result = BareFileName().Replace(result, m => FileToken + m.Groups["ext"].Value);
        result = UnlistedBareFileName().Replace(result, m => FileToken + "." + m.Groups["ext"].Value);
        result = Quoted().Replace(result, NameToken);
        result = Sid().Replace(result, SidToken);
        result = Account().Replace(result, AccountToken);
        result = Ipv4().Replace(result, IpToken);
        result = Ipv6().Replace(result, IpToken);
        // Machine name first: it often embeds the user name (e.g. "BOBS-PC").
        if (_machine is not null) result = _machine.Replace(result, MachineToken);
        if (_user is not null) result = _user.Replace(result, UserToken);
        return result;
    }

    /// <summary>
    /// Redacts ONLY full paths and user/machine names, leaving bare file-name-like tokens
    /// (such as .NET type, module, and package names) untouched.
    /// </summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(text))]
    public string? RedactPathsAndUserNames(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var result = FileUriPattern().Replace(text, UrlToken);
        result = RedactEscapedUncPaths(result);
        result = DrivePath().Replace(result, m => RedactPath(m.Value));
        result = UncPath().Replace(result, m => RedactPath(m.Value));
        result = UnixPath().Replace(result, PathToken);
        if (_machine is not null) result = _machine.Replace(result, MachineToken);
        if (_user is not null) result = _user.Replace(result, UserToken);
        return result;
    }

    private string RedactPath(string path)
    {
        var flat = NormalizeSlashes(path);
        if (_appDirectory is not null && StartsWithFolder(flat, _appDirectory)) return AppToken + flat[_appDirectory.Length..];
        foreach (var root in _keptRoots)
            if (StartsWithFolder(flat, root)) return path;
        var ext = Extension().Match(path);
        return PathToken + (ext.Success ? ext.Value : "");
    }

    private static string NormalizeSlashes(string path)
    {
        var flat = path.Replace('/', '\\');
        while (flat.Contains("\\\\", StringComparison.Ordinal))
            flat = flat.Replace("\\\\", "\\", StringComparison.Ordinal);
        return flat;
    }

    private static string RedactEscapedUncPaths(string text)
    {
        StringBuilder? builder = null;
        int copied = 0, search = 0, index;
        while (search < text.Length && (index = text.IndexOf(EscapedSeparator, search, StringComparison.Ordinal)) >= 0)
        {
            char previous = index > 0 ? text[index - 1] : ' ';
            if (previous == '\\' || char.IsLetterOrDigit(previous) || previous is '_' or '-' or '~')
            {
                search = index + 1;
                continue;
            }

            int cursor = index + EscapedSeparator.Length;
            var names = new List<string> { ReadEscapedSegment(text, ref cursor) };
            while (cursor < text.Length && text.AsSpan(cursor).StartsWith(EscapedPart, StringComparison.Ordinal))
            {
                cursor += EscapedPart.Length;
                names.Add(ReadEscapedSegment(text, ref cursor));
            }

            if (names.Count < 2 || names[0].Length == 0)
            {
                search = index + 1;
                continue;
            }

            var redacted = new string[names.Count];
            for (int n = 0; n < names.Count; n++)
            {
                redacted[n] = n switch
                {
                    0 => IsPlaceholder(names[n]) ? names[n] : ServerToken,
                    1 => names[n].Length == 0 || IsPlaceholder(names[n]) ? names[n] : ShareToken,
                    _ => RedactEscapedSegment(names[n], isLast: n == names.Count - 1),
                };
            }

            builder ??= new StringBuilder(text.Length);
            builder.Append(text, copied, index - copied).Append(EscapedSeparator).Append(string.Join(EscapedPart, redacted));
            copied = cursor;
            search = cursor;
        }

        if (builder is null) return text;
        builder.Append(text, copied, text.Length - copied);
        return builder.ToString();
    }

    private static string ReadEscapedSegment(string text, ref int cursor)
    {
        int start = cursor;
        while (cursor < text.Length && text[cursor] != '\\' && text[cursor] != '"' && !char.IsWhiteSpace(text[cursor]))
            cursor++;
        return text[start..cursor];
    }

    private static string RedactEscapedSegment(string name, bool isLast)
    {
        if (name.Length == 0 || IsPlaceholder(name)) return name;
        if (!isLast) return FolderToken;
        int dot = name.LastIndexOf('.');
        if (dot >= 0 && dot < name.Length - 1 && name.Length - dot - 1 <= 8 && name.AsSpan(dot + 1).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789") < 0)
            return FileToken + name[dot..];
        return NameToken;
    }

    private static bool IsPlaceholder(string name) => name.Length > 2 && name[0] == '<' && name[^1] == '>';

    private static bool StartsWithFolder(string path, string folder) =>
        path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (path.Length == folder.Length || path[folder.Length] == '\\');

    private static string? Trim(string? folder) => string.IsNullOrWhiteSpace(folder) ? null : folder.Trim().TrimEnd('\\', '/').Replace('/', '\\');

    private static Regex? Word(string? word)
    {
        var trimmed = word?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length < 2) return null;
        // Whole words only, and never inside our own placeholders.
        return new Regex(@"(?<![\w<])" + Regex.Escape(trimmed) + @"(?![\w>])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    // Names may hold spaces, so folders run to the next separator; the file ends at its extension or the next space. Also matches JSON-escaped separators.
    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Za-z]:(?:\\{1,2}|/)(?:[^\\/:*?""<>|\r\n]+(?:\\{1,2}|/))*(?:[^\\/:*?""<>|\r\n]*?\.[A-Za-z0-9]{1,8}(?![A-Za-z0-9])|[^\\/:*?""<>|\s]*)", RegexOptions.CultureInvariant)]
    private static partial Regex DrivePath();

    [GeneratedRegex(@"(?<![\\\w:])\\\\[A-Za-z0-9][^\\/:*?""<>|\r\n]*(?:[\\/](?:[^\\/:*?""<>|\r\n]*?\.[A-Za-z0-9]{1,8}(?![A-Za-z0-9])|[^\\/:*?""<>|\s]*|[^\\/:*?""<>|\r\n]+[\\/])?)*", RegexOptions.CultureInvariant)]
    private static partial Regex UncPath();

    // User/system Unix or WSL paths (excludes Roslyn deterministic /_/ source paths).
    [GeneratedRegex(@"(?<![\w:/<>])/(?:Users|home|tmp|var|etc|mnt|opt|root|Volumes|private)/(?:[\w.\-~]+/)*[\w.\-~]*", RegexOptions.CultureInvariant)]
    private static partial Regex UnixPath();

    // Relative Windows backslash path ending in a file name (with any extension).
    [GeneratedRegex(@"(?<![\w:\\/<>%])[\w\-().]+(?:\\[\w\-(). ]+)*\\[\w\-(). ]+\.(?<ext>[A-Za-z][A-Za-z0-9]{1,7})(?![\w]|\.\w)", RegexOptions.CultureInvariant)]
    private static partial Regex RelativeFilePath();

    // A file name on its own (no folder): common document, media, archive, data or config extensions, including " (1)" / " (copy)" suffixes.
    [GeneratedRegex(@"(?<![\w.<>\\/\-])[\w\-+()\[\]~!#&@,]+(?:\.[\w\-+()\[\]~!#&@,]+)*(?:\s+\((?:\d+|copy)\))?(?<ext>\.(?:docx?|xlsx?|pptx?|pdf|txt|csv|rtf|odt|ods|odp|md|epub|pages|numbers|key|png|jpe?g|jfif|gif|bmp|webp|heic|heif|avif|tiff?|svg|ico|psd|raw|cr2|cr3|nef|arw|dng|zip|7z|rar|tar|gz|tgz|bz2|xz|iso|img|vhdx?|mp3|mp4|m4a|m4v|wav|flac|aac|ogg|opus|wma|aiff?|mkv|avi|mov|wmv|webm|flv|json|xml|html?|ya?ml|toml|log|ini|cfg|conf|env|bak|tmp|eml|msg|pst|ost|ics|vcf|kdbx|sqlite|db|sql|pem|crt|cer|pfx|p12|lnk|url|ps1|bat|cmd|vbs|hta|autoportal))(?![\w]|\.\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BareFileName();

    // Fallback for unquoted bare filenames with unlisted extensions (lowercase or ALL-CAPS extensions only, excluding system/code binaries and common domain TLDs).
    [GeneratedRegex(@"(?<![\w.<>\\/\-:@%])[\w\-+()\[\]~!#&@,]+(?:\.[\w\-+()\[\]~!#&@,]+)*(?:\s+\((?:\d+|copy)\))?\.(?<ext>(?!dll\b|exe\b|pdb\b|winmd\b|sys\b|ocx\b|cpl\b|msc\b|drv\b|com\b|org\b|net\b|edu\b|gov\b)(?:[a-z][a-z0-9]{1,7}|[A-Z][A-Z0-9]{2,7}))(?![\w./\\(:@])", RegexOptions.CultureInvariant)]
    private static partial Regex UnlistedBareFileName();

    // Text a person typed or named (shortcut names, values) is quoted in messages. An apostrophe inside a word never opens a quote.
    [GeneratedRegex(@"(?<![\w'""])'[^'\r\n]{1,200}'(?![\w'])|(?<![\w""])""[^""\r\n]{1,200}""(?![\w""])|[‘“][^’”\r\n]{1,200}[’”]", RegexOptions.CultureInvariant)]
    private static partial Regex Quoted();

    [GeneratedRegex(@"\bS-1-\d+(?:-\d+){2,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex Sid();

    // DOMAIN\user or PCNAME\user
    [GeneratedRegex(@"(?<![\\\w<>])[A-Za-z0-9_\-]{2,}\\[A-Za-z0-9_.\-]{2,}(?![\\\w])", RegexOptions.CultureInvariant)]
    private static partial Regex Account();

    // "Version=1.0.0.0" or "Version 1.2.3.4" in .NET type names/logs is not an IP address.
    [GeneratedRegex(@"(?<![\w.=])(?<!\b(?:Version|Ver\.?|v)\s+)(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?![\w.]*\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Ipv4();

    [GeneratedRegex(@"(?<![\w:])(?:(?:[0-9a-f]{1,4}:){7}[0-9a-f]{1,4}|(?:[0-9a-f]{1,4}:){1,6}(?::[0-9a-f]{1,4}){1,6}|(?:[0-9a-f]{1,4}:){1,7}:|:(?::[0-9a-f]{1,4}){1,7})(?![\w:])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Ipv6();

    [GeneratedRegex(@"\.[A-Za-z0-9]{1,8}$", RegexOptions.CultureInvariant)]
    private static partial Regex Extension();

    [GeneratedRegex(@"\bfile:///[^\r\n""'<>|*?\s]+(?: [^\r\n""'<>|*?\s]+)*?\.[A-Za-z0-9]{1,8}(?![\w])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FileUriPattern();

    [GeneratedRegex(@"\b(?:https?|ftp|wss?|file|mailto)://[^\s""'<>]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)+", RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"(?<key>\b(?:api[_\- ]?key|apikey|access[_\- ]?token|auth[_\- ]?token|token|secret|password|passwd|pwd|authorization)\b)(?<sep>\s*[:=]\s*|\s+)(?!<secret>|Bearer\b)[^\s,;""'&]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeyedSecret();

    [GeneratedRegex(@"\bBearer\s+(?!<secret>)[A-Za-z0-9._~+/\-]+=*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerSecret();

    [GeneratedRegex(@"\b(?:sk|pk|rk)-[A-Za-z0-9_\-]{12,}|\b(?:ghp|gho|ghu|ghs|github_pat)_[A-Za-z0-9_]{12,}|\bxox[abprs]-[A-Za-z0-9\-]{10,}|\bAKIA[0-9A-Z]{12,}|\bAIza[0-9A-Za-z_\-]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex KnownKey();

    // A long run of letters and digits mixed (a key, a hash); plain long words are left alone.
    [GeneratedRegex(@"\b(?=[A-Za-z0-9_\-]*\d)(?=[A-Za-z0-9_\-]*[A-Za-z])[A-Za-z0-9_\-]{32,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex LongToken();
}

