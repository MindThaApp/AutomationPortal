using System;
using System.Collections.Generic;

namespace AutomationPortal.Core;

public sealed record StepThroughEntry(int Index, string Uid, string ActionId, bool HasSideEffects);

/// <summary>
/// Step-through dry-run session over a <see cref="Shortcut"/>'s parsed action list,
/// allowing callers to inspect each action one step at a time without executing side effects.
/// </summary>
public sealed class ShortcutStepThroughSession
{
    private readonly IReadOnlyList<StepThroughEntry> _entries;
    private int _cursor;

    public ShortcutStepThroughSession(Shortcut shortcut, ActionRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(shortcut);
        ArgumentNullException.ThrowIfNull(registry);

        // Validate structure with FlowTree before stepping
        _ = FlowTree.Parse(shortcut.Actions);

        var list = new List<StepThroughEntry>(shortcut.Actions.Count);
        for (int i = 0; i < shortcut.Actions.Count; i++)
        {
            var step = shortcut.Actions[i];
            bool isRegistered = registry.TryGet(step.ActionId, out _);
            list.Add(new StepThroughEntry(i, step.Uid, step.ActionId, isRegistered));
        }

        _entries = list;
    }

    public int TotalSteps => _entries.Count;
    public int CurrentIndex => _cursor;
    public bool IsComplete => _cursor >= _entries.Count;

    public StepThroughEntry? Current => IsComplete ? null : _entries[_cursor];

    public StepThroughEntry? StepNext()
    {
        if (IsComplete) return null;
        var item = _entries[_cursor];
        _cursor++;
        return item;
    }

    public void Reset() => _cursor = 0;
}
