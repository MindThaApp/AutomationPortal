using AutomationPortal.App.Startup;
using Sentry;
using Sentry.Protocol;
using Xunit;

namespace AutomationPortal.App.Tests;

public class CrashReportRedactorTests
{
    private static CrashReportRedactor Redactor() =>
        new("Bob", "BOBS-PC", @"C:\Program Files\WindowsApps\AutomationPortal", [@"C:\Windows", @"C:\Program Files"]);

    [Fact]
    public void User_file_path_loses_its_names()
    {
        var text = Redactor().Redact(@"Could not open C:\Users\Bob\Documents\secret.docx because it is in use");
        Assert.DoesNotContain("Bob", text);
        Assert.DoesNotContain("secret", text);
        Assert.Contains("<path>.docx", text);
        Assert.Contains("because it is in use", text);
    }

    [Fact]
    public void Path_with_spaces_and_other_drive_is_redacted()
    {
        var text = Redactor().Redact(@"Missing D:\Tax Returns 2025\Final Draft.xlsx.");
        Assert.DoesNotContain("Tax", text);
        Assert.DoesNotContain("Final", text);
    }

    [Fact]
    public void Network_path_is_redacted()
    {
        var text = Redactor().Redact(@"Access denied: \\nas01\private\plans.pdf");
        Assert.DoesNotContain("nas01", text);
        Assert.DoesNotContain("plans", text);
    }

    [Fact]
    public void Windows_and_app_folders_keep_their_paths()
    {
        var r = Redactor();
        Assert.Equal(@"at C:\Windows\System32\kernel32.dll", r.Redact(@"at C:\Windows\System32\kernel32.dll"));
        Assert.Equal(@"<app>\AutomationPortal.dll", r.Redact(@"C:\Program Files\WindowsApps\AutomationPortal\AutomationPortal.dll"));
    }

    [Fact]
    public void Url_with_query_is_removed()
    {
        var text = Redactor().Redact("Request to https://api.example.com/v1/orders?customer=jane&token=abc123 failed");
        Assert.DoesNotContain("example", text);
        Assert.DoesNotContain("jane", text);
        Assert.Equal("Request to <url> failed", text);
    }

    [Theory]
    [InlineData("Invalid key sk-proj-AbCdEf1234567890XyZ")]
    [InlineData("api_key=Zx81QwErTy99Uu")]
    [InlineData("Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.payload.sig")]
    [InlineData("used 9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08")]
    public void Keys_and_tokens_are_removed(string input)
    {
        var text = Redactor().Redact(input);
        Assert.Contains("<secret>", text);
        Assert.DoesNotContain("AbCdEf", text);
        Assert.DoesNotContain("Zx81", text);
        Assert.DoesNotContain("eyJ", text);
        Assert.DoesNotContain("9f86d", text);
    }

    [Fact]
    public void User_machine_and_email_are_removed()
    {
        var text = Redactor().Redact("User Bob on BOBS-PC wrote to bob@example.com");
        Assert.Equal("User <user> on <machine> wrote to <email>", text);
    }

    [Fact]
    public void Redaction_is_stable_and_leaves_plain_text()
    {
        var r = Redactor();
        var once = r.Redact(@"Failed C:\Users\Bob\a.txt https://x.y/z sk-abcdefghijklmnop1");
        Assert.Equal(once, r.Redact(once));
        Assert.Equal("Object reference not set to an instance of an object.", r.Redact("Object reference not set to an instance of an object."));
        Assert.Null(r.Redact(null));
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

    [Fact]
    public void Plain_error_text_survives_apostrophes()
    {
        var r = Redactor();
        const string message = "It couldn't finish and doesn't know why: step timed out after 30 seconds.";
        Assert.Equal(message, r.Redact(message));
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
    public void Sentry_options_enable_stacktraces_inapp_and_store_breadcrumbs()
    {
        var reporter = CrashReporting.Create(null, sandbox: true);
        var options = new SentryOptions();
        reporter.Configure(options);

        Assert.True(options.AttachStacktrace);
        Assert.True(options.MaxBreadcrumbs > 0);
        var stackFactory = new Sentry.Extensibility.SentryStackTraceFactory(options);
        Exception captured;
        try { throw new InvalidOperationException("probe"); }
        catch (InvalidOperationException ex) { captured = ex; }
        var stack = stackFactory.Create(captured);
        Assert.NotNull(stack);
        Assert.Contains(stack!.Frames, f => f.InApp == true && (f.Function?.Contains("Sentry_options_enable_stacktraces_inapp_and_store_breadcrumbs") == true || f.Module?.Contains("AutomationPortal") == true));
        Assert.Contains(stack.Frames, f => f.LineNumber is > 0 && f.FileName is { Length: > 0 } fn && fn.StartsWith("/_/", StringComparison.Ordinal));

        var dropped = reporter.ScrubBreadcrumb(new Breadcrumb("User typed secret", "ui.input"));
        Assert.Null(dropped);

        var kept = reporter.ScrubBreadcrumb(new Breadcrumb(
            @"Store check failed for C:\Users\Bob\file.txt",
            type: "info",
            data: new Dictionary<string, string> { ["detail"] = "user bob@example.com" },
            category: "store"));
        Assert.NotNull(kept);
        Assert.Equal("store", kept!.Category);
        Assert.DoesNotContain("Bob", kept.Message);
        Assert.DoesNotContain("example.com", kept.Data!["detail"]);
    }

    [Fact]
    public void Event_redact_drops_non_store_breadcrumbs_but_keeps_scrubbed_store_breadcrumbs()
    {
        var reporter = CrashReporting.Create(null, sandbox: true);
        var evt = new SentryEvent();
        evt.AddBreadcrumb(new Breadcrumb("Clicked shortcut 'Backup photos'", "ui.click"));
        evt.AddBreadcrumb(new Breadcrumb(@"Store catalog unavailable at C:\Users\Bob\x.txt", "store.check", category: "store"));

        reporter.Redact(evt);

        var crumbs = evt.Breadcrumbs.ToList();
        Assert.Single(crumbs);
        Assert.Equal("store", crumbs[0].Category);
        Assert.DoesNotContain("Bob", crumbs[0].Message);
    }

    [Fact]
    public void Framework_messages_are_kept_but_redacted()
    {
        var evt = new SentryEvent();
        evt.SentryExceptions = [new SentryException { Type = "System.IO.FileNotFoundException", Value = @"Could not find file 'C:\Users\Bob\Report.docx'." }];
        CrashReporting.Create(null, sandbox: true).Redact(evt);
        var value = evt.SentryExceptions!.Single().Value!;
        Assert.StartsWith("Could not find file", value);
        Assert.DoesNotContain("Report", value);
        Assert.DoesNotContain("Bob", value);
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
        Assert.Equal(["Backup holiday photos"], evt.Fingerprint);
        Assert.Empty(evt.Modules);
        var e = evt.SentryExceptions!.Single();
        Assert.Equal("MyShortcuts", e.Module);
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

    [Theory]
    [InlineData(true, true, "store")]
    [InlineData(true, false, "store")]
    [InlineData(false, true, "dev")]
    [InlineData(false, false, "beta")]
    public void Environment_names(bool packaged, bool debug, string expected) =>
        Assert.Equal(expected, CrashReporting.EnvironmentName(packaged, debug));

    [Fact]
    public void Sentry_options_disable_client_reports_assemblies_disk_cache_and_pii()
    {
        var reporter = CrashReporting.Create(null, sandbox: true);
        var options = new SentryOptions();
        reporter.Configure(options);

        Assert.False(options.SendDefaultPii);
        Assert.False(options.IsEnvironmentUser);
        Assert.False(options.AutoSessionTracking);
        Assert.False(options.SendClientReports);
        Assert.Equal(ReportAssembliesMode.None, options.ReportAssembliesMode);
        Assert.Equal(string.Empty, options.ServerName);
        Assert.Null(options.CacheDirectoryPath);
        Assert.True(options.DisableFileWrite);
        Assert.Equal(0, options.TracesSampleRate);
        Assert.Equal(0, options.ProfilesSampleRate);
    }

    [Fact]
    public void Redact_clears_debug_images_device_unique_id_user_and_contexts()
    {
        var reporter = CrashReporting.Create(null, sandbox: true);
        var evt = new SentryEvent
        {
            ServerName = Environment.MachineName,
            DebugImages =
            [
                new DebugImage { CodeFile = @"C:\Users\Bob\App.dll", DebugFile = @"C:\Users\Bob\App.pdb" },
            ],
            User = new SentryUser
            {
                Id = "user-1",
                Username = "Bob",
                Email = "bob@example.com",
                IpAddress = "203.0.113.9",
                Other = new Dictionary<string, string> { ["tenant"] = "Contoso" },
            },
        };
        evt.Modules["AutomationPortal.App"] = "1.0.0";
        evt.Contexts.OperatingSystem.Name = "Windows";
        evt.Contexts.OperatingSystem.RawDescription = @"Windows custom C:\Users\Bob\secret";
        evt.Contexts.Runtime.Name = ".NET";
        evt.Contexts.Device.Name = "BOBS-PC";
        evt.Contexts.Device.Timezone = TimeZoneInfo.Local;
        evt.Contexts.Device.BootTime = DateTimeOffset.UtcNow;
        evt.Contexts.Device.DeviceUniqueIdentifier = "HWID-SECRET-123";
        evt.Contexts.App.Identifier = "App.Secret.Id";
        evt.Contexts.App.StartTime = DateTimeOffset.UtcNow;
        evt.Contexts["custom"] = "Bob";

        reporter.Redact(evt);

        Assert.Null(evt.ServerName);
        Assert.Empty(evt.Modules);
        Assert.True(evt.DebugImages is null or { Count: 0 });
        Assert.Null(evt.User.Id);
        Assert.Null(evt.User.Username);
        Assert.Null(evt.User.Email);
        Assert.Null(evt.User.IpAddress);
        Assert.Empty(evt.User.Other);
        Assert.Equal(new[] { "os", "runtime" }, evt.Contexts.Keys.OrderBy(k => k));
        Assert.Null(evt.Contexts.Device.DeviceUniqueIdentifier);
        Assert.DoesNotContain("Bob", evt.Contexts.OperatingSystem.RawDescription);
    }

    [Fact]
    public void BeforeSend_and_BeforeBreadcrumb_honour_wanted_and_blocked_flags_and_scrub()
    {
        var prev = Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_NO_CRASH_REPORTS");
        Environment.SetEnvironmentVariable("AUTOMATIONPORTAL_NO_CRASH_REPORTS", null);
        try
        {
            var reporter = CrashReporting.Create(null, sandbox: false);
            reporter.SetWanted(false);

            var evt = new SentryEvent { Message = new SentryMessage { Message = @"Failed on C:\Users\Bob\budget_2026.qbw" } };
            var hint = new SentryHint();
            hint.AddAttachment([1, 2, 3], "secret.txt");
            var crumb = new Breadcrumb(
                @"Store check failed for secret.docx and Tax (2).qbw",
                type: "info",
                data: new Dictionary<string, string> { ["C:\\Users\\Bob\\k.txt"] = "bob@example.com" },
                category: "store");

            Assert.Null(reporter.BeforeSend(evt, hint));
            Assert.Null(reporter.BeforeBreadcrumb(crumb));

            reporter.SetWanted(true);
            var sent = reporter.BeforeSend(evt, hint);
            Assert.NotNull(sent);
            Assert.Empty(hint.Attachments);
            Assert.DoesNotContain("Bob", sent!.Message!.Message);
            Assert.DoesNotContain("budget_2026", sent.Message.Message);

            var scrubbedCrumb = reporter.BeforeBreadcrumb(crumb);
            Assert.NotNull(scrubbedCrumb);
            Assert.DoesNotContain("secret", scrubbedCrumb!.Message);
            Assert.DoesNotContain("Tax", scrubbedCrumb.Message);
            Assert.All(scrubbedCrumb.Data!, kv =>
            {
                Assert.DoesNotContain("Bob", kv.Key);
                Assert.DoesNotContain("example.com", kv.Value);
            });

            var blockedReporter = CrashReporting.Create(null, sandbox: true);
            blockedReporter.SetWanted(true);
            Assert.Null(blockedReporter.BeforeSend(new SentryEvent(), new SentryHint()));
            Assert.Null(blockedReporter.BeforeBreadcrumb(crumb));
        }
        finally
        {
            Environment.SetEnvironmentVariable("AUTOMATIONPORTAL_NO_CRASH_REPORTS", prev);
        }
    }

    [Theory]
    [InlineData("Could not find file budget_2026.qbw", "budget_2026", "<file>.qbw")]
    [InlineData("Access to secret-notes.custom is denied", "secret-notes", "<file>.custom")]
    [InlineData("Failed reading WALLET.DAT", "WALLET", "<file>.DAT")]
    [InlineData("Cannot open Holiday (1).heif", "Holiday", "<file>.heif")]
    [InlineData("Could not open Tax (2).pdf", "Tax", "<file>.pdf")]
    [InlineData(@"Missing Documents\Taxes\Return.pdf", "Taxes", "<file>.pdf")]
    [InlineData(@"Missing Private\budget_2026.qbw", "Private", "<file>.qbw")]
    [InlineData("Failed reading /Users/bob/Documents/secret.qbw", "secret", "<path>")]
    [InlineData("Failed reading /home/alice/notes.dat", "alice", "<path>")]
    [InlineData(@"C:\\Users\\Bob\\Documents\\secret.docx", "secret", "<path>.docx")]
    [InlineData(@"\\\\nas01\\private\\plans.pdf", "nas01", "<file>.pdf")]
    [InlineData("Connection from 192.168.1.42 and 2001:db8::1 failed", "192.168.1.42", "<ip>")]
    public void Extended_redaction_strips_unlisted_extensions_relative_unix_escaped_paths_and_ips(string input, string secret, string expectedToken)
    {
        var r = Redactor();
        var result = r.Redact(input);
        Assert.DoesNotContain(secret, result, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Bob", result, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(expectedToken, result);
        Assert.Equal(result, r.Redact(result));
    }

    [Theory]
    [InlineData("System.IO.FileNotFoundException")]
    [InlineData("AutomationPortal.Core.ActionException")]
    [InlineData("Version 1.2.3.4 failed")]
    [InlineData("Version=1.0.0.0")]
    [InlineData("Unable to load kernel32.dll")]
    [InlineData("at /_/src/AutomationPortal.App/App.xaml.cs:line 42")]
    public void Extended_redaction_preserves_framework_types_versions_system_dlls_and_deterministic_paths(string input)
    {
        var r = Redactor();
        Assert.Equal(input, r.Redact(input));
    }

    [Fact]
    public void Crash_reports_default_is_opt_out_and_honours_user_choice()
    {
        var settings = new AutomationPortal.Core.AppSettings();
        Assert.True(settings.SendCrashReports);
        settings.SendCrashReports = false;
        Assert.False(settings.SendCrashReports);
    }

    [Fact]
    public void Redact_preserves_type_module_package_fingerprint_and_auto_session_tracking()
    {
        var reporter = CrashReporting.Create(null, sandbox: true);
        var options = new SentryOptions();
        reporter.Configure(options);
        Assert.False(options.AutoSessionTracking);

        var evt = new SentryEvent();
        evt.SetFingerprint(["group-key"]);
        evt.SentryExceptions =
        [
            new SentryException
            {
                Type = "System.Text.Json.JsonException",
                Module = "System.Text.Json",
                Value = "Bad JSON",
                Stacktrace = new SentryStackTrace
                {
                    Frames = [new SentryStackFrame { Package = "Newtonsoft.Json" }],
                },
            },
        ];

        reporter.Redact(evt);

        var ex = Assert.Single(evt.SentryExceptions);
        Assert.Equal("System.Text.Json.JsonException", ex.Type);
        Assert.Equal("System.Text.Json", ex.Module);
        Assert.Equal("Newtonsoft.Json", ex.Stacktrace!.Frames.Single().Package);
        Assert.Equal(["group-key"], evt.Fingerprint);

        var r = Redactor();
        Assert.Equal("System.Text.Json.JsonException", r.RedactPathsAndUserNames("System.Text.Json.JsonException"));
        Assert.Equal("System.Text.Json", r.RedactPathsAndUserNames("System.Text.Json"));
        Assert.Equal("Newtonsoft.Json", r.RedactPathsAndUserNames("Newtonsoft.Json"));
        Assert.DoesNotContain("Bob", r.RedactPathsAndUserNames(@"C:\Users\Bob\Newtonsoft.Json.dll"));
        Assert.Equal("<user>.CustomException", r.RedactPathsAndUserNames("Bob.CustomException"));
    }
}
