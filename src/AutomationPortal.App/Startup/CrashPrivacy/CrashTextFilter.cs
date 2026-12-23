using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CrashPrivacy;

/// <summary>
/// The shared filter for free text in a crash report, used by several apps (exception messages, event messages, breadcrumbs, extra data, tag values). A text
/// goes out only when it is safe as a whole; otherwise the whole text is replaced by <see cref="Withheld"/>. Safe means:
/// <list type="bullet">
/// <item>it is one of the known framework messages that carry no user data (<c>Unspecified error</c>, <c>Access is denied.</c>…), or
/// matches one of a few fixed patterns whose only variable parts are numbers, error codes, code names or words from a fixed list; or</item>
/// <item>it is one of the app's own texts or patterns (<see cref="CrashTextProfile"/>).</item>
/// </list>
/// Nothing is cut out of a text and the rest kept: a text either goes as it was, or not at all.
/// </summary>
public sealed partial class CrashTextFilter
{
    /// <summary>What a withheld text becomes.</summary>
    public const string Withheld = "[message withheld]";

    private const int MaxLength = 400;

    // A message is looked at in parts only up to this length.
    private const int MaxMessageLength = 8000;

    private readonly CrashTextProfile _profile;
    private readonly string[] _forbidden;

    /// <param name="profile">The app's own names and texts.</param>
    /// <param name="forbiddenWords">Words that never go out, even if they happen to be ordinary words (the user and PC names).</param>
    public CrashTextFilter(CrashTextProfile profile, params string?[] forbiddenWords)
    {
        ArgumentNullException.ThrowIfNull(profile);
        _profile = profile;
        _forbidden = [.. forbiddenWords.Where(static w => !string.IsNullOrWhiteSpace(w) && w.Trim().Length >= 2).Select(static w => w!.Trim())];
    }

    /// <summary>For this PC: its user name and PC name never go out.</summary>
    public static CrashTextFilter ForThisPc(CrashTextProfile profile) => new(profile, Environment.UserName, Environment.MachineName);

    /// <summary>True when <paramref name="text"/> may go out as it is (null and empty may).</summary>
    public bool IsAllowed(string? text)
    {
        try
        {
            return IsAllowedCore(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private bool IsAllowedCore(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return true;
        }

        if (text.Length > MaxLength || HasForbiddenWord(text))
        {
            return false;
        }

        var normal = Normalize(text);
        if (normal.Length == 0)
        {
            return true;
        }

        if (IsFixedText(normal) || MatchesPattern(normal))
        {
            return true;
        }

        // "Value cannot be null. (Parameter 'path')": a parameter name from a fixed list after a known message.
        var parameter = ParameterSuffix().Match(normal);
        if (parameter.Success && ParameterNames.Contains(parameter.Groups["name"].Value))
        {
            normal = normal[..parameter.Index].TrimEnd();
            if (normal.Length == 0 || IsFixedText(normal))
            {
                return true;
            }
        }

        // Anything that is not a fixed message is withheld whole: no free wording, names, numbers or paths go.
        return false;
    }

    private bool IsFixedText(string text) => CrashSharedTexts.Framework.ContainsKey(text) || _profile.Texts.Contains(text);

    /// <summary>
    /// What an exception's message becomes. A listed message goes as it is. Otherwise type, HRESULT and the marker go, and after it
    /// the last part of the message that is a listed text on its own: Windows puts a translated line above WinUI's English one.
    /// </summary>
    public string? FilterMessage(string? exceptionType, int? hresult, string? text)
    {
        if (IsAllowed(text))
        {
            return text;
        }

        var withheld = WithheldFor(exceptionType, hresult);
        if (text!.Length > MaxMessageLength)
        {
            return withheld;
        }

        var parts = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var listed = parts.Length > 1 ? parts.LastOrDefault(IsAllowed) : null;
        return listed is null ? withheld : withheld + " " + listed;
    }

    /// <summary>The text when it may go, otherwise <see cref="Withheld"/> (null stays null).</summary>
    public string? Filter(string? text) => text is null ? null : IsAllowed(text) ? text : Withheld;

    /// <summary>
    /// Text of several lines (a log, a summary): each line goes or is withheld on its own. A line goes only when it is a fixed
    /// message; a log line keeps its time stamp and level. Stack frame and version lines are not kept.
    /// </summary>
    public string? FilterLines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                builder.Append('\n');
            }

            string line;
            try
            {
                line = FilterLine(lines[i].TrimEnd('\r'));
            }
            catch (RegexMatchTimeoutException)
            {
                line = Withheld;
            }

            builder.Append(line);
        }

        return builder.ToString();
    }

    // One line: a log line (its time stamp and level are kept, the rest is checked), or a fixed message, or withheld.
    private string FilterLine(string line)
    {
        // Printable ASCII only (and tabs): no other scripts, look-alike letters, other digits or invisible characters.
        if (line.Length > MaxLength || HasForbiddenWord(line) || !line.All(static c => c == '\t' || c is >= ' ' and <= '~'))
        {
            return Withheld;
        }

        var prefix = LogPrefix().Match(line);
        if (prefix.Success && prefix.Length > 0)
        {
            var rest = line[prefix.Length..];
            return prefix.Value + (rest.Length == 0 || IsAllowed(rest) ? rest : Withheld);
        }

        return IsAllowed(line) ? line : Withheld;
    }

    /// <summary>An exception type name under a known namespace (System., Microsoft., FilesPortal. and so on), with no generic arguments.</summary>
    public bool IsKnownTypeName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= 300 && !name.Contains('[', StringComparison.Ordinal) && IsRootedTypeName(name);

    /// <summary>
    /// An assembly (with or without version, culture and key) whose name is on the known module list or under a known namespace
    /// (<c>FilesPortal.Core</c>, <c>System.Private.CoreLib</c>). Frames of any other assembly lose their names.
    /// </summary>
    public bool IsKnownAssembly(string? name)
    {
        if (!IsAssemblyName(name))
        {
            return false;
        }

        var simple = name!.Split(',')[0];
        return IsKnownModuleName(simple) || (HasKnownRoot(simple) && RootedTypeShape().IsMatch(simple));
    }

    private bool IsFrameMethod(string? method, bool requireKnownRoot)
    {
        if (string.IsNullOrEmpty(method) || method.Length > 300 || !method.Contains('.', StringComparison.Ordinal) || (requireKnownRoot && !HasKnownRoot(method)))
        {
            return false;
        }

        var plain = method;
        var bracket = plain.IndexOf('[');
        if (bracket >= 0)
        {
            plain = plain[..bracket];
        }

        plain = plain.Replace("..ctor", ".ctor", StringComparison.Ordinal).Replace("..cctor", ".cctor", StringComparison.Ordinal);
        foreach (var part in plain.Split('.', '+'))
        {
            if (!FramePart().IsMatch(part))
            {
                return false;
            }
        }

        return !EndsWithFileExtension(plain);
    }

    /// <summary>
    /// A stack frame's function as the SDK writes it ("async Task&lt;int&gt; FilesPortal.App.Foo.Bar(string path, int count)"), cut to
    /// its name: "async Task&lt;int&gt; FilesPortal.App.Foo.Bar(...)". Null when the name is not a frame method of a known namespace
    /// or a word in front of it is not code (so "Riverside Tower" never passes). Not tied to known namespaces: the SDK names the type without one.
    /// </summary>
    public string? FrameFunction(string? function)
    {
        if (string.IsNullOrEmpty(function) || function.Length > MaxLength)
        {
            return null;
        }

        var open = function.IndexOf('(');
        var head = (open >= 0 ? function[..open] : function).Trim();
        var words = head.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // The SDK writes the type without its namespace ("Exception Copier.Copy(string path)"): any capitalised Type.Method goes.
        if (words.Length == 0 || !IsFrameMethod(words[^1], requireKnownRoot: false))
        {
            return null;
        }

        foreach (var word in words[..^1])
        {
            if (!IsFrameTypeWord(word))
            {
                return null;
            }
        }

        return head + (open >= 0 ? "(...)" : string.Empty);
    }

    // A modifier or return type in front of a frame's method: a keyword, or a type of a known namespace or a capitalised type name, with generic arguments of
    // the same kind ("Task<int>", "IEnumerable<FilesPortal.Core.Item>", "Exception"). Lower-case or spaced words are not.
    private bool IsFrameTypeWord(string word)
    {
        var open = word.IndexOfAny(['<', '[']);
        var head = (open >= 0 ? word[..open] : word).TrimEnd('?');
        if (!FrameKeywords.Contains(head) && !IsFrameMethod(head, requireKnownRoot: false) && !SimpleTypeName().IsMatch(head))
        {
            return false;
        }

        if (open < 0)
        {
            return true;
        }

        foreach (var argument in word[(open + 1)..].Split([',', '<', '>', '[', ']'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var plain = argument.TrimEnd('?');
            if (!FrameKeywords.Contains(plain) && !IsFrameMethod(plain, requireKnownRoot: false) && !SimpleTypeName().IsMatch(plain))
            {
                return false;
            }
        }

        return true;
    }

    private static readonly HashSet<string> FrameKeywords = new(StringComparer.Ordinal)
    {
        "async", "static", "void", "Task", "ValueTask", "string", "int", "long", "bool", "object", "byte", "char", "double", "float",
        "decimal", "short", "uint", "ulong", "ushort", "sbyte", "nint", "nuint", "dynamic", "ref", "out", "in", "params", "readonly",
        "unsafe", "extern", "IEnumerable", "IAsyncEnumerable", "IntPtr",
    };

    /// <summary>
    /// A settings file (JSON): numbers, true/false and null stay; a key stays when it is code-shaped (a compound name like
    /// <c>ShowHidden</c> or a vocabulary word), else it becomes <c>&lt;key N&gt;</c>; a string value goes through the allow-list.
    /// Text that is not JSON is withheld whole.
    /// </summary>
    public string FilterJson(string json, IReadOnlySet<string>? knownKeys = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        System.Text.Json.Nodes.JsonNode? root;
        try
        {
            root = System.Text.Json.Nodes.JsonNode.Parse(json, documentOptions: new System.Text.Json.JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip });
        }
        catch (System.Text.Json.JsonException)
        {
            return Withheld;
        }

        var keys = 0;
        return FilterNode(root, knownKeys, ref keys)?.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) ?? "null";
    }

    private System.Text.Json.Nodes.JsonNode? FilterNode(System.Text.Json.Nodes.JsonNode? node, IReadOnlySet<string>? knownKeys, ref int keys)
    {
        switch (node)
        {
            case System.Text.Json.Nodes.JsonObject obj:
            {
                var copy = new System.Text.Json.Nodes.JsonObject();
                foreach (var (key, value) in obj.ToList())
                {
                    var name = IsKnownKey(key, knownKeys) && !HasForbiddenWord(key) ? key : $"<key {++keys}>";
                    copy[name] = FilterNode(value?.DeepClone(), knownKeys, ref keys);
                }

                return copy;
            }

            case System.Text.Json.Nodes.JsonArray array:
            {
                var copy = new System.Text.Json.Nodes.JsonArray();
                foreach (var item in array.ToList())
                {
                    copy.Add(FilterNode(item?.DeepClone(), knownKeys, ref keys));
                }

                return copy;
            }

            case System.Text.Json.Nodes.JsonValue value when value.GetValueKind() == System.Text.Json.JsonValueKind.String:
                return System.Text.Json.Nodes.JsonValue.Create(Filter(value.GetValue<string>()));

            default:
                return node?.DeepClone();
        }
    }

    // A key of the settings model (ShowHidden), or a vocabulary word. "RiversideTower" or "SmithFamily" (a folder keyed by name) is not.
    private static bool IsKnownKey(string key, IReadOnlySet<string>? knownKeys) =>
        key.Length is > 0 and <= 64 && CodeKey().IsMatch(key) && (knownKeys?.Contains(key) ?? false);

    /// <summary>
    /// What an exception's message becomes when it is withheld: its type, its HRESULT when known, and the marker
    /// (<c>System.IO.IOException 0x80070020 [message withheld]</c>).
    /// </summary>
    public string WithheldFor(string? exceptionType, int? hresult)
    {
        var builder = new StringBuilder();
        if (IsKnownTypeName(exceptionType))
        {
            builder.Append(exceptionType).Append(' ');
        }

        if (hresult is { } code)
        {
            builder.Append("0x").Append(code.ToString("X8", CultureInfo.InvariantCulture)).Append(' ');
        }

        return builder.Append(Withheld).ToString();
    }

    /// <summary>A .NET type name as the runtime writes it (<c>System.IO.IOException</c>, <c>Foo+Bar`1[System.String]</c>).</summary>
    public static bool IsTypeName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= 300 && TypeNameShape().IsMatch(name) && !EndsWithFileExtension(name);

    /// <summary>A method or type name in code (stack frames): identifiers, dots, generic and nested-type marks, no paths or text.</summary>
    public static bool IsCodeName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= 400 && CodeNameShape().IsMatch(name) && !EndsWithFileExtension(name);

    /// <summary>
    /// A module file name we know: Windows and runtime modules from a fixed list, or a module of a known namespace
    /// (<c>Microsoft.UI.Xaml.dll</c>, an app's own <c>App.Core.dll</c>). Any other module name (a third-party shell extension, a plug-in
    /// named after its maker) is withheld.
    /// </summary>
    public bool IsModuleName(string? name)
    {
        if (string.IsNullOrEmpty(name) || !ModuleShape().IsMatch(name))
        {
            return false;
        }

        var dot = name.LastIndexOf('.');
        var stem = name[..dot];
        return IsKnownModuleName(stem) || stem is "Sentry"
            || (stem.Contains('.', StringComparison.Ordinal) && HasKnownRoot(stem)
                && (_profile.LooseModuleNames || RootedTypeShape().IsMatch(stem) || LowerCaseModules.Contains(stem)));
    }

    // Modules under a known first part that don't have the form of a .NET name.
    private static readonly HashSet<string> LowerCaseModules = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.ui.xaml", "Microsoft.ui.xaml.controls", "Microsoft.ui.xaml.phone", "Microsoft.ui.input", "Microsoft.ui.windowing", "Windows.ui.xaml",
    };

    private bool IsKnownModuleName(string name) => KnownModules.Contains(name) || _profile.Modules.Contains(name);

    // Windows and runtime modules; the app's own come from its profile.
    private static readonly HashSet<string> KnownModules = new(StringComparer.OrdinalIgnoreCase)
    {
        "ntdll", "kernel32", "KERNELBASE", "ucrtbase", "msvcrt", "msvcp140", "msvcp140_1", "vcruntime140", "vcruntime140_1", "combase",
        "user32", "gdi32", "gdi32full", "win32u", "ole32", "oleaut32", "shell32", "shlwapi", "shcore", "SHCore", "windows.storage",
        "twinapi.appcore", "dwmapi", "uxtheme", "d3d11", "d3d12", "d2d1", "dxgi", "dwrite", "DWrite", "dcomp", "CoreMessaging",
        "CoreUIComponents", "InputHost", "TextInputFramework", "rpcrt4", "sechost", "advapi32", "bcrypt", "bcryptprimitives", "crypt32",
        "ws2_32", "winhttp", "wininet", "propsys", "comctl32", "comdlg32", "msctf", "imm32", "cfgmgr32", "SetupApi", "powrprof",
        "ntmarta", "profapi", "WindowsCodecs", "mfplat", "mf", "mfreadwrite", "MrmCoreR", "resources.pri", "coreclr", "clrjit",
        "hostfxr", "hostpolicy", "System.Private.CoreLib", "Accessibility", "UIAutomationCore", "dbghelp", "dbgcore", "WerFault",
        "pdfium", "libSkiaSharp", "e_sqlite3", "WinRT.Runtime",
    };

    /// <summary>An assembly name, with or without its version, culture and key token.</summary>
    public static bool IsAssemblyName(string? name) => !string.IsNullOrEmpty(name) && AssemblyShape().IsMatch(name);

    /// <summary>Whether a text that is checked only for its shape (a module, assembly or type name) holds no user or PC name.</summary>
    public bool HasNoNames(string? text) => string.IsNullOrEmpty(text) || !HasForbiddenWord(text);

    private bool HasForbiddenWord(string text)
    {
        foreach (var word in _forbidden)
        {
            for (var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase))
            {
                var before = at == 0 || !char.IsLetterOrDigit(text[at - 1]);
                var end = at + word.Length;
                var after = end >= text.Length || !char.IsLetterOrDigit(text[end]);
                if (before && after)
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Line breaks and runs of spaces become one space; curly quotes become straight ones.
    private static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        var space = false;
        foreach (var raw in text)
        {
            var c = raw switch
            {
                '\u2018' or '\u2019' => '\'',
                '\u201C' or '\u201D' => '"',
                _ => raw,
            };
            if (char.IsWhiteSpace(c))
            {
                space = builder.Length > 0;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    private bool IsRootedTypeName(string token) => HasKnownRoot(token) && RootedTypeShape().IsMatch(token) && !EndsWithFileExtension(token);

    // System., Microsoft., Windows., WinRT., Sentry., MS. and the app's own roots; a deep root (Portal.) only with three parts or more
    // (Portal.Pdf.Reading).
    private bool HasKnownRoot(string name)
    {
        var dot = name.IndexOf('.');
        if (dot <= 0)
        {
            return false;
        }

        var root = name[..dot];
        if (TypeRoots.Contains(root) || _profile.Roots.Contains(root))
        {
            return true;
        }

        return _profile.DeepRoots.Contains(root) && name.AsSpan(dot + 1).IndexOf('.') > 0;
    }

    // "Holiday.Jpg", "Report.PDF": a dotted name whose last part is a file type is a file, whatever its capitals.
    private static bool EndsWithFileExtension(string name)
    {
        var plain = name;
        var generic = plain.IndexOfAny(['[', '`', '(']);
        if (generic >= 0)
        {
            plain = plain[..generic];
        }

        var dot = plain.LastIndexOf('.');
        return dot >= 0 && FileExtensions.Contains(plain[(dot + 1)..]);
    }

    private bool MatchesPattern(string text)
    {
        foreach (var pattern in PatternTemplates)
        {
            var match = pattern.Match(text);
            if (!match.Success)
            {
                continue;
            }

            if ((match.Groups["code"] is { Success: true } code && !ErrorCodeNames.Contains(code.Value))
                || (match.Groups["type"] is { Success: true } type && !IsRootedTypeName(type.Value))
                || (match.Groups["reason"] is { Success: true } reason && !ReasonPhrases.Contains(reason.Value)))
            {
                continue;
            }

            return true;
        }

        foreach (var pattern in _profile.Patterns)
        {
            if (pattern.IsMatch(text, IsModuleName))
            {
                return true;
            }
        }

        return false;
    }


    private static readonly HashSet<string> TypeRoots = new(StringComparer.Ordinal)
    {
        "System", "Microsoft", "Windows", "WinRT", "Sentry", "MS",
    };

    // File types that turn a "Type.Name" into a file name. Kept broad: a type name never ends in one of these.
    private static readonly HashSet<string> FileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "jpg", "jpeg", "jpe", "jfif", "png", "gif", "bmp", "tif", "tiff", "heic", "heif", "webp", "raw", "cr2", "nef", "arw", "dng", "psd",
        "svg", "ico", "pdf", "doc", "docx", "docm", "dot", "dotx", "xls", "xlsx", "xlsm", "xlsb", "csv", "ppt", "pptx", "pps", "ppsx", "odt",
        "ods", "odp", "rtf", "txt", "md", "log", "ini", "cfg", "conf", "json", "xml", "yaml", "yml", "html", "htm", "mht", "eml", "msg",
        "pst", "ost", "vcf", "ics", "one", "zip", "rar", "7z", "tar", "gz", "tgz", "bz2", "xz", "cab", "iso", "img", "vhd", "vhdx", "vmdk",
        "mp3", "wav", "flac", "aac", "m4a", "ogg", "wma", "mp4", "m4v", "mov", "avi", "mkv", "wmv", "webm", "3gp", "dwg", "dxf", "skp",
        "blend", "fbx", "obj", "stl", "epub", "mobi", "lnk", "url", "bak", "tmp", "dat", "db", "sqlite", "accdb", "mdb", "key", "pem",
        "pfx", "cer", "crt", "ps1", "bat", "cmd", "sh", "py", "exe", "dll", "msi", "msix", "appx", "apk", "torrent", "kml", "gpx", "pages",
        "numbers", "indd", "ai", "eps", "sketch", "fig", "xd",
    };

    private static Regex Pattern(string pattern) => new(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    // Windows error code names, a fixed list (a name of the same shape that is not here is withheld).
    private static readonly HashSet<string> ErrorCodeNames = new(StringComparer.Ordinal)
    {
        "S_OK", "S_FALSE", "E_FAIL", "E_UNEXPECTED", "E_ACCESSDENIED", "E_INVALIDARG", "E_OUTOFMEMORY", "E_NOTIMPL", "E_NOINTERFACE",
        "E_POINTER", "E_HANDLE", "E_ABORT", "E_PENDING", "E_BOUNDS", "E_ILLEGAL_METHOD_CALL", "E_ILLEGAL_STATE_CHANGE",
        "E_ILLEGAL_DELEGATE_ASSIGNMENT", "E_CHANGED_STATE", "RPC_E_WRONG_THREAD", "RPC_E_DISCONNECTED", "RPC_E_SERVERCALL_RETRYLATER",
        "RPC_E_CALL_REJECTED", "RPC_E_CANTCALLOUT_ININPUTSYNCCALL", "RPC_E_SERVERFAULT", "RPC_S_SERVER_UNAVAILABLE", "RPC_S_CALL_FAILED",
        "CO_E_NOTINITIALIZED", "CO_E_SERVER_EXEC_FAILURE", "CLASS_E_CLASSNOTAVAILABLE", "REGDB_E_CLASSNOTREG", "DISP_E_EXCEPTION",
        "DISP_E_MEMBERNOTFOUND", "TYPE_E_ELEMENTNOTFOUND", "ERROR_ACCESS_DENIED", "ERROR_FILE_NOT_FOUND", "ERROR_PATH_NOT_FOUND",
        "ERROR_SHARING_VIOLATION", "ERROR_LOCK_VIOLATION", "ERROR_INVALID_HANDLE", "ERROR_INVALID_PARAMETER", "ERROR_NOT_READY",
        "ERROR_CANCELLED", "ERROR_OPERATION_ABORTED", "ERROR_TIMEOUT", "ERROR_INVALID_OPERATION", "ERROR_NOT_FOUND", "ERROR_FILE_EXISTS",
        "ERROR_ALREADY_EXISTS", "ERROR_DISK_FULL", "ERROR_BAD_NETPATH", "ERROR_BAD_NET_NAME", "ERROR_NETNAME_DELETED", "ERROR_SEM_TIMEOUT",
        "ERROR_DIR_NOT_EMPTY", "ERROR_FILENAME_EXCED_RANGE", "ERROR_CLOUD_FILE_PROVIDER_NOT_RUNNING", "ERROR_NOT_SUPPORTED",
        "ERROR_INSUFFICIENT_BUFFER", "ERROR_MORE_DATA", "ERROR_NO_MORE_ITEMS", "ERROR_BROKEN_PIPE", "ERROR_PIPE_NOT_CONNECTED",
        "ERROR_WRITE_PROTECT", "ERROR_HANDLE_EOF", "ERROR_INVALID_STATE", "STATUS_ACCESS_VIOLATION", "STATUS_STACK_OVERFLOW",
        "STATUS_STACK_BUFFER_OVERRUN", "STATUS_HEAP_CORRUPTION", "STATUS_FAIL_FAST_EXCEPTION", "WINCODEC_ERR_COMPONENTNOTFOUND",
        "WINCODEC_ERR_UNSUPPORTEDPIXELFORMAT", "WINCODEC_ERR_BADHEADER", "WINCODEC_ERR_WRONGSTATE", "DXGI_ERROR_DEVICE_REMOVED",
        "DXGI_ERROR_DEVICE_HUNG", "DXGI_ERROR_DEVICE_RESET", "D2DERR_RECREATE_TARGET", "APPMODEL_ERROR_NO_PACKAGE",
    };

    // Standard HTTP reason phrases.
    private static readonly HashSet<string> ReasonPhrases = new(StringComparer.Ordinal)
    {
        "Bad Request", "Unauthorized", "Payment Required", "Forbidden", "Not Found", "Method Not Allowed", "Not Acceptable",
        "Request Timeout", "Conflict", "Gone", "Precondition Failed", "Request Entity Too Large", "Unsupported Media Type",
        "Unprocessable Entity", "Too Many Requests", "Internal Server Error", "Not Implemented", "Bad Gateway", "Service Unavailable",
        "Gateway Timeout",
    };

    // Parameter names of framework argument errors.
    private static readonly HashSet<string> ParameterNames = new(StringComparer.Ordinal)
    {
        "index", "startIndex", "count", "length", "value", "key", "path", "source", "destination", "name", "item", "offset", "buffer",
        "array", "collection", "format", "input", "s", "uriString", "stream", "handle", "timeout", "millisecondsTimeout", "capacity",
        "options", "type", "target", "arg", "args", "other", "obj", "element", "parameter", "position", "size", "width", "height",
        "minimum", "maximum", "min", "max", "comparer", "predicate", "selector", "action", "func", "callback", "task", "tasks",
        "destinationArray", "sourceArray", "chars", "bytes", "encoding", "culture", "provider", "dueTime", "period", "state",
    };

    // Framework messages whose only variable parts are numbers, error codes, type names or HTTP reasons, each from a fixed list or form.
    private static readonly Regex[] PatternTemplates =
    [
        Pattern(@"^Exception of type '(?<type>[A-Za-z0-9_.`+]{1,200})' was thrown\.\z"),
        Pattern(@"^Error HRESULT (?<code>[A-Z][A-Z0-9_]{0,60}) has been returned from a call to a COM component\.\z"),
        Pattern(@"^Exception from HRESULT: 0x[0-9A-Fa-f]{8}(?: \((?<code>[A-Z][A-Z0-9_]{0,60})\))?\z"),
        Pattern(@"^Response status code does not indicate success: [0-9]{3} \((?<reason>[A-Za-z ]{1,40})\)\.\z"),
    ];

    [GeneratedRegex(@" ?\(Parameter '(?<name>[A-Za-z][A-Za-z0-9_]{0,40})'\)\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex ParameterSuffix();

    // A time stamp at the start of a log line ("2026-12-06T10:00:00.1234567+01:00 [INF] "), with an optional level and process id.
    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}[T ][0-9]{2}:[0-9]{2}:[0-9]{2}(?:[.,][0-9]{1,7})?(?:Z|[+-][0-9]{2}:?[0-9]{2})?(?: \[?(?:INF|WRN|ERR|DBG|FTL|TRC|INFO|WARN|ERROR|DEBUG|FATAL|TRACE|info|warn|error|debug|fatal|trace)\]?)?(?: pid=[0-9]{1,7})?:? ?", RegexOptions.CultureInvariant, 100)]
    private static partial Regex LogPrefix();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CodeKey();

    // One part of a frame's method name: Capitalised, get_/set_/add_/remove_ accessor, ctor/cctor, or a compiler-made <Name>… name.
    [GeneratedRegex(@"^(?:[A-Z][A-Za-z0-9]{0,80}(?:`[0-9]{1,2})?|(?:get|set|add|remove|op)_[A-Z][A-Za-z0-9]{0,80}|c?ctor|<[A-Z][A-Za-z0-9]{0,80}>(?:[a-z]__[0-9]{1,5}(?:_[0-9]{1,5})?|g__[A-Z][A-Za-z0-9]{0,80}\|[0-9]{1,5}_[0-9]{1,5}|\$)?|<>(?:c|c__DisplayClass[0-9]{1,5}_[0-9]{1,5}|[0-9]{1,5}__[0-9]{1,5}(?:_[0-9]{1,5})?))\z", RegexOptions.CultureInvariant)]
    private static partial Regex FramePart();

    // A return or argument type written without its namespace (Exception, IReadOnlyList): one capitalised identifier.
    [GeneratedRegex(@"^[A-Z][A-Za-z0-9]{0,60}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SimpleTypeName();

    // Root.Part.Part with every part an identifier that starts with a capital or an underscore, nested (+) and generic (`1, [..]) marks.
    [GeneratedRegex(@"^[A-Za-z]+(?:\.[A-Z][A-Za-z0-9]*(?:`[0-9]+)?)+(?:\+[A-Z][A-Za-z0-9]*(?:`[0-9]+)?)*(?:\[[A-Za-z0-9_.,`+\[\] ]*\])?\z", RegexOptions.CultureInvariant)]
    private static partial Regex RootedTypeShape();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*(?:`[0-9]+)?(?:[.+][A-Za-z_<][A-Za-z0-9_<>]*(?:`[0-9]+)?)*(?:\[[A-Za-z0-9_.,`+\[\] ]*\])?\z", RegexOptions.CultureInvariant)]
    private static partial Regex TypeNameShape();

    // Frame functions as the SDK writes them: "async Task<int> Namespace.Type.Method(string path, int count)", "Type+<>c.<Run>b__0_1".
    [GeneratedRegex(@"^[A-Za-z0-9_<>`\[\],.+()?&*:|$]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex CodeNameShape();

    [GeneratedRegex(@"^[A-Za-z0-9_\-]+(?:\.[A-Za-z0-9_\-]+)*\.(?:dll|exe|sys|winmd|DLL|EXE|SYS)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ModuleShape();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.\-]{0,200}(?:, Version=[0-9]+(?:\.[0-9]+){1,3}(?:, Culture=[A-Za-z\-]+)?(?:, PublicKeyToken=(?:null|[0-9a-fA-F]{16}))?)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex AssemblyShape();

}
