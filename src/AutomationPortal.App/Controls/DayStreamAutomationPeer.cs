using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;

namespace AutomationPortal.App.Controls;

/// <summary>
/// The day stream for UI Automation. In developer and test mode only (a throwaway data root started with <c>--show</c>) it also offers the
/// Value pattern: setting it to "schedule shortcut &lt;name&gt;" does what dropping that tile on the stream does, through
/// <see cref="DayStream.AcceptDroppedShortcut"/>, so the schedule card still decides what is allowed. In a normal session the pattern
/// does not exist, so no automation client can reach it.
/// </summary>
internal sealed class DayStreamAutomationPeer : FrameworkElementAutomationPeer, IValueProvider
{
    private readonly DayStream _stream;
    private string _last = "";

    public DayStreamAutomationPeer(DayStream owner) : base(owner) => _stream = owner;

    protected override string GetClassNameCore() => nameof(DayStream);
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
    protected override string GetAutomationIdCore() => base.GetAutomationIdCore() is { Length: > 0 } id ? id : "DayStream";

    public override object? GetPattern(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.Value && _stream.AutomationDropRouteEnabled ? this : base.GetPattern(patternInterface);

    string IValueProvider.Value => _last;
    bool IValueProvider.IsReadOnly => false;

    void IValueProvider.SetValue(string value)
    {
        if (!_stream.AutomationDropRouteEnabled) throw new InvalidOperationException("Not available.");
        _last = _stream.DropByAutomation(value) ? "opened" : "not opened";
    }
}
