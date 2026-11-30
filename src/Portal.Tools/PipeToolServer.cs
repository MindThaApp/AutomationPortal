using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Portal.Tools;

public static class PipeNames
{
    /// <summary>The pipe an app serves its tools on, per Windows user.</summary>
    public static string For(string appId, string? userSid = null)
        => $"PortalTools.{PortalTools.ProtocolVersion}.{appId}.{userSid ?? ProcessIdentityVerifier.CurrentUserSid}";
}

/// <summary>What an app implements to offer tools. The server handles framing, jobs, progress, status and cancel.</summary>
public interface IToolProvider
{
    ToolManifest Manifest { get; }

    /// <summary>Runs a tool. Throw <see cref="ToolCallException"/> for a clean refusal. Honour <paramref name="ct"/> for cancel.</summary>
    Task<ToolOutcome> InvokeAsync(string tool, JsonElement args, IProgress<ToolProgress> progress, string job, CancellationToken ct);
}

/// <summary>
/// Serves an app's tools on its named pipe, current user only. The first pipe instance is created with
/// FirstPipeInstance, so a squatter that already owns the name makes <see cref="Start"/> fail instead of sharing it.
/// </summary>
public sealed class PipeToolServer : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly IToolProvider _provider;
    private readonly IdentityPolicy? _clientPolicy;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<string, Job> _jobs = new();
    private readonly ConcurrentDictionary<string, string> _byKey = new();
    private NamedPipeServerStream? _first;
    private readonly ConcurrentDictionary<Task, byte> _serving = new();
    private Task? _loop;

    private readonly ToolInbox? _inbox;

    /// <param name="clientPolicy">Who may call. Null accepts any process of the current user (the pipe ACL already limits it to them).</param>
    /// <param name="inbox">Where imports land. Null: this app takes no files.</param>
    public PipeToolServer(string pipeName, IToolProvider provider, IdentityPolicy? clientPolicy, ToolInbox? inbox = null)
    {
        _pipeName = pipeName;
        _provider = provider;
        _clientPolicy = clientPolicy;
        _inbox = inbox;
    }

    /// <summary>An import must keep at least this pace on average, or it is dropped (with its partial file).</summary>
    public long MinImportBytesPerSecond { get; init; } = 256 * 1024;

    /// <summary>Extra time every import gets on top of its size-based deadline.</summary>
    public TimeSpan ImportGrace { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Imports one calling process may have open at once, across all its connections.</summary>
    public int MaxImportsPerPeer { get; init; } = 2;

    /// <summary>Imports open at once on this server.</summary>
    public int MaxImports { get; init; } = 6;

    private readonly Dictionary<int, int> _importsByPeer = [];
    private int _imports;
    private long _reservedBytes;

    /// <summary>The highest protocol offered in hello. Lower it only to test older peers.</summary>
    public int MaxProtocol { get; init; } = PortalTools.ProtocolVersion;

    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long an ended job stays available to status and idempotent retries.</summary>
    public TimeSpan JobTtl { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Most ended jobs kept; the oldest go first.</summary>
    public int MaxEndedJobs { get; init; } = 200;

    internal int JobCount => _jobs.Count;

    /// <summary>Claims the pipe name. Throws <see cref="IOException"/> when another process already owns it.</summary>
    public void Start()
    {
        // Leftovers from an earlier run (partials, and imports older than a day) go before any new import can begin.
        _first = Create(first: true);
        // Only the instance that owns the pipe name sweeps, so a second copy of the app can't remove live imports.
        _inbox?.Sweep();
        _loop = Task.Run(AcceptLoopAsync);
    }

    /// <summary>The pipe may be opened by the current user only; network callers are denied outright.</summary>
    internal static PipeSecurity BuildSecurity()
    {
        var security = new PipeSecurity();
        var me = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("The current user is unknown.");
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        security.SetOwner(me);
        return security;
    }

    private NamedPipeServerStream Create(bool first)
        => NamedPipeServerStreamAcl.Create(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None),
            BufferSize, BufferSize, BuildSecurity());

    // With no buffer a write waits for the reader, so a refusal sent while the client sends its hello would deadlock.
    private const int BufferSize = 64 * 1024;

    private async Task AcceptLoopAsync()
    {
        var next = _first;
        _first = null;
        var failures = 0;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                if (next is null)
                {
                    try
                    {
                        next = Create(first: false);
                        failures = 0;
                    }
                    catch (Exception ex) when (!_stop.IsCancellationRequested)
                    {
                        // Creation failed: back off a little and try again rather than ending the server.
                        System.Diagnostics.Debug.WriteLine("Portal.Tools: could not create a pipe instance: " + ex.Message);
                        failures++;
                        try { await Task.Delay(Math.Min(2000, 50 << Math.Min(failures, 6)), _stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
                        continue;
                    }
                }
                try
                {
                    await next.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Stopping, or a caller that connected and left at once: drop this instance and keep accepting.
                    await next.DisposeAsync().ConfigureAwait(false);
                    next = null;
                    if (_stop.IsCancellationRequested) return;
                    System.Diagnostics.Debug.WriteLine("Portal.Tools: a connection failed before it began: " + ex.Message);
                    continue;
                }
                var connected = next;
                next = null;
                try { next = Create(first: false); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Portal.Tools: could not create a pipe instance: " + ex.Message); }
                var serving = Task.Run(() => ServeAsync(connected));
                _serving[serving] = 0;
                _ = serving.ContinueWith(t => _serving.TryRemove(t, out _), TaskScheduler.Default);
            }
        }
        finally
        {
            if (next is not null) await next.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        var conn = new Connection();
        await using (pipe.ConfigureAwait(false))
        {
            try
            {
                conn.PeerPid = ProcessIdentityVerifier.Native.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var peer) ? (int)peer : -1;
                // Only callers in this Windows session are served, whatever the client policy says.
                if (!ProcessIdentityVerifier.Native.GetNamedPipeClientSessionId(pipe.SafePipeHandle, out var session)
                    || session != ProcessIdentityVerifier.CurrentSessionId)
                {
                    await RefuseAsync(pipe).ConfigureAwait(false);
                    return;
                }
                if (_clientPolicy is not null)
                {
                    if (!ProcessIdentityVerifier.Native.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid))
                        return;
                    try
                    {
                        ProcessIdentityVerifier.Verify((int)pid, _clientPolicy,
                            () => ProcessIdentityVerifier.Native.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var again) ? (int)again : null);
                    }
                    catch (PeerRejectedException)
                    {
                        await RefuseAsync(pipe).ConfigureAwait(false);
                        return;
                    }
                }
                while (!_stop.IsCancellationRequested)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    timeout.CancelAfter(ReadTimeout);
                    var request = await FrameCodec.ReadAsync(pipe, timeout.Token).ConfigureAwait(false);
                    if (request is null) return;
                    await HandleAsync(pipe, request.Value, conn).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // The client left, broke the protocol, or the identity check itself failed (fail closed): drop the
                // connection. Jobs keep running.
            }
            finally
            {
                // An import that never finished leaves nothing behind; exports are closed.
                await AbortUploadAsync(conn).ConfigureAwait(false);
                foreach (var e in conn.Exports.Values) await e.Source.DisposeAsync().ConfigureAwait(false);
                conn.Exports.Clear();
            }
        }
    }

    private static async Task RefuseAsync(NamedPipeServerStream pipe)
    {
        try
        {
            await SendAsync(pipe, Error(null, ToolErrorCodes.Forbidden, "This app may not use these tools.")).ConfigureAwait(false);
            // Let the caller read the refusal before the pipe closes; its request is never handled.
            using var linger = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await FrameCodec.ReadAsync(pipe, linger.Token, 4096).ConfigureAwait(false);
        }
        catch (Exception) { }
    }

    private async Task HandleAsync(Stream pipe, JsonElement request, Connection conn)
    {
        var id = Json.Str(request, "id");
        var op = Json.Str(request, "op");
        if (conn.Upload is { } pending && DateTime.UtcNow > pending.Deadline)
        {
            // Too slow (a trickle or a stall): the import is dropped with its partial file, whatever is asked next.
            await AbortUploadAsync(conn).ConfigureAwait(false);
            if (op is "import_chunk" or "import_end")
            {
                await SendAsync(pipe, Error(id, ToolErrorCodes.Failed, "The file came in too slowly, so it was dropped.")).ConfigureAwait(false);
                return;
            }
        }
        if (op is not null && op.StartsWith("import_", StringComparison.Ordinal) || op is not null && op.StartsWith("export_", StringComparison.Ordinal))
        {
            if (conn.Protocol < PortalTools.FilesProtocol)
            {
                await SendAsync(pipe, Error(id, ToolErrorCodes.UnsupportedProtocol, "Files need protocol 2.")).ConfigureAwait(false);
                return;
            }
            await SendAsync(pipe, await HandleFileOpAsync(id, op!, request, conn).ConfigureAwait(false)).ConfigureAwait(false);
            return;
        }
        switch (op)
        {
            case "hello":
                var shared = request.TryGetProperty("protocols", out var ps) && ps.ValueKind == JsonValueKind.Array
                    ? ps.EnumerateArray().Where(p => p.TryGetInt32(out var v) && v >= 1 && v <= MaxProtocol).Select(p => p.GetInt32()).DefaultIfEmpty(0).Max()
                    : 0;
                conn.Protocol = shared;
                if (shared == 0)
                {
                    await SendAsync(pipe, Error(id, ToolErrorCodes.UnsupportedProtocol, "No shared protocol version.")).ConfigureAwait(false);
                    return;
                }
                await SendAsync(pipe, new JsonObject
                {
                    ["id"] = id, ["type"] = "hello", ["server_app"] = _provider.Manifest.App,
                    ["server_version"] = _provider.Manifest.AppVersion, ["protocol"] = shared,
                }).ConfigureAwait(false);
                return;
            case "manifest":
                var m = ManifestParser.ToJson(_provider.Manifest);
                m["id"] = id;
                m["type"] = "manifest";
                await SendAsync(pipe, m).ConfigureAwait(false);
                return;
            case "invoke":
                await InvokeAsync(pipe, id, request).ConfigureAwait(false);
                return;
            case "status":
                if (Find(request) is not { } job) { await SendAsync(pipe, Error(id, ToolErrorCodes.NotFound, "No such job.")).ConfigureAwait(false); return; }
                await SendAsync(pipe, Snapshot(id, job.Current)).ConfigureAwait(false);
                return;
            case "cancel":
                if (Find(request) is not { } toCancel) { await SendAsync(pipe, Error(id, ToolErrorCodes.NotFound, "No such job.")).ConfigureAwait(false); return; }
                await toCancel.Cts.CancelAsync().ConfigureAwait(false);
                try { if (toCancel.Task is { } running) await running.ConfigureAwait(false); } catch (Exception) { /* its outcome is in the snapshot */ }
                await SendAsync(pipe, Snapshot(id, toCancel.Current)).ConfigureAwait(false);
                return;
            default:
                await SendAsync(pipe, Error(id, ToolErrorCodes.BadRequest, "Unknown operation.")).ConfigureAwait(false);
                return;
        }
    }

    private async Task<JsonObject> HandleFileOpAsync(string? id, string op, JsonElement request, Connection conn)
    {
        try
        {
            switch (op)
            {
                case "import_begin":
                {
                    if (_inbox is null) return Error(id, ToolErrorCodes.Unavailable, "This app does not take files.");
                    if (conn.Upload is not null) return Error(id, ToolErrorCodes.Busy, "Finish the current file first.");
                    var declared = request.TryGetProperty("bytes", out var b) && b.TryGetInt64(out var bv) ? bv : -1;
                    // Every import is for one tool: its cap applies and the file can only be that tool's argument.
                    var tool = Json.Str(request, "tool") is { } tn ? _provider.Manifest.Find(tn) : null;
                    if (tool is not { Available: true } || !FileArguments(tool).Any())
                        return Error(id, ToolErrorCodes.BadRequest, "Say which of this app's tools the file is for.");
                    var cap = tool?.MaxImportBytes ?? TransferLimits.DefaultMaxBytes;
                    if (declared < 0) return Error(id, ToolErrorCodes.BadRequest, "The size is missing.");
                    if (declared > cap) return Error(id, ToolErrorCodes.TooLarge, "That file is too large for this tool.");
                    if (TryClaimImport(conn.PeerPid, declared) is { } refusal)
                        return refusal.Busy
                            ? Error(id, ToolErrorCodes.Busy, refusal.Message, retryable: true)
                            : Error(id, ToolErrorCodes.TooLarge, refusal.Message);
                    InboxFile file;
                    string partial;
                    FileStream stream;
                    try
                    {
                        (file, partial, stream) = _inbox.Create(Json.Str(request, "name"), Json.Str(request, "media_type"), tool?.Name);
                    }
                    catch
                    {
                        ReleaseImport(conn.PeerPid, declared);
                        throw;
                    }
                    var seconds = ImportGrace.TotalSeconds + (declared / (double)Math.Max(1, MinImportBytesPerSecond));
                    conn.Upload = new Upload("up_" + Guid.NewGuid().ToString("N")[..16], file, partial, stream, declared)
                    {
                        Deadline = DateTime.UtcNow.AddSeconds(Math.Min(seconds, TimeSpan.FromDays(1).TotalSeconds)),
                    };
                    return new JsonObject
                    {
                        ["id"] = id, ["type"] = "import", ["upload"] = conn.Upload.Id,
                        ["chunk_bytes"] = TransferLimits.ChunkBytes, ["max_bytes"] = cap,
                    };
                }
                case "import_chunk":
                {
                    if (conn.Upload is not { } up || Json.Str(request, "upload") != up.Id) return Error(id, ToolErrorCodes.NotFound, "No such upload.");
                    var offset = request.TryGetProperty("offset", out var o) && o.TryGetInt64(out var ov) ? ov : -1;
                    var data = Json.Str(request, "data");
                    byte[] bytes;
                    try { bytes = data is null ? [] : Convert.FromBase64String(data); }
                    catch (FormatException) { await AbortUploadAsync(conn).ConfigureAwait(false); return Error(id, ToolErrorCodes.BadRequest, "Bad chunk."); }
                    if (offset != up.Received || bytes.Length == 0 || bytes.Length > TransferLimits.ChunkBytes || up.Received + bytes.Length > up.Declared)
                    {
                        await AbortUploadAsync(conn).ConfigureAwait(false);
                        return Error(id, bytes.Length > TransferLimits.ChunkBytes || up.Received + bytes.Length > up.Declared ? ToolErrorCodes.TooLarge : ToolErrorCodes.BadRequest,
                            "The file did not arrive as announced.");
                    }
                    await up.Stream.WriteAsync(bytes).ConfigureAwait(false);
                    up.Hash.AppendData(bytes);
                    up.Received += bytes.Length;
                    return new JsonObject { ["id"] = id, ["type"] = "ack", ["received"] = up.Received };
                }
                case "import_end":
                {
                    if (conn.Upload is not { } up || Json.Str(request, "upload") != up.Id) return Error(id, ToolErrorCodes.NotFound, "No such upload.");
                    var expected = Json.Str(request, "sha256")?.ToLowerInvariant();
                    var actual = Sha.Hex(up.Hash);
                    if (up.Received != up.Declared || expected is null || expected != actual)
                    {
                        await AbortUploadAsync(conn).ConfigureAwait(false);
                        return Error(id, ToolErrorCodes.BadRequest, "The file did not arrive whole.");
                    }
                    await up.Stream.DisposeAsync().ConfigureAwait(false);
                    var done = up.File with { Bytes = up.Received };
                    _inbox!.Complete(done, up.PartialPath);
                    conn.Upload = null;
                    ReleaseImport(conn.PeerPid, up.Declared);
                    var reference = new FileRef(_provider.Manifest.App, done.Id, done.Name, done.MediaType, done.Bytes);
                    return new JsonObject { ["id"] = id, ["type"] = "result", ["state"] = "succeeded", ["files"] = new JsonArray(reference.ToJson()) };
                }
                case "import_cancel":
                    await AbortUploadAsync(conn).ConfigureAwait(false);
                    return new JsonObject { ["id"] = id, ["type"] = "ack" };
                case "export_begin":
                {
                    if (_provider is not IToolFileExporter exporter) return Error(id, ToolErrorCodes.Unavailable, "This app does not hand out files.");
                    if (conn.Exports.Count >= 4) return Error(id, ToolErrorCodes.Busy, "Too many open files.");
                    var fileId = Json.Str(request, "file");
                    var source = string.IsNullOrEmpty(fileId) ? null : await exporter.OpenExportAsync(fileId, _stop.Token).ConfigureAwait(false);
                    if (source is null) return Error(id, ToolErrorCodes.NotFound, "No such file.");
                    var dl = new Download("dl_" + Guid.NewGuid().ToString("N")[..16], source);
                    conn.Exports[dl.Id] = dl;
                    return new JsonObject
                    {
                        ["id"] = id, ["type"] = "export", ["download"] = dl.Id, ["name"] = source.Name, ["media_type"] = source.MediaType,
                        ["bytes"] = source.Length, ["chunk_bytes"] = TransferLimits.ChunkBytes,
                    };
                }
                case "export_chunk":
                {
                    if (Json.Str(request, "download") is not { } dlId || !conn.Exports.TryGetValue(dlId, out var dl)) return Error(id, ToolErrorCodes.NotFound, "No such download.");
                    var buffer = new byte[TransferLimits.ChunkBytes];
                    var n = await dl.Source.Content.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, _stop.Token).ConfigureAwait(false);
                    dl.Hash.AppendData(buffer, 0, n);
                    dl.Sent += n;
                    var eof = n < buffer.Length;
                    var answer = new JsonObject { ["id"] = id, ["type"] = "chunk", ["data"] = Convert.ToBase64String(buffer, 0, n), ["eof"] = eof };
                    if (eof) answer["sha256"] = Sha.Hex(dl.Hash);
                    return answer;
                }
                case "export_end":
                {
                    if (Json.Str(request, "download") is { } dlId && conn.Exports.Remove(dlId, out var dl)) await dl.Source.DisposeAsync().ConfigureAwait(false);
                    return new JsonObject { ["id"] = id, ["type"] = "ack" };
                }
                default:
                    return Error(id, ToolErrorCodes.BadRequest, "Unknown operation.");
            }
        }
        catch (IOException)
        {
            await AbortUploadAsync(conn).ConfigureAwait(false);
            return Error(id, ToolErrorCodes.Failed, "The file could not be stored.");
        }
    }

    /// <summary>The names of a tool's "portal-file" arguments (single, or a list of files).</summary>
    internal static IEnumerable<string> FileArguments(ToolDescriptor tool)
    {
        if (!tool.Parameters.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object) yield break;
        foreach (var p in props.EnumerateObject())
        {
            if (Json.Str(p.Value, "format") == ArgumentValidator.FileFormat
                || (p.Value.TryGetProperty("items", out var items) && Json.Str(items, "format") == ArgumentValidator.FileFormat))
                yield return p.Name;
        }
    }

    private static IEnumerable<string> FileValues(ToolDescriptor tool, JsonElement args)
    {
        foreach (var name in FileArguments(tool))
        {
            if (!args.TryGetProperty(name, out var v)) continue;
            if (v.ValueKind == JsonValueKind.String) yield return v.GetString()!;
            else if (v.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in v.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String) yield return item.GetString()!;
                }
            }
        }
    }

    /// <summary>
    /// Claims an import slot and reserves its announced size, all under one lock, so imports running in parallel can't
    /// each pass the free-space and quota checks and together fill the drive. Null when claimed.
    /// </summary>
    private (bool Busy, string Message)? TryClaimImport(int peer, long declared)
    {
        lock (_importsByPeer)
        {
            var mine = _importsByPeer.GetValueOrDefault(peer);
            if (mine >= MaxImportsPerPeer || _imports >= MaxImports) return (true, "Too many files are coming in at once. Try again in a moment.");
            if (_inbox!.CheckRoom(declared, _reservedBytes) is { } noRoom) return (false, noRoom);
            _importsByPeer[peer] = mine + 1;
            _imports++;
            _reservedBytes += declared;
            return null;
        }
    }

    /// <summary>Gives back a slot and its reservation, once the import finished or was dropped.</summary>
    private void ReleaseImport(int peer, long declared)
    {
        lock (_importsByPeer)
        {
            var mine = _importsByPeer.GetValueOrDefault(peer);
            if (mine <= 1) _importsByPeer.Remove(peer);
            else _importsByPeer[peer] = mine - 1;
            _imports = Math.Max(0, _imports - 1);
            _reservedBytes = Math.Max(0, _reservedBytes - declared);
        }
    }

    private async Task AbortUploadAsync(Connection conn)
    {
        if (conn.Upload is not { } up) return;
        conn.Upload = null;
        ReleaseImport(conn.PeerPid, up.Declared);
        await up.Stream.DisposeAsync().ConfigureAwait(false);
        _inbox?.RemovePartial(up.PartialPath);
    }

    private sealed class Connection
    {
        public int Protocol { get; set; }

        public int PeerPid { get; set; } = -1;

        public Upload? Upload { get; set; }

        public Dictionary<string, Download> Exports { get; } = [];
    }

    private sealed class Upload(string id, InboxFile file, string partialPath, FileStream stream, long declared)
    {
        public string Id { get; } = id;

        public InboxFile File { get; } = file;

        public string PartialPath { get; } = partialPath;

        public DateTime Deadline { get; init; }

        public FileStream Stream { get; } = stream;

        public long Declared { get; } = declared;

        public long Received { get; set; }

        public System.Security.Cryptography.IncrementalHash Hash { get; } = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
    }

    private sealed class Download(string id, ExportSource source)
    {
        public string Id { get; } = id;

        public ExportSource Source { get; } = source;

        public long Sent { get; set; }

        public System.Security.Cryptography.IncrementalHash Hash { get; } = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
    }

    private Job? Find(JsonElement request) => Json.Str(request, "job") is { } j && _jobs.TryGetValue(j, out var job) ? job : null;

    private async Task InvokeAsync(Stream pipe, string? id, JsonElement request)
    {
        var name = Json.Str(request, "tool");
        var tool = name is null ? null : _provider.Manifest.Find(name);
        if (tool is null || !tool.Available)
        {
            await SendAsync(pipe, Error(id, ToolErrorCodes.UnknownTool, "That tool is not offered.")).ConfigureAwait(false);
            return;
        }
        var args = request.TryGetProperty("args", out var a) ? a.Clone() : JsonDocument.Parse("{}").RootElement.Clone();
        if (ArgumentValidator.Validate(tool.Parameters, args) is { } why)
        {
            await SendAsync(pipe, Error(id, ToolErrorCodes.InvalidArgs, why)).ConfigureAwait(false);
            return;
        }
        if (_inbox is not null && FileValues(tool, args).Any(h => _inbox.IsInboxHandle(h) && _inbox.Resolve(h, tool.Name) is null))
        {
            await SendAsync(pipe, Error(id, ToolErrorCodes.InvalidArgs, "That file was sent for another tool. Send it again for this one.")).ConfigureAwait(false);
            return;
        }

        var rawKey = Json.Str(request, "idempotency_key");
        // The same key with different arguments (or another tool) is a different request.
        var key = rawKey is null ? null : tool.Name + "\0" + rawKey + "\0" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(args.GetRawText())));
        Job job;
        lock (_jobs)
        {
            PruneJobs();
            if (key is not null && _byKey.TryGetValue(key, out var existingId) && _jobs.TryGetValue(existingId, out var existing))
            {
                job = existing;
            }
            else
            {
                job = new Job("j_" + Guid.NewGuid().ToString("N")[..16]) { Key = key };
                _jobs[job.Id] = job;
                if (key is not null) _byKey[key] = job.Id;
                job.Task = Task.Run(() => RunAsync(job, tool.Name, args));
            }
        }

        // Stream progress to this caller until the job ends or the caller leaves; the job does not depend on the caller.
        var lastSent = -1;
        while (true)
        {
            var snapshot = job.Current;
            if (snapshot.IsEnded)
            {
                await SendAsync(pipe, Snapshot(id, snapshot)).ConfigureAwait(false);
                // Delivered: a result nobody can ask for again by key needn't keep its output in memory.
                if (job.Key is null) job.FreeOutput();
                return;
            }
            if (job.Version != lastSent)
            {
                lastSent = job.Version;
                await SendAsync(pipe, Snapshot(id, snapshot)).ConfigureAwait(false);
            }
            await Task.WhenAny(job.Task!, job.Changed.Task, Task.Delay(1000, _stop.Token)).ConfigureAwait(false);
            if (_stop.IsCancellationRequested) return;
        }
    }

    /// <summary>Drops ended jobs older than the TTL, then the oldest ended ones beyond the cap. Call under the jobs lock.</summary>
    private void PruneJobs()
    {
        var now = DateTime.UtcNow;
        var ended = _jobs.Values.Where(j => j.EndedAt is not null).OrderBy(j => j.EndedAt).ToList();
        var excess = ended.Count - MaxEndedJobs;
        for (var i = 0; i < ended.Count; i++)
        {
            var j = ended[i];
            if (i < excess || now - j.EndedAt!.Value > JobTtl)
            {
                _jobs.TryRemove(j.Id, out _);
                if (j.Key is not null) _byKey.TryRemove(new KeyValuePair<string, string>(j.Key, j.Id));
                j.Cts.Dispose();
            }
        }
    }

    private async Task RunAsync(Job job, string tool, JsonElement args)
    {
        try
        {
            var outcome = await _provider.InvokeAsync(tool, args, new SyncProgress(job), job.Id, job.Cts.Token).ConfigureAwait(false);
            job.Set(new JobSnapshot(job.Id, JobState.Succeeded, Output: outcome.Output, Files: outcome.Files));
        }
        catch (OperationCanceledException) when (job.Cts.IsCancellationRequested)
        {
            job.Set(new JobSnapshot(job.Id, JobState.Cancelled, Error: new ToolError(ToolErrorCodes.Cancelled, "Stopped.")));
        }
        catch (ToolCallException ex)
        {
            job.Set(new JobSnapshot(job.Id, JobState.Failed, Error: ex.Error));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            job.Set(new JobSnapshot(job.Id, JobState.Failed, Error: new ToolError(ToolErrorCodes.Failed, "The tool stopped with an error.")));
        }
    }

    private static JsonObject Snapshot(string? id, JobSnapshot s)
    {
        if (s.State == JobState.Running)
        {
            return new JsonObject
            {
                ["id"] = id, ["type"] = "progress", ["job"] = s.Job,
                ["fraction"] = s.Progress?.Fraction, ["stage"] = s.Progress?.Stage,
            };
        }
        if (s.State == JobState.Succeeded)
        {
            return new JsonObject
            {
                ["id"] = id, ["type"] = "result", ["job"] = s.Job, ["state"] = "succeeded",
                ["output"] = s.Output is { } o ? JsonNode.Parse(o.GetRawText()) : null,
                ["files"] = new JsonArray([.. (s.Files ?? []).Select(f => (JsonNode)f.ToJson())]),
            };
        }
        var e = s.Error ?? new ToolError(ToolErrorCodes.Failed, "Failed.");
        var err = Error(id, e.Code, e.Message, e.Retryable);
        err["job"] = s.Job;
        err["state"] = s.State == JobState.Cancelled ? "cancelled" : "failed";
        return err;
    }

    private static JsonObject Error(string? id, string code, string message, bool retryable = false)
        => new() { ["id"] = id, ["type"] = "error", ["code"] = code, ["message"] = message, ["retryable"] = retryable };

    private static Task SendAsync(Stream pipe, JsonObject message)
    {
        return SendCoreAsync(pipe, message);
    }

    private static async Task SendCoreAsync(Stream pipe, JsonObject message)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await FrameCodec.WriteAsync(pipe, message, cts.Token).ConfigureAwait(false);
        }
        catch (ToolProtocolException ex) when (ex.Code == ToolErrorCodes.TooLarge)
        {
            // Nothing was written yet: answer with a proper error instead of dropping the connection.
            var reply = Error(message["id"]?.GetValue<string>(), ToolErrorCodes.TooLarge, "The result is too large to send.");
            if (message["job"] is { } j) reply["job"] = j.GetValue<string>();
            await FrameCodec.WriteAsync(pipe, reply, cts.Token).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        foreach (var job in _jobs.Values) await job.Cts.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Portal.Tools: the accept loop ended with an error: " + ex.Message); }
        }
        if (_first is not null) await _first.DisposeAsync().ConfigureAwait(false);
        // Let open connections finish their cleanup (partial files, exports) before the owner removes anything.
        try { await Task.WhenAll(_serving.Keys).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false); } catch (Exception) { }
        _stop.Dispose();
    }

    private sealed class SyncProgress(Job job) : IProgress<ToolProgress>
    {
        public void Report(ToolProgress value) => job.Set(new JobSnapshot(job.Id, JobState.Running, value with { Job = job.Id }));
    }

    private sealed class Job(string id)
    {
        private JobSnapshot _current = new(id, JobState.Running);

        public string Id { get; } = id;

        public CancellationTokenSource Cts { get; } = new();

        public Task? Task { get; set; }

        public string? Key { get; init; }

        public DateTime? EndedAt { get; private set; }

        public void FreeOutput()
        {
            lock (this)
            {
                if (_current.State == JobState.Succeeded && _current.Output is not null) _current = _current with { Output = null };
            }
        }

        public int Version { get; private set; }

        public TaskCompletionSource Changed { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public JobSnapshot Current { get { lock (this) return _current; } }

        public void Set(JobSnapshot s)
        {
            TaskCompletionSource old;
            lock (this)
            {
                if (_current.IsEnded) return;
                _current = s;
                if (s.IsEnded) EndedAt = DateTime.UtcNow;
                Version++;
                old = Changed;
                Changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            old.TrySetResult();
        }
    }
}
