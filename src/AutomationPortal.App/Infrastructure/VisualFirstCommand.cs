namespace AutomationPortal.App.Infrastructure;

/// <summary>Lifecycle state of a visual-first command execution.</summary>
public enum VisualFirstState
{
    Idle,
    Running,
    Succeeded,
    RolledBack,
}

/// <summary>Outcome returned by <see cref="VisualFirstCommand"/>.</summary>
public readonly record struct VisualFirstOutcome(VisualFirstState State, bool WasIgnored, Exception? Error)
{
    public static VisualFirstOutcome Ignored => new(VisualFirstState.Running, WasIgnored: true, Error: null);
    public static VisualFirstOutcome Succeeded => new(VisualFirstState.Succeeded, WasIgnored: false, Error: null);
    public static VisualFirstOutcome RolledBack(Exception error) => new(VisualFirstState.RolledBack, WasIgnored: false, Error: error);
}

/// <summary>
/// Implements the "visual first, work after" command pattern:
/// applies the visible UI change immediately in the same frame, runs heavy or async work afterwards,
/// guards against re-entrancy (including programmatic rollback events), and rolls back honestly on failure.
/// </summary>
public sealed class VisualFirstCommand
{
    private bool _running;
    private bool _rollingBack;

    /// <summary>Current state of the command.</summary>
    public VisualFirstState State { get; private set; } = VisualFirstState.Idle;

    /// <summary>True while background work is in flight or a rollback is being applied.</summary>
    public bool IsBusy => _running || _rollingBack;

    /// <summary>True only while a programmatic rollback is executing, so UI event handlers can ignore re-entrant events.</summary>
    public bool IsRollingBack => _rollingBack;

    /// <summary>
    /// Runs an optimistic visual-first command: <paramref name="applyVisual"/> runs synchronously first,
    /// then <paramref name="workAsync"/> executes; if it throws, <paramref name="rollbackVisual"/> runs
    /// with <see cref="IsRollingBack"/> set to true and <paramref name="onError"/> is notified.
    /// </summary>
    public async Task<VisualFirstOutcome> RunAsync(
        Action applyVisual,
        Func<CancellationToken, Task> workAsync,
        Action rollbackVisual,
        Action<Exception>? onError = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(applyVisual);
        ArgumentNullException.ThrowIfNull(workAsync);
        ArgumentNullException.ThrowIfNull(rollbackVisual);

        if (_running || _rollingBack)
            return VisualFirstOutcome.Ignored;

        _running = true;
        State = VisualFirstState.Running;

        try
        {
            applyVisual();
            await workAsync(cancellationToken);
            State = VisualFirstState.Succeeded;
            return VisualFirstOutcome.Succeeded;
        }
        catch (Exception ex)
        {
            _rollingBack = true;
            try
            {
                rollbackVisual();
            }
            finally
            {
                _rollingBack = false;
            }

            State = VisualFirstState.RolledBack;
            onError?.Invoke(ex);
            return VisualFirstOutcome.RolledBack(ex);
        }
        finally
        {
            _running = false;
        }
    }

    /// <summary>
    /// Visual-first helper for a boolean toggle whose visual state has already flipped to <paramref name="newValue"/>.
    /// Runs <paramref name="workAsync"/>; on failure, calls <paramref name="setVisual"/> with <c>!newValue</c>
    /// while <see cref="IsRollingBack"/> is true so re-entrant Checked/Unchecked events are ignored.
    /// </summary>
    public Task<VisualFirstOutcome> RunToggleAsync(
        bool newValue,
        Action<bool> setVisual,
        Func<bool, CancellationToken, Task> workAsync,
        Action<Exception>? onError = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(setVisual);
        ArgumentNullException.ThrowIfNull(workAsync);

        return RunAsync(
            applyVisual: () => { },
            workAsync: ct => workAsync(newValue, ct),
            rollbackVisual: () => setVisual(!newValue),
            onError: onError,
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Visual-first helper for an action that shows an immediate busy state (<paramref name="setBusy"/>(true)),
    /// runs async work, and restores <paramref name="setBusy"/>(false) on completion or failure.
    /// </summary>
    public async Task<VisualFirstOutcome> RunBusyAsync(
        Action<bool> setBusy,
        Func<CancellationToken, Task> workAsync,
        Action<Exception>? onError = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(setBusy);
        ArgumentNullException.ThrowIfNull(workAsync);

        if (_running || _rollingBack)
            return VisualFirstOutcome.Ignored;

        _running = true;
        State = VisualFirstState.Running;

        try
        {
            setBusy(true);
            await workAsync(cancellationToken);
            State = VisualFirstState.Succeeded;
            return VisualFirstOutcome.Succeeded;
        }
        catch (Exception ex)
        {
            State = VisualFirstState.RolledBack;
            onError?.Invoke(ex);
            return VisualFirstOutcome.RolledBack(ex);
        }
        finally
        {
            _running = false;
            setBusy(false);
        }
    }
}
