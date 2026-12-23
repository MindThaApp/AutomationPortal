using System.Diagnostics;
using AutomationPortal.App.Startup;
using Xunit;
using Xunit.Abstractions;

namespace AutomationPortal.App.Tests;

public sealed class CrashReportRedactorTests(ITestOutputHelper output)
{
    private static AutomationPortalCrashRedactor Redactor() =>
        new("Bob", "BOBS-PC", "CONTOSO", @"C:\Users\Bob");

    [Fact]
    public void Url_with_query_is_removed()
    {
        var text = Redactor().Redact("Request to https://api.example.com/v1/orders?customer=jane&token=abc123 failed");
        Assert.DoesNotContain("example", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("jane", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("abc123", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(AutomationPortalCrashRedactor.UrlToken, text);
        Assert.Equal(text, Redactor().Redact(text));
    }

    [Fact]
    public void Plain_web_addresses_are_removed()
    {
        var text = Redactor().Redact("See https://example.com and http://example.org/docs/private.");
        Assert.DoesNotContain("example.com", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("example.org", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(AutomationPortalCrashRedactor.UrlToken, text);
        Assert.Equal(text, Redactor().Redact(text));
    }

    [Theory]
    [InlineData("Invalid key sk-proj-AbCdEf1234567890XyZ")]
    [InlineData("api_key=Zx81QwErTy99Uu")]
    [InlineData("Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.payload.sig")]
    [InlineData("used 9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08")]
    public void Keys_and_tokens_are_removed(string input)
    {
        var text = Redactor().Redact(input);
        Assert.Contains(AutomationPortalCrashRedactor.SecretToken, text);
        Assert.DoesNotContain("AbCdEf", text);
        Assert.DoesNotContain("Zx81", text);
        Assert.DoesNotContain("eyJ", text);
        Assert.DoesNotContain("9f86d", text);
        Assert.Equal(text, Redactor().Redact(text));
    }

    [Theory]
    [InlineData(@"Could not find file 'C:\Users\Bob\Documents\Report.docx'.", "Report")]
    [InlineData(@"Access to the path 'C:\Users\Bob\OneDrive - Contoso\Taxes 2026\Return.pdf' is denied.", "Contoso")]
    [InlineData(@"The network path was not found: \\fileserver\HR\Salaries\Q3 Review.xlsx", "Salaries")]
    [InlineData(@"The network path was not found: \\fileserver\HR\Salaries\Q3 Review.xlsx", "fileserver")]
    [InlineData("Shortcut 'Backup holiday photos' failed at step 3", "holiday")]
    [InlineData("Shortcut \"Pay Mum's rent\" failed", "rent")]
    [InlineData("Shortcut \u201CMorning routine\u201D failed", "Morning")]
    [InlineData("Could not copy Report.docx to the share", "Report")]
    [InlineData("Could not copy Holiday-2026(1).jpeg to the share", "Holiday")]
    [InlineData(@"Denied for CONTOSO\bob.smith", "bob.smith")]
    [InlineData(@"Denied for BOBS-PC\Bob", "BOBS-PC")]
    [InlineData("Owner S-1-5-21-1004336348-1177238915-682003330-1001 not allowed", "1004336348")]
    [InlineData("Clipboard held 'my bank PIN is 4821'", "4821")]
    public void Realistic_messages_do_not_leak(string input, string secret)
    {
        var text = Redactor().Redact(input);
        Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Bob", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(text, Redactor().Redact(text));
    }

    [Theory]
    [InlineData("The shortcut \"Backup holiday photos\" failed: Couldn't understand 'my private text' as a date.", "Backup|holiday|photos|private")]
    [InlineData("The shortcut \"Pay Mum's rent\" failed: Missing value", "Pay|Mum|rent")]
    public void Shortcut_names_and_user_text_in_quotes_are_removed(string input, string secrets)
    {
        var text = Redactor().Redact(input);
        foreach (var secret in secrets.Split('|'))
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(AutomationPortalCrashRedactor.NameToken, text);
        Assert.StartsWith("The shortcut <name> failed:", text);
        Assert.Equal(text, Redactor().Redact(text));
    }

    [Theory]
    [InlineData("The command failed (exit code 1). Output: \"Customer Alice Smith token=sk-proj-AbCdEf1234567890XyZ\"", "Alice|Smith|AbCdEf")]
    [InlineData("The command failed (exit code 1). api_key=Secret12345 https://internal.corp/report", "Secret12345|internal.corp|report")]
    public void Script_output_in_error_messages_is_scrubbed(string input, string secrets)
    {
        var text = Redactor().Redact(input);
        foreach (var secret in secrets.Split('|'))
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(text, Redactor().Redact(text));
    }

    [Theory]
    [InlineData("Couldn't understand 'Dinner with Anna https://maps.google.com/x' as a date.", "Dinner|with|Anna|maps|google")]
    [InlineData(@"The shortcut ""Copy Anna's invoices to D:\Archive"" failed", "Copy|Anna|invoices|Archive")]
    [InlineData("Couldn't understand 'Dinner with Anna https://maps.google.com/x", "Dinner|with|Anna|maps|google")]
    [InlineData(@"The shortcut ""Copy Anna's invoices to D:\Archive", "Copy|Anna|invoices|Archive")]
    [InlineData("Error in 'Anna's secret' today", "Anna|secret")]
    [InlineData("Shortcut \u201CMorning routine", "Morning|routine")]
    public void Quoted_urls_and_paths_never_eat_closing_quote_or_leak_inside_words(string input, string secrets)
    {
        var text = Redactor().Redact(input);
        foreach (var secret in secrets.Split('|'))
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(AutomationPortalCrashRedactor.NameToken, text);
        Assert.Equal(text, Redactor().Redact(text));
    }

    [Theory]
    [InlineData("Could not run payroll-anna.ps1", "payroll|anna")]
    [InlineData("Could not run backup-anna.bat", "backup|anna")]
    [InlineData("Could not run deploy-anna.cmd", "deploy|anna")]
    [InlineData("Could not import Anna-Taxes.autoportal", "Anna|Taxes")]
    [InlineData("Could not import Anna-Taxes.flowmate", "Anna|Taxes")]
    [InlineData("Could not run export-anna.py", "export|anna")]
    [InlineData("Could not run cleanup-anna.vbs", "cleanup|anna")]
    [InlineData("Could not import helpers-anna.psm1", "helpers|anna")]
    [InlineData("Could not run My Secret.ps1", "Secret")]
    public void Bare_app_and_script_filenames_are_redacted(string input, string secrets)
    {
        var text = Redactor().Redact(input);
        foreach (var secret in secrets.Split('|'))
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<file>.", text);
        Assert.Equal(text, Redactor().Redact(text));

        // Also verify ScrubExtras directly handles the app's extra bare file names.
        foreach (var ext in new[] { "ps1", "bat", "cmd", "autoportal", "flowmate", "py", "vbs", "psm1" })
        {
            var extras = AutomationPortalCrashRedactor.ScrubExtras($"Could not run payroll-anna.{ext}");
            Assert.DoesNotContain("payroll", extras, StringComparison.OrdinalIgnoreCase);
            Assert.Contains($"<file>.{ext}", extras);
        }
    }

    [Fact]
    public void Shared_plus_app_extensions_cover_every_extension_from_main()
    {
        string[] mainExtensions =
        [
            "doc", "docx", "xls", "xlsx", "ppt", "pptx", "pdf", "txt", "csv", "rtf", "odt", "ods", "md",
            "png", "jpg", "jpeg", "gif", "bmp", "webp", "heic", "tif", "tiff", "svg",
            "zip", "7z", "rar", "mp3", "mp4", "m4a", "wav", "mkv", "avi", "mov",
            "json", "xml", "htm", "html", "log", "ini", "lnk",
            "ps1", "bat", "cmd", "autoportal", "flowmate", "py", "vbs", "psm1",
        ];

        var missingFromShared = mainExtensions
            .Where(ext => !CrashPrivacy.CrashReportRedactor.SharedDocumentExtensions.Contains(ext))
            .ToArray();

        Assert.Equal(["ps1", "bat", "cmd", "autoportal", "flowmate", "py", "vbs", "psm1"], missingFromShared);
        Assert.All(missingFromShared, ext => Assert.Contains(ext, AutomationPortalCrashRedactor.ExtraFileExtensions));

        var covered = new HashSet<string>(CrashPrivacy.CrashReportRedactor.SharedDocumentExtensions, StringComparer.OrdinalIgnoreCase);
        covered.UnionWith(AutomationPortalCrashRedactor.ExtraFileExtensions);
        Assert.All(mainExtensions, ext => Assert.Contains(ext, covered));
    }

    [Theory]
    [InlineData("Ordner \u201EKestrel Vault\u201C nicht gefunden", "Kestrel|Vault", "Ordner <name> nicht gefunden")]
    [InlineData("Ordner \u201AAmber Ledger\u2018 nicht gefunden", "Amber|Ledger", "Ordner <name> nicht gefunden")]
    [InlineData("Dossier \u00AB Cobalt Annex \u00BB introuvable", "Cobalt|Annex", "Dossier <name> introuvable")]
    [InlineData("Dossier \u00AB\u00A0Cobalt Annex\u00A0\u00BB introuvable", "Cobalt|Annex", "Dossier <name> introuvable")]
    [InlineData("\u041F\u0430\u043F\u043A\u0430 \u00ABFjord Depot\u00BB \u043D\u0435 \u043D\u0430\u0439\u0434\u0435\u043D\u0430", "Fjord|Depot", "\u041F\u0430\u043F\u043A\u0430 <name> \u043D\u0435 \u043D\u0430\u0439\u0434\u0435\u043D\u0430")]
    [InlineData("Folder \u201ECedar Alcove\u201D nie istnieje", "Cedar|Alcove", "Folder <name> nie istnieje")]
    [InlineData("Mappen \u201DLinden Nook\u201D hittades inte", "Linden|Nook", "Mappen <name> hittades inte")]
    [InlineData("\u30D5\u30A9\u30EB\u30C0\u300CQuarry Shelf\u300D\u304C\u898B\u3064\u304B\u308A\u307E\u305B\u3093", "Quarry|Shelf", "\u30D5\u30A9\u30EB\u30C0<name>\u304C\u898B\u3064\u304B\u308A\u307E\u305B\u3093")]
    [InlineData("\u8CC7\u6599\u593E\u300EHarbor Crate\u300F\u627E\u4E0D\u5230", "Harbor|Crate", "\u8CC7\u6599\u593E<name>\u627E\u4E0D\u5230")]
    [InlineData("Ordner \u2039Bramble Loft\u203A fehlt", "Bramble|Loft", "Ordner <name> fehlt")]
    [InlineData("Dossier \u2039 Pebble Shed \u203A manquant", "Pebble|Shed", "Dossier <name> manquant")]
    public void Quoted_names_in_app_languages_are_redacted(string input, string secrets, string expected)
    {
        var text = Redactor().Redact(input);
        foreach (var secret in secrets.Split('|'))
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(expected, text);
        Assert.Equal(text, Redactor().Redact(text));
    }

    [Theory]
    [InlineData("Shortcut \u201EKestrel Vault\nsecond secret\r\nthird secret", "Kestrel|Vault|second|third")]
    [InlineData("Shortcut \u201AAmber Ledger\nmore secret", "Amber|Ledger|more|secret")]
    [InlineData("Dossier \u00AB Cobalt Annex\nsecond secret", "Cobalt|Annex|second|secret")]
    [InlineData("Mappen \u201DLinden Nook\nsecond secret", "Linden|Nook|second|secret")]
    [InlineData("\u30D5\u30A9\u30EB\u30C0\u300CQuarry Shelf\nsecond secret", "Quarry|Shelf|second|secret")]
    [InlineData("\u8CC7\u6599\u593E\u300EHarbor Crate\nsecond secret", "Harbor|Crate|second|secret")]
    [InlineData("Ordner \u2039Bramble Loft\nsecond secret", "Bramble|Loft|second|secret")]
    [InlineData("Shortcut 'Pebble Shed\nsecond secret", "Pebble|Shed|second|secret")]
    [InlineData("Shortcut \"Pebble Shed\r\nsecond secret", "Pebble|Shed|second|secret")]
    public void Unclosed_quotes_run_to_end_of_text_across_line_breaks(string input, string secrets)
    {
        var text = Redactor().Redact(input);
        foreach (var secret in secrets.Split('|'))
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(AutomationPortalCrashRedactor.NameToken, text);
        Assert.DoesNotContain("\n", text);
        Assert.DoesNotContain("\r", text);
        Assert.Equal(text, Redactor().Redact(text));
    }

    [Theory]
    [InlineData("The string is missing the terminator: \".\nThe shortcut \"Anna Taxes\" failed.", "Anna|Taxes")]
    [InlineData("The string is missing the terminator: \". The shortcut \"Anna Taxes\" failed.", "Anna|Taxes")]
    [InlineData("The string is missing the terminator: \".\nThe shortcut \"\U0001F4F7 Anna Taxes\" failed.", "Anna|Taxes")]
    [InlineData("The string is missing the terminator: \".\nThe shortcut \"(Anna) Taxes\" failed.", "Anna|Taxes")]
    [InlineData("The string is missing the terminator: \".\nThe shortcut \"#Anna Taxes\" failed.", "Anna|Taxes")]
    [InlineData("The string is missing the terminator: \".\nThe shortcut \"123 Anna Taxes\" failed.", "Anna|Taxes")]
    [InlineData("The string is missing the terminator: '.\nThe shortcut '\U0001F4F7 Anna Taxes' failed.", "Anna|Taxes")]
    [InlineData("The string is missing the terminator: '.\nThe shortcut '(Anna) Taxes' failed.", "Anna|Taxes")]
    [InlineData("The string is missing the terminator: '.\nThe shortcut '#Anna Taxes' failed.", "Anna|Taxes")]
    [InlineData("The shortcut \"The \"Anna\" folder\" failed.", "Anna|folder")]
    [InlineData("The shortcut \"The\n\"Anna\" folder\" failed.", "Anna|folder")]
    [InlineData("The shortcut \"Print 5\" Anna Taxes\" failed.", "Anna|Taxes")]
    [InlineData("The shortcut 'My parents' photos' failed.", "parents|photos")]
    [InlineData("\"(Anna) Taxes\"", "Anna|Taxes")]
    [InlineData("'#Anna Taxes'", "Anna|Taxes")]
    [InlineData("\"\U0001F4F7 Anna Taxes\"", "Anna|Taxes")]
    public void Stray_and_nested_ascii_quotes_never_expose_quoted_names(string input, string secrets)
    {
        var text = Redactor().Redact(input);
        foreach (var secret in secrets.Split('|'))
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(AutomationPortalCrashRedactor.NameToken, text);
        Assert.Equal(text, Redactor().Redact(text));
    }

    [Theory]
    [InlineData("Shortcut \u201Eunclosed\nShortcut \u201CAnna Taxes\u201D failed.", "Anna|Taxes")]
    [InlineData("Shortcut \u201Eunclosed. Shortcut \u201CAnna Taxes\u201D failed.", "Anna|Taxes")]
    [InlineData("Shortcut \u201Eunclosed\nShortcut \u201C Anna Taxes \u201D failed.", "Anna|Taxes")]
    [InlineData("Shortcut \u201Eunclosed\nShortcut \u201C\U0001F4F7 Anna Taxes\u201D failed.", "Anna|Taxes")]
    [InlineData("Shortcut \u201Eunclosed\nShortcut \u201C(Anna) Taxes\u201D failed.", "Anna|Taxes")]
    [InlineData("Shortcut \u201Eunclosed\nShortcut \u201C#Anna Taxes\u201D failed.", "Anna|Taxes")]
    [InlineData("Shortcut \u201Aunclosed\nShortcut \u2018Anna Taxes\u2019 failed.", "Anna|Taxes")]
    [InlineData("Shortcut \u201Aunclosed. Shortcut \u2018Anna Taxes\u2019 failed.", "Anna|Taxes")]
    [InlineData("Shortcut \u201Aunclosed\nShortcut \u2018#Anna Taxes\u2019 failed.", "Anna|Taxes")]
    [InlineData("Shortcut \u201Dunclosed\nShortcut \u201DAnna Taxes\u201D failed.", "Anna|Taxes")]
    [InlineData("Shortcut \u201Dunclosed\nShortcut \u201D(Anna) Taxes\u201D failed.", "Anna|Taxes")]
    [InlineData("Shortcut \u201Cunclosed\nShortcut \u201DAnna Taxes\u201D failed.", "Anna|Taxes")]
    [InlineData("Shortcut \u201Cunclosed\nShortcut \u201D\U0001F4F7 Anna Taxes\u201D failed.", "Anna|Taxes")]
    [InlineData("Shortcut \u2019unclosed\nShortcut \u2019#Anna Taxes\u2019 failed.", "Anna|Taxes")]
    [InlineData("Shortcut \u2018unclosed\nShortcut \u2019(Anna) Taxes\u2019 failed.", "Anna|Taxes")]
    public void Unclosed_low_and_curly_quotes_do_not_close_at_following_opening_quote(string input, string secrets)
    {
        var text = Redactor().Redact(input);
        foreach (var secret in secrets.Split('|'))
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(AutomationPortalCrashRedactor.NameToken, text);
        Assert.Equal(text, Redactor().Redact(text));
    }

    [Theory]
    [InlineData("\u30D5\u30A9\u30EB\u30C0'Anna Taxes'\u304C\u898B\u3064\u304B\u308A\u307E\u305B\u3093", "Anna|Taxes", "\u30D5\u30A9\u30EB\u30C0<name>\u304C\u898B\u3064\u304B\u308A\u307E\u305B\u3093")]
    [InlineData("\u30D5\u30A9\u30EB\u30C0\"Anna Taxes\"\u304C\u898B\u3064\u304B\u308A\u307E\u305B\u3093", "Anna|Taxes", "\u30D5\u30A9\u30EB\u30C0<name>\u304C\u898B\u3064\u304B\u308A\u307E\u305B\u3093")]
    [InlineData("\u30D5\u30A9\u30EB\u30C0\u201CAnna Taxes\u201D\u304C\u898B\u3064\u304B\u308A\u307E\u305B\u3093", "Anna|Taxes", "\u30D5\u30A9\u30EB\u30C0<name>\u304C\u898B\u3064\u304B\u308A\u307E\u305B\u3093")]
    [InlineData("\u30D5\u30A9\u30EB\u30C0\"\u7530\u4E2D\"\u304C\u898B\u3064\u304B\u308A\u307E\u305B\u3093", "\u7530\u4E2D", "\u30D5\u30A9\u30EB\u30C0<name>\u304C\u898B\u3064\u304B\u308A\u307E\u305B\u3093")]
    [InlineData("Ordner \u00BBAnna Taxes\u00AB fehlt", "Anna|Taxes", "Ordner <name> fehlt")]
    [InlineData("Ordner \u203AAnna Taxes\u2039 fehlt", "Anna|Taxes", "Ordner <name> fehlt")]
    public void Quotes_without_spaces_and_reverse_guillemets_are_redacted(string input, string secrets, string expected)
    {
        var text = Redactor().Redact(input);
        foreach (var secret in secrets.Split('|'))
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(expected, text);
        Assert.Equal(text, Redactor().Redact(text));
    }

    [Theory]
    [InlineData(@"Could not find file 'C:\Users\Someone\Documents\Bob's review.docx'", "Someone|Bob|review|docx")]
    [InlineData("Could not replace 'Bob's review.docx'", "Bob|review|docx")]
    [InlineData("Could not replace 'Plain review.docx'.", "Plain|review|docx")]
    [InlineData("Could not replace 'Bob's and Alice's review.docx'.", "Bob|Alice|review|docx")]
    [InlineData("Could not replace 'Bob\u2019s review.docx'.", "Bob|review|docx")]
    [InlineData("Could not replace \u2018Bob\u2019s review.docx\u2019.", "Bob|review|docx")]
    [InlineData("Could not open 'Bob's Quarterly Review'", "Bob|Quarterly|Review")]
    public void Quoted_names_with_apostrophes_and_extensions_are_redacted(string input, string secrets)
    {
        var text = Redactor().Redact(input);
        foreach (var secret in secrets.Split('|'))
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(text, Redactor().Redact(text));
    }

    [Theory]
    [InlineData("Could not replace item because the target is read-only.")]
    [InlineData("The operation timed out after 30 seconds; please try again.")]
    [InlineData("It couldn't finish because the service isn't ready yet.")]
    public void Ordinary_error_texts_stay_readable(string input)
    {
        Assert.Equal(input, Redactor().Redact(input));
    }

    [Theory]
    [InlineData("Could not load file or assembly 'Newtonsoft.Json, Version=13.0.0.0, Culture=neutral, PublicKeyToken=30ad4fe6b2a6aeed'. The system cannot find the file specified.", "Could not load file or assembly <name>. The system cannot find the file specified.")]
    [InlineData("App version 1.4.2.0 installed, Newtonsoft.Json 13.0.3, SomeLib 3.0.0.0", "App version 1.4.2.0 installed, Newtonsoft.Json 13.0.3, SomeLib 3.0.0.0")]
    [InlineData("Method not found: 'Void Newtonsoft.Json.JsonConvert.Foo()'.", "Method not found: <name>.")]
    [InlineData("System.Text.Json.JsonException: The JSON value could not be converted to System.Int32. Path: $.a | LineNumber: 0 | BytePositionInLine: 12.", "System.Text.Json.JsonException: The JSON value could not be converted to System.Int32. Path: $.a | LineNumber: 0 | BytePositionInLine: 12.")]
    [InlineData("See https://example.com and http://example.org.", "See <url> and <url>")]
    [InlineData("He said \"Stop\" and 'Pause'; it doesn't work and/or crashes, 24/7, since 12/22/2026 at 12:30:45.", "He said <name> and <name>; it doesn't work and/or crashes, 24/7, since 12/22/2026 at 12:30:45.")]
    [InlineData("HRESULT: 0x8007000E, code 80070005 (E_ACCESSDENIED), Error -2147024891 at line 42:17", "HRESULT: 0x8007000E, code 80070005 (E_ACCESSDENIED), Error -2147024891 at line 42:17")]
    [InlineData("Connected over TCP/IP at 12 MB/s, true/false", "Connected over TCP/IP at 12 MB/s, true/false")]
    [InlineData("OneDrive is not signed in", "OneDrive is not signed in")]
    [InlineData("std::vector, Foo::Bar, List`1[[System.String]] and MainWindow+<>c__DisplayClass12_0.<Open>b__0()", "std::vector, Foo::Bar, List`1[[System.String]] and MainWindow+<>c__DisplayClass12_0.<Open>b__0()")]
    [InlineData("deskpal@1.3.6 started, serial port COM3 is open, the label is wrong", "deskpal@1.3.6 started, serial port COM3 is open, the label is wrong")]
    [InlineData(@"Loaded C:\Windows\System32\ntdll.dll and ""C:\Program Files (x86)\Tool\Tool.exe"", then C:\Program Files\WindowsApps\App_1.0.0.0_x64__abc\App.dll.", @"Loaded C:\Windows\System32\ntdll.dll and <name>, then C:\Program Files\WindowsApps\App_1.0.0.0_x64__abc\App.dll.")]
    [InlineData("   at MyApp.Core.Store.Save[T](String path, T value) in /_/src/MyApp.Core/Store.cs:line 214", "   at MyApp.Core.Store.Save[T](String path, T value) in /_/src/MyApp.Core/Store.cs:line 214")]
    [InlineData("at Foo() in /_/src/A/B.cs:line 12 --- at Bar() in /_/src/C.cs:line 9", "at Foo() in /_/src/A/B.cs:line 12 --- at Bar() in /_/src/C.cs:line 9")]
    public void Ordinary_dotnet_messages_keep_expected_output(string input, string expected)
    {
        Assert.Equal(expected, Redactor().Redact(input));
    }

    [Fact]
    public void Random_stray_quotes_of_every_kind_around_quoted_name_never_leak_it()
    {
        var r = Redactor();
        var rng = new Random(8705);
        (string Open, string Close)[] wrappers =
        [
            ("\"", "\""),
            ("'", "'"),
            ("\u2018", "\u2019"),
            ("\u2019", "\u2019"),
            ("\u201C", "\u201D"),
            ("\u201E", "\u201C"),
            ("\u201E", "\u201D"),
            ("\u201A", "\u2018"),
            ("\u201D", "\u201D"),
            ("\u00AB", "\u00BB"),
            ("\u00AB ", " \u00BB"),
            ("\u00BB", "\u00AB"),
            ("\u2039", "\u203A"),
            ("\u2039 ", " \u203A"),
            ("\u203A", "\u2039"),
            ("\u300C", "\u300D"),
            ("\u300E", "\u300F"),
        ];
        char[] strayChars =
        [
            '\'', '"',
            '\u2018', '\u2019',
            '\u201C', '\u201D',
            '\u201E', '\u201A',
            '\u00AB', '\u00BB',
            '\u2039', '\u203A',
            '\u300C', '\u300D',
            '\u300E', '\u300F',
        ];
        (string Name, string Secret)[] sampleNames =
        [
            ("Anna Taxes", "Anna"),
            ("\U0001F4F7 Anna Taxes", "Anna"),
            ("(Anna) Taxes", "Anna"),
            ("#Anna Taxes", "Anna"),
            ("123 Anna Taxes", "Anna"),
            ("\u0410\u043D\u043D\u0430 Taxes", "\u0410\u043D\u043D\u0430"),
            ("\u7530\u4E2D Taxes", "\u7530\u4E2D"),
        ];
        string[] words = ["error", "step", "line", "missing", "failed", "check", "value", "item", "next", "done"];
        string[] gaps = [" ", "\n", "\r\n", ": ", ". ", " - "];

        for (var i = 0; i < 2000; i++)
        {
            var (open, close) = wrappers[rng.Next(wrappers.Length)];
            var (name, secret) = sampleNames[rng.Next(sampleNames.Length)];
            var quotedName = $"{open}{name}{close}";
            var sb = new System.Text.StringBuilder();

            var beforeStrays = rng.Next(4); // 0 to 3 stray quotes
            var afterStrays = rng.Next(4);
            AppendChunk(sb, rng, words, gaps, strayChars, beforeStrays);
            sb.Append(gaps[rng.Next(gaps.Length)]);
            sb.Append(quotedName);
            sb.Append(gaps[rng.Next(gaps.Length)]);
            AppendChunk(sb, rng, words, gaps, strayChars, afterStrays);

            var redacted = r.Redact(sb.ToString());
            Assert.DoesNotContain(secret, redacted, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Taxes", redacted, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(redacted, r.Redact(redacted));
        }

        static void AppendChunk(System.Text.StringBuilder sb, Random rng, string[] words, string[] gaps, char[] strays, int strayCount)
        {
            var wordCount = rng.Next(1, 5);
            var positions = Enumerable.Range(0, strayCount).Select(_ => rng.Next(wordCount + 1)).ToList();
            for (var w = 0; w <= wordCount; w++)
            {
                foreach (var _ in positions.Where(p => p == w))
                {
                    sb.Append(strays[rng.Next(strays.Length)]);
                    if (rng.Next(2) == 0) sb.Append(gaps[rng.Next(gaps.Length)]);
                }
                if (w < wordCount)
                {
                    sb.Append(words[rng.Next(words.Length)]);
                    sb.Append(gaps[rng.Next(gaps.Length)]);
                }
            }
        }
    }

    [Fact]
    public void One_million_characters_redacts_under_100_ms()
    {
        var open = new AutomationPortalCrashRedactor("Bob", "BOBS-PC", "CONTOSO", @"C:\Users\Bob", maxTextLength: int.MaxValue)
        {
            TimeLimit = TimeSpan.FromMinutes(1),
        };
        const int targetLength = 1_000_000;
        const string sampleLine = "Step failed on 'My parents' photos' and \"Print 5\" ok\" with 'Bob's file' and \".\n";
        var sb = new System.Text.StringBuilder(targetLength + sampleLine.Length);
        while (sb.Length < targetLength)
            sb.Append(sampleLine);
        var payload = sb.ToString(0, targetLength);

        // Warm up JIT and regexes before timing.
        _ = open.Redact("Warmup 'a' \"b\" https://example.com");

        var sw = Stopwatch.StartNew();
        var redacted = open.Redact(payload);
        sw.Stop();
        output.WriteLine($"TIME 1M={sw.ElapsedMilliseconds} ms");

        Assert.DoesNotContain("parents", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("photos", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.True(sw.ElapsedMilliseconds < 100, $"Expected < 100 ms for 1M chars, took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Plain_error_text_survives_apostrophes()
    {
        var r = Redactor();
        const string message = "It couldn't finish and doesn't know why: step timed out after 30 seconds.";
        Assert.Equal(message, r.Redact(message));
        const string plural = "Users' files couldn't be read.";
        Assert.Equal(plural, r.Redact(plural));
    }
}
