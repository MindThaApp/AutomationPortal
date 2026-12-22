using System.IO;
using System.Text;
using AutomationPortal.App.Startup;
using AutomationPortal.Core;
using CrashPrivacy;
using Sentry;
using Sentry.Extensibility;
using Sentry.Protocol;
using Sentry.Protocol.Envelopes;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class CrashSentryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ap-crash-sentry-" + Guid.NewGuid().ToString("N"));
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed class InMemoryTransport : ITransport
    {
        public List<string> Envelopes { get; } = [];

        public async Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken = default)
        {
            using var ms = new MemoryStream();
            await envelope.SerializeAsync(ms, null, cancellationToken).ConfigureAwait(false);
            Envelopes.Add(Encoding.UTF8.GetString(ms.ToArray()));
        }
    }

    private sealed class ThrowingAttachmentContent(Exception error) : IAttachmentContent
    {
        public Stream GetStream() => throw error;
    }

    private sealed class FailingRedactor(Exception error) : CrashReportRedactor("Anna Smith", "ANNA-PC")
    {
        protected override void CleanLine(string line, bool identifier, StringBuilder result) => throw error;
    }

    [Fact]
    public void In_memory_transport_removes_planted_name_from_every_outgoing_field_and_drops_feedback()
    {
        const string plantedName = "Anna Smith";
        const string userFolder = "annas";
        const string machine = "ANNA-PC";
        var redactor = new CrashReportRedactor(plantedName, machine, "CONTOSO", @"C:\Users\" + userFolder);
        var transport = new InMemoryTransport();

        var options = new SentryOptions();
        CrashSentryScrubber.ConfigureOptions(
            options,
            "https://public@example.invalid/1",
            "automation-portal@1.0.13",
            "dev",
            cacheDirectoryPath: null,
            (evt, hint) => CrashSentryScrubber.FilterBeforeSend(evt, hint, wanted: true, redactor),
            crumb => CrashSentryScrubber.ScrubBreadcrumb(crumb, redactor));
        options.Transport = transport;

        Assert.False(options.AutoSessionTracking);
        Assert.False(options.SendDefaultPii);
        Assert.False(options.IsEnvironmentUser);
        Assert.Equal(string.Empty, options.ServerName);
        Assert.False(options.SendClientReports);
        Assert.Equal(ReportAssembliesMode.None, options.ReportAssembliesMode);
        Assert.False(options.EnableLogs);
        Assert.Equal(0, options.TracesSampleRate);
        Assert.Equal(TimeSpan.Zero, options.InitCacheFlushTimeout);

        using var client = new SentryClient(options);

        var inner1 = new InvalidOperationException(@"Inner fail for Anna Smith at C:\Users\annas\Docs\secret.pdf")
        {
            HelpLink = "https://example.com/help/Anna%20Smith/detail",
            Source = @"MyShortcut_Anna Smith",
        };
        var inner2 = new ArgumentException("Second branch for Anna Smith via anna@contoso.com")
        {
            HelpLink = @"file:///C:/Users/Anna%20Smith/notes.txt",
        };
        var outer = new AggregateException(@"Aggregate for Anna Smith on ANNA-PC", inner1, inner2)
        {
            HelpLink = "https://contoso.local/AnnaSmith",
        };

        var scope = new Scope(options);
        scope.User = new SentryUser
        {
            Username = plantedName,
            Email = "anna.smith@contoso.com",
            Id = "user-anna-smith",
            IpAddress = "192.168.1.42",
        };
        scope.TransactionName = @"Tx\Anna Smith\Run";
        scope.SetTag("Anna Smith tag", @"Value for Anna Smith at C:\Users\annas\a.txt");
        scope.SetExtra("Anna Smith extra", @"Extra Anna Smith payload");
        scope.Contexts["shortcut"] = new Dictionary<string, string> { ["name"] = "Anna Smith shortcut", ["output"] = "Anna Smith output" };
        scope.Contexts["device"] = new Sentry.Protocol.Device
        {
            Name = "ANNA-PC",
            DeviceUniqueIdentifier = "dev-anna",
            Timezone = TimeZoneInfo.CreateCustomTimeZone("Anna/Zone", TimeSpan.FromHours(1), "Anna Smith Zone", "Anna Smith Std"),
        };
        scope.Contexts["os"] = new Sentry.Protocol.OperatingSystem { Name = "Windows Anna Smith", RawDescription = "OS Anna Smith", Version = "10.0 Anna Smith" };
        scope.Contexts["runtime"] = new Sentry.Protocol.Runtime { Name = ".NET Anna Smith", RawDescription = "RT Anna Smith", Identifier = "win-Anna Smith" };
        scope.SetFingerprint(["{{ default }}", "fp-Anna Smith"]);
        scope.AddBreadcrumb(new Breadcrumb(
            @"Breadcrumb Anna Smith opened C:\Users\annas\plan.pdf",
            type: "ui.Anna Smith",
            data: new Dictionary<string, string> { ["Anna Smith key"] = "Anna Smith val" },
            category: "nav.Anna Smith"));
        scope.AddBreadcrumb(new Breadcrumb(
            @"Store check for Anna Smith at C:\Users\annas\store.dat",
            type: "info",
            data: new Dictionary<string, string> { ["store_id"] = "Anna Smith id" },
            category: "store"));
        scope.AddAttachment(Encoding.UTF8.GetBytes("2026-12-22 log Anna Smith opened C:\\Users\\annas\\x.pdf\n"), "log-tail.txt", AttachmentType.Default, "text/plain");
        scope.AddAttachment(Encoding.UTF8.GetBytes("Shortcut content Anna Smith"), "Anna Smith.autoportal", AttachmentType.Default, "application/json");

        var evt = new SentryEvent(outer)
        {
            Logger = "Logger.Anna Smith",
            Message = new SentryMessage
            {
                Message = "Message for {0} Anna Smith",
                Formatted = "Formatted Anna Smith at D:\\Anna Smith\\doc.docx",
                Params = ["Anna Smith"],
            },
        };

        client.CaptureEvent(evt, scope);
        // Feedback must be dropped by SetBeforeSendFeedback.
        client.CaptureFeedback(new SentryFeedback("Feedback from Anna Smith", "anna@contoso.com", "Anna Smith", null, null, null));
        client.Flush(TimeSpan.FromSeconds(5));

        var envelope = Assert.Single(transport.Envelopes);
        foreach (var leak in new[] { "Anna", "Smith", userFolder, machine, "contoso.com", "192.168.1.42", "secret.pdf", "doc.docx", "autoportal", "Shortcut content", "log-tail.txt", "2026-12-22 log" })
        {
            Assert.DoesNotContain(leak, envelope, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void User_scripts_and_shortcuts_use_Redact_not_RedactIdentifier_for_types_modules_and_methods()
    {
        var redactor = new CrashReportRedactor("Anna", "ANNA-PC", "CONTOSO", @"C:\Users\annas");
        // Confirm RedactIdentifier would have left dotted/underscored script names alone.
        Assert.Contains("Anna", redactor.RedactIdentifier("MyShortcuts.Anna_Module")!);

        var evt = new SentryEvent();
        evt.SentryExceptions =
        [
            new SentryException
            {
                Type = "UserScripts.Anna_Action",
                Module = "Anna_Script.pdf",
                Value = "System.InvalidOperationException in user script",
                Mechanism = new Mechanism
                {
                    Type = "Anna_Mechanism",
                    Description = "Desc Anna",
                    Source = "Anna.Source",
                    HelpLink = "https://example.com/Anna/detail",
                    Data = { ["shortcut"] = "Anna" },
                },
                Stacktrace = new SentryStackTrace
                {
                    Frames =
                    [
                        new SentryStackFrame
                        {
                            Package = "Anna_Package.pdf",
                            Module = "MyShortcuts.Anna_Module",
                            Function = "Run_Anna_Method()",
                            FileName = @"C:\Users\annas\MyShortcut.ps1",
                            AbsolutePath = @"C:\Users\annas\MyShortcut.ps1",
                            ContextLine = "Write-Output 'Anna'",
                        },
                        new SentryStackFrame
                        {
                            Package = "AutomationPortal.Core",
                            Module = "AutomationPortal.Core.ShortcutRunner",
                            Function = "AutomationPortal.Core.ShortcutRunner.RunAsync()",
                            FileName = "/_/src/AutomationPortal.Core/Execution/ShortcutRunner.cs",
                        },
                    ],
                },
            },
        ];

        CrashSentryScrubber.Scrub(evt, redactor);

        var ex = Assert.Single(evt.SentryExceptions!);
        Assert.DoesNotContain("Anna", ex.Type!, StringComparison.OrdinalIgnoreCase);
        Assert.Null(ex.Module);
        Assert.DoesNotContain("Anna", ex.Mechanism!.Type!, StringComparison.OrdinalIgnoreCase);
        Assert.Null(ex.Mechanism.Description);
        Assert.DoesNotContain("Anna", ex.Mechanism.Source!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Anna", ex.Mechanism.HelpLink!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(ex.Mechanism.Data);

        var userFrame = ex.Stacktrace!.Frames[0];
        Assert.DoesNotContain("Anna", userFrame.Package!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Anna", userFrame.Module!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Anna", userFrame.Function!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("annas", userFrame.FileName!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("annas", userFrame.AbsolutePath!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Anna", userFrame.ContextLine!, StringComparison.OrdinalIgnoreCase);

        // Framework and app code names remain readable.
        var appFrame = ex.Stacktrace.Frames[1];
        Assert.Equal("AutomationPortal.Core", appFrame.Package);
        Assert.Equal("AutomationPortal.Core.ShortcutRunner", appFrame.Module);
        Assert.Equal("AutomationPortal.Core.ShortcutRunner.RunAsync()", appFrame.Function);
        Assert.Equal("/_/src/AutomationPortal.Core/Execution/ShortcutRunner.cs", appFrame.FileName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void When_the_cleaner_throws_the_event_is_dropped(bool outOfMemory)
    {
        Exception error = outOfMemory ? new OutOfMemoryException("oom") : new InvalidOperationException("boom");
        var transport = new InMemoryTransport();
        var redactor = new CrashReportRedactor("Anna Smith", "ANNA-PC");
        var options = new SentryOptions();
        CrashSentryScrubber.ConfigureOptions(
            options,
            "https://public@example.invalid/1",
            "automation-portal@1.0.13",
            "dev",
            cacheDirectoryPath: null,
            (evt, hint) => CrashSentryScrubber.FilterBeforeSend(evt, hint, wanted: true, redactor, () => throw error),
            crumb => CrashSentryScrubber.ScrubBreadcrumb(crumb, redactor));
        options.Transport = transport;

        using var client = new SentryClient(options);
        client.CaptureEvent(new SentryEvent(new InvalidOperationException("Anna Smith")));
        client.Flush(TimeSpan.FromSeconds(5));

        Assert.Empty(transport.Envelopes);

        // FailingRedactor never lets raw text out even if CleanLine throws:
        Assert.Equal(CrashReportRedactor.RemovedToken, new FailingRedactor(error).Redact("Anna Smith"));
    }

    [Fact]
    public void Old_cached_reports_are_removed_at_startup_and_never_sent()
    {
        var oldCacheDir = Path.Combine(_root, "local", "CrashReports", "Outbox");
        Directory.CreateDirectory(oldCacheDir);
        var oldEnvelope = Path.Combine(oldCacheDir, "old-report.envelope");
        File.WriteAllText(oldEnvelope, "{\"event_id\":\"1234\"}\n{\"type\":\"event\"}\n{\"message\":\"Anna Smith\"}");

        var transport = new InMemoryTransport();
        using var reporter = CrashReporting.CreateForTesting(
            new CrashReportRedactor("Anna Smith", "ANNA-PC"),
            Paths.LocalRoot,
            transport);

        reporter.SetWanted(true);
        reporter.Apply();

        Assert.True(reporter.IsRunning);
        Assert.False(File.Exists(oldEnvelope));
        Assert.False(Directory.Exists(oldCacheDir));
        Assert.Empty(transport.Envelopes);

        var options = new SentryOptions();
        reporter.Configure(options);
        Assert.Equal(CrashReportCache.Folder(Paths.LocalRoot), options.CacheDirectoryPath);
    }

    [Fact]
    public void When_settings_cannot_be_read_at_start_reports_stay_off_for_the_entire_run()
    {
        Directory.CreateDirectory(Paths.RoamingRoot);
        var settings = new AppSettings { SettingsVersion = AppSettings.CurrentVersion, CrashReportsChoice = null, WelcomeShown = true };
        File.WriteAllText(Paths.SettingsFile, AutomationPortalJson.Serialize(settings, indented: true));

        JsonSettingsStore lockedStore;
        bool unreadableAtStart;
        bool canSendAtStart;
        using (new FileStream(Paths.SettingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            lockedStore = new JsonSettingsStore(Paths);
            unreadableAtStart = CrashReporting.IsSettingsUnreadable(lockedStore, Paths);
            canSendAtStart = CrashReporting.CanSendAtStart(lockedStore, Paths);
        }

        Assert.True(unreadableAtStart);
        Assert.False(canSendAtStart);

        var transport = new InMemoryTransport();
        using var reporter = CrashReporting.CreateForTesting(
            new CrashReportRedactor("Anna Smith", "ANNA-PC"),
            Paths.LocalRoot,
            transport,
            settingsUnreadable: unreadableAtStart);

        reporter.SetWanted(canSendAtStart);
        reporter.Apply();
        Assert.False(reporter.IsRunning);

        // Even after the lock clears and the store reads settings again, reports stay off for this run.
        Assert.True(lockedStore.TryAgain());
        Assert.True(lockedStore.Current.SendCrashReports);
        reporter.SetWanted(true);
        reporter.Apply();
        Assert.False(reporter.IsRunning);

        reporter.CaptureCrash(new InvalidOperationException("Anna Smith"), "test", handled: true);
        Assert.Empty(transport.Envelopes);
    }

    [Fact]
    public void Damaged_newer_and_backup_settings_fail_closed_at_start()
    {
        // Damaged
        Directory.CreateDirectory(Paths.RoamingRoot);
        File.WriteAllText(Paths.SettingsFile, "{ not json");
        var damaged = new JsonSettingsStore(Paths);
        Assert.True(CrashReporting.IsSettingsUnreadable(damaged, Paths));
        Assert.False(CrashReporting.CanSendAtStart(damaged, Paths));

        // Newer version
        File.WriteAllText(Paths.SettingsFile, "{\"settingsVersion\":" + (AppSettings.CurrentVersion + 5) + ",\"crashReportsChoice\":true}");
        var newer = new JsonSettingsStore(Paths);
        Assert.True(CrashReporting.IsSettingsUnreadable(newer, Paths));
        Assert.False(CrashReporting.CanSendAtStart(newer, Paths));

        // Missing main with .bak saying on
        File.Delete(Paths.SettingsFile);
        File.WriteAllText(Paths.SettingsFile + ".bak", AutomationPortalJson.Serialize(new AppSettings { SettingsVersion = AppSettings.CurrentVersion, CrashReportsChoice = true }));
        var fromBak = new JsonSettingsStore(Paths);
        Assert.True(CrashReporting.IsSettingsUnreadable(fromBak, Paths));
        Assert.False(CrashReporting.CanSendAtStart(fromBak, Paths));
    }

    [Fact]
    public void Environment_names_stay_expected()
    {
        Assert.Equal("store", CrashReporting.EnvironmentName(true, true));
        Assert.Equal("store", CrashReporting.EnvironmentName(true, false));
        Assert.Equal("dev", CrashReporting.EnvironmentName(false, true));
        Assert.Equal("beta", CrashReporting.EnvironmentName(false, false));
    }

    [Fact]
    public void ScrubBreadcrumb_only_lets_store_breadcrumbs_pass()
    {
        var redactor = new AutomationPortalCrashRedactor("Bob", "BOBS-PC");
        Assert.Null(CrashSentryScrubber.ScrubBreadcrumb(new Breadcrumb("Clicked 'Backup photos'", "ui.click"), redactor));
        Assert.Null(CrashSentryScrubber.ScrubBreadcrumb(new Breadcrumb("Navigated", "nav", category: "navigation"), redactor));
        Assert.Null(CrashSentryScrubber.ScrubBreadcrumb(new Breadcrumb("Uppercase category", "info", category: "Store"), redactor));

        var kept = CrashSentryScrubber.ScrubBreadcrumb(new Breadcrumb(
            @"Store check failed for C:\Users\Bob\file.txt",
            type: "info",
            data: new Dictionary<string, string> { ["detail"] = "user bob@example.com" },
            category: "store"), redactor);

        Assert.NotNull(kept);
        Assert.Equal("store", kept!.Category);
        Assert.DoesNotContain("Bob", kept.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("example.com", kept.Data!["detail"], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Scrub_replaces_every_extra_value_with_removed()
    {
        var evt = new SentryEvent();
        evt.SetExtra("clipboard", "password hunter2");
        evt.SetExtra("Anna Smith key", "safe");
        CrashSentryScrubber.Scrub(evt, new AutomationPortalCrashRedactor("Anna Smith", "ANNA-PC"));

        Assert.Equal("<removed>", evt.Extra["clipboard"]);
        Assert.Equal("<removed>", evt.Extra["removed"]);
        Assert.False(evt.Extra.ContainsKey("Anna Smith key"));
    }

    [Fact]
    public void Scrub_replaces_every_tag_except_source_with_removed()
    {
        var evt = new SentryEvent();
        evt.SetTag("source", "AppDomain.UnhandledException");
        evt.SetTag("shortcut", "Backup holiday photos");
        evt.SetTag("Anna Smith tag", "secret");
        CrashSentryScrubber.Scrub(evt, new AutomationPortalCrashRedactor("Anna Smith", "ANNA-PC"));

        Assert.Equal("AppDomain.UnhandledException", evt.Tags["source"]);
        Assert.Equal("<removed>", evt.Tags["shortcut"]);
        Assert.Equal("<removed>", evt.Tags["removed"]);
        Assert.False(evt.Tags.ContainsKey("Anna Smith tag"));
    }

    [Fact]
    public void Scrub_empties_fingerprint()
    {
        var evt = new SentryEvent();
        evt.SetFingerprint(["{{ default }}", "Backup holiday photos"]);
        CrashSentryScrubber.Scrub(evt, new AutomationPortalCrashRedactor("Anna Smith", "ANNA-PC"));
        Assert.Empty(evt.Fingerprint ?? []);
    }

    [Fact]
    public void Scrub_empties_exception_module()
    {
        var evt = new SentryEvent { SentryExceptions = [new SentryException { Type = "System.Exception", Module = "MyShortcuts" }] };
        CrashSentryScrubber.Scrub(evt, new AutomationPortalCrashRedactor("Anna Smith", "ANNA-PC"));
        Assert.Null(evt.SentryExceptions!.Single().Module);
    }

    [Fact]
    public void Scrub_empties_thread_name()
    {
        var evt = new SentryEvent { SentryThreads = [new SentryThread { Name = "Backup holiday photos" }] };
        CrashSentryScrubber.Scrub(evt, new AutomationPortalCrashRedactor("Anna Smith", "ANNA-PC"));
        Assert.Null(evt.SentryThreads!.Single().Name);
    }

    [Fact]
    public void Scrub_empties_mechanism_description()
    {
        var evt = new SentryEvent
        {
            SentryExceptions =
            [
                new SentryException
                {
                    Type = "System.Exception",
                    Mechanism = new Mechanism { Type = "AppDomain.UnhandledException", Description = "Backup holiday photos" },
                },
            ],
        };
        CrashSentryScrubber.Scrub(evt, new AutomationPortalCrashRedactor("Anna Smith", "ANNA-PC"));
        var mechanism = evt.SentryExceptions!.Single().Mechanism!;
        Assert.Equal("AppDomain.UnhandledException", mechanism.Type);
        Assert.Null(mechanism.Description);
    }

    [Fact]
    public async Task Opt_out_under_real_file_lock_tells_reporter_first_and_stops_sending_and_clears_cache()
    {
        Directory.CreateDirectory(Paths.RoamingRoot);
        var initial = new AppSettings { SettingsVersion = AppSettings.CurrentVersion, CrashReportsChoice = null, WelcomeShown = true };
        File.WriteAllText(Paths.SettingsFile, AutomationPortalJson.Serialize(initial, indented: true));

        var store = new JsonSettingsStore(Paths);
        var cacheFolder = CrashReportCache.Folder(Paths.LocalRoot);
        Directory.CreateDirectory(cacheFolder);
        var waitingEnvelope = Path.Combine(cacheFolder, "waiting.envelope");
        File.WriteAllText(waitingEnvelope, "{\"event_id\":\"abcd\"}\n{\"type\":\"event\"}\n{\"message\":\"ok\"}");

        var transport = new InMemoryTransport();
        using var reporter = CrashReporting.CreateForTesting(
            new AutomationPortalCrashRedactor("Anna Smith", "ANNA-PC"),
            Paths.LocalRoot,
            transport);
        reporter.SetWanted(true);
        reporter.Apply();
        Assert.True(reporter.IsRunning);

        Exception? saveError = null;
        using (new FileStream(Paths.SettingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Logic.WelcomeFlow.TrySaveCrashChoice(
                false,
                v => store.Update(x => x.SendCrashReports = v),
                v => reporter.Update(v),
                ex => saveError = ex);

            // Reporter was told first even though saving threw under the real file lock.
            Assert.IsType<IOException>(saveError);
            reporter.CaptureCrash(new InvalidOperationException("after opt-out"), "test", handled: true);
            await reporter.WhenReadyAsync();
            Assert.False(reporter.IsRunning);
            Assert.False(File.Exists(waitingEnvelope));
            Assert.False(Directory.Exists(cacheFolder));
            Assert.Empty(transport.Envelopes);
        }

        // After the lock clears, the next launch still sees the opt-out.
        var reloaded = new JsonSettingsStore(Paths);
        Assert.False(reloaded.Current.SendCrashReports);
        Assert.False(CrashReporting.CanSendAtStart(reloaded, Paths));
    }

    [Fact]
    public void Whole_event_has_no_personal_text()
    {
        var reporter = CrashReporting.Create(null, sandbox: true);
        var evt = new SentryEvent
        {
            ServerName = Environment.MachineName,
            Message = new SentryMessage { Message = @"Failed 'Rename invoices' on C:\Users\" + Environment.UserName + @"\Report.docx" },
            User = { Username = Environment.UserName, Email = "bob@example.com", IpAddress = "203.0.113.9", Id = "user-1" },
        };
        evt.SentryExceptions =
        [
            new SentryException
            {
                Type = "IOException",
                Value = @"Could not find file '\\nas\home\Bob\Quarterly Report.docx' (shortcut 'Archive Q3').",
                Stacktrace = new SentryStackTrace
                {
                    Frames = [new SentryStackFrame { FileName = @"C:\Users\" + Environment.UserName + @"\src\Step.cs", ContextLine = "var f = \"Report.docx\";" }],
                },
            },
        ];
        evt.SetExtra("clipboard", "password hunter2 for bob@example.com");
        evt.SetTag("shortcut", "Archive Q3");
        reporter.Redact(evt);

        var all = string.Join("\n",
            evt.ServerName, evt.Message!.Message, evt.User.Username, evt.User.Email, evt.User.IpAddress, evt.User.Id,
            evt.SentryExceptions!.Single().Value, evt.SentryExceptions!.Single().Stacktrace!.Frames[0].FileName,
            evt.SentryExceptions!.Single().Stacktrace!.Frames[0].ContextLine, evt.Extra["clipboard"], evt.Tags["shortcut"]);
        foreach (var leak in new[] { "Report", "Rename", "invoices", "Archive", "Quarterly", "nas", "hunter2", "example.com", "203.0", Environment.UserName, Environment.MachineName })
            Assert.DoesNotContain(leak, all, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("AutomationPortal.Core.ActionException")]
    [InlineData("ActionException")]
    [InlineData("AutomationPortal.App.LibraryException")]
    public void App_exceptions_keep_redacted_message_without_pii(string type)
    {
        var evt = new SentryEvent();
        evt.SentryExceptions =
        [
            new SentryException
            {
                Type = type,
                Value = @"Could not open C:\Users\Bob\Documents\Report.docx for 'Backup holiday photos' (password hunter2)",
            },
        ];
        CrashReporting.Create(null, sandbox: true).Redact(evt);
        var e = evt.SentryExceptions!.Single();
        Assert.Equal(type, e.Type);
        Assert.NotNull(e.Value);
        Assert.Contains("Could not open", e.Value);
        Assert.DoesNotContain("Report", e.Value);
        Assert.DoesNotContain("Backup holiday photos", e.Value);
        Assert.DoesNotContain("hunter2", e.Value);
    }

    [Fact]
    public void Contexts_and_extra_detail_are_stripped()
    {
        var evt = new SentryEvent();
        evt.Contexts["os"] = new Sentry.Protocol.OperatingSystem { Name = "Windows" };
        evt.Contexts["runtime"] = new Sentry.Protocol.Runtime { Name = ".NET" };
        evt.Contexts["device"] = new Sentry.Protocol.Device { Name = "BOBS-PC" };
        evt.Contexts["app"] = new Sentry.Protocol.App { Identifier = "x" };
        evt.Contexts["custom"] = new Dictionary<string, string> { ["shortcut"] = "Backup holiday photos" };
        evt.SetFingerprint(["Backup holiday photos"]);
        evt.Modules["Secret.Module"] = "1.0";
        var frame = new SentryStackFrame { Module = "Backup", ContextLine = "x" };
        frame.PreContext.Add("var name = \"Backup holiday photos\";");
        frame.PostContext.Add("after");
        frame.Vars["name"] = "Backup holiday photos";
        evt.SentryExceptions =
        [
            new SentryException
            {
                Type = "System.InvalidOperationException", Value = "x", Module = "MyShortcuts",
                Mechanism = new Mechanism { Type = "AppDomain.UnhandledException", Description = "Backup holiday photos", Data = { ["name"] = "Backup holiday photos" } },
                Stacktrace = new SentryStackTrace { Frames = [frame] },
            },
        ];
        evt.SentryThreads = [new SentryThread { Name = "Backup holiday photos" }];
        CrashReporting.Create(null, sandbox: true).Redact(evt);

        Assert.Equal(new[] { "os", "runtime" }, evt.Contexts.Keys.OrderBy(k => k));
        Assert.Empty(evt.Fingerprint ?? []);
        Assert.Empty(evt.Modules);
        var e = evt.SentryExceptions!.Single();
        Assert.Null(e.Module);
        Assert.Null(e.Mechanism!.Description);
        Assert.Empty(e.Mechanism.Data);
        Assert.Equal("AppDomain.UnhandledException", e.Mechanism.Type);
        var f = e.Stacktrace!.Frames.Single();
        Assert.Empty(f.PreContext);
        Assert.Empty(f.PostContext);
        Assert.Empty(f.Vars);
        Assert.Null(evt.SentryThreads!.Single().Name);
    }

    [Fact]
    public void Turning_it_off_takes_effect_before_the_sdk_is_touched()
    {
        var reporter = CrashReporting.Create(null, sandbox: true);
        reporter.SetWanted(false);
        reporter.CaptureCrash(new InvalidOperationException("Backup holiday photos"), "test", handled: true);
        Assert.False(reporter.IsRunning);
    }
}
