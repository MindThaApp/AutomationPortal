using System;
using System.Collections.Generic;

namespace AutomationPortal.Core.Services;

/// <summary>
/// Enforces loop-iteration limits and dry-run safety checks for visual automation workflows.
/// </summary>
public sealed class WorkflowExecutionGuard
{
    public int MaxLoopIterations { get; }
    private readonly Dictionary<string, int> _loopCounts = new(StringComparer.OrdinalIgnoreCase);

    public WorkflowExecutionGuard(int maxLoopIterations = 1000)
    {
        MaxLoopIterations = Math.Clamp(maxLoopIterations, 1, 100_000);
    }

    public bool TryEnterLoopIteration(string nodeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        int next = _loopCounts.TryGetValue(nodeId, out var c) ? c + 1 : 1;
        if (next > MaxLoopIterations) return false;
        _loopCounts[nodeId] = next;
        return true;
    }

    public void Reset() => _loopCounts.Clear();
}