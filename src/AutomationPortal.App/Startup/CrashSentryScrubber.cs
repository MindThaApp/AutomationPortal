using CrashPrivacy;
using Sentry;
using Sentry.Protocol;

namespace AutomationPortal.App.Startup;

/// <summary>
/// Configures privacy-hardened Sentry options and scrubs crash events and breadcrumbs using <see cref="CrashReportRedactor"/>.
/// Kept free of WPF types so tests exercise it directly without launching the app.
/// </summary>
internal static class CrashSentryScrubber
{
    public const string LogTailName = "log-tail.txt";

    // Stands for the name of a tag, an extra or a breadcrumb value when the name itself held something personal.
    private const string RemovedKey = "removed";
    internal const string RemovedValue = "<removed>";

    private static readonly string[] KeptContexts = ["os", "runtime"];

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(text))]
    internal static string? RedactText(CrashReportRedactor redactor, string? text)
    {
        var cleaned = redactor.Redact(text);
        if (redactor is AutomationPortalCrashRedactor
            || string.IsNullOrEmpty(cleaned)
            || cleaned is CrashReportRedactor.RemovedToken or CrashReportRedactor.CutToken)
        {
            return cleaned;
        }
        return AutomationPortalCrashRedactor.ScrubExtras(cleaned);
    }

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(text))]
    private static string? RedactLogText(CrashReportRedactor redactor, string? text)
    {
        var cleaned = redactor.RedactLog(text);
        if (redactor is AutomationPortalCrashRedactor
            || string.IsNullOrEmpty(cleaned)
            || cleaned is CrashReportRedactor.RemovedToken or CrashReportRedactor.CutToken)
        {
            return cleaned;
        }
        return AutomationPortalCrashRedactor.ScrubExtras(cleaned);
    }

    internal static void ConfigureOptions(
        SentryOptions options,
        string dsn,
        string release,
        string environment,
        string? cacheDirectoryPath,
        Func<SentryEvent, SentryHint, SentryEvent?> beforeSend,
        Func<Breadcrumb, Breadcrumb?> beforeBreadcrumb)
    {
        options.Dsn = dsn;
        options.Debug = false;
        options.SendDefaultPii = false;
        options.IsEnvironmentUser = false;
        options.ServerName = string.Empty;
        // Nothing goes out at a start or an exit: only a crash or an error sends something.
        options.AutoSessionTracking = false;
        options.IsGlobalModeEnabled = true;
        options.Release = release;
        options.Environment = environment;
        if (!string.IsNullOrWhiteSpace(cacheDirectoryPath))
        {
            options.CacheDirectoryPath = cacheDirectoryPath;
        }
        options.InitCacheFlushTimeout = TimeSpan.Zero;
        options.ShutdownTimeout = TimeSpan.FromSeconds(2);
        options.AttachStacktrace = true;
        options.AddInAppInclude("AutomationPortal");
        options.SendClientReports = false;
        options.ReportAssembliesMode = ReportAssembliesMode.None;
        options.EnableLogs = false;
        options.TracesSampleRate = 0;
        options.MaxBreadcrumbs = 20;
        // App.xaml.cs reports its own handlers with a source tag.
        options.DisableAppDomainUnhandledExceptionCapture();
        options.DisableUnobservedTaskExceptionCapture();
        options.SetBeforeSend(beforeSend);
        options.SetBeforeBreadcrumb(beforeBreadcrumb);
        options.SetBeforeSendTransaction(static _ => null);
        options.SetBeforeSendFeedback(static _ => null);
    }

    internal static SentryEvent? FilterBeforeSend(
        SentryEvent evt,
        SentryHint hint,
        bool wanted,
        CrashReportRedactor redactor,
        Func<bool>? beforeAccept = null)
    {
        if (!wanted)
        {
            return null;
        }

        try
        {
            // No screenshots, no arbitrary files, no shortcut files: only a scrubbed log tail if one is present.
            var keep = hint.Attachments
                .Where(static a => a.FileName == LogTailName)
                .Select(a => ScrubAttachment(a, redactor))
                .ToList();
            hint.Attachments.Clear();
            foreach (var attachment in keep) hint.Attachments.Add(attachment);

            Scrub(evt, redactor);
            return beforeAccept?.Invoke() == false ? null : evt;
        }
        catch (Exception)
        {
            // Unsure what is in it: it does not go. That includes running out of memory half way.
            return null;
        }
    }

    internal static Breadcrumb? ScrubBreadcrumb(Breadcrumb? crumb, CrashReportRedactor redactor)
    {
        if (crumb is null || !string.Equals(crumb.Category, "store", StringComparison.Ordinal)) return null;
        if (crumb.Message is { } msg && msg.StartsWith("CRASH", StringComparison.Ordinal)) return null;

        try
        {
            var message = RedactText(redactor, crumb.Message);
            var type = RedactText(redactor, crumb.Type);
            var category = RedactText(redactor, crumb.Category);
            var data = crumb.Data is null ? null : ScrubValues(crumb.Data, redactor);
            // A clean one stays as it is, with the time it was made.
            if (message == crumb.Message && type == crumb.Type && category == crumb.Category
                && (data is null || data.SequenceEqual(crumb.Data!))) return crumb;
            return new Breadcrumb(message ?? string.Empty, type ?? "default", data, category, crumb.Level);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // The names can hold as much as the values.
    private static Dictionary<string, string> ScrubValues(IEnumerable<KeyValuePair<string, string>> values, CrashReportRedactor redactor)
    {
        var result = new Dictionary<string, string>();
        foreach (var (key, value) in values) result[CleanKey(key, redactor, result.ContainsKey)] = RedactText(redactor, value) ?? string.Empty;
        return result;
    }

    private static string CleanKey(string key, CrashReportRedactor redactor, Func<string, bool> taken)
    {
        if (RedactText(redactor, key) == key && !taken(key)) return key;
        var name = RemovedKey;
        for (var i = 2; taken(name); i++) name = $"{RemovedKey}-{i}";
        return name;
    }

    internal static void Scrub(SentryEvent evt, CrashReportRedactor redactor)
    {
        evt.ServerName = null;
        evt.User = new SentryUser();
        evt.Request = new SentryRequest();
        evt.Modules.Clear();
        evt.DebugImages?.Clear();

        if (evt.Contexts.ContainsKey("device"))
        {
            evt.Contexts.Device.Name = null;
            evt.Contexts.Device.DeviceUniqueIdentifier = null;
            evt.Contexts.Device.Timezone = null;
            evt.Contexts.Device.BootTime = null;
        }

        foreach (var key in evt.Contexts.Keys.ToList())
        {
            if (!KeptContexts.Contains(key, StringComparer.Ordinal))
            {
                evt.Contexts.Remove(key);
            }
        }

        if (evt.Contexts.TryGetValue("os", out var osObj))
        {
            if (osObj is Sentry.Protocol.OperatingSystem os)
            {
                os.Name = RedactText(redactor, os.Name);
                os.RawDescription = RedactText(redactor, os.RawDescription);
                os.Version = RedactText(redactor, os.Version);
                os.Build = RedactText(redactor, os.Build);
                os.KernelVersion = RedactText(redactor, os.KernelVersion);
            }
            else
            {
                evt.Contexts.Remove("os");
            }
        }

        if (evt.Contexts.TryGetValue("runtime", out var runtimeObj))
        {
            if (runtimeObj is Sentry.Protocol.Runtime runtime)
            {
                runtime.Name = RedactText(redactor, runtime.Name);
                runtime.RawDescription = RedactText(redactor, runtime.RawDescription);
                runtime.Identifier = RedactText(redactor, runtime.Identifier);
                runtime.Version = RedactText(redactor, runtime.Version);
            }
            else
            {
                evt.Contexts.Remove("runtime");
            }
        }

        evt.SetFingerprint([]);

        if (evt.Breadcrumbs is ICollection<Breadcrumb> crumbs)
        {
            var kept = crumbs.Select(b => ScrubBreadcrumb(b, redactor)).Where(static b => b is not null).Cast<Breadcrumb>().ToList();
            crumbs.Clear();
            foreach (var b in kept) crumbs.Add(b);
        }

        evt.TransactionName = RedactText(redactor, evt.TransactionName);
        evt.Logger = RedactText(redactor, evt.Logger);
        evt.Environment = RedactText(redactor, evt.Environment);
        evt.Distribution = RedactText(redactor, evt.Distribution);
        evt.Release = RedactText(redactor, evt.Release);
        if (evt.Message is { } message)
        {
            message.Message = RedactText(redactor, message.Message);
            message.Formatted = RedactText(redactor, message.Formatted);
            message.Params = null;
        }

        foreach (var exception in evt.SentryExceptions ?? [])
        {
            exception.Value = RedactText(redactor, exception.Value);
            // Users run their own scripts and shortcuts: use Redact, not RedactIdentifier, on every type and frame name.
            exception.Type = RedactText(redactor, exception.Type);
            exception.Module = null;

            if (exception.Mechanism is { } mechanism)
            {
                mechanism.Type = RedactText(redactor, mechanism.Type);
                mechanism.Description = null;
                mechanism.Source = RedactText(redactor, mechanism.Source);
                mechanism.HelpLink = RedactText(redactor, mechanism.HelpLink);
                mechanism.Meta.Clear();
                mechanism.Data.Clear();
            }

            RedactFrames(exception.Stacktrace);
        }

        foreach (var thread in evt.SentryThreads ?? [])
        {
            thread.Name = null;
            RedactFrames(thread.Stacktrace);
        }

        // Extra data and tags can hold free text (names, values), so extras and every tag except "source" become <removed>.
        // An extra has no public way out but its own dictionary. When that is not there, the event is dropped (see FilterBeforeSend).
        var extras = (IDictionary<string, object?>)evt.Extra;
        var extraValues = extras.ToList();
        extras.Clear();
        foreach (var (key, _) in extraValues)
        {
            extras[CleanKey(key, redactor, extras.ContainsKey)] = RemovedValue;
        }

        var tags = evt.Tags.ToList();
        foreach (var (key, _) in tags) evt.UnsetTag(key);
        var scrubbedTags = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in tags)
        {
            if (string.Equals(key, "source", StringComparison.Ordinal))
            {
                scrubbedTags["source"] = RedactText(redactor, value) ?? string.Empty;
            }
            else
            {
                scrubbedTags[CleanKey(key, redactor, scrubbedTags.ContainsKey)] = RemovedValue;
            }
        }
        foreach (var (key, value) in scrubbedTags) evt.SetTag(key, value);

        void RedactFrames(SentryStackTrace? stack)
        {
            foreach (var frame in stack?.Frames ?? [])
            {
                frame.FileName = RedactText(redactor, frame.FileName);
                frame.AbsolutePath = RedactText(redactor, frame.AbsolutePath);
                frame.ContextLine = RedactText(redactor, frame.ContextLine);
                // Users run their own scripts and shortcuts: use Redact, not RedactIdentifier, on package, module and method names.
                frame.Package = RedactText(redactor, frame.Package);
                frame.Module = RedactText(redactor, frame.Module);
                frame.Function = RedactText(redactor, frame.Function);
                frame.PreContext.Clear();
                frame.PostContext.Clear();
                frame.Vars.Clear();
            }
        }
    }

    private static SentryAttachment ScrubAttachment(SentryAttachment attachment, CrashReportRedactor redactor)
    {
        using var stream = attachment.Content.GetStream();
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var scrubbed = RedactLogText(redactor, reader.ReadToEnd());
        return new SentryAttachment(
            attachment.Type,
            new ByteAttachmentContent(System.Text.Encoding.UTF8.GetBytes(scrubbed)),
            attachment.FileName,
            attachment.ContentType);
    }
}
