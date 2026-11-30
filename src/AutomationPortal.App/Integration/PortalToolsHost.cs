using AutomationPortal.Core;
using AutomationPortal.PortalTools;
using Portal.Tools;

namespace AutomationPortal.App.Integration;

/// <summary>
/// Offers Automation Portal's tools to AI Portal on a named pipe, only while Automation Portal is running and only while
/// "Let other Portal apps use my automations" is on. The pipe name carries the user's SID; only AI Portal (Store package, or a
/// portable AIPortal.exe with its portable.flag) may call. If another process already owns the pipe name, nothing is served and
/// the app carries on normally. A run still goes through the app's own request sheet, which defaults to Don't run.
/// </summary>
internal sealed class PortalToolsHost : IDisposable
{
    private readonly object _gate = new();
    private readonly ISettingsStore _settings;
    private readonly Func<IAutomationToolBackend> _backend;
    private readonly string _version;
    private PipeToolServer? _server;
    private Task? _pendingStop;
    private bool _disposed;

    public PortalToolsHost(ISettingsStore settings, Func<IAutomationToolBackend> backend, string version)
    {
        _settings = settings;
        _backend = backend;
        _version = version;
    }

    /// <summary>Starts serving when the switch is on and follows it afterwards. Never throws: a failure only means the tools are not offered this session.</summary>
    public void Start()
    {
        try
        {
            _settings.Changed += OnSettingsChanged;
            Apply(_settings.Current.ShareWithPortalApps);
        }
        catch (Exception) { }
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        try { Apply(settings.ShareWithPortalApps); }
        catch (Exception) { }
    }

    private void Apply(bool share)
    {
        Task? waitFor = null;
        lock (_gate)
        {
            if (_disposed) return;
            if (share && _server is null)
            {
                // A stop that is still running owns the pipe name: start only after it has finished.
                if (_pendingStop is { IsCompleted: false } pending) waitFor = pending;
                else _server = TryStart();
            }
            else if (!share && _server is not null)
            {
                _pendingStop = StopAsync(_server);
                _server = null;
            }
        }
        if (waitFor is not null) _ = StartAfterAsync(waitFor);
    }

    private async Task StartAfterAsync(Task pending)
    {
        try { await pending.ConfigureAwait(false); } catch (Exception) { }
        lock (_gate)
        {
            if (_disposed || _server is not null || !_settings.Current.ShareWithPortalApps) return;
            _server = TryStart();
        }
    }

    private PipeToolServer? TryStart()
    {
        try
        {
            var provider = new AutomationToolProvider(_backend(), _version, () => _settings.Current.ShareWithPortalApps);
            var server = new PipeToolServer(AutomationTools.PipeName(), provider, AutomationTools.CallerPolicy);
            server.Start();
            return server;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task StopAsync(PipeToolServer server)
    {
        try { await server.DisposeAsync(); }
        catch (Exception) { }
    }

    public void Dispose()
    {
        PipeToolServer? s;
        lock (_gate)
        {
            _disposed = true;
            s = _server;
            _server = null;
        }
        _settings.Changed -= OnSettingsChanged;
        if (s is not null) { try { StopAsync(s).Wait(TimeSpan.FromSeconds(2)); } catch (Exception) { } }
    }
}
