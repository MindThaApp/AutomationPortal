using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AutomationPortal.Actions.Windows.Apps;
using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Wpf.Ui.Controls;

namespace AutomationPortal.App.Pages;

/// <summary>Settings › Connected apps: whether Files Portal, Power Plan Manager and Desk Pal are installed, with a button for the one next step. Checked on demand only.</summary>
public sealed class ConnectedAppsPanel : StackPanel
{
    // Microsoft Store product ids. "Get it" points to the full Power Plan Manager (its free trial covers every action).
    private const string FilesPortalStoreId = "9N0SH8H0TH2D";
    private const string PowerPlanManagerStoreId = "9NC994G4LCQG";
    private const string FilesPortalAppId = "34458MindtheApp.FilesPortal_24e29cj9741rt!App";

    private enum Probe { None, PowerPlanManager, DeskPal }

    private sealed record Row(string Name, string Blurb, string[] Schemes, string? StoreId, bool Released, bool HasOpen, Probe Probe);

    private static readonly Row[] Rows =
    {
        new(Strings.Get("ConnectedAppsPanel_FilesPortal"), Strings.Get("ConnectedAppsPanel_BrowseAndManageYour"), new[] { "filesportal" }, FilesPortalStoreId, true, true, Probe.None),
        new(Strings.Get("ConnectedAppsPanel_PowerPlanManager"), Strings.Get("ConnectedAppsPanel_SwitchPowerPlansAnd"), new[] { "powerplanmanager", "powerplanmanager-lite" }, PowerPlanManagerStoreId, true, true, Probe.PowerPlanManager),
        // Not in the Store yet (no "Get it"); its status comes from its control pipe, see ConnectedApps.MapDeskPal.
        new(Strings.Get("FirstRun_DeskPal"), Strings.Get("ConnectedAppsPanel_DeskPalBlurb"), new[] { "deskpal" }, null, false, true, Probe.DeskPal),
    };

    private readonly StackPanel _list = new();
    private readonly Wpf.Ui.Controls.Button _refresh;
    private readonly VisualFirstCommand _refreshCommand = new();

    public ConnectedAppsPanel()
    {
        var head = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Ui.Text(Strings.Get("ConnectedAppsPanel_OtherAppsFromThe"), secondary: true, size: 12));
        _refresh = new Wpf.Ui.Controls.Button { Content = Strings.Get("ConnectedAppsPanel_Refresh"), Icon = new SymbolIcon(SymbolRegular.ArrowClockwise24) };
        AutomationProperties.SetName(_refresh, Strings.Get("ConnectedAppsPanel_RefreshConnectedApps"));
        _refresh.Click += async (_, _) => await RefreshAsync();
        Grid.SetColumn(_refresh, 1);
        head.Children.Add(_refresh);
        Children.Add(head);
        Children.Add(_list);
        Loaded += async (_, _) => { if (_list.Children.Count == 0) await RefreshAsync(); };
    }

    private Task RefreshAsync() => _refreshCommand.RunBusyAsync(
        setBusy: busy => _refresh.IsEnabled = !busy,
        workAsync: async _ =>
        {
            // Registry reads and the status pipe run off the UI thread; the pipe gets a short deadline.
            var results = await Task.Run(async () =>
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var list = new List<(Row Row, SiblingStatus Status)>();
                foreach (var row in Rows)
                {
                    if (row.Probe == Probe.DeskPal)
                    {
                        DeskPalLinkState probe;
                        try { probe = await SiblingApps.ProbeDeskPalAsync(cts.Token); }
                        catch (OperationCanceledException) { probe = DeskPalLinkState.NotRunning; }
                        list.Add((row, ConnectedApps.MapDeskPal(row.Schemes.Any(SiblingApps.IsRegistered), probe)));
                        continue;
                    }
                    var installed = row.Released && row.Schemes.Any(SiblingApps.IsRegistered);
                    PpmLinkState? ppm = null;
                    if (installed && row.Probe == Probe.PowerPlanManager)
                    {
                        try { ppm = await SiblingApps.ProbePowerPlanManagerAsync(cts.Token); }
                        catch (OperationCanceledException) { ppm = PpmLinkState.NotRunning; }
                    }
                    list.Add((row, ConnectedApps.Map(row.Released, installed, ppm)));
                }
                return list;
            });
            _list.Children.Clear();
            foreach (var (row, status) in results) _list.Children.Add(BuildRow(row, status));
        });

    private UIElement BuildRow(Row row, SiblingStatus status)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel();
        text.Children.Add(Ui.Text(row.Name, size: 14));
        var statusLine = ConnectedApps.StatusText(status);
        text.Children.Add(Ui.Text(status == SiblingStatus.ControlOff ? statusLine + ". " + ConnectedApps.FixText(status, row.Name) : $"{statusLine}. {row.Blurb}", secondary: true, size: 12));
        grid.Children.Add(text);

        var buttons = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(buttons, 1);
        var store = ConnectedApps.StoreUri(row.StoreId);
        if (status == SiblingStatus.NotInstalled && store is not null)
        {
            var get = new Wpf.Ui.Controls.Button { Content = Strings.Get("ConnectedAppsPanel_GetIt"), Appearance = ControlAppearance.Primary };
            AutomationProperties.SetName(get, Strings.Format("ConnectedAppsPanel_GetFromStore", row.Name));
            get.Click += (_, _) => OpenLink(store);
            buttons.Children.Add(get);
        }
        else if (row.HasOpen && status is SiblingStatus.Installed or SiblingStatus.Running)
        {
            var open = new Wpf.Ui.Controls.Button { Content = Strings.Get("ConnectedAppsPanel_Open") };
            AutomationProperties.SetName(open, Strings.Format("ConnectedAppsPanel_OpenApp", row.Name));
            if (row.StoreId == FilesPortalStoreId) open.Click += (_, _) => OpenApp(FilesPortalAppId);
            else if (row.Probe == Probe.DeskPal) open.Click += (_, _) => OpenLink("deskpal://open?page=home");
            else open.Click += async (_, _) => await OpenPpmAsync();
            buttons.Children.Add(open);
        }
        grid.Children.Add(buttons);

        var card = new Border { Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 6), CornerRadius = AutomationPortal.Editor.Radius.Card, BorderThickness = new Thickness(1), Child = grid };
        card.SetResourceReference(Border.BackgroundProperty, "DsCardBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "DsStrokeBrush");
        AutomationProperties.SetName(card, row.Name + ": " + ConnectedApps.StatusText(status));
        return card;
    }

    private async Task OpenPpmAsync()
    {
        try { await SiblingApps.OpenPowerPlanManagerAsync(default); }
        catch (Exception ex) when (ex is ActionException or InvalidOperationException)
        { await Prompts.MessageAsync(Window.GetWindow(this), Strings.Get("ConnectedAppsPanel_CouldntOpenPowerPlan"), ex.Message); }
    }

    /// <summary>Starts a packaged app by its app user model id (opens or focuses it).</summary>
    private static void OpenApp(string appUserModelId)
    {
        try
        {
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            psi.ArgumentList.Add(@"shell:AppsFolder\" + appUserModelId);
            Process.Start(psi)?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private static void OpenLink(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}
