using System.IO;
using System.Reflection;
using AutomationPortal.App.Startup;
using AutomationPortal.Core;
using Sentry;
using Sentry.Extensibility;
using Sentry.Protocol.Envelopes;
using Xunit;

namespace AutomationPortal.App.Tests.CrashLists;

/// <summary>The crash library is one per process.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SentrySdkCollection
{
    public const string Name = "SentrySdk";
}

/// <summary>
/// The library started with the app's real start-up options, a transport that only keeps what would be sent, and a reporter that counts
/// as running, so that the app's own capture and breadcrumb methods work. This is the one place that knows how the app starts it.
/// Nothing goes over the network; the log and the settings are in a temporary folder of its own.
/// </summary>
internal sealed class AppCrashSession : IDisposable
{
    private const string TestDsn = "https://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa@localhost.invalid/1";

    private readonly Transport _transport = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "AutomationPortal.App.Tests", "crash-" + Guid.NewGuid().ToString("N"));
    private readonly string _previousLog;

    private AppCrashSession(Action<JsonSettingsStore, string>? beforeStart)
    {
        Directory.CreateDirectory(_folder);
        _previousLog = UseLog(Path.Combine(_folder, "app.log"));
        var paths = AutomationPortalPaths.ForRoot(_folder);
        SettingsFile = paths.SettingsFile;
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
        beforeStart?.Invoke(new JsonSettingsStore(paths), SettingsFile);
        Settings = new JsonSettingsStore(paths);

        // Blocked, so it never starts the library on its own.
        Reporter = CrashReporting.Create(null, sandbox: true);
        Reporter.SetWanted(Settings.Current.SendCrashReports);
        var sdk = SentrySdk.Init(o =>
        {
            Reporter.Configure(o);
            o.Dsn = TestDsn;
            o.Transport = _transport;
            o.DisableFileWrite = true;
        });
        typeof(CrashReporting).GetField("_sdk", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Reporter, sdk);
    }

    public CrashReporting Reporter { get; }

    public JsonSettingsStore Settings { get; }

    public string SettingsFile { get; }

    /// <summary>Starts as the app does: the choice is read from the settings. <paramref name="beforeStart"/> gets a
    /// store and the path of the settings file, to prepare it.</summary>
    public static AppCrashSession Start(Action<JsonSettingsStore, string>? beforeStart = null) => new(beforeStart);

    /// <summary>Everything that would have left the PC, each envelope as text.</summary>
    public async Task<IReadOnlyList<string>> SentAsync()
    {
        await SentrySdk.FlushAsync(TimeSpan.FromSeconds(5));
        return _transport.Sent;
    }

    public void Dispose()
    {
        Reporter.Dispose();
        UseLog(_previousLog);
        try { Directory.Delete(_folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // The log's first use would otherwise look for the real data folders.
    private static string UseLog(string path)
    {
        var before = Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_LOG");
        Environment.SetEnvironmentVariable("AUTOMATIONPORTAL_LOG", path);
        try
        {
            var previous = AppLog.FilePath;
            AppLog.FilePath = path;
            return previous;
        }
        finally
        {
            Environment.SetEnvironmentVariable("AUTOMATIONPORTAL_LOG", before);
        }
    }

    private sealed class Transport : ITransport
    {
        private readonly List<string> _sent = [];

        public IReadOnlyList<string> Sent
        {
            get { lock (_sent) return [.. _sent]; }
        }

        public async Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken = default)
        {
            using var stream = new MemoryStream();
            await envelope.SerializeAsync(stream, null, cancellationToken);
            lock (_sent) _sent.Add(System.Text.Encoding.UTF8.GetString(stream.ToArray()));
        }
    }
}
