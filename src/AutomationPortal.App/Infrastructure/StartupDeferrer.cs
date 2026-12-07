namespace AutomationPortal.App.Infrastructure;

/// <summary>
/// Defers post-paint startup tasks until after the first frame renders (or runs them immediately when starting headless),
/// cancelling pending and in-flight work cleanly on shutdown.
/// </summary>
internal sealed class StartupDeferrer : IDisposable
{
    private readonly object _gate = new();
    private readonly Action<Action> _dispatchUi;
    private readonly Action<Func<CancellationToken, Task>> _dispatchBackground;
    private readonly Action<Exception>? _onError;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Action<CancellationToken>> _uiQueue = new();
    private readonly List<Func<CancellationToken, Task>> _bgQueue = new();
    private bool _painted;
    private bool _disposed;

    public StartupDeferrer(
        Action<Action>? dispatchUi = null,
        Action<Func<CancellationToken, Task>>? dispatchBackground = null,
        Action<Exception>? onError = null)
    {
        _dispatchUi = dispatchUi ?? (static work => work());
        _dispatchBackground = dispatchBackground ?? (work => _ = RunBackgroundAsync(work));
        _onError = onError;
    }

    public bool HasPainted { get { lock (_gate) return _painted; } }
    public CancellationToken Token => _cts.Token;

    public void QueueUi(Action<CancellationToken> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        lock (_gate)
        {
            if (_disposed) return;
            if (!_painted) { _uiQueue.Add(work); return; }
        }
        DispatchUiItem(work);
    }

    public void QueueBackground(Func<CancellationToken, Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        lock (_gate)
        {
            if (_disposed) return;
            if (!_painted) { _bgQueue.Add(work); return; }
        }
        DispatchBackgroundItem(work);
    }

    public void MarkFirstPaint()
    {
        List<Action<CancellationToken>>? ui = null;
        List<Func<CancellationToken, Task>>? bg = null;
        lock (_gate)
        {
            if (_disposed || _painted) return;
            _painted = true;
            if (_uiQueue.Count > 0) { ui = _uiQueue.ToList(); _uiQueue.Clear(); }
            if (_bgQueue.Count > 0) { bg = _bgQueue.ToList(); _bgQueue.Clear(); }
        }
        if (ui is not null)
            foreach (var item in ui) DispatchUiItem(item);
        if (bg is not null)
            foreach (var item in bg) DispatchBackgroundItem(item);
    }

    private void DispatchUiItem(Action<CancellationToken> work)
    {
        var token = _cts.Token;
        if (token.IsCancellationRequested) return;
        _dispatchUi(() =>
        {
            if (token.IsCancellationRequested) return;
            try { work(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { _onError?.Invoke(ex); }
        });
    }

    private void DispatchBackgroundItem(Func<CancellationToken, Task> work)
    {
        if (_cts.IsCancellationRequested) return;
        _dispatchBackground(work);
    }

    private async Task RunBackgroundAsync(Func<CancellationToken, Task> work)
    {
        var token = _cts.Token;
        if (token.IsCancellationRequested) return;
        try
        {
            await Task.Run(() => work(token), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { _onError?.Invoke(ex); }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _uiQueue.Clear();
            _bgQueue.Clear();
        }
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        _cts.Dispose();
    }
}
