using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace AutomationPortal.Core;

/// <summary>Process exit codes of <c>ap</c> (see docs/CLI.md).</summary>
public static class CliExit
{
    public const int Ok = 0;
    /// <summary>The shortcut ran but a step failed.</summary>
    public const int Failed = 1;
    /// <summary>Wrong or missing arguments.</summary>
    public const int Usage = 2;
    public const int NotFound = 3;
    /// <summary>The shortcut was cancelled or stopped before finishing.</summary>
    public const int Cancelled = 4;
    /// <summary>A file, import or export problem, or the app couldn't do it here.</summary>
    public const int Problem = 5;
    /// <summary>Another app asked to run a shortcut and the user said no, nobody answered in time, or that app already had a request waiting.</summary>
    public const int Declined = 6;
}

/// <summary>One request on the Automation Portal pipe. Kind: ping, capabilities, list, run, import, event (contract v1, see docs/CLI.md), and the internal launch and export.</summary>
public sealed class PipeRequest
{
    public string Kind { get; set; } = "";
    /// <summary>launch: the command line of the second AutomationPortal.exe.</summary>
    public string[] Args { get; set; } = Array.Empty<string>();
    public string? Name { get; set; }
    /// <summary>run: input text. import: the .autoportal file text. event: the details, a JSON object as text.</summary>
    public string? Input { get; set; }
    public string[] Files { get; set; } = Array.Empty<string>();
    public bool Wait { get; set; }
    public bool Json { get; set; }
    /// <summary>Who says they sent it ("cli" from ap.exe). Advisory only: any program running as the same user can set it.</summary>
    public string? Source { get; set; }
    /// <summary>run: ask the user first, naming <see cref="Source"/> (a caller id, see <see cref="Callers"/>) as the app that wants to run it.</summary>
    public bool Ask { get; set; }
    /// <summary>run, preview (contract 1.1): who says they are asking, shown on the request sheet. Kind "ai" is always asked.</summary>
    public CallerInfo? Caller { get; set; }
    /// <summary>
    /// launch: the program that started the ap.exe or AutomationPortal.exe sending it, as that process found it. Only used for
    /// "launch" requests, which are accepted only from those two programs in the app's own folder.
    /// </summary>
    public string? ParentImage { get; set; }
    /// <summary>Set by the pipe server from the connection itself (never from the request): the client's process id, or 0.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int ClientProcessId { get; set; }
    /// <summary>Set by the pipe server from the connection itself (never from the request): true when the client is in the same Windows session.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsSameSession { get; set; } = true;
}

/// <summary>Who is at the other end of a pipe connection, as Windows reports it.</summary>
public static class PipeClients
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientSessionId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint sessionId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerSessionId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint sessionId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool GetNamedPipeClientComputerName(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, StringBuilder clientComputerName, uint clientComputerNameLength);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    private const int ErrorPipeLocal = 229;

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private const uint QueryLimitedInformation = 0x1000;

    /// <summary>The client process id of a connected server pipe, or 0.</summary>
    public static int ProcessIdOf(NamedPipeServerStream pipe)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        try { return GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid) ? (int)pid : 0; }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { return 0; }
    }

    /// <summary>True when the connected pipe client runs in the same Windows session as this process (fails closed on Windows).</summary>
    public static bool IsSameSession(NamedPipeServerStream pipe)
    {
        if (!OperatingSystem.IsWindows()) return true;
        try
        {
            return GetNamedPipeClientSessionId(pipe.SafePipeHandle, out var clientSession)
                && ProcessIdToSessionId((uint)Environment.ProcessId, out var currentSession)
                && clientSession == currentSession;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { return false; }
    }

    /// <summary>True when the connected pipe client is on this PC rather than over the network (fails closed on Windows).</summary>
    public static bool IsLocalClient(NamedPipeServerStream pipe)
    {
        if (!OperatingSystem.IsWindows()) return true;
        try
        {
            var name = new StringBuilder(260);
            if (GetNamedPipeClientComputerName(pipe.SafePipeHandle, name, (uint)(name.Capacity * sizeof(char))))
                return false;
            return System.Runtime.InteropServices.Marshal.GetLastWin32Error() == ErrorPipeLocal;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { return false; }
    }

    /// <summary>True when the connected pipe server runs in the same Windows session as this process (fails closed on Windows).</summary>
    public static bool IsServerSameSession(NamedPipeClientStream pipe)
    {
        if (!OperatingSystem.IsWindows()) return true;
        try
        {
            return GetNamedPipeServerSessionId(pipe.SafePipeHandle, out var serverSession)
                && ProcessIdToSessionId((uint)Environment.ProcessId, out var currentSession)
                && serverSession == currentSession;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { return false; }
    }

    /// <summary>The full path of the process's program file, or null when it can't be read.</summary>
    public static string? ImagePathOf(int processId)
    {
        if (processId <= 0 || !OperatingSystem.IsWindows()) return null;
        var handle = OpenProcess(QueryLimitedInformation, false, (uint)processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = (uint)sb.Capacity;
            return QueryFullProcessImageName(handle, 0, sb, ref size) ? sb.ToString(0, (int)size) : null;
        }
        finally { CloseHandle(handle); }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetPackageFamilyName(IntPtr process, ref uint length, StringBuilder? name);

    /// <summary>
    /// What the process is: "package:" and the family name of a Store app (the same after an update), else the full path of its
    /// program file; null when neither can be read.
    /// </summary>
    public static string? ProgramOf(int processId)
    {
        if (processId <= 0 || !OperatingSystem.IsWindows()) return null;
        const int noPackage = 15700, tooSmall = 122;
        var handle = OpenProcess(QueryLimitedInformation, false, (uint)processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            uint length = 0;
            var rc = GetPackageFamilyName(handle, ref length, null);
            if (rc == noPackage) return ImagePathOf(processId);
            if (rc != tooSmall || length is 0 or > 1024) return null;
            var name = new StringBuilder((int)length);
            return GetPackageFamilyName(handle, ref length, name) == 0 && name.Length > 0 ? "package:" + name : null;
        }
        finally { CloseHandle(handle); }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    /// <summary>The id of the process that started <paramref name="processId"/>, or 0.</summary>
    public static int ParentProcessIdOf(int processId)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        var snapshot = CreateToolhelp32Snapshot(0x2, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) return 0;
        try
        {
            var entry = new ProcessEntry { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<ProcessEntry>() };
            for (var ok = Process32FirstW(snapshot, ref entry); ok; ok = Process32NextW(snapshot, ref entry))
                if (entry.ProcessId == (uint)processId) return (int)entry.ParentProcessId;
            return 0;
        }
        finally { CloseHandle(snapshot); }
    }

    /// <summary>
    /// The program file of the process that started <paramref name="processId"/>, or null when it can't be found. A parent that
    /// started after the child (its id was reused after the real parent exited) counts as not found.
    /// </summary>
    public static string? ParentImageOf(int processId)
    {
        try
        {
            var parent = ParentProcessIdOf(processId);
            if (parent <= 0) return null;
            using var child = System.Diagnostics.Process.GetProcessById(processId);
            using var p = System.Diagnostics.Process.GetProcessById(parent);
            if (p.StartTime > child.StartTime) return null;
            return ImagePathOf(parent);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }

    /// <summary>True when <paramref name="imagePath"/> is AutomationPortal.exe or ap.exe in <paramref name="appFolder"/>.</summary>
    public static bool IsOwnLauncher(string? imagePath, string appFolder)
    {
        if (string.IsNullOrEmpty(imagePath)) return false;
        string full, folder;
        try { full = Path.GetFullPath(imagePath); folder = Path.GetFullPath(appFolder).TrimEnd('\\', '/'); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        var name = Path.GetFileName(full);
        return (name.Equals("AutomationPortal.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("ap.exe", StringComparison.OrdinalIgnoreCase))
               && string.Equals(Path.GetDirectoryName(full)?.TrimEnd('\\', '/'), folder, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// The app that says it is asking (<c>{"app":"AI Portal","kind":"ai"}</c>). Advisory, like <see cref="PipeRequest.Source"/>: it is
/// shown to the user and only ever makes Automation Portal ask more, never less.
/// </summary>
public sealed class CallerInfo
{
    public const int MaxAppLength = 48;

    public string? App { get; set; }
    /// <summary>"app" (the default) or "ai" for an assistant acting for the user.</summary>
    public string? Kind { get; set; }

    public bool IsAi => string.Equals(Kind?.Trim(), "ai", StringComparison.OrdinalIgnoreCase);

    /// <summary>The app's name as it may be shown: control characters dropped, spaces collapsed, at most 48 characters; null when empty.</summary>
    public string? SafeAppName => Sanitize(App, MaxAppLength);

    /// <summary>Text from another program made safe to show or log: control and format characters dropped, spaces collapsed, at most <paramref name="max"/> characters; null when empty.</summary>
    public static string? Sanitize(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var sb = new StringBuilder();
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c)) { if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' '); }
            else if (!char.IsControl(c) && char.GetUnicodeCategory(c) is not System.Globalization.UnicodeCategory.Format) sb.Append(c);
        }
        var result = sb.ToString().Trim();
        if (result.Length > max) result = result[..max].TrimEnd() + "…";
        return result.Length == 0 ? null : result;
    }
}

public sealed class PipeResponse
{
    public int ExitCode { get; set; }
    /// <summary>What the command prints to standard output.</summary>
    public string? Output { get; set; }
    /// <summary>What the command prints to standard error (a plain-English problem).</summary>
    public string? Message { get; set; }

    public static PipeResponse Done(string? output = null, string? message = null) => new() { ExitCode = CliExit.Ok, Output = output, Message = message };
    public static PipeResponse Error(int code, string message) => new() { ExitCode = code, Message = message };
}

internal static class PipeJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public static readonly UTF8Encoding Utf8 = new(false);
}

/// <summary>
/// Listens on the per-user Automation Portal pipe. One request line in, one response line out. Closing the pipe early cancels the request.
/// A request line longer than <see cref="MaxRequestBytes"/>, or one that doesn't arrive within <see cref="ReadTimeout"/>, gets an error reply and the pipe is closed.
/// </summary>
public sealed class PipeServer : IDisposable
{
    public const int DefaultMaxRequestBytes = 4 * 1024 * 1024;
    public static readonly TimeSpan DefaultReadTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The longest request line accepted, in UTF-8 bytes, without the line break.</summary>
    public int MaxRequestBytes { get; init; } = DefaultMaxRequestBytes;
    /// <summary>How long a client has to send its whole request line after connecting. Also bounds sending an error reply.</summary>
    public TimeSpan ReadTimeout { get; init; } = DefaultReadTimeout;

    internal Func<NamedPipeServerStream, bool> IsLocalClientCheck { get; init; } = PipeClients.IsLocalClient;
    internal Func<NamedPipeServerStream, bool> IsSameSessionCheck { get; init; } = PipeClients.IsSameSession;

    private readonly string _name;
    private readonly Func<PipeRequest, CancellationToken, Task<PipeResponse>> _handler;
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;

    public PipeServer(string name, Func<PipeRequest, CancellationToken, Task<PipeResponse>> handler)
    {
        _name = name;
        _handler = handler;
    }

    /// <summary>Creates the pipe right away with FirstPipeInstance (so a squatter fails Start instead of sharing the name) and starts accepting.</summary>
    public void Start()
    {
        var first = Create(first: true);
        _loop = Task.Run(() => AcceptLoopAsync(first));
    }

    private NamedPipeServerStream Create(bool first) =>
        new(_name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None));

    private async Task AcceptLoopAsync(NamedPipeServerStream pipe)
    {
        while (!_stop.IsCancellationRequested)
        {
            try { await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { pipe.Dispose(); return; }
            catch (IOException) { pipe.Dispose(); pipe = Create(first: false); continue; }

            var connected = pipe;
            try { pipe = Create(first: false); }
            catch (IOException) { connected.Dispose(); return; }
            _ = Task.Run(() => ServeAsync(connected));
        }
        pipe.Dispose();
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        await using var owned = pipe;
        try
        {
            if (!IsLocalClientCheck(pipe))
            {
                await ReplyAndCloseAsync(pipe, PipeResponse.Error(CliExit.Problem, "Automation Portal only accepts connections from this PC.")).ConfigureAwait(false);
                return;
            }

            var (line, problem) = await ReadRequestLineAsync(pipe).ConfigureAwait(false);
            if (problem is not null)
            {
                await ReplyAndCloseAsync(pipe, problem).ConfigureAwait(false);
                return;
            }
            if (line is null) return;

            PipeRequest? request = null;
            try { request = JsonSerializer.Deserialize<PipeRequest>(line, PipeJson.Options); } catch (JsonException) { }
            if (request is not null)
            {
                request.ClientProcessId = PipeClients.ProcessIdOf(pipe);
                request.IsSameSession = IsSameSessionCheck(pipe);
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            using var watchStop = new CancellationTokenSource();
            _ = Task.Run(async () =>
            {
                try { if (await pipe.ReadAsync(new byte[1], watchStop.Token).ConfigureAwait(false) == 0) cts.Cancel(); }
                catch { }
            });

            PipeResponse response;
            if (request is null) response = PipeResponse.Error(CliExit.Usage, "Automation Portal couldn't understand that request.");
            else
            {
                try { response = await _handler(request, cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { response = PipeResponse.Error(CliExit.Cancelled, "Cancelled."); }
                catch (Exception ex) { response = PipeResponse.Error(CliExit.Problem, "Something went wrong. " + ex.Message); }
            }
            watchStop.Cancel();

            if (cts.IsCancellationRequested && !_stop.IsCancellationRequested) return;
            var bytes = PipeJson.Utf8.GetBytes(JsonSerializer.Serialize(response, PipeJson.Options) + "\n");
            await pipe.WriteAsync(bytes, _stop.Token).ConfigureAwait(false);
            await pipe.FlushAsync(_stop.Token).ConfigureAwait(false);
            if (OperatingSystem.IsWindows()) { try { pipe.WaitForPipeDrain(); } catch (IOException) { } }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    /// <summary>Reads up to the first line break. Null line when the client left without sending anything; a problem when the line is too long or too slow.</summary>
    private async Task<(string? Line, PipeResponse? Problem)> ReadRequestLineAsync(Stream pipe)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(ReadTimeout);
        var buffer = new byte[16 * 1024];
        using var line = new MemoryStream();
        try
        {
            while (true)
            {
                var n = await pipe.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                if (n == 0)
                {
                    if (line.Length == 0) return (null, null);
                    break;
                }
                var end = Array.IndexOf(buffer, (byte)'\n', 0, n);
                var take = end < 0 ? n : end;
                if (line.Length + take > MaxRequestBytes)
                    return (null, PipeResponse.Error(CliExit.Problem, $"That request is too large. Automation Portal accepts up to {MaxRequestBytes / (1024 * 1024)} MB at a time."));
                line.Write(buffer, 0, take);
                if (end >= 0) break;
            }
        }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
        {
            return (null, PipeResponse.Error(CliExit.Usage, "Automation Portal didn't receive a complete request in time."));
        }

        var text = PipeJson.Utf8.GetString(line.GetBuffer(), 0, (int)line.Length);
        return (text.EndsWith('\r') ? text[..^1] : text, null);
    }

    /// <summary>Best effort: the client may not be reading (it never sent anything, or it is still busy sending too much), so this never waits long.</summary>
    private async Task ReplyAndCloseAsync(Stream pipe, PipeResponse response)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(ReadTimeout);
        var bytes = PipeJson.Utf8.GetBytes(JsonSerializer.Serialize(response, PipeJson.Options) + "\n");
        await pipe.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
        await pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _loop?.Wait(500); } catch { }
        _stop.Dispose();
    }
}

public static class PipeClient
{
    /// <summary>Sends one request to the running app. Null when no app is listening (nothing to connect to within <paramref name="connectTimeout"/>).</summary>
    public static Task<PipeResponse?> TrySendAsync(string pipeName, PipeRequest request, TimeSpan connectTimeout, CancellationToken ct = default) =>
        TrySendAsync(pipeName, request, connectTimeout, requireSameSession: false, isServerSameSession: null, ct);

    /// <summary>Sends one request to the running app, optionally refusing a server running in another Windows session.</summary>
    public static Task<PipeResponse?> TrySendAsync(string pipeName, PipeRequest request, TimeSpan connectTimeout, bool requireSameSession, CancellationToken ct = default) =>
        TrySendAsync(pipeName, request, connectTimeout, requireSameSession, isServerSameSession: null, ct);

    internal static async Task<PipeResponse?> TrySendAsync(
        string pipeName,
        PipeRequest request,
        TimeSpan connectTimeout,
        bool requireSameSession,
        Func<NamedPipeClientStream, bool>? isServerSameSession,
        CancellationToken ct = default)
    {
        await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await client.ConnectAsync(Math.Max(1, (int)connectTimeout.TotalMilliseconds), ct).ConfigureAwait(false); }
        catch (TimeoutException) { return null; }

        if (requireSameSession && !(isServerSameSession ?? PipeClients.IsServerSameSession)(client))
            return PipeResponse.Error(CliExit.Problem, "Automation Portal is already running in another Windows session.");

        var bytes = PipeJson.Utf8.GetBytes(JsonSerializer.Serialize(request, PipeJson.Options) + "\n");
        // The app stops reading at the limit, which would leave this side stuck mid-write and never seeing its answer.
        if (bytes.Length - 1 > PipeServer.DefaultMaxRequestBytes)
            return PipeResponse.Error(CliExit.Problem, $"That is too large to send to Automation Portal. It accepts up to {PipeServer.DefaultMaxRequestBytes / (1024 * 1024)} MB at a time.");
        await client.WriteAsync(bytes, ct).ConfigureAwait(false);
        await client.FlushAsync(ct).ConfigureAwait(false);

        using var reader = new StreamReader(client, PipeJson.Utf8, false, 4096, leaveOpen: true);
        var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
        if (line is null) throw new IOException("Automation Portal closed the connection before it answered.");
        return JsonSerializer.Deserialize<PipeResponse>(line, PipeJson.Options) ?? throw new IOException("Automation Portal sent an answer that couldn't be read.");
    }
}
