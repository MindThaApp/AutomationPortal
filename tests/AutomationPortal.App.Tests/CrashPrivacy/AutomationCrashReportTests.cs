using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using AutomationPortal.Actions.Content.Utilities;
using AutomationPortal.App.Services;
using AutomationPortal.App.Startup;
using AutomationPortal.Core;
using CrashPrivacy;
using Portal.Tools;
using Sentry;
using Sentry.Protocol;
using Xunit;

namespace AutomationPortal.App.Tests.CrashLists;

/// <summary>What this app's reports hold, with its real start-up options and the real library.</summary>
[Collection(SentrySdkCollection.Name)]
public sealed class AutomationCrashReportTests
{
    private const string Name = "Nora Carter";
    private const string Source = "AppDomain.UnhandledException";
    private const string StoreId = "9NBLGGH4R32N";
    private const int SharingViolation = unchecked((int)0x80070020);
    private const string Withheld = "System.IO.IOException 0x80070020 [message withheld]";

    private static readonly string[] StoreTexts =
    [
        "Store purchase starting",
        "Store purchase starting (current app SKU)",
        "Store purchase skipped: catalog unavailable",
        "Store purchase skipped: SKU unavailable in catalog",
        "Store purchase skipped: catalog unavailable exception",
        "Store purchase skipped: catalog check failed",
        "Incomplete Store purchase detected on launch",
    ];

    private const string IncompleteCall = "Previous Microsoft Store purchase call did not complete before exit.";

    [Fact]
    public async Task A_name_in_every_field_is_nowhere_in_what_is_sent()
    {
        using var session = AppCrashSession.Start();
        SentrySdk.ConfigureScope(static s =>
        {
            s.SetTag("owner", Name);
            s.SetTag(Name, Name);
            s.SetExtra(Name, Name);
        });
        SentrySdk.AddBreadcrumb(Name, category: "store", data: new Dictionary<string, string> { ["store_id"] = Name, [Name] = Name }, level: BreadcrumbLevel.Info);
        SentrySdk.AddBreadcrumb("Store purchase starting", category: Name, level: BreadcrumbLevel.Info);

        var inner = Filled(new IOException(Name) { HResult = SharingViolation });
        session.Reporter.CaptureCrash(Thrown(Filled(new InvalidOperationException(Name, inner))), Source, handled: true);

        var planted = new SentryEvent
        {
            SentryExceptions =
            [
                new SentryException
                {
                    Type = Name,
                    Value = Name,
                    Module = Name,
                    Mechanism = new Mechanism { Type = Name, Description = Name, HelpLink = Name, Source = Name },
                    Stacktrace = new SentryStackTrace
                    {
                        Frames = [new SentryStackFrame { Function = Name, Module = Name, Package = Name, FileName = Name, AbsolutePath = Name, ContextLine = Name }],
                    },
                },
            ],
            SentryThreads = [new SentryThread { Name = Name }],
        };
        SentrySdk.CaptureEvent(planted);

        var sent = await session.SentAsync();
        Assert.Equal(2, sent.Count);
        Assert.All(sent, NoName);
        Assert.Contains("System.IO.IOException", sent[0], StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException", sent[0], StringComparison.Ordinal);
        Assert.Contains("0x80070020", sent[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0x80131509", sent[0], StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("' Kestrel tax'")]
    [InlineData("'!Kestrel'")]
    [InlineData("'?Kestrel'")]
    [InlineData("':) Kestrel'")]
    [InlineData("'...Kestrel'")]
    [InlineData("''Kestrel''")]
    [InlineData("Shortcut'Kestrel'")]
    [InlineData("Kestrel'")]
    [InlineData("`Kestrel`")]
    [InlineData("'Kestrel'")]
    [InlineData("\"!Kestrel\"")]
    [InlineData("\"?Kestrel\"")]
    [InlineData("\":) Kestrel\"")]
    [InlineData("\"...Kestrel\"")]
    [InlineData("\uFF07 Kestrel tax\uFF07")]
    [InlineData("\uFF07!Kestrel\uFF07")]
    [InlineData("\uFF07?Kestrel\uFF07")]
    [InlineData("\uFF07:) Kestrel\uFF07")]
    [InlineData("\uFF07...Kestrel\uFF07")]
    [InlineData("\uFF07\uFF07Kestrel\uFF07\uFF07")]
    [InlineData("Shortcut\uFF07Kestrel\uFF07")]
    [InlineData("Kestrel\uFF07")]
    [InlineData("\uFF02Kestrel\uFF02")]
    [InlineData("Nora Kestrel")]
    [InlineData("Nora Kestrel.gguf failed")]
    [InlineData(@"C:\Work\Kestrel\Plan.docx")]
    [InlineData("sk-made-up-0000000000Kestrel")]
    public async Task A_name_quoted_or_not_is_withheld_alone_and_in_a_sentence(string text)
    {
        using var session = AppCrashSession.Start();
        session.Reporter.CaptureCrash(Thrown(new IOException(text, SharingViolation)), Source, handled: true);
        session.Reporter.CaptureCrash(Thrown(new IOException("The item " + text + " could not start.", SharingViolation)), Source, handled: true);

        var sent = await session.SentAsync();
        Assert.Equal(2, sent.Count);
        Assert.All(sent, envelope =>
        {
            Assert.DoesNotContain("Kestrel", envelope, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(Withheld, envelope, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Feedback_never_leaves(bool attachment)
    {
        using var session = AppCrashSession.Start();
        var hint = new SentryHint();
        if (attachment) hint.AddAttachment([1, 2, 3], "window-screenshot.png");
        SentrySdk.CaptureFeedback(new SentryFeedback(Name, "reply@example.invalid", Name), static _ => { }, hint);
        SentrySdk.CaptureFeedback("Access is denied.");

        Assert.Empty(await session.SentAsync());
    }

    [Fact]
    public void Nothing_in_the_app_sends_feedback_through_the_library()
    {
        var calls = SourceFiles().Where(static path => Regex.IsMatch(File.ReadAllText(path), @"\bCapture(?:User)?Feedback\s*\("));
        Assert.Empty(calls);
    }

    [Fact]
    public async Task Starting_closing_and_disposing_send_nothing()
    {
        using var session = AppCrashSession.Start();
        session.Reporter.Dispose();

        Assert.Empty(await session.SentAsync());
    }

    [Fact]
    public async Task A_type_or_method_of_a_script_is_not_named()
    {
        using var session = AppCrashSession.Start();
        SentrySdk.CaptureEvent(new SentryEvent
        {
            SentryExceptions =
            [
                new SentryException
                {
                    Type = "Invoke-AnnaTaxes",
                    Value = "Access is denied.",
                    Stacktrace = new SentryStackTrace
                    {
                        Frames = [new SentryStackFrame { Function = "Invoke-AnnaTaxes", Module = "AnnaTaxes", Package = "AnnaTaxes", FileName = "AnnaTaxes.cs" }],
                    },
                },
            ],
        });

        var envelope = Assert.Single(await session.SentAsync());
        Assert.DoesNotContain("Anna", envelope, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"type\":\"Exception\"", envelope, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_store_breadcrumb_and_the_incomplete_call_go_unchanged()
    {
        using var session = AppCrashSession.Start();
        await EveryStorePath(session.Reporter);
        session.Reporter.CaptureIncompleteStoreCall("purchase", StoreId);

        var envelope = Assert.Single(await session.SentAsync());
        Assert.All(StoreTexts, text => Assert.Contains(Json(text), envelope, StringComparison.Ordinal));
        Assert.Contains(Json(IncompleteCall), envelope, StringComparison.Ordinal);
        Assert.Contains(StoreId, envelope, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_store_text_with_a_word_added_does_not_go()
    {
        using var session = AppCrashSession.Start();
        foreach (var text in StoreTexts) SentrySdk.AddBreadcrumb(text + " Kestrel", category: "store", level: BreadcrumbLevel.Info);
        session.Reporter.CaptureCrash(Thrown(new IOException(IncompleteCall + " Kestrel", SharingViolation)), Source, handled: true);

        var envelope = Assert.Single(await session.SentAsync());
        Assert.DoesNotContain("Kestrel", envelope, StringComparison.Ordinal);
        Assert.Contains(Withheld, envelope, StringComparison.Ordinal);
    }

    [Fact]
    public void The_list_has_every_store_text_and_nothing_with_a_word_added()
    {
        var filter = new CrashTextFilter(AutomationCrashTexts.Profile);
        Assert.All(StoreTexts.Append(IncompleteCall), text =>
        {
            Assert.True(filter.IsAllowed(text), text);
            Assert.False(filter.IsAllowed(text + " Kestrel"), text);
            Assert.False(filter.IsAllowed("Kestrel " + text), text);
        });
    }

    [Fact]
    public async Task The_apps_own_exceptions_take_no_name_with_them()
    {
        using var session = AppCrashSession.Start();
        Exception[] thrown =
        [
            new ActionException($"The shortcut \"{Name}\" failed: {Name}"),
            new ActionException(Name, new IOException(Name)),
            new LibraryException($"Couldn't open {Name}."),
            new FlowStructureException($"This {Name} is missing its end.", Name),
            new ExpressionException($"Unknown word {Name}."),
            new PeerRejectedException(Name, Name),
            new ToolProtocolException(Name, Name),
        ];
        foreach (var exception in thrown) session.Reporter.CaptureCrash(Thrown(exception), Source, handled: true);

        var sent = await session.SentAsync();
        Assert.Equal(thrown.Length, sent.Count);
        Assert.All(sent, NoName);
    }

    // Reports on at the start, then off in the same run.
    [Fact]
    public async Task Once_reports_are_off_nothing_goes()
    {
        using var session = AppCrashSession.Start();
        session.Settings.Update(static s => s.SendCrashReports = false);
        session.Reporter.SetWanted(false);
        CrashNow(session.Reporter);

        Assert.Empty(await session.SentAsync());
    }

    [Fact]
    public async Task A_breadcrumb_from_the_time_reports_were_off_never_goes()
    {
        using var session = AppCrashSession.Start();
        session.Reporter.SetWanted(false);
        session.Reporter.AddStoreBreadcrumb("Store purchase starting");
        session.Reporter.SetWanted(true);
        session.Reporter.CaptureCrash(Thrown(new IOException(Name, SharingViolation)), Source, handled: true);

        var envelope = Assert.Single(await session.SentAsync());
        Assert.DoesNotContain("Store purchase starting", envelope, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_settings_file_that_gets_locked_during_the_run_stops_reports()
    {
        using var session = AppCrashSession.Start(static (s, _) => s.Update(static x => x.SendCrashReports = true));
        using var locked = new FileStream(session.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None);
        CrashNow(session.Reporter);

        Assert.Empty(await session.SentAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not settings")]
    [InlineData("{ \"crashReportsChoice\": tr")]
    public async Task A_settings_file_that_gets_damaged_during_the_run_stops_reports(string content)
    {
        using var session = AppCrashSession.Start(static (s, _) => s.Update(static x => x.SendCrashReports = true));
        File.WriteAllText(session.SettingsFile, content);
        CrashNow(session.Reporter);

        Assert.Empty(await session.SentAsync());
    }

    // The toggle in Settings and the welcome window save first and tell the reporter second.
    [Fact]
    public async Task Turning_reports_off_counts_even_when_the_settings_file_is_locked()
    {
        using var session = AppCrashSession.Start(static (s, _) => s.Update(static x => x.SendCrashReports = true));
        using (new FileStream(session.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Record.Exception(() => WelcomeSave(session, on: false));
            CrashNow(session.Reporter);
        }

        Assert.Empty(await session.SentAsync());
    }

    // The person had turned reports off; at the next start the file can't be used.
    [Fact]
    public async Task A_stored_off_that_is_locked_at_start_is_not_taken_as_on()
    {
        FileStream? locked = null;
        try
        {
            using var session = AppCrashSession.Start((store, file) =>
            {
                store.Update(static x => x.SendCrashReports = false);
                locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            });
            CrashNow(session.Reporter);

            Assert.Empty(await session.SentAsync());
            locked?.Dispose();
        }
        finally
        {
            locked?.Dispose();
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("not settings")]
    [InlineData("{ \"crashReportsChoice\": fal")]
    public async Task A_stored_off_that_is_damaged_at_start_is_not_taken_as_on(string content)
    {
        using var session = AppCrashSession.Start((store, file) =>
        {
            store.Update(static x => x.SendCrashReports = false);
            File.WriteAllText(file, content);
        });
        CrashNow(session.Reporter);

        Assert.Empty(await session.SentAsync());
    }

    private static void WelcomeSave(AppCrashSession session, bool on) =>
        AutomationPortal.App.Logic.WelcomeFlow.SaveCrashChoice(on, v => session.Settings.Update(x => x.SendCrashReports = v), session.Reporter.SetWanted);

    // A crash, and a breadcrumb, the ways the app makes them.
    private static void CrashNow(CrashReporting reporter)
    {
        reporter.AddStoreBreadcrumb("Store purchase starting", StoreId);
        reporter.CaptureCrash(Thrown(new IOException(Name, SharingViolation)), Source, handled: true);
        SentrySdk.CaptureException(Thrown(new IOException(Name, SharingViolation)));
    }

    // The six breadcrumbs of the purchase check, through the real check and the app's own method.
    private static async Task EveryStorePath(CrashReporting reporter)
    {
        var unavailable = new InvalidOperationException("made up") { HResult = unchecked((int)0x803F6107) };
        var other = new InvalidOperationException("made up");
        Probe[] probes =
        [
            new(new([StoreId], null)),
            new(new([], null), new(StoreId, null)),
            new(new([], unavailable)),
            new(new([], null)),
            new(Failure: unavailable),
            new(Failure: other),
        ];
        foreach (var probe in probes)
            await StoreCatalogGuard.PurchaseAsync(StoreId, probe, reporter.AddStoreBreadcrumb);
    }

    private sealed record Probe(StoreCatalogResult? Associated = null, StoreCurrentAppResult? Current = null, Exception? Failure = null) : IStoreCatalogProbe
    {
        public Task<StoreCatalogResult> GetAssociatedProductsAsync(IReadOnlyList<string> productKinds) =>
            Failure is null ? Task.FromResult(Associated!) : Task.FromException<StoreCatalogResult>(Failure);

        public Task<StoreCurrentAppResult> GetProductForCurrentAppAsync() => Task.FromResult(Current ?? new StoreCurrentAppResult(null, null));

        public Task<PurchaseStatus> RequestPurchaseAsync(string storeId) => Task.FromResult(PurchaseStatus.Succeeded);
    }

    private static Exception Thrown(Exception exception)
    {
        try { throw exception; }
        catch (Exception caught) { return caught; }
    }

    private static T Filled<T>(T exception)
        where T : Exception
    {
        exception.HelpLink = "https://example.test/" + Name;
        exception.Data["RestrictedDescription"] = Name;
        exception.Data[Name] = Name;
        exception.Data["sentry:tag:owner"] = Name;
        return exception;
    }

    private static void NoName(string envelope)
    {
        Assert.DoesNotContain("Nora", envelope, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Carter", envelope, StringComparison.OrdinalIgnoreCase);
    }

    // As the report writes a text.
    private static string Json(string text) => JsonEncodedText.Encode(text).ToString();

    private static IEnumerable<string> SourceFiles()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AutomationPortal.sln")))
            root = root.Parent;

        Assert.NotNull(root);
        return Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(static p => !p.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase) && !p.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase));
    }
}
