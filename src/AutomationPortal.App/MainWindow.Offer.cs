using System.Windows;
using System.Windows.Input;

namespace AutomationPortal.App;

/// <summary>
/// One inline, non-modal panel for informational and upsell surfaces (trial summary, upgrade offer). It sits over the top of the
/// page, never blocks the rest of the window, closes on Esc, moves focus in on open and puts it back on close.
/// </summary>
public partial class MainWindow
{
    private TaskCompletionSource? _offerDone;
    private Action? _offerPrimary;
    private IInputElement? _offerReturnFocus;

    public bool IsOfferOpen => OfferHost.Visibility == Visibility.Visible;

    public Task ShowOffer(string title, FrameworkElement body, string closeText, string? primaryText = null, Action? onPrimary = null)
    {
        CloseOffer();
        _offerReturnFocus = Keyboard.FocusedElement;
        _offerDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _offerPrimary = onPrimary;
        OfferTitle.Text = title;
        System.Windows.Automation.AutomationProperties.SetName(OfferHost, title);
        OfferBody.Content = body;
        OfferClose.Content = closeText;
        System.Windows.Automation.AutomationProperties.SetName(OfferClose, closeText.Replace("_", ""));
        OfferPrimary.Visibility = primaryText is null ? Visibility.Collapsed : Visibility.Visible;
        if (primaryText is not null)
        {
            OfferPrimary.Content = primaryText;
            System.Windows.Automation.AutomationProperties.SetName(OfferPrimary, primaryText.Replace("_", ""));
        }
        OfferHost.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            if (!IsOfferOpen) return;
            var first = primaryText is not null ? OfferPrimary : (UIElement)OfferClose;
            first.Focus();
        });
        return _offerDone.Task;
    }

    public void SetOfferCloseText(string text)
    {
        OfferClose.Content = text;
        System.Windows.Automation.AutomationProperties.SetName(OfferClose, text.Replace("_", ""));
    }

    public void CloseOffer()
    {
        if (!IsOfferOpen) return;
        OfferHost.Visibility = Visibility.Collapsed;
        OfferBody.Content = null;
        _offerPrimary = null;
        var done = _offerDone; _offerDone = null;
        var back = _offerReturnFocus; _offerReturnFocus = null;
        if (back is UIElement { IsVisible: true } ui && ui.Focusable) ui.Focus();
        done?.TrySetResult();
    }

    private void OnOfferKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        CloseOffer();
        e.Handled = true;
    }

    private void OnOfferClose(object sender, RoutedEventArgs e) => CloseOffer();

    private void OnOfferPrimary(object sender, RoutedEventArgs e)
    {
        var action = _offerPrimary;
        CloseOffer();
        action?.Invoke();
    }
}