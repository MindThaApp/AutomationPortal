using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AutomationPortal.Actions.Documents;
using AutomationPortal.Ai.Windows;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using Wpf.Ui.Controls;

namespace AutomationPortal.App.Dialogs;

/// <summary>
/// "Get AI ready": the one place that offers the ways to get an AI going, in order: Portal AI Host, Windows on-device AI,
/// then the user's own API key. It never asks the host for access until the user presses Allow.
/// </summary>
public sealed class GetAiReadySheet
{
    private readonly AppHost _host;
    private readonly StackPanel _body = new();
    private readonly WindowsAiProvider _windows = new();
    private FlowDialog? _dialog;
    private PortalAiHostState? _hostState;
    private AiAvailability? _windowsState;
    private string? _note;
    private string? _windowsNote;
    private bool _busy;
    private bool _hostOpened;
    private bool _built;
    private RowHandle _hostRow = null!;
    private RowHandle _windowsRow = null!;
    private RowHandle _apiKeyRow = null!;

    private sealed class RowHandle
    {
        public required Border Card;
        public required string Title;
        public required System.Windows.Controls.TextBox StatusText;
        public required Wpf.Ui.Controls.Button ActionButton;
        public GetAiReadyAction CurrentAction;
        public string? LastActionLabel;
    }

    private GetAiReadySheet(AppHost host) { _host = host; }

    private AiProviderStore Store => AiProviderStore.For(_host.Services);

    public static void Show(AppHost host)
    {
        var sheet = new GetAiReadySheet(host);
        // The caption stays empty so the large heading in the body is the only visible title; the window keeps the name.
        sheet._dialog = new FlowDialog(string.Empty, sheet._body, primaryText: null, secondaryText: Strings.Get("GetAiReady_Close"), width: 480);
        sheet._dialog.Title = Strings.Get("GetAiReady_Title");
        sheet.Rebuild();
        _ = sheet._dialog.ShowTopmostAsync(default, host.MainWindow);
        _ = sheet.RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        try { _hostState = await Store.Host.GetStateAsync(); }
        catch (Exception ex) { _hostState = AiSettingsState.HostCheckFailed(ex); }
        if (AiProviderRegistry.Get(AiProviderIds.WindowsAi) is not null)
        {
            try { _windowsState = await _windows.IsAvailableAsync(); }
            catch (Exception) { _windowsState = new AiAvailability(false, WindowsAiProvider.CheckFailedReason); }
        }
        Rebuild();
    }

    private void EnsureBuilt()
    {
        if (_built) return;
        _built = true;

        var heading = Ui.Text(Strings.Get("GetAiReady_Title"), weight: FontWeights.SemiBold);
        heading.SetResourceReference(TextBlock.FontSizeProperty, "DsFontSizeSubtitle");
        heading.Margin = new Thickness(0, 0, 0, 4);
        _body.Children.Add(heading);
        var intro = Ui.Text(Strings.Get("GetAiReady_Intro"), secondary: true, size: 13);
        intro.Margin = new Thickness(0, 0, 0, 12);
        _body.Children.Add(intro);

        _hostRow = CreateRow(Strings.Get("GetAiReady_HostName"));
        _windowsRow = CreateRow(Strings.Get("GetAiReady_WindowsName"));
        _apiKeyRow = CreateRow(Strings.Get("GetAiReady_ApiKeyName"));
        _body.Children.Add(_hostRow.Card);
        _body.Children.Add(_windowsRow.Card);
        _body.Children.Add(_apiKeyRow.Card);
    }

    private void Rebuild()
    {
        EnsureBuilt();

        var presentation = GetAiReadyStateModel.Evaluate(new GetAiReadySnapshot(
            HostState: _hostState,
            WindowsState: _windowsState,
            HostNote: _note,
            WindowsNote: _windowsNote,
            IsBusy: _busy,
            HostOpened: _hostOpened));

        UpdateRow(_hostRow, visible: true, presentation.HostStatusLine, presentation.ShowHostAction,
            presentation.HostAction, presentation.HostActionLabel, presentation.IsHostActionPrimary, _busy);
        UpdateRow(_windowsRow, presentation.ShowWindowsRow, presentation.WindowsStatusLine, presentation.ShowWindowsAction,
            presentation.WindowsAction, presentation.WindowsActionLabel, presentation.IsWindowsActionPrimary, _busy);
        UpdateRow(_apiKeyRow, visible: true, Strings.Get("GetAiReady_ApiKeyAbout"), presentation.ShowApiKeyAction,
            presentation.ApiKeyAction, presentation.ApiKeyActionLabel, presentation.IsApiKeyActionPrimary, isBusy: false);
    }

    private void UpdateRow(RowHandle row, bool visible, string statusLine, bool showAction,
        GetAiReadyAction action, string? actionLabel, bool isPrimary, bool isBusy)
    {
        row.Card.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (row.StatusText.Text != statusLine)
            row.StatusText.Text = statusLine;

        if (showAction && actionLabel is not null)
        {
            row.CurrentAction = action;
            row.ActionButton.Visibility = Visibility.Visible;
            row.ActionButton.IsEnabled = true;
            if (row.LastActionLabel != actionLabel)
            {
                row.LastActionLabel = actionLabel;
                row.ActionButton.Content = actionLabel;
                AutomationProperties.SetName(row.ActionButton, actionLabel + ", " + row.Title);
            }
            var appearance = isPrimary ? ControlAppearance.Primary : ControlAppearance.Secondary;
            if (row.ActionButton.Appearance != appearance)
                row.ActionButton.Appearance = appearance;
        }
        else if (isBusy && row.ActionButton.Visibility == Visibility.Visible)
        {
            row.CurrentAction = GetAiReadyAction.None;
            row.ActionButton.IsEnabled = false;
        }
        else
        {
            row.CurrentAction = GetAiReadyAction.None;
            row.ActionButton.Visibility = Visibility.Collapsed;
        }
    }

    private void Dispatch(GetAiReadyAction action)
    {
        switch (action)
        {
            case GetAiReadyAction.GetHost:
                OpenOutside.Link(PortalAiHostConstants.StoreUri, _dialog);
                break;
            case GetAiReadyAction.StartHost:
                _ = StartAsync();
                break;
            case GetAiReadyAction.OpenHost:
                if (!OpenOutside.Link(PortalAiHostConstants.OpenUri, _dialog)) break;
                _hostOpened = true; _note = null;
                Rebuild();
                break;
            case GetAiReadyAction.CheckAgain:
                _hostState = null; _hostOpened = false; _note = null; _windowsNote = null; Rebuild();
                _ = RefreshAsync();
                break;
            case GetAiReadyAction.AllowHost:
                _ = AllowAsync();
                break;
            case GetAiReadyAction.UseHost:
                Use(AiProviderIds.PortalAiHost);
                break;
            case GetAiReadyAction.PrepareWindowsAi:
                _ = PrepareWindowsAsync();
                break;
            case GetAiReadyAction.UseWindowsAi:
                Use(AiProviderIds.WindowsAi);
                break;
            case GetAiReadyAction.OpenApiKeySettings:
                _dialog?.Close();
                _host.OpenAiSettings();
                break;
        }
    }

    private RowHandle CreateRow(string title)
    {
        var card = new Border { Style = Application.Current.TryFindResource("SurfaceCard") as Style, Margin = new Thickness(0, 0, 0, 8) };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel();
        texts.Children.Add(Ui.Text(title, weight: FontWeights.SemiBold));
        var statusText = Ui.SelectableText("", size: 12, brush: "DsTextSecondaryBrush", isTabStop: false);
        texts.Children.Add(statusText);
        grid.Children.Add(texts);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var button = new Wpf.Ui.Controls.Button { Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
        var row = new RowHandle { Card = card, Title = title, StatusText = statusText, ActionButton = button };
        button.Click += (_, _) => { if (row.ActionButton.IsEnabled && row.CurrentAction != GetAiReadyAction.None) Dispatch(row.CurrentAction); };
        right.Children.Add(button);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        card.Child = grid;
        return row;
    }

    private async Task StartAsync()
    {
        _busy = true; _note = Strings.Get("GetAiReady_Starting"); Rebuild();
        try { _hostState = await Store.Host.StartAsync(); }
        catch (Exception ex) { _hostState = AiSettingsState.HostCheckFailed(ex); }
        _busy = false; _note = null; Rebuild();
    }

    private async Task AllowAsync()
    {
        _busy = true; _note = Strings.Get("GetAiReady_Waiting"); Rebuild();
        try
        {
            var session = Store.Host;
            var result = await session.RequestAccessAsync(typeof(GetAiReadySheet).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
            _hostState = await session.GetStateAsync();
            _note = result.Outcome == PortalAiHostAccessOutcome.Approved ? null : result.Message;
        }
        catch (Exception ex) { _note = ex.Message; }
        _busy = false; Rebuild();
    }

    private async Task PrepareWindowsAsync()
    {
        _busy = true; _windowsNote = null; Rebuild();
        string? problem;
        try { problem = await _windows.EnsureReadyAsync(); }
        catch (Exception ex) { problem = ex.Message; }
        try { _windowsState = await _windows.IsAvailableAsync(); }
        catch (Exception) { _windowsState = new AiAvailability(false, WindowsAiProvider.CheckFailedReason); }
        _busy = false; _windowsNote = problem; Rebuild();
    }

    /// <summary>Makes the provider the default and closes the sheet.</summary>
    private void Use(string id)
    {
        Store.Update(c =>
        {
            var s = Store.Get(id);
            s.Enabled = true;
            c.Providers[id] = s;
            c.DefaultProvider = id;
            c.DefaultChosen = true;
        });
        _dialog?.Close();
    }
}
