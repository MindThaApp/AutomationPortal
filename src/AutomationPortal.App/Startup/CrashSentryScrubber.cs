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

    private static readonly string[] KeptContexts = ["os", "runtime"];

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
        if (crumb is null) return null;
        if (crumb.Message is { } msg && msg.StartsWith("CRASH", StringComparison.Ordinal)) return null;

        try
        {
            var message = redactor.Redact(crumb.Message);
            var type = redactor.Redact(crumb.Type);
            var category = redactor.Redact(crumb.Category);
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
        foreach (var (key, value) in values) result[CleanKey(key, redactor, result.ContainsKey)] = redactor.Redact(value) ?? string.Empty;
        return result;
    }

    private static string CleanKey(string key, CrashReportRedactor redactor, Func<string, bool> taken)
    {
        if (redactor.Redact(key) == key && !taken(key)) return key;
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
                os.Name = redactor.Redact(os.Name);
                os.RawDescription = redactor.Redact(os.RawDescription);
                os.Version = redactor.Redact(os.Version);
                os.Build = redactor.Redact(os.Build);
                os.KernelVersion = redactor.Redact(os.KernelVersion);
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
                runtime.Name = redactor.Redact(runtime.Name);
                runtime.RawDescription = redactor.Redact(runtime.RawDescription);
                runtime.Identifier = redactor.Redact(runtime.Identifier);
                runtime.Version = redactor.Redact(runtime.Version);
            }
            else
            {
                evt.Contexts.Remove("runtime");
            }
        }

        // "{{ default }}" and type names stay, so grouping only changes where a fingerprint held something personal.
        if (evt.Fingerprint is { Count: > 0 } fingerprint)
        {
            evt.SetFingerprint(fingerprint.Select(f => redactor.Redact(f) ?? string.Empty).ToArray());
        }

        if (evt.Breadcrumbs is ICollection<Breadcrumb> crumbs)
        {
            var kept = crumbs.Select(b => ScrubBreadcrumb(b, redactor)).Where(static b => b is not null).Cast<Breadcrumb>().ToList();
            crumbs.Clear();
            foreach (var b in kept) crumbs.Add(b);
        }

        evt.TransactionName = redactor.Redact(evt.TransactionName);
        evt.Logger = redactor.Redact(evt.Logger);
        evt.Environment = redactor.Redact(evt.Environment);
        evt.Distribution = redactor.Redact(evt.Distribution);
        evt.Release = redactor.Redact(evt.Release);
        if (evt.Message is { } message)
        {
            message.Message = redactor.Redact(message.Message);
            message.Formatted = redactor.Redact(message.Formatted);
            message.Params = null;
        }

        foreach (var exception in evt.SentryExceptions ?? [])
        {
            exception.Value = redactor.Redact(exception.Value);
            // Users run their own scripts and shortcuts: use Redact, not RedactIdentifier, on every type, module and method name.
            exception.Type = redactor.Redact(exception.Type);
            if (!string.IsNullOrEmpty(exception.Module))
            {
                exception.Module = redactor.Redact(exception.Module);
            }

            if (exception.Mechanism is { } mechanism)
            {
                mechanism.Type = redactor.Redact(mechanism.Type);
                mechanism.Description = redactor.Redact(mechanism.Description);
                mechanism.Source = redactor.Redact(mechanism.Source);
                mechanism.HelpLink = redactor.Redact(mechanism.HelpLink);
                mechanism.Meta.Clear();
                mechanism.Data.Clear();
            }

            RedactFrames(exception.Stacktrace);
        }

        foreach (var thread in evt.SentryThreads ?? [])
        {
            thread.Name = redactor.Redact(thread.Name);
            RedactFrames(thread.Stacktrace);
        }

        // An extra has no public way out but its own dictionary. When that is not there, the event is dropped (see FilterBeforeSend).
        var extras = (IDictionary<string, object?>)evt.Extra;
        var extraValues = extras.ToList();
        extras.Clear();
        foreach (var (key, value) in extraValues)
        {
            extras[CleanKey(key, redactor, extras.ContainsKey)] = redactor.Redact(value?.ToString());
        }

        var tags = evt.Tags.ToList();
        foreach (var (key, _) in tags) evt.UnsetTag(key);
        foreach (var (key, value) in ScrubValues(tags, redactor)) evt.SetTag(key, value);

        void RedactFrames(SentryStackTrace? stack)
        {
            foreach (var frame in stack?.Frames ?? [])
            {
                frame.FileName = redactor.Redact(frame.FileName);
                frame.AbsolutePath = redactor.Redact(frame.AbsolutePath);
                frame.ContextLine = redactor.Redact(frame.ContextLine);
                // Users run their own scripts and shortcuts: use Redact, not RedactIdentifier, on package, module and method names.
                frame.Package = redactor.Redact(frame.Package);
                frame.Module = redactor.Redact(frame.Module);
                frame.Function = redactor.Redact(frame.Function);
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
        var scrubbed = redactor.RedactLog(reader.ReadToEnd());
        return new SentryAttachment(
            attachment.Type,
            new ByteAttachmentContent(System.Text.Encoding.UTF8.GetBytes(scrubbed)),
            attachment.FileName,
            attachment.ContentType);
    }
}
