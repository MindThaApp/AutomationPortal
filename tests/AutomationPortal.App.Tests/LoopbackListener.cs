using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AutomationPortal.App.Tests;

/// <summary>
/// A very small HTTP/1.1 server that only this PC can reach (127.0.0.1, a port the system picks). A request has arrived when it is
/// complete, headers and body. Answers can be held back, everything is noted in the order it happened, and a client that breaks off
/// while its answer is held is noticed. Every wait has a time limit.
/// </summary>
internal sealed class LoopbackListener : IAsyncDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lock = new();
    private readonly List<Request> _arrived = [];
    private readonly List<string> _log = [];
    private readonly List<string> _errors = [];
    private readonly List<Task> _connections = [];
    private readonly Task _accepting;
    private TaskCompletionSource _changed = NewSignal();
    private TaskCompletionSource _released = NewSignal();
    private int _begun, _brokenOff;

    public LoopbackListener()
    {
        _released.SetResult();
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accepting = AcceptAsync();
    }

    public int Port { get; }

    /// <summary>Requests of which at least one byte came in, complete or not.</summary>
    public int Begun { get { lock (_lock) return _begun; } }

    /// <summary>Connections the client gave up while its answer was held.</summary>
    public int BrokenOff { get { lock (_lock) return _brokenOff; } }

    public IReadOnlyList<Request> Arrived { get { lock (_lock) return [.. _arrived]; } }

    /// <summary>What happened, oldest first: "arrived 1", "released", "broken off 1", "answered 1".</summary>
    public IReadOnlyList<string> Log { get { lock (_lock) return [.. _log]; } }

    /// <summary>Requests the listener could not read.</summary>
    public IReadOnlyList<string> Errors { get { lock (_lock) return [.. _errors]; } }

    /// <summary>Answers wait from now on, until <see cref="Release"/>.</summary>
    public void Hold()
    {
        lock (_lock)
        {
            if (_released.Task.IsCompleted) _released = NewSignal();
        }
    }

    public void Release() => Note(() =>
    {
        if (_released.TrySetResult()) _log.Add("released");
    });

    public Task WaitForArrived(int count) => WaitFor(() => _arrived.Count >= count, $"{count} requests to arrive");

    public Task WaitForBrokenOff(int count) => WaitFor(() => _brokenOff >= count, $"{count} connections to be broken off");

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        Task[] open;
        lock (_lock) open = [_accepting, .. _connections];
        await Task.WhenAll(open).WaitAsync(Limit).ConfigureAwait(false);
        _stop.Dispose();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void Note(Action change)
    {
        TaskCompletionSource changed;
        lock (_lock)
        {
            change();
            (changed, _changed) = (_changed, NewSignal());
        }

        changed.TrySetResult();
    }

    private async Task WaitFor(Func<bool> condition, string what)
    {
        using var limit = new CancellationTokenSource(Limit);
        while (true)
        {
            Task next;
            lock (_lock)
            {
                if (condition()) return;
                next = _changed.Task;
            }

            try
            {
                await next.WaitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException($"Waited for {what}. So far: {string.Join(", ", Log)}. {string.Join(" ", Errors)}");
            }
        }
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                lock (_lock) _connections.Add(ServeAsync(client));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // Closing.
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var connection = client;
        try
        {
            var stream = client.GetStream();
            var reader = new Reader(stream, _stop.Token);
            while (await reader.HasDataAsync().ConfigureAwait(false))
            {
                Note(() => _begun++);
                var (requestLine, body) = await ReadRequestAsync(reader).ConfigureAwait(false);
                var number = 0;
                Task released = Task.CompletedTask;
                Note(() =>
                {
                    _arrived.Add(new Request(requestLine, body));
                    number = _arrived.Count;
                    released = _released.Task;
                    _log.Add($"arrived {number}");
                });

                if (!released.IsCompleted)
                {
                    // While the answer is held, the only thing the connection can tell is that the client gave it up.
                    var next = reader.HasDataAsync();
                    if (await Task.WhenAny(released, next).WaitAsync(_stop.Token).ConfigureAwait(false) == next
                        && !await next.ConfigureAwait(false))
                    {
                        _stop.Token.ThrowIfCancellationRequested();
                        Note(() =>
                        {
                            _brokenOff++;
                            _log.Add($"broken off {number}");
                        });
                        return;
                    }

                    await released.WaitAsync(_stop.Token).ConfigureAwait(false);
                }

                Note(() => _log.Add($"answered {number}"));
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 2\r\n\r\n{}"u8.ToArray(), _stop.Token)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
            // Closing, or the client went away.
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or OverflowException)
        {
            Note(() => _errors.Add(ex.Message));
        }
    }

    private static async Task<(string RequestLine, string Body)> ReadRequestAsync(Reader reader)
    {
        var requestLine = await reader.LineAsync().ConfigureAwait(false);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var line = await reader.LineAsync().ConfigureAwait(false); line.Length > 0; line = await reader.LineAsync().ConfigureAwait(false))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0) throw new InvalidDataException("A header without a name.");
            headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        byte[] body = [];
        if (headers.TryGetValue("Transfer-Encoding", out var transfer) && transfer.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            var chunks = new MemoryStream();
            while (true)
            {
                var size = Convert.ToInt32((await reader.LineAsync().ConfigureAwait(false)).Split(';')[0].Trim(), 16);
                if (size == 0) break;
                chunks.Write(await reader.BytesAsync(size).ConfigureAwait(false));
                await reader.LineAsync().ConfigureAwait(false);
            }

            while ((await reader.LineAsync().ConfigureAwait(false)).Length > 0)
            {
                // Trailers.
            }

            body = chunks.ToArray();
        }
        else if (headers.TryGetValue("Content-Length", out var length))
        {
            body = await reader.BytesAsync(int.Parse(length, System.Globalization.CultureInfo.InvariantCulture)).ConfigureAwait(false);
        }

        if (headers.TryGetValue("Content-Encoding", out var encoding))
        {
            if (!encoding.Equals("gzip", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Unknown encoding: " + encoding);
            using var zipped = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
            var plain = new MemoryStream();
            zipped.CopyTo(plain);
            body = plain.ToArray();
        }

        return (requestLine, Encoding.UTF8.GetString(body));
    }

    /// <param name="RequestLine">For example "POST /path HTTP/1.1".</param>
    /// <param name="Body">Decompressed, as text.</param>
    internal sealed record Request(string RequestLine, string Body);

    // Reads ahead into a buffer. At most one read of the connection is under way at a time.
    private sealed class Reader(NetworkStream stream, CancellationToken stop)
    {
        private readonly byte[] _chunk = new byte[8192];
        private readonly List<byte> _buffer = [];
        private Task<bool>? _filling;

        /// <summary>False when the client closed or reset the connection and nothing is left to read.</summary>
        public Task<bool> HasDataAsync()
        {
            if (_buffer.Count > 0) return Task.FromResult(true);
            if (_filling is null || _filling is { IsCompletedSuccessfully: true, Result: true }) _filling = FillAsync();   // the last one is used up
            return _filling;
        }

        public async Task<string> LineAsync()
        {
            int end;
            while ((end = _buffer.IndexOf((byte)'\n')) < 0) await MoreAsync().ConfigureAwait(false);
            var line = Encoding.ASCII.GetString(_buffer.GetRange(0, end).ToArray()).TrimEnd('\r');
            _buffer.RemoveRange(0, end + 1);
            return line;
        }

        public async Task<byte[]> BytesAsync(int count)
        {
            while (_buffer.Count < count) await MoreAsync().ConfigureAwait(false);
            byte[] bytes = [.. _buffer.GetRange(0, count)];
            _buffer.RemoveRange(0, count);
            return bytes;
        }

        private async Task MoreAsync()
        {
            if (!await (_filling ??= FillAsync()).ConfigureAwait(false)) throw new IOException("The request broke off.");
            _filling = null;
        }

        private async Task<bool> FillAsync()
        {
            int read;
            try
            {
                read = await stream.ReadAsync(_chunk, stop).ConfigureAwait(false);
            }
            catch (IOException)
            {
                return false;
            }

            _buffer.AddRange(_chunk.AsSpan(0, read));
            return read > 0;
        }
    }
}
