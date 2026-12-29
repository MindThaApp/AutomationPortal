using AutomationPortal.Core;

namespace AutomationPortal.App.Integration;

/// <summary>
/// One running copy of Automation Portal per user (and data root). The first copy owns a named mutex and listens on the
/// <c>AutomationPortal-&lt;SID&gt;</c> pipe; later launches hand their command line to it and exit.
/// </summary>
public sealed class InstanceCoordinator : IDisposable
{
    private readonly Mutex? _mutex;
    private PipeServer? _server;

    public string Name { get; }
    public bool IsPrimary { get; }

    public InstanceCoordinator(string name)
    {
        Name = name;
        var mutex = new Mutex(true, @"Local\" + name, out var created);
        IsPrimary = created;
        if (created) _mutex = mutex; else mutex.Dispose();
    }

    public void StartServer(Func<PipeRequest, CancellationToken, Task<PipeResponse>> handler)
    {
        var server = new PipeServer(Name, handler);
        try
        {
            server.Start();
            _server = server;
        }
        catch
        {
            server.Dispose();
            throw;
        }
    }

    /// <summary>Hands this launch's arguments to the running copy (waits up to 10 seconds for it to come up). False when nobody answered.</summary>
    public bool Forward(string[] args) => ForwardAsync(Name, args, TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();

    /// <summary>Also sends the program that started this copy, so a --run token can be checked against Explorer.</summary>
    public static async Task<bool> ForwardAsync(string name, string[] args, TimeSpan patience)
    {
        var until = DateTime.UtcNow + patience;
        var parent = PipeClients.ParentImageOf(Environment.ProcessId);
        while (true)
        {
            try
            {
                var reply = await PipeClient.TrySendAsync(name, new PipeRequest { Kind = "launch", Args = args, ParentImage = parent }, TimeSpan.FromMilliseconds(500), requireSameSession: true).ConfigureAwait(false);
                if (reply is not null) return reply.ExitCode == CliExit.Ok;
            }
            catch (IOException) { }
            if (DateTime.UtcNow >= until) return false;
            await Task.Delay(200).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        _server?.Dispose();
        try { _mutex?.ReleaseMutex(); } catch (ApplicationException) { }
        _mutex?.Dispose();
    }
}
