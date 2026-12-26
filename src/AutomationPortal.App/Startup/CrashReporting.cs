using System.Reflection;
using AutomationPortal.Core;
using CrashPrivacy;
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
    private readonly Action<SentryOptions>? _adjust;
    private IDisposable? _sdk;
    // Only held for a moment, unlike _gate, which Apply holds while the SDK starts or stops. Guards the three fields below.
    private readonly object _choice = new();
    private volatile bool _wanted;
    private CrashSendGate? _open;   // the send block of the SDK that is starting or running; null once reports were switched off
    private Task _applyTask = Task.CompletedTask;

    /// <param name="adjust">Changes the SDK options just before the send block goes in; tests put a stand-in for the network here.</param>
    internal CrashReporting(bool blocked, Action<SentryOptions>? adjust = null)
    {
        _blocked = blocked;
        _adjust = adjust;
    }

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

    /// <summary>The user's choice. Off takes effect at once: nothing is sent from then on, not even what was already waiting, while the SDK is still starting or shutting down.</summary>
    public void SetWanted(bool wanted)
    {
        CrashSendGate? close = null;
        lock (_choice)
        {
            _wanted = wanted;
            if (!wanted) (close, _open) = (_open, null);
        }
        close?.Close();
    }

    /// <summary>Follows what the settings say from now on, also when settings.json is read again later in the run, starting with what they say now.</summary>
    public void Follow(ISettingsStore settings)
    {
        if (settings is JsonSettingsStore store) store.CrashReportsDecided += Update;
        Update(settings.Current.SendCrashReports);
    }

    /// <summary>Sets the choice, then starts or stops the SDK on the pool (stopping can take a moment).</summary>
    public void Update(bool wanted)
    {
        SetWanted(wanted);
        lock (_choice) _applyTask = Task.Run(Apply);
    }

    public Task WhenReadyAsync()
    {
        lock (_choice) return _applyTask;
    }

    /// <summary>Starts or stops the SDK to match <see cref="SetWanted"/>. Call off the UI thread.</summary>
    public void Apply()
    {
        lock (_gate)
        {
            if (!(_wanted && !_blocked && IsAvailable))
            {
                StopSdk();
                return;
            }

            CrashSendGate gate;
            lock (_choice)
            {
                if (!_wanted) return;   // switched off just now; the Apply that follows it stops the SDK
                if (_sdk is not null && _open is not null) return;
                gate = _open = new CrashSendGate();   // known before the SDK starts, so switching off meanwhile closes it too
            }

            // Off and on again: the running SDK's block is closed for good, so it could never send again.
            StopSdk();
            try { _sdk = Start(gate); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                AppLog.Write("Crash reporting couldn't start: " + ex.Message);
                _sdk = null;
            }

            // Turned off while it was starting.
            if (!_wanted) StopSdk();
        }
    }

    /// <summary>Stops the running SDK, if any. An error in there must not keep the next one from starting. Call with <see cref="_gate"/> held.</summary>
    private void StopSdk()
    {
        try { _sdk?.Dispose(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { AppLog.Write("Crash reporting didn't stop cleanly: " + ex.Message); }
        _sdk = null;
    }

    // Kept apart so that a run with reporting off never loads the SDK.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private IDisposable Start(CrashSendGate gate) => SentrySdk.Init(options =>
    {
        Configure(options);
        _adjust?.Invoke(options);
        gate.Attach(options);   // always last: it wraps what the options send with
    });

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
        options.MaxBreadcrumbs = 20;
        options.TracesSampleRate = 0;
        options.ShutdownTimeout = TimeSpan.FromSeconds(2);
        // Unobserved task exceptions are captured by our own handler, as handled errors.
        options.DisableUnobservedTaskExceptionCapture();
        options.SetBeforeSend(BeforeSend);
        options.SetBeforeBreadcrumb(ScrubBreadcrumb);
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
            // Not SetWanted: with reports on, what is waiting may still go out at exit. With reports off the block is closed already.
            _wanted = false;
            StopSdk();
        }
    }

    private SentryEvent? BeforeSend(SentryEvent evt, SentryHint hint)
    {
        if (!_wanted) return null;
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

    internal Breadcrumb? ScrubBreadcrumb(Breadcrumb? breadcrumb)
    {
        if (breadcrumb is null || !string.Equals(breadcrumb.Category, "store", StringComparison.Ordinal))
            return null;

        Dictionary<string, string>? data = null;
        if (breadcrumb.Data is { Count: > 0 })
        {
            data = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, value) in breadcrumb.Data)
                data[key] = _redactor.Redact(value) ?? string.Empty;
        }

        return new Breadcrumb(
            message: _redactor.Redact(breadcrumb.Message) ?? string.Empty,
            type: breadcrumb.Type,
            data: data,
            category: "store",
            level: breadcrumb.Level);
    }

    // Contexts that say nothing about the person or their PC.
    private static readonly string[] KeptContexts = ["os", "runtime"];

    internal void Redact(SentryEvent evt)
    {
        evt.ServerName = null;
        evt.User.Username = null;
        evt.User.Email = null;
        evt.User.IpAddress = null;
        evt.User.Id = null;
        foreach (var key in evt.Contexts.Keys.ToList())
            if (!KeptContexts.Contains(key)) evt.Contexts.Remove(key);
        evt.Request = new SentryRequest();
        evt.Fingerprint = [];
        evt.Modules.Clear();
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
            exception.Value = _redactor.Redact(exception.Value);
            exception.Module = null;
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

        foreach (var image in evt.DebugImages ?? [])
        {
            image.CodeFile = _redactor.Redact(image.CodeFile);
            image.DebugFile = _redactor.Redact(image.DebugFile);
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
            frame.Package = _redactor.Redact(frame.Package);
            frame.Vars.Clear();
            frame.PreContext.Clear();
            frame.PostContext.Clear();
        }
    }
}
