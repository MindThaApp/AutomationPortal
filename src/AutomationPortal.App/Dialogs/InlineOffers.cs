using System.Windows;
using AutomationPortal.App.Infrastructure;

namespace AutomationPortal.App.Dialogs;

/// <summary>Shows informational and upsell surfaces in the main window's inline panel, bringing the window forward if it is hidden.</summary>
public static class InlineOffers
{
    public static Task ShowAsync(AppHost host, Window? owner, string title, FrameworkElement body, string closeText,
                                 string? primaryText = null, Action? onPrimary = null)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Present()
        {
            try
            {
                if (host.MainWindow is not { } w) { tcs.TrySetResult(); return; }
                w.ShowOffer(title, body, closeText, primaryText, onPrimary).ContinueWith(_ => tcs.TrySetResult(), TaskScheduler.Default);
            }
            catch (Exception ex) { AppLog.Write("Offer panel: " + ex.Message); tcs.TrySetResult(); }
        }
        if (host.MainWindow is { IsVisible: true, IsLoaded: true }) host.Dispatcher.BeginInvoke(Present);
        else
        {
            host.ShowMainWindow();
            host.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, Present);
        }
        return tcs.Task;
    }
}