using AutomationPortal.Core;
using CrashPrivacy;
using Sentry;
using Sentry.Extensibility;
using Sentry.Protocol;

namespace AutomationPortal.App.Startup;

/// <summary>
/// Crash reports through Sentry (EU region), on unless the user turned them off (<see cref="AppSettings.SendCrashReports"/>),
/// settings could not be read at start, or <see cref="Dsn"/> is empty. Every event passes
/// <see cref="CrashSentryScrubber.FilterBeforeSend"/>; no shortcut name, content, output or log file is ever sent.
/// Never started in test runs or with a throwaway data root (AUTOMATIONPORTAL_NO_CRASH_REPORTS=1, --data-root, AUTOMATIONPORTAL_DATA_ROOT).
/// </summary>
internal sealed class CrashReporting : IDisposable
{
    // The Sentry project's public client key (DSN). It can only send events; paste it here. Empty = crash reporting is off.
    internal const string Dsn = "https://d2e46e7dda882f96f82f75d8a2983e22@o4512289248706560.ingest.de.sentry.io/4512449904640080";

    private readonly object _gate = new();
    private readonly CrashReportRedactor _redactor;
    private readonly string? _localRoot;
    private readonly bool _blockedByEnvironment;
    private readonly bool _settingsUnreadable;
    private readonly bool _blocked;
    private readonly ITransport? _transport;
    private IDisposable? _sdk;
    private Task _applyTask = Task.CompletedTask;
    private volatile bool _wanted;

    private CrashReporting(
        CrashReportRedactor redactor,
        string? localRoot,
        bool blockedByEnvironment,
        bool settingsUnreadable,
        ITransport? transport = null)
    {
        _redactor = redactor;
        _localRoot = localRoot;
        _blockedByEnvironment = blockedByEnvironment;
        _settingsUnreadable = settingsUnreadable;
        _blocked = blockedByEnvironment || settingsUnreadable;
        _transport = transport;
    }

    public static CrashReporting? Current { get; private set; }

    public static CrashReporting Create(
        string? explicitDataRoot,
        bool sandbox,
        string? localRoot = null,
        bool settingsUnreadable = false) =>
        Current = new CrashReporting(
            AutomationPortalCrashRedactor.ForThisPc(),
            localRoot,
            IsBlocked(explicitDataRoot, sandbox, Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_NO_CRASH_REPORTS")),
            settingsUnreadable);

    internal static CrashReporting CreateForTesting(
        CrashReportRedactor redactor,
        string? localRoot,
        ITransport transport,
        bool settingsUnreadable = false)
    {
        ArgumentNullException.ThrowIfNull(redactor);
        ArgumentNullException.ThrowIfNull(transport);
        return new CrashReporting(redactor, localRoot, blockedByEnvironment: false, settingsUnreadable, transport);
    }

    /// <summary>Only a throwaway root, a shell sandbox or the opt-out variable block reports. A portable run (marker beside the exe) is a normal session and is not blocked.</summary>
    internal static bool IsBlocked(string? explicitDataRoot, bool sandbox, string? noReportsVariable) =>
        !string.IsNullOrWhiteSpace(explicitDataRoot) || sandbox || noReportsVariable == "1";

    /// <summary>True when settings could not be read as written at start; reports stay off for this run.</summary>
    internal static bool IsSettingsUnreadable(ISettingsStore settings, AutomationPortalPaths paths)
    {
        if (settings.LoadProblem != SettingsLoadProblem.None || settings.Current.LibraryUnknown != SettingsLoadProblem.None)
            return true;
        if (File.Exists(paths.SettingsFile))
            return false;
        return HasSetAsideSettingsCopy(paths);
    }

    internal static bool CanSendAtStart(ISettingsStore settings, AutomationPortalPaths paths) =>
        !IsSettingsUnreadable(settings, paths) && settings.Current.SendCrashReports;

    private static bool HasSetAsideSettingsCopy(AutomationPortalPaths paths)
    {
        try
        {
            if (!Directory.Exists(paths.RoamingRoot)) return false;
            var name = Path.GetFileName(paths.SettingsFile);
            return Directory.EnumerateFiles(paths.RoamingRoot, name + ".corrupt-*").Any()
                || Directory.EnumerateFiles(paths.RoamingRoot, name + ".newer-*").Any()
                || Directory.EnumerateFiles(paths.RoamingRoot, name + ".before-damage*").Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Whether this build can send reports at all (a DSN is set). The first-run choice and the Settings toggle show only then.</summary>
    public static bool IsAvailable => Dsn.Length > 0;

    public bool IsRunning => _sdk is not null;

    public bool SettingsUnreadable => _settingsUnreadable;

    public static string EnvironmentName(bool packaged, bool debug) => packaged ? "store" : debug ? "dev" : "beta";

#if DEBUG
    private const bool DebugBuild = true;
#else
    private const bool DebugBuild = false;
#endif

    /// <summary>The user's choice. Takes effect at once: nothing is sent after this returns false, even while the SDK is still shutting down.</summary>
    public void SetWanted(bool wanted) => _wanted = wanted && !_settingsUnreadable;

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
                if (!_blockedByEnvironment && !string.IsNullOrWhiteSpace(_localRoot))
                {
                    if (!_wanted && !_settingsUnreadable)
                        CrashReportCache.RemoveAll(_localRoot);
                    else
                        CrashReportCache.RemoveOlder(_localRoot);
                }
                return;
            }

            if (_sdk is not null) return;
            if (!_blockedByEnvironment && !string.IsNullOrWhiteSpace(_localRoot))
                CrashReportCache.RemoveOlder(_localRoot);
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
        var release = "automation-portal@" + (typeof(CrashReporting).Assembly.GetName().Version?.ToString(3) ?? "0.0.0");
        var environment = EnvironmentName(PackageIdentity.IsPackaged, DebugBuild);
        var cacheDir = string.IsNullOrWhiteSpace(_localRoot) ? null : CrashReportCache.Folder(_localRoot);
        CrashSentryScrubber.ConfigureOptions(options, Dsn, release, environment, cacheDir, BeforeSend, ScrubBreadcrumb);
        if (_transport is not null)
        {
            options.Transport = _transport;
        }
    }

    /// <summary>Records a PII-free breadcrumb in the <c>"store"</c> category when reporting is active.</summary>
    public void AddStoreBreadcrumb(string message, string? storeId = null)
    {
        if (!_wanted || _blocked || !IsRunning || string.IsNullOrWhiteSpace(message)) return;
        try
        {
            var data = string.IsNullOrWhiteSpace(storeId)
                ? null
                : new Dictionary<string, string> { ["store_id"] = CrashSentryScrubber.RedactText(_redactor, storeId) ?? string.Empty };
            SentrySdk.AddBreadcrumb(CrashSentryScrubber.RedactText(_redactor, message) ?? message, category: "store", level: BreadcrumbLevel.Info, data: data);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    /// <summary>Captures a left-behind Store marker from a previous session with a real stack trace.</summary>
    public void CaptureIncompleteStoreCall(string operation, string? storeId)
    {
        AppLog.Write($"Store: previous {operation} did not finish ({storeId ?? "unknown"}).");
        AddStoreBreadcrumb($"Incomplete Store {operation} detected on launch", storeId);
        if (!_wanted || _blocked || !IsRunning) return;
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
        if (!_wanted || _blocked || !IsRunning || exception is null) return;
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

    internal SentryEvent? BeforeSend(SentryEvent evt, SentryHint hint) =>
        CrashSentryScrubber.FilterBeforeSend(evt, hint, _wanted && !_blocked, _redactor);

    internal Breadcrumb? ScrubBreadcrumb(Breadcrumb? breadcrumb) =>
        CrashSentryScrubber.ScrubBreadcrumb(breadcrumb, _redactor);

    internal void Redact(SentryEvent evt) =>
        CrashSentryScrubber.Scrub(evt, _redactor);
}
