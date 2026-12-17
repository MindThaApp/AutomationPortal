using System.Windows;
using System.Windows.Controls;
using AutomationPortal.Actions.Documents;
using AutomationPortal.Ai.Windows;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBox = Wpf.Ui.Controls.TextBox;

namespace AutomationPortal.App.Pages;

/// <summary>Settings › AI: one card per AI provider (key, address, model, Test) and the default provider choice.</summary>
public sealed class AiSettingsPanel : UserControl
{
    private readonly AppHost _host;
    private readonly StackPanel _root = new();
    private readonly HashSet<string> _expanded = new();
    private readonly Dictionary<string, string> _status = new();

    public AiSettingsPanel(AppHost host)
    {
        _host = host;
        Content = _root;
        Rebuild();
        _ = RefreshWindowsAiAsync();
        _ = RefreshHostAsync();
    }

    private AiProviderStore Store => AiProviderStore.For(_host.Services);
    private static Style? Res(string key) => Application.Current.TryFindResource(key) as Style;

    private TextBlock Text(string text, bool secondary = true, double size = 12, FontWeight? weight = null, bool wrap = true)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, FontWeight = weight ?? FontWeights.Normal };
        t.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "DsTextSecondaryBrush" : "DsTextPrimaryBrush");
        return t;
    }

    public void Rebuild()
    {
        _root.Children.Clear();
        var store = Store;
        var defaultId = store.DefaultProviderId;

        _root.Children.Add(Text(Strings.Get("AiSettingsPanel_ChooseWhichAIThe"), wrap: true));
        ((TextBlock)_root.Children[0]).Margin = new Thickness(0, 0, 0, 10);

        var local = AiProviderRegistry.All.Where(p => p.IsLocal && p.Id != AiProviderIds.WindowsAi && p.Id != AiProviderIds.PortalAiHost).ToList();
        foreach (var info in AiProviderRegistry.All.Where(p => !p.IsLocal)) _root.Children.Add(Card(info, store, defaultId));

        var header = Text(Strings.Get("AiSettingsPanel_OnThisPCFree"), false, 14, FontWeights.SemiBold);
        System.Windows.Automation.AutomationProperties.SetHeadingLevel(header, System.Windows.Automation.AutomationHeadingLevel.Level3);
        header.Margin = new Thickness(0, 12, 0, 2);
        _root.Children.Add(header);
        var hint = Text("Windows AI needs nothing to install on a Copilot+ PC. Otherwise install Ollama or LM Studio, start it, and download a model. Then turn it on here. Nothing leaves your PC.");
        hint.Margin = new Thickness(0, 0, 0, 8);
        _root.Children.Add(hint);
        _root.Children.Add(HostCard(store, defaultId));
        if (AiProviderRegistry.Get(AiProviderIds.WindowsAi) is not null) _root.Children.Add(WindowsAiCard(store, defaultId));
        foreach (var info in local) _root.Children.Add(Card(info, store, defaultId));
    }

    // ---- Portal AI Host ----------------------------------------------------------------------------

    private PortalAiHostState? _hostState;
    private string? _hostNote;
    private bool _hostBusy;

    private async Task RefreshHostAsync()
    {
        try { _hostState = await Store.Host.GetStateAsync(); }
        catch (Exception) { _hostState = new PortalAiHostState(PortalAiHostPhase.NotRunning, "Portal AI Host isn't running"); }
        Rebuild();
    }

    private UIElement HostCard(AiProviderStore store, string defaultId)
    {
        var id = AiProviderIds.PortalAiHost;
        var view = AiSettingsPanelStateModel.EvaluateHost(new AiHostCardInput(
            HostState: _hostState,
            Note: _hostNote,
            IsBusy: _hostBusy,
            IsDefault: id == defaultId,
            HasHostToken: store.HasHostToken));
        var name = Strings.Get("AiSettingsPanel_HostName");

        var card = new Border { Style = Res("SurfaceCard"), Margin = new Thickness(0, 0, 0, 6) };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel();
        var nameLine = new WrapPanel();
        nameLine.Children.Add(Text(name, false, 14, FontWeights.SemiBold, wrap: true));
        if (view.ShowDefaultBadge)
        {
            var badge = new Border { CornerRadius = AutomationPortal.Editor.Radius.Card, Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            badge.SetResourceReference(Border.BackgroundProperty, "DsAccentBrush");
            var b = Text(Strings.Get("AiSettingsPanel_DefaultBadge"), false, 11, wrap: false);
            b.SetResourceReference(TextBlock.ForegroundProperty, "DsOnAccentTextBrush");
            badge.Child = b;
            nameLine.Children.Add(badge);
        }
        texts.Children.Add(nameLine);
        texts.Children.Add(Text(view.StatusLine));
        if (view.ShowHint) texts.Children.Add(Text(Strings.Get("AiSettingsPanel_HostHint")));
        grid.Children.Add(texts);

        var narrowHost = ActualWidth > 0 && ActualWidth < 560;
        var right = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = narrowHost ? HorizontalAlignment.Left : HorizontalAlignment.Right, Margin = narrowHost ? new Thickness(0, 8, 0, 0) : new Thickness(8, 0, 0, 0) };
        void Add(string text, Action click, bool primary = false)
        {
            var button = new Button { Content = text, IsEnabled = view.CanRunActions, Margin = new Thickness(0, 2, 8, 2), Appearance = primary ? ControlAppearance.Primary : ControlAppearance.Secondary };
            System.Windows.Automation.AutomationProperties.SetName(button, text + ", " + name);
            button.Click += (_, _) => click();
            right.Children.Add(button);
        }
        if (view.PrimaryActionLabel is not null)
        {
            switch (view.PrimaryAction)
            {
                case AiHostPrimaryAction.InstallHost:
                    Add(view.PrimaryActionLabel, () =>
                    {
                        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(PortalAiHostConstants.StoreUri) { UseShellExecute = true }); }
                        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                    }, primary: true);
                    break;
                case AiHostPrimaryAction.StartHost:
                    Add(view.PrimaryActionLabel, () => _ = HostRunAsync(Strings.Get("GetAiReady_Starting"), () => Store.Host.StartAsync()), primary: true);
                    break;
                case AiHostPrimaryAction.AllowAccess:
                    Add(view.PrimaryActionLabel, () => _ = HostRunAsync(Strings.Get("GetAiReady_Waiting"), async () =>
                    {
                        var session = Store.Host;
                        var result = await session.RequestAccessAsync(typeof(AiSettingsPanel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
                        var after = await session.GetStateAsync();
                        return result.Outcome == PortalAiHostAccessOutcome.Approved ? after : after with { Message = result.Message };
                    }), primary: true);
                    break;
                case AiHostPrimaryAction.UseAsDefault:
                    Add(view.PrimaryActionLabel, () => { Store.Update(c => { c.DefaultProvider = id; c.DefaultChosen = true; }); Rebuild(); }, primary: true);
                    break;
            }
        }
        if (view.ShowForget)
            Add(Strings.Get("AiSettingsPanel_HostForget"), () => _ = HostRunAsync(null, async () => { await Store.Host.ForgetAsync(); return await Store.Host.GetStateAsync(); }));
        if (view.ShowRefresh)
            Add(Strings.Get("AiSettingsPanel_HostRefresh"), () => _ = RefreshHostAsync());
        Grid.SetRow(right, narrowHost ? 1 : 0);
        Grid.SetColumn(right, narrowHost ? 0 : 1);
        Grid.SetColumnSpan(right, narrowHost ? 2 : 1);
        grid.Children.Add(right);
        card.Child = grid;
        return card;
    }

    /// <summary>The Portal AI Host card's status line. This page is Settings › AI itself, so it never names that page.</summary>
    internal static string HostStatus(PortalAiHostState state) => AiSettingsPanelStateModel.HostStatus(state);

    private async Task HostRunAsync(string? progress, Func<Task<PortalAiHostState>> work)
    {
        _hostBusy = true; _hostNote = progress; Rebuild();
        try
        {
            var state = await work();
            _hostState = state;
            _hostNote = state.IsReady || state.Phase is PortalAiHostPhase.NeedsAccess ? null : state.Message;
        }
        catch (Exception ex) { _hostNote = ex.Message; }
        _hostBusy = false; Rebuild();
    }

    // ---- Windows AI (on this PC) -------------------------------------------------------------------

    private readonly WindowsAiProvider _windowsAi = new();
    private AiAvailability? _windowsAiState;
    private string? _windowsAiProgress;
    private bool _windowsAiBusy;

    private async Task RefreshWindowsAiAsync()
    {
        try { _windowsAiState = await _windowsAi.IsAvailableAsync(); }
        catch (Exception) { _windowsAiState = new AiAvailability(false, WindowsAiProvider.NotSupportedReason); }
        Rebuild();
    }

    private UIElement WindowsAiCard(AiProviderStore store, string defaultId)
    {
        var id = AiProviderIds.WindowsAi;
        var settings = store.Get(id);
        var state = _windowsAiState;
        var view = AiSettingsPanelStateModel.EvaluateWindowsAi(new WindowsAiCardInput(
            Availability: state,
            CanGetReady: state is not null && WindowsAiProvider.CanGetReady(state),
            IsEnabled: settings.Enabled,
            IsDefault: id == defaultId,
            DefaultHasSetupProblem: store.SetupProblem(defaultId) is not null,
            ProgressNote: _windowsAiProgress,
            IsBusy: _windowsAiBusy));

        var card = new Border { Style = Res("SurfaceCard"), Margin = new Thickness(0, 0, 0, 6) };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel();
        var nameLine = new WrapPanel();
        nameLine.Children.Add(Text(WindowsAiProvider.Info.Name, false, 14, FontWeights.SemiBold, wrap: true));
        if (view.ShowDefaultBadge || view.ShowSuggestedBadge)
        {
            var badge = new Border { CornerRadius = AutomationPortal.Editor.Radius.Card, Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            badge.SetResourceReference(Border.BackgroundProperty, "DsAccentBrush");
            var b = Text(Strings.Get(view.ShowDefaultBadge ? "AiSettingsPanel_DefaultBadge" : "AiSettingsPanel_SuggestedBadge"), false, 11, wrap: false);
            b.SetResourceReference(TextBlock.ForegroundProperty, "DsOnAccentTextBrush");
            badge.Child = b;
            nameLine.Children.Add(badge);
        }
        texts.Children.Add(nameLine);
        texts.Children.Add(Text(view.StatusLine));
        grid.Children.Add(texts);

        var narrowWinAi = ActualWidth > 0 && ActualWidth < 560;
        var right = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = narrowWinAi ? HorizontalAlignment.Left : HorizontalAlignment.Right, Margin = narrowWinAi ? new Thickness(0, 8, 0, 0) : new Thickness(8, 0, 0, 0) };
        if (view.ShowGetItReady)
        {
            var ready = new Button { Content = Strings.Get("AiSettingsPanel_GetItReady"), IsEnabled = view.CanGetItReady, Margin = new Thickness(0, 0, 8, 0), Appearance = ControlAppearance.Primary };
            ready.Click += async (_, _) =>
            {
                _windowsAiBusy = true;
                _windowsAiProgress = Strings.Get("AiSettingsPanel_WindowsIsGettingOn");
                Rebuild();
                var progress = new Progress<double>(p => { _windowsAiProgress = $"Windows is getting on-device AI ready… {Math.Round(p * 100)}%"; Rebuild(); });
                string? problem;
                try { problem = await _windowsAi.EnsureReadyAsync(progress); }
                catch (Exception ex) { problem = ex.Message; }
                _windowsAiBusy = false;
                _windowsAiProgress = problem;
                await RefreshWindowsAiAsync();
            };
            right.Children.Add(ready);
        }
        if (view.ShowUseAsDefault)
        {
            var make = new Button { Content = Strings.Get("AiSettingsPanel_UseAsDefault"), Margin = new Thickness(0, 0, 8, 0) };
            make.Click += (_, _) => { Store.Update(c => { c.DefaultProvider = id; c.DefaultChosen = true; }); Rebuild(); };
            right.Children.Add(make);
        }
        var toggle = new ToggleSwitch { IsEnabled = view.CanToggle, IsChecked = view.IsToggleChecked, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(toggle, view.CanToggle ? "Turn on " + WindowsAiProvider.Info.Name : WindowsAiProvider.Info.Name + ", not available: " + state?.Reason);
        toggle.Click += (_, _) =>
        {
            var on = toggle.IsChecked == true;
            Store.Update(c =>
            {
                var s = Store.Get(id); s.Enabled = on; c.Providers[id] = s;
                // Free and private: if nothing else is set up yet, it becomes the default the moment it is turned on.
                if (on && Store.SetupProblem(c.DefaultProvider) is not null) c.DefaultProvider = id;
            });
            Rebuild();
        };
        right.Children.Add(toggle);
        Grid.SetRow(right, narrowWinAi ? 1 : 0);
        Grid.SetColumn(right, narrowWinAi ? 0 : 1);
        Grid.SetColumnSpan(right, narrowWinAi ? 2 : 1);
        grid.Children.Add(right);
        card.Child = grid;
        return card;
    }
    /// <summary>The line under a provider's name. Wording for this page: it is already on Settings › AI, so it says what to do, not where.</summary>
    public static string StatusText(AiProviderInfo info, AiProviderSettings settings, bool hasKey, string endpoint, bool ready)
        => AiSettingsPanelStateModel.ProviderStatusText(info, settings, hasKey, endpoint, ready);

    /// <summary>"Claude (Anthropic)" becomes "Claude".</summary>
    public static string ShortName(AiProviderInfo info) => AiSettingsPanelStateModel.ShortName(info);

    private UIElement Card(AiProviderInfo info, AiProviderStore store, string defaultId)
    {
        var id = info.Id;
        var isClaude = id == AiProviderIds.Claude;
        var settings = store.Get(id);
        var problem = store.SetupProblem(id);
        var ready = problem is null;
        var hasKey = store.GetKey(id) is not null;
        var effectiveEndpoint = store.EffectiveEndpoint(id);
        var view = AiSettingsPanelStateModel.EvaluateProvider(new AiProviderCardInput(
            Info: info,
            Settings: settings,
            HasKey: hasKey,
            EffectiveEndpoint: effectiveEndpoint,
            IsReady: ready,
            IsDefault: id == defaultId,
            IsExpanded: _expanded.Contains(id)));

        var card = new Border { Style = Res("SurfaceCard"), Margin = new Thickness(0, 0, 0, 6) };
        var body = new StackPanel();
        card.Child = body;

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new StackPanel();
        var nameLine = new WrapPanel();
        nameLine.Children.Add(Text(info.Name, false, 14, FontWeights.SemiBold, wrap: true));
        if (view.ShowDefaultBadge)
        {
            var badge = new Border { CornerRadius = AutomationPortal.Editor.Radius.Card, Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            badge.SetResourceReference(Border.BackgroundProperty, "DsAccentBrush");
            var b = Text(Strings.Get("AiSettingsPanel_DefaultBadge"), false, 11, wrap: false);
            b.SetResourceReference(TextBlock.ForegroundProperty, "DsOnAccentTextBrush");
            badge.Child = b;
            nameLine.Children.Add(badge);
        }
        title.Children.Add(nameLine);
        title.Children.Add(Text(view.StatusLine));
        head.Children.Add(title);

        var right = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        if (view.ShowToggle)
        {
            var toggle = new ToggleSwitch { IsChecked = view.IsToggleChecked };
            System.Windows.Automation.AutomationProperties.SetName(toggle, "Turn on " + info.Name);
            toggle.Click += (_, _) =>
            {
                var on = toggle.IsChecked == true;
                Store.Update(c => { var s = Store.Get(id); s.Enabled = on; c.Providers[id] = s; });
                if (on) _expanded.Add(id);
                Rebuild();
            };
            right.Children.Add(toggle);
        }
        var expandLabel = view.ExpandLabel;
        var expand = new Button { Content = expandLabel, Margin = new Thickness(8, 2, 0, 2) };
        System.Windows.Automation.AutomationProperties.SetName(expand, $"{expandLabel}, {info.Name}");
        expand.Click += (_, _) => { if (!_expanded.Remove(id)) _expanded.Add(id); Rebuild(); };
        right.Children.Add(expand);
        Grid.SetColumn(right, 1);
        head.Children.Add(right);
        body.Children.Add(head);

        if (!_expanded.Contains(id)) return card;

        var form = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        body.Children.Add(form);
        form.Children.Add(Text(info.Help));

        if (view.ShowKeySection)
        {
            var row = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var key = new Wpf.Ui.Controls.PasswordBox { PlaceholderText = !hasKey ? Strings.Get("AiSettingsPanel_PasteYourKeyHere") : "A key is saved. Paste a new one to replace it." };
            System.Windows.Automation.AutomationProperties.SetName(key, info.Name + " key");
            row.Children.Add(key);
            var buttons = new WrapPanel { Margin = new Thickness(8, 0, 0, 0) };
            var save = new Button { Content = "Save", Appearance = ControlAppearance.Primary };
            System.Windows.Automation.AutomationProperties.SetName(save, $"Save, {info.Name}");
            save.Click += (_, _) =>
            {
                if (key.Password.Trim().Length == 0) return;
                Store.SetKey(id, key.Password);
                if (!isClaude) Store.Update(c => { var s = Store.Get(id); s.Enabled = true; c.Providers[id] = s; });
                _status[id] = Strings.Get("AiSettingsPanel_KeySaved");
                Rebuild();
            };
            buttons.Children.Add(save);
            if (view.ShowRemoveKey)
            {
                var remove = new Button { Content = "Remove", Margin = new Thickness(8, 0, 0, 0) };
                System.Windows.Automation.AutomationProperties.SetName(remove, $"Remove, {info.Name}");
                remove.Click += (_, _) => { Store.SetKey(id, null); _status[id] = Strings.Get("AiSettingsPanel_TheKeyWasRemoved"); Rebuild(); };
                buttons.Children.Add(remove);
            }
            Grid.SetColumn(buttons, 1);
            row.Children.Add(buttons);
            form.Children.Add(row);
        }

        if (view.ShowEndpointSection)
        {
            var box = new TextBox { Text = effectiveEndpoint, PlaceholderText = info.DefaultEndpoint ?? "https://", Margin = new Thickness(0, 10, 0, 0), FlowDirection = FlowDirection.LeftToRight };
            System.Windows.Automation.AutomationProperties.SetName(box, info.Name + " address");
            box.LostFocus += (_, _) => Store.Update(c => { var s = Store.Get(id); s.Endpoint = box.Text.Trim(); c.Providers[id] = s; });
            form.Children.Add(Text("Address", true, 12, FontWeights.SemiBold));
            ((TextBlock)form.Children[^1]).Margin = new Thickness(0, 10, 0, 0);
            box.Margin = new Thickness(0, 4, 0, 0);
            form.Children.Add(box);
        }

        if (view.ShowDeploymentSection)
        {
            var box = new TextBox { Text = settings.Deployment ?? "", PlaceholderText = Strings.Get("AiSettingsPanel_ForExampleGpt4o") };
            System.Windows.Automation.AutomationProperties.SetName(box, "Deployment name");
            box.LostFocus += (_, _) => Store.Update(c => { var s = Store.Get(id); s.Deployment = box.Text.Trim(); c.Providers[id] = s; });
            form.Children.Add(Text(Strings.Get("AiSettingsPanel_DeploymentName"), true, 12, FontWeights.SemiBold));
            ((TextBlock)form.Children[^1]).Margin = new Thickness(0, 10, 0, 4);
            form.Children.Add(box);
        }

        // Model
        form.Children.Add(Text(isClaude ? Strings.Get("AiSettingsPanel_ModelLeaveEmptyTo") : "Model", true, 12, FontWeights.SemiBold));
        ((TextBlock)form.Children[^1]).Margin = new Thickness(0, 10, 0, 4);
        var modelRow = new Grid();
        modelRow.ColumnDefinitions.Add(new ColumnDefinition());
        modelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var model = new System.Windows.Controls.ComboBox { IsEditable = true, Text = settings.Model ?? "" };
        System.Windows.Automation.AutomationProperties.SetName(model, info.Name + " model");
        void SaveModel() => Store.Update(c => { var s = Store.Get(id); s.Model = string.IsNullOrWhiteSpace(model.Text) ? null : model.Text.Trim(); c.Providers[id] = s; });
        model.LostFocus += (_, _) => SaveModel();
        model.SelectionChanged += (_, _) => { if (model.SelectedItem is string) Dispatcher.BeginInvoke(SaveModel); };
        modelRow.Children.Add(model);
        var refresh = new Button { Content = Strings.Get("AiSettingsPanel_FindModels"), Margin = new Thickness(8, 0, 0, 0) };
        var modelNote = Text("");
        refresh.Click += async (_, _) =>
        {
            if (Store.SetupProblem(id) is { } why) { modelNote.Text = why; return; }
            refresh.IsEnabled = false;
            modelNote.Text = Strings.Get("AiSettingsPanel_LookingForModels");
            try
            {
                var models = await Store.ListModelsAsync(id, default, refresh: true);
                model.ItemsSource = models;
                if (string.IsNullOrWhiteSpace(model.Text) && AiProviderStore.SuggestModel(models) is { } suggested) { model.Text = suggested; SaveModel(); }
                modelNote.Text = models.Count == 0 ? "No models found. Download one first." : $"{models.Count} models found.";
            }
            catch (Exception ex) { modelNote.Text = ex is ActionException ? ex.Message : "Couldn't get the list of models. " + ex.Message; }
            finally { refresh.IsEnabled = true; }
        };
        Grid.SetColumn(refresh, 1);
        modelRow.Children.Add(refresh);
        form.Children.Add(modelRow);
        form.Children.Add(modelNote);

        // Test + default
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var test = new Button { Content = "Test", Margin = new Thickness(0, 2, 0, 2) };
        System.Windows.Automation.AutomationProperties.SetName(test, $"Test, {info.Name}");
        var busy = new ProgressRing { IsIndeterminate = true, Width = 16, Height = 16, Visibility = Visibility.Collapsed, Margin = new Thickness(10, 0, 0, 0) };
        var result = Text(_status.GetValueOrDefault(id) ?? "");
        result.VerticalAlignment = VerticalAlignment.Center;
        result.Margin = new Thickness(10, 0, 0, 0);
        test.Click += async (_, _) =>
        {
            test.IsEnabled = false;
            busy.Visibility = Visibility.Visible;
            result.Text = Strings.Get("AiSettingsPanel_Checking");
            try
            {
                var r = await Store.TestConnectionAsync(id);
                _status[id] = result.Text = (r.Ok ? "It works. " : "") + r.Message;
            }
            catch (Exception ex) { result.Text = "Couldn't check. " + ex.Message; }
            finally { test.IsEnabled = true; busy.Visibility = Visibility.Collapsed; }
        };
        actions.Children.Add(test);
        if (view.ShowUseAsDefault)
        {
            var make = new Button { Content = Strings.Get("AiSettingsPanel_UseAsDefault"), Margin = new Thickness(8, 2, 0, 2) };
            System.Windows.Automation.AutomationProperties.SetName(make, $"{Strings.Get("AiSettingsPanel_UseAsDefault")}, {info.Name}");
            make.Click += (_, _) => { Store.Update(c => { c.DefaultProvider = id; c.DefaultChosen = true; }); Rebuild(); };
            actions.Children.Add(make);
        }
        actions.Children.Add(busy);
        actions.Children.Add(result);
        form.Children.Add(actions);
        return card;
    }
}
