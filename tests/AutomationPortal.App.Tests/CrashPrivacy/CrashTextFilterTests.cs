using System.IO;
using System.Text.RegularExpressions;
using CrashPrivacy;
using AutomationPortal.App.Startup;
using Xunit;

namespace AutomationPortal.App.Tests.CrashLists;

/// <summary>
/// The shared crash-text filter: what is on its lists, and what this app gets from it with its own profile. The checks on the lists
/// fail as soon as a text is added that could carry something of the user.
/// </summary>
public sealed partial class CrashTextFilterTests
{
    // Made-up user data, each put into every place of every listed text.
    private static readonly string[] Names = ["Nora Carter", "Plan.docx", @"C:\Work\a.txt", "'ZZ tax'", "Invoke-AnnaTaxes", "nora@example.test"];

    // Listed texts that need a character the lists normally refuse, each with its reason.
    private static readonly Dictionary<string, string> Exceptions = new(StringComparer.Ordinal)
    {
        ["The I/O operation has been aborted because of either a thread exit or an application request."] = "I/O is the word itself",
        ["Couldn't create the share helper window."] = "apostrophe in a fixed English word",
        ["Windows wouldn't switch the power plan."] = "apostrophe in a fixed English word",
        ["The copy didn't match."] = "apostrophe in a fixed English word",
        ["The trimmed run history didn't verify, so the existing history was left as it was."] = "apostrophe in a fixed English word",
        ["Automation Portal's trigger system isn't running yet."] = "apostrophes in fixed English words",
        ["Automation Portal couldn't start listening for system events."] = "apostrophe in a fixed English word",
        ["Automation Portal's keyboard and system listener isn't running."] = "apostrophes in fixed English words",
        ["Automation Portal's keyboard listener didn't respond."] = "apostrophes in fixed English words",
    };

    private static readonly CrashTextProfile OtherApp = new(
        roots: ["AutomationPortal"],
        texts: CrashSharedTexts.WinUi.Keys,
        patterns:
        [
            new CrashTextPattern("Store add-on query failed (0x{hex8})."),
            new CrashTextPattern("PowerEnumerate failed with error code {number}."),
            new CrashTextPattern("Previous Microsoft Store {word} call did not complete before exit.", "purchase"),
        ]);

    private static readonly CrashTextFilter Other = new(OtherApp, "jdoe", "DESKTOP-7Q2X");

    private static CrashTextFilter App() => new(AutomationCrashTexts.Profile, "jdoe");

    private static IEnumerable<string> FixedTexts =>
        CrashSharedTexts.Framework.Keys.Concat(CrashSharedTexts.WinUi.Keys).Concat(AutomationCrashTexts.Profile.Texts);

    [Fact]
    public void No_fixed_text_has_a_placeholder_a_quote_or_a_path_character()
    {
        Assert.All(FixedTexts, text =>
        {
            if (!Exceptions.ContainsKey(text))
            {
                Assert.DoesNotMatch("[{}<>'\"`\u00B4\u2018-\u201F\u00AB\u00BB\u2039\u203A\uFF02\uFF07\\\\/@%]", text);
            }

            Assert.DoesNotMatch("[0-9]{6}", text);
            Assert.DoesNotMatch(@"[^\x20-\x7E]", text);
            Assert.Equal(text, SpaceRuns().Replace(text, " ").Trim());
        });
        Assert.All(Exceptions.Keys, text => Assert.Contains(text, FixedTexts));
    }

    [Fact]
    public void Every_shared_text_names_its_source()
    {
        Assert.All(CrashSharedTexts.Framework.Concat(CrashSharedTexts.WinUi), entry =>
            Assert.Matches(@"^(?:\.NET System\.[A-Za-z.]+ \w+|Windows 0x[0-9A-F]{8}|WinUI Microsoft\.ui\.xaml\.resources\.common\.dll)(?: \(other full stop\))?\z|^Taken over from the Files list; origin not traced\z", entry.Value));

        // Nothing new may come in without a source: only these older texts have none.
        Assert.Equal(8, CrashSharedTexts.Framework.Count(static e => e.Value.StartsWith("Taken over", StringComparison.Ordinal)));
        Assert.DoesNotContain(CrashSharedTexts.WinUi.Values, static s => s.StartsWith("Taken over", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Could not open {name}.")]
    [InlineData("Could not open {0}.")]
    [InlineData("Could not open {.*} now.")]
    [InlineData("Could not open {text}.")]
    [InlineData("Could not open {word}.")]
    [InlineData("Could not open { now.")]
    [InlineData("Could not open } now.")]
    [InlineData("a {number}")]
    [InlineData("Could not open file {hex}.")]
    [InlineData("Could not find user {hex8}.")]
    [InlineData("Could not call 0{hex} today.")]
    [InlineData("Could not call {number}{number}.")]
    [InlineData("Could not call {number}-{number} today.")]
    [InlineData("Could not call {number} {word} today.")]
    [InlineData("{number}")]
    public void A_pattern_with_an_open_variable_part_is_refused(string template) =>
        Assert.Throws<ArgumentException>(() => new CrashTextPattern(template));

    [Theory]
    [InlineData("Nora Carter")]
    [InlineData(".*")]
    [InlineData("plan.docx")]
    [InlineData("")]
    public void A_pattern_word_that_is_not_plain_is_refused(string word) =>
        Assert.Throws<ArgumentException>(() => new CrashTextPattern("The store call {word} failed.", word));

    [Theory]
    [InlineData("System.nora-carter_taxes-2026.exe", false)]
    [InlineData("Windows.Nora-Carter.dll", false)]
    [InlineData("Microsoft.nora.dll", false)]
    [InlineData("AutomationPortal.nora_taxes.dll", false)]
    [InlineData("AutomationPortal.Core.dll", true)]
    [InlineData("System.Private.CoreLib.dll", true)]
    [InlineData("Microsoft.ui.xaml.dll", true)]
    [InlineData("ntdll.dll", true)]
    public void A_module_under_a_known_name_has_the_form_of_a_net_name(string name, bool known)
    {
        Assert.Equal(known, Other.IsModuleName(name));
        Assert.Equal(known, new CrashTextFilter(new CrashTextProfile(["AutomationPortal"], patterns: [new CrashTextPattern("Module failed in {module}")])).IsAllowed("Module failed in " + name));
    }

    [Fact]
    public void A_line_break_after_a_listed_pattern_or_a_forbidden_word_in_it_withholds_it()
    {
        var pattern = new CrashTextPattern("PowerEnumerate failed with error code {number}.");
        Assert.True(pattern.IsMatch("PowerEnumerate failed with error code 5.", static _ => true));
        Assert.False(pattern.IsMatch("PowerEnumerate failed with error code 5.\n", static _ => true));

        Assert.True(Other.IsAllowed("Access is denied."));
        Assert.False(new CrashTextFilter(OtherApp, "denied").IsAllowed("Access is denied."));
    }

    [Fact]
    public void User_data_in_any_place_of_a_listed_text_withholds_it()
    {
        var app = App();
        foreach (var name in Names)
        {
            foreach (var text in FixedTexts)
            {
                foreach (var changed in Places(text, name))
                {
                    Assert.False(app.IsAllowed(changed), changed);
                    Assert.False(Other.IsAllowed(changed), changed);
                }
            }

            foreach (var pattern in AutomationCrashTexts.Profile.Patterns.Concat(OtherApp.Patterns))
            {
                var parts = VariablePart().Matches(pattern.Template);
                var plain = VariablePart().Replace(pattern.Template, m => Sample(m.Value, pattern));
                Assert.True(app.IsAllowed(plain) || Other.IsAllowed(plain), plain);
                foreach (var changed in Places(plain, name).Concat(parts.Select(part =>
                    VariablePart().Replace(pattern.Template, m => m.Index == part.Index ? name : Sample(m.Value, pattern)))))
                {
                    Assert.False(app.IsAllowed(changed), changed);
                    Assert.False(Other.IsAllowed(changed), changed);
                }
            }
        }

        static IEnumerable<string> Places(string text, string name)
        {
            yield return name + text;
            yield return name + " " + text;
            yield return text + name;
            yield return text + " " + name;
            var middle = text.IndexOf(' ', text.Length / 2);
            if (middle > 0)
            {
                yield return text[..middle] + " " + name + text[middle..];
            }
        }

        static string Sample(string part, CrashTextPattern pattern) => part switch
        {
            "{number}" or "{seconds}" => "12",
            "{module}" => "ntdll.dll",
            "{word}" => pattern.Words[0],
            _ => "C0000005",
        };
    }

    [Fact]
    public void Every_own_text_is_still_in_the_apps_source()
    {
        var source = Source().Where(static f => !Path.GetFileName(f.Path).StartsWith("AutomationCrashTexts", StringComparison.Ordinal)).ToList();
        foreach (var text in AutomationCrashTexts.Profile.Texts)
        {
            Assert.Contains(source, f => f.Text.Contains("\"" + text + "\"", StringComparison.Ordinal));
        }

        foreach (var pattern in AutomationCrashTexts.Profile.Patterns)
        {
            var start = pattern.Template[..pattern.Template.IndexOf('{')].Replace("0x", string.Empty, StringComparison.Ordinal);
            Assert.Contains(source, f => f.Text.Contains(start, StringComparison.Ordinal));
        }
    }

    // Each exception text in the source with a variable part, with a made-up name in every variable part.
    [Fact]
    public void No_exception_the_app_throws_carries_a_name_out()
    {
        var allow = App();
        var count = 0;
        foreach (var (path, text) in Source())
        {
            foreach (Match thrown in ThrownText().Matches(text))
            {
                var message = Hole().Replace(thrown.Groups["text"].Value, "Nora Carter").Replace("\\\"", "\"", StringComparison.Ordinal);
                if (!message.Contains("Nora Carter", StringComparison.Ordinal))
                {
                    continue;
                }

                count++;
                Assert.False(allow.IsAllowed(message), path + ": " + message);
                Assert.DoesNotContain("Nora", allow.WithheldFor("System.IO.IOException", 5) + allow.Filter(message), StringComparison.Ordinal);
            }
        }

        Assert.True(count > 50, $"Only {count} texts found: does the search still fit the source?");
    }

    // A name with a quoted word in it, as it is and as an app's own cleaning leaves it; and a script's function name.
    [Theory]
    [InlineData("Could not save Anna Smith 'draft' notes.pdf")]
    [InlineData("Could not save Anna Smith '<name>' notes.pdf")]
    [InlineData("Could not save Anna Smith <name> notes.pdf")]
    [InlineData("Could not save Anna Smith \"<text>\" notes.pdf")]
    [InlineData("Could not save Anna Smith <removed> notes.pdf")]
    [InlineData("Could not save Anna Smith  notes.pdf")]
    [InlineData("Invoke-AnnaTaxes")]
    [InlineData("Invoke-AnnaTaxes : Access is denied.")]
    [InlineData("The term 'Invoke-AnnaTaxes' is not recognized")]
    [InlineData("The item ' ZZ tax' could not start.")]
    [InlineData("The item '!Backup' could not start.")]
    [InlineData("The item '?Test' could not start.")]
    [InlineData("The item ':) list' could not start.")]
    [InlineData("The item '...notes' could not start.")]
    [InlineData("The item ''ZZ tax'' could not start.")]
    [InlineData("The item Shortcut'ZZ tax' could not start.")]
    [InlineData("The item ZZ tax' could not start.")]
    [InlineData("The item `ZZ tax` could not start.")]
    [InlineData("The item \uFF07ZZ tax\uFF07 could not start.")]
    [InlineData("The item \uFF02ZZ tax\uFF02 could not start.")]
    [InlineData("Nora Carter.gguf failed")]
    public void Names_in_and_out_of_quotes_are_withheld_in_every_app(string text)
    {
        foreach (var sent in new[] { App().Filter(text), Other.Filter(text), Other.FilterLines(text) })
        {
            Assert.Equal(CrashTextFilter.Withheld, sent);
        }

        Assert.Equal("System.IO.IOException 0x80070020 [message withheld]", Other.FilterMessage("System.IO.IOException", unchecked((int)0x80070020), text));
    }

    [Fact]
    public void A_script_function_name_is_no_type_module_or_frame()
    {
        Assert.False(Other.IsKnownTypeName("Invoke-AnnaTaxes"));
        Assert.False(Other.IsKnownTypeName("AnnaTaxes.Invoke"));
        Assert.False(Other.IsKnownAssembly("Invoke-AnnaTaxes, Version=1.0.0.0"));
        Assert.False(Other.IsModuleName("Invoke-AnnaTaxes.dll"));
        Assert.Null(Other.FrameFunction("Invoke-AnnaTaxes"));
        Assert.Null(Other.FrameFunction("void Script.Invoke-AnnaTaxes()"));
        Assert.Equal("0x00000005 [message withheld]", Other.WithheldFor("AnnaTaxes.Invoke", 5));
    }

    [Fact]
    public void An_app_knows_its_own_names_and_not_those_of_another()
    {
        Assert.True(Other.IsKnownTypeName("AutomationPortal.Core.ActionException"));
        Assert.False(Other.IsKnownTypeName("FilesPortal.Core.Io.CopyException"));
        Assert.False(Other.IsKnownTypeName("Portal.Pdf.Reading"));
        Assert.False(Other.IsModuleName("FilesPortal.exe"));
        Assert.True(App().IsKnownTypeName("AutomationPortal.Core.ActionException"));
        Assert.False(App().IsKnownTypeName("FilesPortal.Core.Io.CopyException"));
        Assert.False(Other.IsAllowed("Diagnostics report"));
        Assert.True(Other.IsAllowed("Access is denied."));
    }

    [Theory]
    [InlineData("Store add-on query failed (0x803F6107).", true)]
    [InlineData("Store add-on query failed (0x803F61).", false)]
    [InlineData("PowerEnumerate failed with error code 1722.", true)]
    [InlineData("PowerEnumerate failed with error code 123456.", false)]
    [InlineData("PowerEnumerate failed with error code \u0661\u0662.", false)]
    [InlineData("Previous Microsoft Store purchase call did not complete before exit.", true)]
    [InlineData("Previous Microsoft Store Nora call did not complete before exit.", false)]
    [InlineData("Element is already the child of another element.", true)]
    public void An_app_sends_its_own_patterns_and_the_shared_texts_it_takes_in(string text, bool goes)
    {
        Assert.Equal(goes, Other.IsAllowed(text));
        // Of these, only the Store text with the listed word is also on this app's own list.
        Assert.Equal(goes && text.StartsWith("Previous Microsoft Store", StringComparison.Ordinal), App().IsAllowed(text));
    }

    [Fact]
    public void A_translated_first_line_is_withheld_and_the_fixed_part_goes()
    {
        const string winUi = "Access denied.  Calling OpacityTransition API is not allowed on this object at this time, as this object currently has the RenderTransform property in use.";
        const int denied = unchecked((int)0x80070005);
        Assert.Equal("System.UnauthorizedAccessException 0x80070005 [message withheld] " + winUi, Other.FilterMessage("System.UnauthorizedAccessException", denied, "Acc\u00E8s refus\u00E9.\r\n\r\n" + winUi));
        Assert.Equal("System.IO.IOException 0x80070005 [message withheld] Access is denied.", Other.FilterMessage("System.IO.IOException", denied, "Could not open Nora Carter.docx\r\n\r\nAccess is denied."));
        Assert.Equal("System.IO.IOException 0x80070005 [message withheld]", Other.FilterMessage("System.IO.IOException", denied, "Access is denied. Nora\r\n\r\nNora Carter"));
        Assert.Equal("System.IO.IOException 0x80070005 [message withheld]", Other.FilterMessage("System.IO.IOException", denied, new string('a', 9000) + "\r\n\r\nAccess is denied."));
        Assert.Null(Other.FilterMessage("System.IO.IOException", denied, null));
    }

    [Fact]
    public void Random_messages_are_a_listed_text_or_withheld()
    {
        var random = new Random(4321);
        string[] pieces = ["Nora", "Carter", "Access is denied.", "Element not found.", "\r\n\r\n", "\n\n", " ", "'", "\"", "\uFF07", "C:\\Work", ".docx", "0x80070005", "Store add-on query failed (0x803F6107).", "(", ")", "Invoke-AnnaTaxes"];
        for (var i = 0; i < 20_000; i++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(1, 7)).Select(_ => pieces[random.Next(pieces.Length)]));
            var sent = Other.FilterMessage("System.IO.IOException", 5, text)!;
            Assert.DoesNotContain("Nora", sent, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Carter", sent, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Work", sent, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("docx", sent, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Anna", sent, StringComparison.OrdinalIgnoreCase);
            Assert.True(sent == text || sent.StartsWith("System.IO.IOException 0x00000005 [message withheld]", StringComparison.Ordinal), sent);
        }
    }

    // The source files of the app and its libraries.
    private static IEnumerable<(string Path, string Text)> Source()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AutomationPortal.sln")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (!path.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase) && !path.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase))
            {
                yield return (path, File.ReadAllText(path));
            }
        }
    }

    [GeneratedRegex(@"throw new \w+\(\$""(?<text>(?:[^""\\\r\n]|\\.)*)""")]
    private static partial Regex ThrownText();

    [GeneratedRegex(@"\{[^{}]*\}")]
    private static partial Regex Hole();

    [GeneratedRegex(@"\{[a-z0-9]+\}")]
    private static partial Regex VariablePart();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRuns();
}
