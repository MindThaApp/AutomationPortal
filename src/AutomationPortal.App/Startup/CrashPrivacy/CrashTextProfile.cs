using System.Text;
using System.Text.RegularExpressions;

namespace CrashPrivacy;

/// <summary>
/// What is an app's own in <see cref="CrashTextFilter"/>: the first part of its namespaces, its modules, and its own fixed texts and
/// patterns. Texts come from the app's source code only, and never hold anything a user typed, a file, device or person's name, or the
/// text of another program.
/// </summary>
public sealed class CrashTextProfile
{
    /// <param name="roots">First parts of the app's namespaces (<c>FilesPortal</c>).</param>
    /// <param name="deepRoots">First parts that count only in a name of three parts or more (<c>Portal</c> in <c>Portal.Pdf.Reading</c>).</param>
    /// <param name="modules">The app's module names, without ending.</param>
    /// <param name="texts">The app's own fixed texts, and shared ones it takes in.</param>
    /// <param name="patterns">The app's own texts with a number, code or listed word in them.</param>
    public CrashTextProfile(
        IEnumerable<string> roots,
        IEnumerable<string>? deepRoots = null,
        IEnumerable<string>? modules = null,
        IEnumerable<string>? texts = null,
        IEnumerable<CrashTextPattern>? patterns = null)
    {
        ArgumentNullException.ThrowIfNull(roots);
        Roots = new HashSet<string>(roots, StringComparer.Ordinal);
        DeepRoots = new HashSet<string>(deepRoots ?? [], StringComparer.Ordinal);
        Modules = new HashSet<string>(modules ?? [], StringComparer.OrdinalIgnoreCase);
        Texts = new HashSet<string>(texts ?? [], StringComparer.Ordinal);
        Patterns = [.. patterns ?? []];
    }

    public IReadOnlySet<string> Roots { get; }

    public IReadOnlySet<string> DeepRoots { get; }

    public IReadOnlySet<string> Modules { get; }

    public IReadOnlySet<string> Texts { get; }

    public IReadOnlyList<CrashTextPattern> Patterns { get; }

    /// <summary>
    /// Whether anything after a known first part counts as a module (<c>System.any-text_1.dll</c>). Only Files Portal has this, so that
    /// it sends what it always sent. Elsewhere such a name has the form of a .NET name.
    /// </summary>
    public bool LooseModuleNames { get; init; }
}

/// <summary>
/// A fixed text with variable parts of a closed kind, matched as a whole. The kinds: <c>{number}</c> (1 to 5 digits), <c>{seconds}</c>
/// (1 to 6 digits), <c>{hex}</c> (1 to 8 hex digits) and <c>{hex8}</c> (8 hex digits), both only right after <c>0x</c>, <c>{module}</c>
/// (a module the filter knows) and <c>{word}</c> (one of the words given). Any other name between braces is refused, and so are two
/// parts without a word between them, which could hold a phone number. The words and the text are for constants in the source code
/// only; nothing here can see whether a value came from the user.
/// </summary>
public sealed partial class CrashTextPattern
{
    private readonly Regex _regex;

    /// <exception cref="ArgumentException">The text has an unknown kind, a loose brace, no fixed wording or a word that is not plain.</exception>
    public CrashTextPattern(string template, params string[] words)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(template);
        ArgumentNullException.ThrowIfNull(words);
        if (words.Any(static w => !PlainWord().IsMatch(w)))
        {
            throw new ArgumentException("A listed word holds only letters and hyphens.", nameof(words));
        }

        var pattern = new StringBuilder("^");
        var at = 0;
        var letters = 0;
        foreach (Match part in Placeholder().Matches(template))
        {
            var before = template[at..part.Index];
            var kind = part.Groups["kind"].Value;
            if (at > 0 && !before.Any(char.IsAsciiLetter))
            {
                throw new ArgumentException("Two variable parts need a word between them.", nameof(template));
            }

            if (kind is "hex" or "hex8" && !before.EndsWith("0x", StringComparison.Ordinal))
            {
                throw new ArgumentException("A hex number stands right after 0x.", nameof(template));
            }

            letters += Fixed(pattern, before);
            pattern.Append(kind switch
            {
                "number" => "[0-9]{1,5}",
                "seconds" => "[0-9]{1,6}",
                "hex" => "[0-9A-Fa-f]{1,8}",
                "hex8" => "[0-9A-Fa-f]{8}",
                "module" => @"(?<module>[A-Za-z0-9_\-]{1,64}(?:\.[A-Za-z0-9_\-]{1,64}){0,6}\.(?:dll|exe|sys|DLL|EXE|SYS))",
                "word" when words.Length > 0 => "(?:" + string.Join('|', words.Select(Regex.Escape)) + ")",
                _ => throw new ArgumentException("Unknown kind of variable part.", nameof(template)),
            });
            at = part.Index + part.Length;
        }

        letters += Fixed(pattern, template[at..]);
        if (letters < 8)
        {
            throw new ArgumentException("A pattern needs fixed wording.", nameof(template));
        }

        Template = template;
        Words = [.. words];
        _regex = new Regex(pattern.Append(@"\z").ToString(), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }

    /// <summary>The text with its variable parts between braces.</summary>
    public string Template { get; }

    public IReadOnlyList<string> Words { get; }

    internal bool IsMatch(string text, Func<string, bool> isModule)
    {
        var match = _regex.Match(text);
        return match.Success && match.Groups["module"].Captures.All(c => isModule(c.Value));
    }

    // Adds fixed wording to the pattern and counts its letters.
    private static int Fixed(StringBuilder pattern, string text)
    {
        if (text.AsSpan().IndexOfAny('{', '}') >= 0)
        {
            throw new ArgumentException("Unknown kind of variable part.", nameof(text));
        }

        pattern.Append(Regex.Escape(text));
        return text.Count(char.IsAsciiLetter);
    }

    [GeneratedRegex(@"\{(?<kind>[a-z0-9]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z\-]{0,31}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PlainWord();
}
