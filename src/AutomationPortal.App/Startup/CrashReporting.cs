using System.Reflection;
using AutomationPortal.Core;
using Sentry;
using Sentry.Protocol;

namespace AutomationPortal.App.Startup;

/// <summary>
/// Crash reports through Sentry (EU region), on unless the user turned them off (<see cref="AppSettings.SendCrashReports"/>)
/// and only when <see cref="Dsn"/> is set. Every event is redacted in <see cref="BeforeSend"/>; only explicit PII-free
/// <c>"store"</c> breadcrumbs are kept, so no step values, file names, clipboard text or typed text can ride along.
/// Never started in test runs or with a throwaway data root (AUTOMATIONPORTAL_NO_CRASH_REPORTS=1, --data-root, AUTOMATIONPORTAL_DATA_ROOT).
/// </summary>
internal sealed class CrashReporting : IDisposable
{
    // The Sentry project's public client key (DSN). It can only send events; paste it here. Empty = crash reporting is off.
    internal const string Dsn = "https://d2e46e7dda882f96f82f75d8a2983e22@o4512289248706560.ingest.de.sentry.io/4512449904640080";

    private readonly object _gate = new();
    private readonly CrashReportRedactor _redactor = CrashReportRedactor.ForThisPc(AppContext.BaseDirectory);
    private readonly bool _blocked;
    private IDisposable? _sdk;
    private Task _applyTask = Task.CompletedTask;
    private volatile bool _wanted;

    private CrashReporting(bool blocked) => _blocked = blocked;

    public static CrashReporting? Current { get; private set; }

    public static CrashReporting Create(string? dataRoot, bool sandbox) =>
        Current = new CrashReporting(IsBlocked(dataRoot, sandbox, Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_NO_CRASH_REPORTS")));

    /// <summary>Only a throwaway root, a shell sandbox or the opt-out variable block reports. A portable run (marker beside the exe) is a normal session and is not blocked.</summary>
    internal static bool IsBlocked(string? explicitDataRoot, bool sandbox, string? noReportsVariable) =>
        !string.IsNullOrWhiteSpace(explicitDataRoot) || sandbox || noReportsVariable == "1";

    /// <summary>Whether this build can send reports at all (a DSN is set). The first-run choice and the Settings toggle show only then.</summary>
    public static bool IsAvailable => Dsn.Length > 0;

    public bool IsRunning => _sdk is not null;

    public static string EnvironmentName(bool packaged, bool debug) => packaged ? "store" : debug ? "dev" : "beta";

#if DEBUG
    private const bool DebugBuild = true;
#else
    private const bool DebugBuild = false;
#endif

    /// <summary>The user's choice. Takes effect at once: nothing is sent after this returns false, even while the SDK is still shutting down.</summary>
    public void SetWanted(bool wanted) => _wanted = wanted;

    /// <summary>Sets the choice, then starts or stops the SDK on the pool (stopping can take a moment).</summary>
    public void Update(bool wanted)
    {
        SetWanted(wanted);
        lock (_gate) _applyTask = Task.Run(Apply);
    }

    public Task WhenReadyAsync()
    {
        lock (_gate) return _applyTask;
    }

    /// <summary>Starts or stops the SDK to match <see cref="SetWanted"/>. Call off the UI thread.</summary>
    public void Apply()
    {
        lock (_gate)
        {
            if (!(_wanted && !_blocked && IsAvailable))
            {
                _sdk?.Dispose();
                _sdk = null;
                return;
            }

            if (_sdk is not null) return;
            try { _sdk = Start(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                AppLog.Write("Crash reporting couldn't start: " + ex.Message);
                _sdk = null;
            }

            // Turned off while it was starting.
            if (!_wanted) { _sdk?.Dispose(); _sdk = null; }
        }
    }

    // Kept apart so that a run with reporting off never loads the SDK.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private IDisposable Start() => SentrySdk.Init(Configure);

    internal void Configure(SentryOptions options)
    {
        options.Dsn = Dsn;
        options.Debug = false;
        options.SendDefaultPii = false;
        options.IsEnvironmentUser = false;
        options.ServerName = string.Empty;
        options.AutoSessionTracking = false;
        options.IsGlobalModeEnabled = true;
        options.Release = "automation-portal@" + (typeof(CrashReporting).Assembly.GetName().Version?.ToString(3) ?? "0");
        options.Environment = EnvironmentName(PackageIdentity.IsPackaged, DebugBuild);
        options.AttachStacktrace = true;
        options.AddInAppInclude("AutomationPortal");
        options.SendClientReports = false;
        options.ReportAssembliesMode = ReportAssembliesMode.None;
        options.MaxBreadcrumbs = 20;
        options.TracesSampleRate = 0;
        options.ProfilesSampleRate = 0;
        options.CacheDirectoryPath = null;
        options.DisableFileWrite = true;
        options.ShutdownTimeout = TimeSpan.FromSeconds(2);
        // Unobserved task exceptions are captured by our own handler, as handled errors.
        options.DisableUnobservedTaskExceptionCapture();
        options.SetBeforeSend(BeforeSend);
        options.SetBeforeBreadcrumb(BeforeBreadcrumb);
        options.SetBeforeSendTransaction(static _ => null);
        options.SetBeforeSendFeedback(static _ => null);
    }

    /// <summary>Records a PII-free breadcrumb in the <c>"store"</c> category when reporting is active.</summary>
    public void AddStoreBreadcrumb(string message, string? storeId = null)
    {
        if (!_wanted || !IsRunning || string.IsNullOrWhiteSpace(message)) return;
        try
        {
            var data = string.IsNullOrWhiteSpace(storeId)
                ? null
                : new Dictionary<string, string> { ["store_id"] = _redactor.Redact(storeId) ?? string.Empty };
            SentrySdk.AddBreadcrumb(_redactor.Redact(message) ?? message, category: "store", level: BreadcrumbLevel.Info, data: data);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    /// <summary>Captures a left-behind Store marker from a previous session with a real stack trace.</summary>
    public void CaptureIncompleteStoreCall(string operation, string? storeId)
    {
        AppLog.Write($"Store: previous {operation} did not finish ({storeId ?? "unknown"}).");
        AddStoreBreadcrumb($"Incomplete Store {operation} detected on launch", storeId);
        if (!_wanted || !IsRunning) return;
        try
        {
            throw new InvalidOperationException($"Previous Microsoft Store {operation} call did not complete before exit.");
        }
        catch (InvalidOperationException ex)
        {
            CaptureCrash(ex, "StoreClickMarker", handled: true);
        }
    }

    public void CaptureCrash(Exception exception, string source, bool handled)
    {
        if (!_wanted || !IsRunning || exception is null) return;
        try
        {
            exception.Data[Mechanism.HandledKey] = handled;
            exception.Data[Mechanism.MechanismKey] = source;
            SentrySdk.CaptureException(exception, scope => scope.SetTag("source", source));
            if (!handled) SentrySdk.Flush(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Reporting a crash must never be the next crash.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _wanted = false;
            try { _sdk?.Dispose(); } catch { }
            _sdk = null;
        }
    }

    internal SentryEvent? BeforeSend(SentryEvent evt, SentryHint hint)
    {
        if (!_wanted || _blocked) return null;
        try
        {
            hint.Attachments.Clear();
            Redact(evt);
            return evt;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Unsure what is in it: it does not go.
            return null;
        }
    }

    internal Breadcrumb? BeforeBreadcrumb(Breadcrumb? breadcrumb) =>
        !_wanted || _blocked ? null : ScrubBreadcrumb(breadcrumb);

    internal Breadcrumb? ScrubBreadcrumb(Breadcrumb? breadcrumb)
    {
        if (breadcrumb is null || !string.Equals(breadcrumb.Category, "store", StringComparison.Ordinal))
            return null;

        Dictionary<string, string>? data = null;
        if (breadcrumb.Data is { Count: > 0 })
        {
            data = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, value) in breadcrumb.Data)
                data[_redactor.Redact(key) ?? string.Empty] = _redactor.Redact(value) ?? string.Empty;
        }

        return new Breadcrumb(
            message: _redactor.Redact(breadcrumb.Message) ?? string.Empty,
            type: string.IsNullOrWhiteSpace(breadcrumb.Type) ? null : _redactor.Redact(breadcrumb.Type),
            data: data,
            category: "store",
            level: breadcrumb.Level);
    }

    // Contexts that say nothing about the person or their PC.
    private static readonly string[] KeptContexts = ["os", "runtime"];

    internal void Redact(SentryEvent evt)
    {
        evt.ServerName = null;
        evt.User = new SentryUser();
        if (evt.Contexts.ContainsKey(Sentry.Protocol.Device.Type))
        {
            evt.Contexts.Device.Name = null;
            evt.Contexts.Device.Timezone = null;
            evt.Contexts.Device.BootTime = null;
            evt.Contexts.Device.DeviceUniqueIdentifier = null;
        }
        if (evt.Contexts.ContainsKey(Sentry.Protocol.App.Type))
        {
            evt.Contexts.App.Identifier = null;
            evt.Contexts.App.StartTime = null;
            evt.Contexts.App.Hash = null;
            evt.Contexts.App.BuildType = null;
        }
        if (evt.Contexts.ContainsKey(Sentry.Protocol.OperatingSystem.Type))
            evt.Contexts.OperatingSystem.RawDescription = _redactor.Redact(evt.Contexts.OperatingSystem.RawDescription);
        foreach (var key in evt.Contexts.Keys.ToList())
            if (!KeptContexts.Contains(key)) evt.Contexts.Remove(key);
        evt.Request = new SentryRequest();
        evt.Modules.Clear();
        evt.DebugImages?.Clear();
        if (evt.Breadcrumbs is ICollection<Breadcrumb> crumbs)
        {
            var kept = crumbs.Select(ScrubBreadcrumb).Where(static b => b is not null).Cast<Breadcrumb>().ToList();
            crumbs.Clear();
            foreach (var b in kept) crumbs.Add(b);
        }
        evt.TransactionName = _redactor.Redact(evt.TransactionName);
        evt.Logger = _redactor.Redact(evt.Logger);
        if (evt.Message is { } message)
        {
            message.Message = _redactor.Redact(message.Message);
            message.Formatted = _redactor.Redact(message.Formatted);
            message.Params = null;
        }

        foreach (var exception in evt.SentryExceptions ?? [])
        {
            exception.Type = _redactor.RedactPathsAndUserNames(exception.Type);
            exception.Value = _redactor.Redact(exception.Value);
            exception.Module = _redactor.RedactPathsAndUserNames(exception.Module);
            if (exception.Mechanism is { } mechanism)
            {
                mechanism.Data.Clear();
                mechanism.Description = null;
            }

            RedactFrames(exception.Stacktrace);
        }

        foreach (var thread in evt.SentryThreads ?? [])
        {
            thread.Name = null;
            RedactFrames(thread.Stacktrace);
        }

        // Extra data and tags can hold free text (names, values), so only the tag we set ourselves keeps its value.
        foreach (var key in evt.Extra.Keys.ToList())
            evt.SetExtra(key, "<removed>");
        foreach (var (key, value) in evt.Tags.ToList())
            evt.SetTag(key, key == "source" ? _redactor.Redact(value) ?? string.Empty : "<removed>");
    }

    /// <summary>True for .NET and Windows exception types, whose messages are fixed text (plus paths, which are redacted). Anything else is the app's own.</summary>
    internal static bool IsFrameworkType(string? type) =>
        type is not null && (type.StartsWith("System.", StringComparison.Ordinal) || type.StartsWith("Microsoft.", StringComparison.Ordinal)
            || type.StartsWith("Windows.", StringComparison.Ordinal) || type.StartsWith("WinRT.", StringComparison.Ordinal));

    private void RedactFrames(SentryStackTrace? stack)
    {
        foreach (var frame in stack?.Frames ?? [])
        {
            frame.FileName = _redactor.Redact(frame.FileName);
            frame.AbsolutePath = _redactor.Redact(frame.AbsolutePath);
            frame.ContextLine = _redactor.Redact(frame.ContextLine);
            frame.Package = _redactor.RedactPathsAndUserNames(frame.Package);
            frame.Vars.Clear();
            frame.PreContext.Clear();
            frame.PostContext.Clear();
        }
    }
}
