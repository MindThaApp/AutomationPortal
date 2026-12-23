using System.IO;
using System.Text.Json;
using CrashPrivacy;
using Sentry;
using Sentry.Extensibility;
using Sentry.Protocol;
using Sentry.Protocol.Envelopes;
using Xunit;
using static CrashPrivacy.Tests.PlantedCrashEvent;

namespace AutomationPortal.App.Tests.CrashLists;

/// <summary>
/// The shared report filter as another app uses it: it gives only its lists, and nothing of the user is in the finished report,
/// whatever field it was put in.
/// </summary>
[Collection(SentrySdkCollection.Name)]
public sealed class CrashListScrubberTests
{
    private const string Dsn = "https://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa@localhost.invalid/1";

    private static readonly CrashListRules Rules = new(
        new CrashTextFilter(new CrashTextProfile(["AutomationPortal"], texts: ["Store product checked"]), "jdoe", "TESTPC-01"),
        new HashSet<string>(StringComparer.Ordinal) { "Application.UnhandledException" },
        "automation-portal@1.0.13",
        "production")
    {
        Tags = new Dictionary<string, Func<string, bool>>(StringComparer.Ordinal) { ["channel"] = static v => v is "store" or "beta" },
        BreadcrumbCategories = new HashSet<string>(StringComparer.Ordinal) { "store" },
        BreadcrumbData = new Dictionary<string, Func<string, bool>>(StringComparer.Ordinal) { ["store_id"] = static v => v.Length == 12 && v.All(char.IsAsciiLetterOrDigit) },
    };

    [Theory]
    [InlineData("Nora Carter")]
    [InlineData("Invoke-AnnaTaxes")]
    [InlineData("AnnaTaxes.Invoke")]
    [InlineData("Anna Smith 'draft' notes.pdf")]
    [InlineData(@"C:\Work\Riverside\Plan.docx")]
    public void A_name_in_every_field_is_nowhere_in_the_report(string name)
    {
        var evt = new SentryEvent
        {
            ServerName = name,
            User = new SentryUser { Username = name, Id = name, Email = name },
            Message = new SentryMessage { Message = "Could not save " + name, Formatted = name, Params = [name] },
            TransactionName = name,
            Logger = name,
            Fingerprint = [name],
            Request = new SentryRequest { Url = name },
        };
        evt.Modules[name] = name;
        evt.Contexts[name] = name;
        evt.Contexts["winui"] = new Dictionary<string, object?> { [name] = name };
        evt.Contexts.OperatingSystem.Name = name;
        evt.Contexts.Runtime.Name = name;
        evt.Contexts.Device.Name = name;
        evt.SetTag("source", name);
        evt.SetTag("channel", name);
        evt.SetTag(name, name);
        evt.SetExtra(name, name);
        evt.AddBreadcrumb(new Breadcrumb(name, "default", new Dictionary<string, string> { [name] = name }, "store"));
        evt.AddBreadcrumb(new Breadcrumb("Store product checked", "default", new Dictionary<string, string> { ["store_id"] = name }, "store"));
        evt.AddBreadcrumb(new Breadcrumb("Store product checked", "default", null, name));
        evt.AddBreadcrumb(new Breadcrumb("Store product checked", name, null, "store"));
        evt.SentryExceptions = [Exception(name, "System.IO.IOException"), Exception(name, name)];
        evt.SentryThreads = [new SentryThread { Name = name, Stacktrace = Stack(name) }];

        var sent = CrashListScrubber.BeforeSend(evt, null, Rules);

        Assert.NotNull(sent);
        AssertNoName(Json(sent), name);
        Assert.Empty(sent.Breadcrumbs);
        Assert.Empty(sent.Tags);
        Assert.Empty(sent.Extra);

        // Still useful: type, error code and place, of the exception and of the inner one.
        Assert.All(sent.SentryExceptions!, e => Assert.Equal("0x80070020", Assert.Single(e.Mechanism!.Data).Value));
        Assert.Equal("System.IO.IOException 0x80070020 [message withheld]", sent.SentryExceptions!.First().Value);
        Assert.Equal("Exception", sent.SentryExceptions!.Last().Type);
        Assert.Equal("0x80070020 [message withheld]", sent.SentryExceptions!.Last().Value);
        var frames = sent.SentryExceptions!.First().Stacktrace!.Frames;
        Assert.Equal(2, frames.Count);
        Assert.Null(frames[0].Function);
        Assert.Equal("void Runner.Start(...)", frames[1].Function);
        Assert.Equal("Runner.cs", frames[1].FileName);
        Assert.Equal(42, frames[1].LineNumber);
    }

    [Theory]
    [InlineData("Nora Carter")]
    [InlineData("0x80070020 Nora Carter")]
    [InlineData("0x800700200")]
    [InlineData("0x")]
    public void An_error_code_that_is_no_hex_number_does_not_go(string code)
    {
        var exception = new SentryException { Type = "System.IO.IOException", Value = "x", Mechanism = new Mechanism() };
        exception.Mechanism.Data["HResult"] = code;
        var evt = new SentryEvent { SentryExceptions = [exception] };

        CrashListScrubber.Scrub(evt, Rules);

        Assert.Empty(exception.Mechanism.Data);
        Assert.Equal("System.IO.IOException [message withheld]", exception.Value);
    }

    [Fact]
    public void What_the_app_listed_stays()
    {
        var evt = new SentryEvent { Message = new SentryMessage { Message = "Access is denied." } };
        evt.SetTag("source", "Application.UnhandledException");
        evt.SetTag("channel", "store");
        evt.AddBreadcrumb(new Breadcrumb("Store product checked", "default", new Dictionary<string, string> { ["store_id"] = "9NBLGGH4R32N" }, "store"));

        CrashListScrubber.Scrub(evt, Rules);

        Assert.Equal("Access is denied.", evt.Message!.Message);
        Assert.Equal(2, evt.Tags.Count);
        Assert.Equal("9NBLGGH4R32N", Assert.Single(evt.Breadcrumbs).Data!["store_id"]);
    }

    [Fact]
    public void The_user_is_empty_and_no_place_is_looked_up()
    {
        var evt = new SentryEvent { User = new SentryUser { Id = "nora-1", Username = "Nora", Email = "nora@example.test", IpAddress = "10.1.2.3" } };

        CrashListScrubber.Scrub(evt, Rules);

        using var json = JsonDocument.Parse(Json(evt));
        var user = Assert.Single(json.RootElement.GetProperty("user").EnumerateObject());
        Assert.Equal("ip_address", user.Name);
        Assert.Equal("0.0.0.0", user.Value.GetString());
    }

    [Fact]
    public void Attachments_never_go()
    {
        var hint = new SentryHint();
        hint.AddAttachment([1, 2, 3], "Nora Carter.png");

        Assert.NotNull(CrashListScrubber.BeforeSend(new SentryEvent(), hint, Rules));

        Assert.Empty(hint.Attachments);
    }

    // Real exceptions through the crash library itself: it copies Data and HelpLink of each one into the report.
    [Fact]
    public async Task Data_and_help_link_of_real_exceptions_are_not_in_what_is_sent()
    {
        var transport = new Transport();
        using (SentrySdk.Init(o =>
        {
            o.Dsn = Dsn;
            o.IsGlobalModeEnabled = true;
            o.DisableFileWrite = true;
            o.Transport = transport;
            CrashListScrubber.Configure(o, Rules);
        }))
        {
            SentrySdk.AddBreadcrumb("Opened Nora Carter", "store");
            SentrySdk.CaptureException(new AggregateException("Could not save Nora Carter", Fill(new InvalidOperationException("Nora Carter", Fill(new IOException("Plan.docx")))), Fill(new IOException("Plan.docx"))));
            await SentrySdk.FlushAsync(TimeSpan.FromSeconds(5));
        }

        var sent = Assert.Single(transport.Sent);
        AssertNoName(sent, "Nora Carter");
        Assert.DoesNotContain("RestrictedDescription", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("Custom", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("example.test", sent, StringComparison.Ordinal);
        Assert.Contains("System.IO.IOException", sent, StringComparison.Ordinal);
        Assert.Contains("0x80131620", sent, StringComparison.OrdinalIgnoreCase);
    }

    // Without its file the library makes the network adapter's address the user; it stands in for every ID here.
    [Fact]
    public async Task Nothing_else_the_library_sends_by_itself_leaves()
    {
        var transport = new Transport();
        using (SentrySdk.Init(o =>
        {
            o.Dsn = Dsn;
            o.IsGlobalModeEnabled = true;
            o.DisableFileWrite = true;
            o.Transport = transport;

            // What an app or the PC may have set before.
            o.AutoSessionTracking = true;
            o.Release = "Nora build";
            o.Environment = "Nora PC";
            o.Distribution = "Nora";
            o.ServerName = "Nora";
            o.EnableLogs = true;
            o.EnableSpotlight = true;
            o.CacheDirectoryPath = Path.Combine(Path.GetTempPath(), "never-made-" + Guid.NewGuid().ToString("N"));
            o.SendDefaultPii = true;
            o.TracesSampleRate = 1;
            CrashListScrubber.Configure(o, Rules);
            Assert.Null(o.CacheDirectoryPath);
            Assert.False(o.EnableSpotlight);

            // Switched on again by mistake: the callbacks still hold it back.
            o.EnableLogs = true;
        }))
        {
            SentrySdk.Logger.LogError("Nora Carter in a log");
            SentrySdk.Metrics.EmitCounter("nora.carter", 1);
            SentrySdk.ConfigureScope(static s =>
            {
                s.Release = "Nora build";
                s.Environment = "Nora PC";
                s.Distribution = "Nora";
            });
            SentrySdk.CaptureFeedback("Nora Carter wrote this", "nora@example.test");
            SentrySdk.CaptureException(new IOException("Nora Carter"));

            var transaction = SentrySdk.StartTransaction("Nora Carter", "Nora");
            SentrySdk.ConfigureScope(s => s.Transaction = transaction);
            SentrySdk.CaptureException(new IOException("while a transaction runs"));
            transaction.Finish();
            await SentrySdk.FlushAsync(TimeSpan.FromSeconds(5));
        }

        var sent = Assert.Single(transport.Sent);
        AssertNoName(sent, "Nora Carter");
        Assert.Contains("automation-portal@1.0.13", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("\"id\":\"", sent, StringComparison.Ordinal);
        Assert.Contains("0.0.0.0", sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Feedback_goes_through_the_apps_filter_and_without_a_user()
    {
        var transport = new Transport();
        using (SentrySdk.Init(o =>
        {
            o.Dsn = Dsn;
            o.IsGlobalModeEnabled = true;
            o.DisableFileWrite = true;
            o.Transport = transport;
            CrashListScrubber.Configure(o, Rules, static (evt, _) => evt.Tags.ContainsKey("keep") ? evt : null);
        }))
        {
            SentrySdk.CaptureFeedback("Dropped by the app");
            SentrySdk.CaptureFeedback(new SentryFeedback("The button does nothing"), static s =>
            {
                s.SetTag("keep", "1");
                s.User = new SentryUser { Username = "Nora Carter" };
            });
            await SentrySdk.FlushAsync(TimeSpan.FromSeconds(5));
        }

        var sent = Assert.Single(transport.Sent);
        Assert.Contains("The button does nothing", sent, StringComparison.Ordinal);
        AssertNoName(sent, "Nora Carter");
        Assert.DoesNotContain("\"id\":\"", sent, StringComparison.Ordinal);
        Assert.Contains("0.0.0.0", sent, StringComparison.Ordinal);
    }

    // The app's filter here looks at nothing: what is not the message or the e-mail address is cleaned all the same.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Feedback_takes_nothing_else_with_it(bool screenshot)
    {
        var transport = new Transport();
        var rules = screenshot ? Rules with { FeedbackAttachments = new HashSet<string>(StringComparer.Ordinal) { "window-screenshot.png" } } : Rules;
        using (SentrySdk.Init(o =>
        {
            o.Dsn = Dsn;
            o.IsGlobalModeEnabled = true;
            o.DisableFileWrite = true;
            o.Transport = transport;
            CrashListScrubber.Configure(o, rules, static (evt, _) => evt);
        }))
        {
            SentrySdk.AddBreadcrumb("Store product checked", "store");
            var hint = new SentryHint();
            hint.AddAttachment([1, 2, 3], "window-screenshot.png");
            hint.AddAttachment([1, 2, 3], "Nora Carter.png");
            SentrySdk.CaptureFeedback(
                new SentryFeedback("The button does nothing", "reply@example.invalid", "Nora Carter", null, "https://localhost.invalid/Nora"),
                static s =>
                {
                    s.SetTag("channel", "store");
                    s.SetTag("owner", "Nora Carter");
                    s.SetExtra("owner", "Nora Carter");
                    s.Contexts["owner"] = "Nora Carter";
                    s.Contexts.Device.Name = "Nora Carter";
                    s.AddAttachment([1, 2, 3], "Nora Carter.txt");
                },
                hint);
            await SentrySdk.FlushAsync(TimeSpan.FromSeconds(5));
        }

        var sent = Assert.Single(transport.Sent);
        AssertNoName(sent, "Nora Carter");
        Assert.Contains("The button does nothing", sent, StringComparison.Ordinal);
        Assert.Contains("reply@example.invalid", sent, StringComparison.Ordinal);
        Assert.Contains("\"channel\":\"store\"", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("\"device\"", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("Store product checked", sent, StringComparison.Ordinal);
        Assert.Equal(screenshot, sent.Contains("window-screenshot.png", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Nora build", "production")]
    [InlineData("nora@", "production")]
    [InlineData("automation-portal@1.0.13\n", "production")]
    [InlineData("automation-portal@1.0.13", "Nora PC")]
    public void A_release_or_environment_in_another_form_is_refused(string release, string environment) =>
        Assert.Throws<ArgumentException>(() => CrashListScrubber.Configure(new SentryOptions(), Rules with { Release = release, Environment = environment }));

    // Every text field that can be set, found by reflection, so that a field of a later version is covered too. Collections are filled
    // by hand; the library's own list of integrations can't be read or emptied, and only the app's code can add to it.
    [Theory]
    [InlineData("Nora Carter")]
    [InlineData("AnnaTaxes")]
    public void Every_text_field_of_the_library_is_cleaned(string name)
    {
        var frame = Planted(new SentryStackFrame(), name);
        var ours = Planted(new SentryStackFrame(), name);
        ours.Package = "AutomationPortal.Core";
        foreach (var f in new[] { frame, ours })
        {
            f.PreContext.Add(name);
            f.PostContext.Add(name);
            f.Vars[name] = name;
        }

        var mechanism = Planted(new Mechanism(), name);
        mechanism.Data[name] = name;
        mechanism.Meta[name] = name;
        var exception = Planted(new SentryException(), name);
        exception.Mechanism = mechanism;
        exception.Stacktrace = new SentryStackTrace { Frames = [frame, ours] };
        var thread = Planted(new SentryThread(), name);
        thread.Stacktrace = new SentryStackTrace { Frames = [Planted(new SentryStackFrame(), name)] };

        var evt = Planted(new SentryEvent(), name);
        evt.Message = Planted(new SentryMessage(), name);
        evt.User = Planted(new SentryUser(), name);
        evt.Request = Planted(new SentryRequest(), name);
        evt.SentryExceptions = [exception];
        evt.SentryThreads = [thread];
        evt.DebugImages = [Planted(new DebugImage(), name)];
        Planted(evt.Sdk, name);
        foreach (var context in new object[] { evt.Contexts.App, evt.Contexts.Browser, evt.Contexts.Device, evt.Contexts.Gpu, evt.Contexts.OperatingSystem, evt.Contexts.Response, evt.Contexts.Runtime, evt.Contexts.Trace })
        {
            Planted(context, name);
        }

        Assert.Contains(name, Json(evt), StringComparison.Ordinal);

        AssertNoName(Json(CrashListScrubber.BeforeSend(evt, null, Rules)!), name);
    }

    [Fact]
    public void Exceptions_and_threads_made_while_reading_are_cleaned_too()
    {
        var evt = new SentryEvent
        {
            SentryExceptions = Enumerable.Range(0, 2).Select(static _ => new SentryException { Type = "Nora", Value = "Nora" }),
            SentryThreads = Enumerable.Range(0, 2).Select(static _ => new SentryThread { Name = "Nora" }),
        };

        AssertNoName(Json(CrashListScrubber.BeforeSend(evt, null, Rules)!), "Nora");
        Assert.Equal(2, evt.SentryExceptions!.Count());
    }

    [Fact]
    public void When_the_filter_fails_nothing_goes()
    {
        var failing = Rules with { Tags = new Dictionary<string, Func<string, bool>>(StringComparer.Ordinal) { ["channel"] = static _ => throw new InvalidOperationException() } };
        var evt = new SentryEvent();
        evt.SetTag("channel", "store");
        Assert.Null(CrashListScrubber.BeforeSend(evt, null, failing));

        var package = new SentryEvent();
        package.Sdk.AddPackage("Nora Carter", "1.0");
        Assert.Null(CrashListScrubber.BeforeSend(package, null, Rules));
        var version = new SentryEvent();
        version.Sdk.AddPackage("nuget:Sentry", "Nora Carter");
        Assert.Null(CrashListScrubber.BeforeSend(version, null, Rules));

        Assert.Null(CrashListScrubber.BeforeFeedback(new SentryEvent(), new SentryHint(), Rules, static (_, _) => throw new InvalidOperationException()));
        Assert.Null(CrashListScrubber.BeforeBreadcrumb(new Breadcrumb("Store product checked", "default", new Dictionary<string, string> { ["x"] = "y" }, "store"), Rules with { BreadcrumbData = new Dictionary<string, Func<string, bool>>(StringComparer.Ordinal) { ["x"] = static _ => throw new InvalidOperationException() } }));
    }

    // The user or PC name inside something that is allowed otherwise.
    [Theory]
    [InlineData("jdoe")]
    [InlineData("Jdoe")]
    public void The_user_name_does_not_go_in_a_place_that_is_allowed(string user)
    {
        var rules = Rules with
        {
            Tags = new Dictionary<string, Func<string, bool>>(StringComparer.Ordinal) { ["channel"] = static _ => true },
            BreadcrumbData = new Dictionary<string, Func<string, bool>>(StringComparer.Ordinal) { ["store_id"] = static _ => true },
        };
        var evt = new SentryEvent
        {
            SentryExceptions =
            [
                new SentryException
                {
                    Type = "AutomationPortal.Jdoe.RunException",
                    Module = "AutomationPortal.Jdoe",
                    Stacktrace = new SentryStackTrace
                    {
                        Frames =
                        [
                            new SentryStackFrame { Package = "AutomationPortal.Jdoe", Function = "Runner.Start()" },
                            new SentryStackFrame { Package = "AutomationPortal.Core", Function = "Jdoe.Start()", Module = "AutomationPortal.Jdoe.Runner", FileName = user + ".cs", AbsolutePath = user + ".xaml" },
                        ],
                    },
                },
            ],
        };
        evt.SetTag("channel", user);
        evt.AddBreadcrumb(new Breadcrumb("Store product checked", "default", new Dictionary<string, string> { ["store_id"] = user }, "store"));

        Assert.DoesNotContain("jdoe", Json(CrashListScrubber.BeforeSend(evt, null, rules)!), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void What_windows_and_net_say_about_themselves_stays_and_nothing_else()
    {
        var evt = new SentryEvent();
        evt.Contexts.OperatingSystem.Name = "Windows";
        evt.Contexts.OperatingSystem.Version = "10.0.26300";
        evt.Contexts.OperatingSystem.RawDescription = "Microsoft Windows 10.0.26300";
        evt.Contexts.OperatingSystem.Build = "26300\n";
        evt.Contexts.OperatingSystem.KernelVersion = "Windows 11 Nora Carter taxes";
        evt.Contexts.Runtime.Name = ".NET";
        evt.Contexts.Runtime.RawDescription = ".NET 10.0.1";
        evt.Contexts.Runtime.Identifier = "win-x64";
        evt.Contexts.Runtime.Version = ".NET Nora";
        evt.Contexts.Runtime.Build = "4479460958";

        CrashListScrubber.Scrub(evt, Rules);

        var os = evt.Contexts.OperatingSystem;
        var runtime = evt.Contexts.Runtime;
        Assert.Equal(["Windows", "10.0.26300", "Microsoft Windows 10.0.26300", null, null], [os.Name, os.Version, os.RawDescription, os.Build, os.KernelVersion]);
        Assert.Equal([".NET", ".NET 10.0.1", "win-x64", null, null], [runtime.Name, runtime.RawDescription, runtime.Identifier, runtime.Version, runtime.Build]);
    }

    [Fact]
    public void A_line_break_at_the_end_is_not_part_of_an_allowed_form()
    {
        var mechanism = new Mechanism { Source = "InnerException\n" };
        mechanism.Data["HResult"] = "0x80070020\n";
        var frame = new SentryStackFrame { Package = "AutomationPortal.Core", FileName = "Runner.cs\n", AddressMode = "rel:1\n" };
        var other = new SentryStackFrame { AddressMode = "rel:1" };
        var evt = new SentryEvent { SentryExceptions = [new SentryException { Mechanism = mechanism, Stacktrace = new SentryStackTrace { Frames = [frame, other] } }] };

        CrashListScrubber.Scrub(evt, Rules);

        Assert.Null(mechanism.Source);
        Assert.Empty(mechanism.Data);
        Assert.Null(frame.FileName);
        Assert.Null(frame.AddressMode);
        Assert.Equal("rel:1", other.AddressMode);
    }

    // Puts the name in every text field that can be set.
    private static T Planted<T>(T target, string name)
        where T : class
    {
        foreach (var property in target.GetType().GetProperties().Where(static p => p.PropertyType == typeof(string) && p.SetMethod is { IsPublic: true }))
        {
            property.SetValue(target, name);
        }

        return target;
    }

    private static T Fill<T>(T exception)
        where T : Exception
    {
        exception.HelpLink = "https://example.test/Nora Carter";
        exception.Data["RestrictedDescription"] = @"C:\Work\Riverside\Plan.docx";
        exception.Data["Custom"] = "Nora Carter";
        exception.Data["sentry:tag:owner"] = "Nora Carter";
        exception.Data["sentry:context:owner"] = new Dictionary<string, object> { ["name"] = "Nora Carter" };
        return exception;
    }

    private static SentryException Exception(string name, string type)
    {
        var mechanism = new Mechanism { Type = name, Description = name, HelpLink = name, Source = name, Handled = false };
        mechanism.Meta[name] = name;
        mechanism.Data["HResult"] = "0x80070020";
        mechanism.Data["RestrictedDescription"] = name;
        mechanism.Data["Custom"] = name;
        mechanism.Data[name] = name;
        return new SentryException { Type = type, Value = "Could not save " + name, Module = name, Mechanism = mechanism, Stacktrace = Stack(name) };
    }

    private static SentryStackTrace Stack(string name) => new()
    {
        Frames =
        [
            // A frame of nobody we know, with a source file that looks like ours.
            new SentryStackFrame { Function = "AnnaTaxes.Invoke()", Module = name, Package = name, FileName = "AnnaTaxes.cs", AbsolutePath = @"C:\Work\AnnaTaxes.cs", ContextLine = name },
            new SentryStackFrame
            {
                Function = "void Runner.Start(string script)",
                Module = "AutomationPortal.Core.Runner",
                Package = "AutomationPortal.Core, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null",
                FileName = @"C:\Work\Riverside\Runner.cs",
                AbsolutePath = @"C:\Work\Riverside\Runner.cs",
                ContextLine = name,
                LineNumber = 42,
            },
        ],
    };

    private static void AssertNoName(string json, string name)
    {
        foreach (var part in new[] { name, JsonEncodedText.Encode(name).ToString(), "Nora", "Carter", "Anna", "Riverside", "Plan.docx", "notes.pdf" })
        {
            Assert.DoesNotContain(part, json, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class Transport : ITransport
    {
        public List<string> Sent { get; } = [];

        public async Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken = default)
        {
            using var stream = new MemoryStream();
            await envelope.SerializeAsync(stream, null, cancellationToken);
            Sent.Add(System.Text.Encoding.UTF8.GetString(stream.ToArray()));
        }
    }
}
