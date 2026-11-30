using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Portal.Tools;

/// <summary>
/// One verified connection to an app's tool pipe. <see cref="ConnectAsync"/> checks the server's process identity
/// before a single byte is sent, so a squatter on the name learns nothing.
/// </summary>
public sealed class PipeToolClient : IAsyncDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private int _next;

    private PipeToolClient(NamedPipeClientStream pipe, PeerIdentity server, int protocol, string serverApp)
    {
        _pipe = pipe;
        Server = server;
        Protocol = protocol;
        ServerApp = serverApp;
    }

    public PeerIdentity Server { get; }

    public int Protocol { get; }

    public string ServerApp { get; }

    public static TimeSpan ReadTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Connects, verifies and says hello. Throws <see cref="TimeoutException"/> when nothing listens,
    /// <see cref="PeerRejectedException"/> for an impostor, <see cref="ToolProtocolException"/> for a protocol mismatch.</summary>
    public static async Task<PipeToolClient> ConnectAsync(string pipeName, IdentityPolicy serverPolicy, string clientApp, string clientVersion,
        TimeSpan connectTimeout, CancellationToken ct)
    {
        // CurrentUserOnly also makes the OS refuse a server whose pipe is owned by another user.
        // Identification only: the server may learn who is calling but can never act as the caller.
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
            System.Security.Principal.TokenImpersonationLevel.Identification);
        try
        {
            await pipe.ConnectAsync(connectTimeout, ct).ConfigureAwait(false);
            if (!ProcessIdentityVerifier.Native.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid))
                throw new PeerRejectedException(PeerRejection.Gone, serverPolicy.DisplayName);
            var identity = ProcessIdentityVerifier.Verify((int)pid, serverPolicy,
                () => ProcessIdentityVerifier.Native.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var again) ? (int)again : null);

            var client = new PipeToolClient(pipe, identity, 0, "");
            var hello = await client.RequestAsync(new JsonObject
            {
                ["op"] = "hello", ["client_app"] = clientApp, ["client_version"] = clientVersion,
                ["protocols"] = new JsonArray([.. Enumerable.Range(1, PortalTools.ProtocolVersion).Select(v => (JsonNode)v)]),
            }, ct).ConfigureAwait(false);
            if (Json.Str(hello, "type") == "error") throw new ToolProtocolException(Json.Str(hello, "code") ?? ToolErrorCodes.UnsupportedProtocol, Json.Str(hello, "message") ?? "");
            var protocol = hello.TryGetProperty("protocol", out var p) && p.TryGetInt32(out var pv) ? pv : 0;
            if (protocol is < 1 or > PortalTools.ProtocolVersion) throw new ToolProtocolException(ToolErrorCodes.UnsupportedProtocol, "No shared protocol version.");
            return new PipeToolClient(pipe, identity, protocol, Json.Str(hello, "server_app") ?? "") { _next = client._next };
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<ToolManifest> GetManifestAsync(CancellationToken ct)
    {
        var answer = await RequestAsync(new JsonObject { ["op"] = "manifest" }, ct, PortalTools.MaxManifestBytes).ConfigureAwait(false);
        ThrowIfError(answer);
        var manifest = ManifestParser.Parse(answer);
        if (manifest.App != ServerApp) throw new ToolProtocolException(ToolErrorCodes.BadRequest, "The tool list names a different app.");
        return manifest;
    }

    /// <summary>Runs a tool and waits for it, reporting progress. Cancelling <paramref name="ct"/> stops waiting only;
    /// use <see cref="CancelAsync"/> to stop the job itself.</summary>
    public async Task<JobSnapshot> InvokeAsync(string tool, JsonElement args, string? idempotencyKey, IProgress<ToolProgress>? progress,
        Action<string>? jobStarted, CancellationToken ct)
    {
        var id = "r" + Interlocked.Increment(ref _next);
        await FrameCodec.WriteAsync(_pipe, new JsonObject
        {
            ["v"] = PortalTools.ProtocolVersion, ["id"] = id, ["op"] = "invoke", ["tool"] = tool,
            ["args"] = JsonNode.Parse(args.GetRawText()), ["idempotency_key"] = idempotencyKey,
        }, ct).ConfigureAwait(false);
        string? announced = null;
        while (true)
        {
            // Long jobs send progress at least every second; a silent pipe for the read timeout is a dead server.
            var frame = await ReadAsync(ct, PortalTools.MaxFrameBytes).ConfigureAwait(false);
            var snapshot = ToSnapshot(frame);
            if (snapshot.Job.Length > 0 && announced is null)
            {
                announced = snapshot.Job;
                jobStarted?.Invoke(announced);
            }
            if (snapshot.State == JobState.Running)
            {
                if (snapshot.Progress is { } p) progress?.Report(p);
                continue;
            }
            return snapshot;
        }
    }

    public async Task<JobSnapshot> StatusAsync(string job, CancellationToken ct)
        => ToSnapshot(await RequestAsync(new JsonObject { ["op"] = "status", ["job"] = job }, ct).ConfigureAwait(false));

    public async Task<JobSnapshot> CancelAsync(string job, CancellationToken ct)
        => ToSnapshot(await RequestAsync(new JsonObject { ["op"] = "cancel", ["job"] = job }, ct).ConfigureAwait(false));

    public bool SupportsFiles => Protocol >= PortalTools.FilesProtocol;

    /// <summary>
    /// Sends a file to this app's inbox in chunks and returns its new handle. Only a display name travels, never a path.
    /// The app checks the SHA-256 at the end; on any failure or cancel it removes the partial file.
    /// </summary>
    /// <param name="tool">The tool the file is for. The app applies that tool's size cap and lets only that tool use it.</param>
    public async Task<FileRef> ImportAsync(Stream content, long length, string displayName, string mediaType, string tool,
        IProgress<long>? progress, CancellationToken ct)
    {
        if (!SupportsFiles) throw new ToolCallException(ToolErrorCodes.UnsupportedProtocol, "This app needs an update before it can take files.");
        if (string.IsNullOrEmpty(tool)) throw new ToolCallException(ToolErrorCodes.BadRequest, "Say which tool the file is for.");
        var begin = await RequestAsync(new JsonObject
        {
            ["op"] = "import_begin", ["name"] = ToolInbox.SafeDisplayName(displayName), ["media_type"] = mediaType, ["bytes"] = length, ["tool"] = tool,
        }, ct).ConfigureAwait(false);
        ThrowIfError(begin);
        var upload = Json.Str(begin, "upload") ?? throw new ToolProtocolException(ToolErrorCodes.BadRequest, "No upload id.");
        var chunk = begin.TryGetProperty("chunk_bytes", out var cb) && cb.TryGetInt32(out var cbv) ? Math.Clamp(cbv, 1024, TransferLimits.ChunkBytes) : TransferLimits.ChunkBytes;
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        var buffer = new byte[chunk];
        long sent = 0;
        try
        {
            while (sent < length)
            {
                var n = await content.ReadAtLeastAsync(buffer.AsMemory(0, (int)Math.Min(chunk, length - sent)), 1, throwOnEndOfStream: false, ct).ConfigureAwait(false);
                if (n == 0) throw new ToolCallException(ToolErrorCodes.BadRequest, "The file got shorter while it was being sent.");
                hash.AppendData(buffer, 0, n);
                var ack = await RequestAsync(new JsonObject
                {
                    ["op"] = "import_chunk", ["upload"] = upload, ["offset"] = sent, ["data"] = Convert.ToBase64String(buffer, 0, n),
                }, ct).ConfigureAwait(false);
                ThrowIfError(ack);
                sent += n;
                progress?.Report(sent);
            }
            var end = await RequestAsync(new JsonObject { ["op"] = "import_end", ["upload"] = upload, ["sha256"] = Sha.Hex(hash) }, ct).ConfigureAwait(false);
            var snapshot = ToSnapshot(end);
            if (snapshot.State != JobState.Succeeded || snapshot.Files is not [var file]) throw new ToolCallException(snapshot.Error ?? new ToolError(ToolErrorCodes.Failed, "The app did not keep the file."));
            if (file.App != ServerApp) throw new ToolProtocolException(ToolErrorCodes.BadRequest, "The app answered for another app.");
            return file;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // Best effort: the app also removes the partial file when the connection closes.
            using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await RequestAsync(new JsonObject { ["op"] = "import_cancel", ["upload"] = upload }, quick.Token).ConfigureAwait(false); }
            catch (Exception) { }
            throw;
        }
    }

    /// <summary>
    /// Copies one of this app's files into <paramref name="destination"/>, refusing more than <paramref name="maxBytes"/>,
    /// and checks the SHA-256 the app sends at the end.
    /// </summary>
    public async Task<ExportedFile> ExportAsync(string fileId, Stream destination, long maxBytes, IProgress<long>? progress, CancellationToken ct)
    {
        if (!SupportsFiles) throw new ToolCallException(ToolErrorCodes.UnsupportedProtocol, "This app needs an update before it can hand out files.");
        var begin = await RequestAsync(new JsonObject { ["op"] = "export_begin", ["file"] = fileId }, ct).ConfigureAwait(false);
        ThrowIfError(begin);
        var download = Json.Str(begin, "download") ?? throw new ToolProtocolException(ToolErrorCodes.BadRequest, "No download id.");
        var declared = begin.TryGetProperty("bytes", out var b) && b.TryGetInt64(out var bv) ? bv : -1;
        try
        {
            if (declared < 0 || declared > maxBytes) throw new ToolCallException(ToolErrorCodes.TooLarge, "That file is too large to pass on.");
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            long received = 0;
            while (true)
            {
                var chunk = await RequestAsync(new JsonObject { ["op"] = "export_chunk", ["download"] = download, ["offset"] = received }, ct).ConfigureAwait(false);
                ThrowIfError(chunk);
                byte[] data;
                try { data = Convert.FromBase64String(Json.Str(chunk, "data") ?? ""); }
                catch (FormatException) { throw new ToolProtocolException(ToolErrorCodes.BadRequest, "Bad chunk."); }
                if (data.Length == 0 && !Json.Bool(chunk, "eof"))
                    throw new ToolProtocolException(ToolErrorCodes.BadRequest, "The app sent an empty part.");
                if (data.Length > TransferLimits.ChunkBytes || received + data.Length > Math.Min(declared, maxBytes))
                    throw new ToolProtocolException(ToolErrorCodes.TooLarge, "The file is larger than announced.");
                hash.AppendData(data);
                await destination.WriteAsync(data, ct).ConfigureAwait(false);
                received += data.Length;
                progress?.Report(received);
                if (!Json.Bool(chunk, "eof")) continue;
                if (received != declared || Json.Str(chunk, "sha256")?.ToLowerInvariant() != Sha.Hex(hash))
                    throw new ToolProtocolException(ToolErrorCodes.BadRequest, "The file did not arrive whole.");
                return new ExportedFile(ToolInbox.SafeDisplayName(Json.Str(begin, "name")), Json.Str(begin, "media_type") ?? "application/octet-stream", received);
            }
        }
        finally
        {
            using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await RequestAsync(new JsonObject { ["op"] = "export_end", ["download"] = download }, quick.Token).ConfigureAwait(false); }
            catch (Exception) { }
        }
    }

    internal static JobSnapshot ToSnapshot(JsonElement frame)
    {
        var job = Json.Str(frame, "job") ?? "";
        switch (Json.Str(frame, "type"))
        {
            case "progress":
                double? fraction = frame.TryGetProperty("fraction", out var f) && f.ValueKind == JsonValueKind.Number && f.TryGetDouble(out var fv) ? Math.Clamp(fv, 0, 1) : null;
                return new JobSnapshot(job, JobState.Running, new ToolProgress(job, fraction, Json.Str(frame, "stage")));
            case "result":
                var files = new List<FileRef>();
                if (frame.TryGetProperty("files", out var fs) && fs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in fs.EnumerateArray())
                    {
                        if (FileRef.FromJson(item) is { } r) files.Add(r);
                    }
                }
                JsonElement? output = frame.TryGetProperty("output", out var o) ? o.Clone() : null;
                return new JobSnapshot(job, JobState.Succeeded, Output: output, Files: files);
            case "error":
                var code = Json.Str(frame, "code") ?? ToolErrorCodes.Failed;
                var error = new ToolError(code, Json.Str(frame, "message") ?? "", Json.Bool(frame, "retryable"));
                return new JobSnapshot(job, Json.Str(frame, "state") == "cancelled" || code == ToolErrorCodes.Cancelled ? JobState.Cancelled : JobState.Failed, Error: error);
            default:
                throw new ToolProtocolException(ToolErrorCodes.BadRequest, "Unexpected answer.");
        }
    }

    private async Task<JsonElement> RequestAsync(JsonObject request, CancellationToken ct, int maxBytes = PortalTools.MaxFrameBytes)
    {
        var id = "r" + Interlocked.Increment(ref _next);
        request["v"] = PortalTools.ProtocolVersion;
        request["id"] = id;
        await FrameCodec.WriteAsync(_pipe, request, ct).ConfigureAwait(false);
        var answer = await ReadAsync(ct, maxBytes).ConfigureAwait(false);
        // A refusal before any request was read (the caller is not allowed) carries no id.
        if (Json.Str(answer, "type") == "error" && Json.Str(answer, "id") is null) ThrowIfError(answer);
        if (Json.Str(answer, "id") != id) throw new ToolProtocolException(ToolErrorCodes.BadRequest, "The answer does not match the request.");
        return answer;
    }

    private async Task<JsonElement> ReadAsync(CancellationToken ct, int maxBytes)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ReadTimeout);
        try
        {
            return await FrameCodec.ReadAsync(_pipe, timeout.Token, maxBytes).ConfigureAwait(false)
                ?? throw new IOException("The app closed the connection.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The app stopped answering.");
        }
    }

    private static void ThrowIfError(JsonElement answer)
    {
        if (Json.Str(answer, "type") == "error")
            throw new ToolCallException(Json.Str(answer, "code") ?? ToolErrorCodes.Failed, Json.Str(answer, "message") ?? "", Json.Bool(answer, "retryable"));
    }

    public ValueTask DisposeAsync() => _pipe.DisposeAsync();
}
