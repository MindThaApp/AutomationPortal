using System.Windows;
using Wpf.Ui.Controls;

namespace Portal.Shell.Flyouts;

/// <summary>
/// Base window for light-dismiss tray flyouts and popups managed by <see cref="LightDismissFlyoutController"/>.
/// </summary>
public class LightDismissWindow : FluentWindow
{
    private LightDismissFlyoutController? _flyout;

    internal LightDismissFlyoutController Flyout =>
        _flyout ?? throw new InvalidOperationException("Call InitializeFlyout after InitializeComponent.");

    public bool IsFlyoutOpen => _flyout?.IsOpen ?? false;
    public bool JustDeactivated => _flyout?.JustDeactivated ?? false;

    internal LightDismissFlyoutController InitializeFlyout(
        FrameworkElement root,
        int cornerPreference = FlyoutWindowTeardown.DwmCornerRound,
        WindowBackdropType? backdropType = null,
        bool topmost = true,
        bool closeOnHide = false)
    {
        _flyout ??= new LightDismissFlyoutController(this, root, cornerPreference, backdropType, topmost, closeOnHide);
        return _flyout;
    }

    internal void HideFlyout(FlyoutDismissReason reason = FlyoutDismissReason.ProgrammaticHide) => _flyout?.Hide(reason);

    public void QuitFlyout() => _flyout?.Quit();
}
