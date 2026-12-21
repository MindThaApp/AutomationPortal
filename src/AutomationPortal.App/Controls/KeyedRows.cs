using System.Windows;
using System.Windows.Controls;

namespace AutomationPortal.App.Controls;

/// <summary>One wanted row: its key, a signature of everything that changes how it looks, how to build it, and how to patch a kept row's soft state.</summary>
public sealed record KeyedRow(string Key, string Signature, Func<FrameworkElement> Create, Action<FrameworkElement>? Patch = null);

/// <summary>
/// Keeps a panel's rows in step with a list by key instead of clearing and rebuilding it: a row whose key and signature are unchanged stays the very same
/// element (so a clicked switch keeps keyboard focus, hover state and the scroll offset), a changed row is built again, a row that is gone is removed and a
/// new one is inserted at its place. <see cref="KeyedRow.Patch"/> updates state that is deliberately not part of the signature (a switch's value).
/// </summary>
public sealed class KeyedRows
{
    private readonly Panel _panel;
    private readonly Dictionary<string, (string Signature, FrameworkElement Element)> _kept = new();

    public KeyedRows(Panel panel) => _panel = panel;

    /// <summary>The keys currently shown.</summary>
    public IReadOnlyCollection<string> Keys => _kept.Keys;

    public FrameworkElement? Get(string key) => _kept.TryGetValue(key, out var k) ? k.Element : null;

    /// <summary>
    /// Brings the panel to <paramref name="sequence"/>, in that order. Each item is a <see cref="KeyedRow"/> or a fixed <see cref="FrameworkElement"/>
    /// (such as the Now line) that simply belongs at that place. Anything else in the panel is removed. Returns the keys of rows that were built (new or changed).
    /// </summary>
    public IReadOnlyList<string> Sync(IReadOnlyList<object> sequence)
    {
        var built = new List<string>();
        var order = new List<FrameworkElement>();
        var next = new Dictionary<string, (string Signature, FrameworkElement Element)>();
        foreach (var item in sequence)
        {
            if (item is FrameworkElement fixedElement) { order.Add(fixedElement); continue; }
            var row = (KeyedRow)item;
            if (_kept.TryGetValue(row.Key, out var have) && have.Signature == row.Signature)
            {
                row.Patch?.Invoke(have.Element);
                next[row.Key] = have;
                order.Add(have.Element);
            }
            else
            {
                var element = row.Create();
                next[row.Key] = (row.Signature, element);
                order.Add(element);
                built.Add(row.Key);
            }
        }

        var wanted = new HashSet<FrameworkElement>(order);
        for (var i = _panel.Children.Count - 1; i >= 0; i--)
            if (_panel.Children[i] is not FrameworkElement fe || !wanted.Contains(fe)) _panel.Children.RemoveAt(i);
        for (var i = 0; i < order.Count; i++)
        {
            if (i < _panel.Children.Count && ReferenceEquals(_panel.Children[i], order[i])) continue;
            if (_panel.Children.Contains(order[i])) _panel.Children.Remove(order[i]);
            _panel.Children.Insert(Math.Min(i, _panel.Children.Count), order[i]);
        }
        _kept.Clear();
        foreach (var kv in next) _kept[kv.Key] = kv.Value;
        return built;
    }
}
