using System.Windows;
using System.Windows.Controls;
using AutomationPortal.Actions.Documents;
using AutomationPortal.Ai.Windows;
using AutomationPortal.App.Infrastructure;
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
        var secrets = _host.Secrets as DpapiSecretStore;
        if (AiSettingsState.EvaluateKeys(store.KeysReadOnlyReason, secrets?.CanStartAgain == true, secrets?.HasLastGoodKeys == true) is { } keys) _root.Children.Add(KeysNotice(keys));
        else if (_keysNote is { } note) _root.Children.Add(Note(note));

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

    // ---- saved keys that can't be used ---------------------------------------------------------------

    private string? _keysNote;

    private static System.Windows.Controls.TextBox Note(string text)
    {
        var t = new System.Windows.Controls.TextBox
        {
            Text = text, IsReadOnly = true, IsTabStop = false, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent,
            Padding = new Thickness(0), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 10),
        };
        t.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "DsTextPrimaryBrush");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(t, System.Windows.Automation.AutomationLiveSetting.Polite);
        System.Windows.Automation.AutomationProperties.SetName(t, text);
        return t;
    }

    /// <summary>One card above the providers: why keys can't be saved, and "Start again" when that is the only way on.</summary>
    private UIElement KeysNotice(KeysNoticeModel model)
    {
        var card = new Border { Style = Res("SurfaceCard"), Margin = new Thickness(0, 0, 0, 10) };
        card.SetResourceReference(Border.BackgroundProperty, "DsCautionBackgroundBrush");
        var body = new StackPanel();
        var text = Note(model.StatusLine);
        body.Children.Add(text);
        var actions = new WrapPanel();
        if (model.ShowLastGood)
        {
            var good = new Button { Content = Strings.Get("AiSettingsPanel_LastGood"), Appearance = ControlAppearance.Primary, Margin = new Thickness(0, 0, 8, 4), ToolTip = Strings.Get("AiSettingsPanel_LastGood_Tip") };
            System.Windows.Automation.AutomationProperties.SetName(good, Strings.Get("AiSettingsPanel_LastGood"));
            System.Windows.Automation.AutomationProperties.SetHelpText(good, Strings.Get("AiSettingsPanel_LastGood_Tip"));
            good.Click += (_, _) => _ = UseLastGoodAsync();
            actions.Children.Add(good);
        }
        if (model.ShowStartAgain)
        {
            var again = new Button { Content = Strings.Get("AiSettingsPanel_StartAgain"), HorizontalAlignment = HorizontalAlignment.Left, ToolTip = Strings.Get("AiSettingsPanel_StartAgain_Tip") };
            System.Windows.Automation.AutomationProperties.SetName(again, Strings.Get("AiSettingsPanel_StartAgain"));
            System.Windows.Automation.AutomationProperties.SetHelpText(again, Strings.Get("AiSettingsPanel_StartAgain_Tip"));
            again.Click += (_, _) => _ = StartAgainAsync();
            actions.Children.Add(again);
            body.Children.Add(actions);
        }
        else text.Margin = new Thickness(0);
        card.Child = body;
        return card;
    }

    /// <summary>Loses at most the last change, and keeps the file that can't be opened, so it needs no question.</summary>
    private async Task UseLastGoodAsync()
    {
        if (_host.Secrets is not DpapiSecretStore secrets) return;
        try { _keysNote = Strings.Format("AiSettingsPanel_LastGood_Done", secrets.UseLastGoodKeys()); }
        catch (LibraryException ex) { await Dialogs.Prompts.MessageAsync(Window.GetWindow(this), Strings.Get("AiSettingsPanel_LastGood"), ex.Message); }
        await RefreshHostAsync();
    }

    /// <summary>Only after the person read what is lost and chose it; Cancel is the default button.</summary>
    private async Task StartAgainAsync()
    {
        if (_host.Secrets is not DpapiSecretStore secrets) return;
        var owner = Window.GetWindow(this);
        if (!await Dialogs.Prompts.ConfirmAsync(owner, Strings.Get("AiSettingsPanel_StartAgain_Title"), Strings.Get("AiSettingsPanel_StartAgain_Message") + "\n\n" + Strings.Get("AiSettingsPanel_StartAgain_Work"),
                Strings.Get("AiSettingsPanel_StartAgain_Ok"), danger: true, cancelIsDefault: true)) return;
        try { _keysNote = Strings.Format("AiSettingsPanel_StartAgain_Done", secrets.StartAgain()); }
        catch (LibraryException ex) { await Dialogs.Prompts.MessageAsync(owner, Strings.Get("AiSettingsPanel_StartAgain_Title"), ex.Message); }
        await RefreshHostAsync();
    }

    // ---- Portal AI Host ----------------------------------------------------------------------------

    private PortalAiHostState? _hostState;
    private string? _hostNote;
    private bool _hostBusy;

    private async Task RefreshHostAsync()
    {
        try { _hostState = await Store.Host.GetStateAsync(); }
        catch (Exception ex) { _hostState = AiSettingsState.HostCheckFailed(ex); }
        if (!_hostBusy) _hostNote = null;   // it was about the state before this look
        Rebuild();
    }

    private UIElement HostCard(AiProviderStore store, string defaultId)
    {
        var id = AiProviderIds.PortalAiHost;
        var model = AiSettingsState.EvaluateHost(_hostState, id == defaultId, store.HasHostToken, _hostBusy, _hostNote, store.KeysReadOnlyReason);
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
        if (id == defaultId)
        {
            var badge = new Border { CornerRadius = AutomationPortal.Editor.Radius.Card, Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            badge.SetResourceReference(Border.BackgroundProperty, "DsAccentBrush");
            var b = Text(Strings.Get("AiSettingsPanel_DefaultBadge"), false, 11, wrap: false);
            b.SetResourceReference(TextBlock.ForegroundProperty, "DsOnAccentTextBrush");
            badge.Child = b;
            nameLine.Children.Add(badge);
        }
        texts.Children.Add(nameLine);
        texts.Children.Add(Text(model.StatusLine));
        if (model.ShowHint) texts.Children.Add(Text(Strings.Get("AiSettingsPanel_HostHint")));
        grid.Children.Add(texts);

        var narrowHost = ActualWidth > 0 && ActualWidth < 560;
        var right = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = narrowHost ? HorizontalAlignment.Left : HorizontalAlignment.Right, Margin = narrowHost ? new Thickness(0, 8, 0, 0) : new Thickness(8, 0, 0, 0) };
        void Add(string text, Action click, bool primary = false, bool enabled = true)
        {
            var button = new Button { Content = text, IsEnabled = enabled, Margin = new Thickness(0, 2, 8, 2), Appearance = primary ? ControlAppearance.Primary : ControlAppearance.Secondary };
            System.Windows.Automation.AutomationProperties.SetName(button, text + ", " + name);
            if (!enabled && model.DisabledReason is not null)
            {
                button.ToolTip = model.DisabledReason;
                System.Windows.Automation.AutomationProperties.SetHelpText(button, model.DisabledReason);
            }
            button.Click += (_, _) => click();
            right.Children.Add(button);
        }
        if (model.PrimaryAction != HostPrimaryAction.None && model.PrimaryLabel is not null)
        {
            switch (model.PrimaryAction)
            {
                case HostPrimaryAction.Get:
                    Add(model.PrimaryLabel, () => OpenOutside.Link(PortalAiHostConstants.StoreUri, Window.GetWindow(this)), primary: true, enabled: model.PrimaryEnabled);
                    break;
                case HostPrimaryAction.Open:
                    Add(model.PrimaryLabel, () => OpenOutside.Link(PortalAiHostConstants.StartUri, Window.GetWindow(this)), primary: true, enabled: model.PrimaryEnabled);
                    break;
                case HostPrimaryAction.Start:
                    Add(model.PrimaryLabel, () => _ = HostRunAsync(Strings.Get("GetAiReady_Starting"), () => Store.Host.StartAsync()), primary: true, enabled: model.PrimaryEnabled);
                    break;
                case HostPrimaryAction.Allow:
                    Add(model.PrimaryLabel, () => _ = HostRunAsync(Strings.Get("GetAiReady_Waiting"), async () =>
                    {
                        var session = Store.Host;
                        var result = await session.RequestAccessAsync(typeof(AiSettingsPanel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
                        var after = await session.GetStateAsync();
                        return result.Outcome == PortalAiHostAccessOutcome.Approved ? after : after with { Message = result.Message };
                    }), primary: true, enabled: model.PrimaryEnabled);
                    break;
                case HostPrimaryAction.UseAsDefault:
                    Add(model.PrimaryLabel, () => { Store.Update(c => { c.DefaultProvider = id; c.DefaultChosen = true; }); Rebuild(); }, primary: true, enabled: model.PrimaryEnabled);
                    break;
            }
        }
        if (model.ShowForget)
            Add(Strings.Get("AiSettingsPanel_HostForget"), () => _ = HostRunAsync(null, async () => { await Store.Host.ForgetAsync(); return await Store.Host.GetStateAsync(); }), enabled: model.SecondaryEnabled);
        if (model.ShowRefresh)
            Add(Strings.Get("AiSettingsPanel_HostRefresh"), () => _ = RefreshHostAsync(), enabled: model.SecondaryEnabled);
        Grid.SetRow(right, narrowHost ? 1 : 0);
        Grid.SetColumn(right, narrowHost ? 0 : 1);
        Grid.SetColumnSpan(right, narrowHost ? 2 : 1);
        grid.Children.Add(right);
        card.Child = grid;
        return card;
    }

    /// <summary>The Portal AI Host card's status line. This page is Settings › AI itself, so it never names that page.</summary>
    internal static string HostStatus(PortalAiHostState state) => AiSettingsState.HostStatus(state);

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
        catch (Exception) { _windowsAiState = new AiAvailability(false, WindowsAiProvider.CheckFailedReason); }
        Rebuild();
    }

    private UIElement WindowsAiCard(AiProviderStore store, string defaultId)
    {
        var id = AiProviderIds.WindowsAi;
        var settings = store.Get(id);
        var model = AiSettingsState.EvaluateWindowsAi(
            _windowsAiState,
            settings.Enabled,
            id == defaultId,
            store.SetupProblem(defaultId) is not null,
            _windowsAiBusy,
            _windowsAiProgress);

        var card = new Border { Style = Res("SurfaceCard"), Margin = new Thickness(0, 0, 0, 6) };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel();
        var nameLine = new WrapPanel();
        nameLine.Children.Add(Text(WindowsAiProvider.Info.Name, false, 14, FontWeights.SemiBold, wrap: true));
        if (model.ShowDefaultBadge || model.ShowSuggestedBadge)
        {
            var badge = new Border { CornerRadius = AutomationPortal.Editor.Radius.Card, Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            badge.SetResourceReference(Border.BackgroundProperty, "DsAccentBrush");
            var b = Text(Strings.Get(model.ShowDefaultBadge ? "AiSettingsPanel_DefaultBadge" : "AiSettingsPanel_SuggestedBadge"), false, 11, wrap: false);
            b.SetResourceReference(TextBlock.ForegroundProperty, "DsOnAccentTextBrush");
            badge.Child = b;
            nameLine.Children.Add(badge);
        }
        texts.Children.Add(nameLine);
        texts.Children.Add(Text(model.StatusLine));
        grid.Children.Add(texts);

        var narrowWinAi = ActualWidth > 0 && ActualWidth < 560;
        var right = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = narrowWinAi ? HorizontalAlignment.Left : HorizontalAlignment.Right, Margin = narrowWinAi ? new Thickness(0, 8, 0, 0) : new Thickness(8, 0, 0, 0) };
        if (model.PrimaryAction == WindowsAiPrimaryAction.GetItReady && model.PrimaryLabel is not null)
        {
            var ready = new Button { Content = model.PrimaryLabel, IsEnabled = model.PrimaryEnabled, Margin = new Thickness(0, 0, 8, 0), Appearance = ControlAppearance.Primary };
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
        if (model.PrimaryAction == WindowsAiPrimaryAction.UseAsDefault && model.PrimaryLabel is not null)
        {
            var make = new Button { Content = model.PrimaryLabel, IsEnabled = model.PrimaryEnabled, Margin = new Thickness(0, 0, 8, 0) };
            make.Click += (_, _) => { Store.Update(c => { c.DefaultProvider = id; c.DefaultChosen = true; }); Rebuild(); };
            right.Children.Add(make);
        }
        var toggle = new ToggleSwitch { IsEnabled = model.ToggleEnabled, IsChecked = model.ToggleChecked, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(toggle, model.ToggleEnabled ? "Turn on " + WindowsAiProvider.Info.Name : WindowsAiProvider.Info.Name + ", " + model.ToggleDisabledReason);
        if (!model.ToggleEnabled && model.ToggleDisabledReason is not null)
        {
            toggle.ToolTip = model.ToggleDisabledReason;
            System.Windows.Automation.AutomationProperties.SetHelpText(toggle, model.ToggleDisabledReason);
        }
        toggle.Click += (_, _) =>
        {
            var on = toggle.IsChecked == true;
            Store.Update(c =>
            {
                var s = Store.Get(id); s.Enabled = on; c.Providers[id] = s;
                // Free and private: if nothing else is set up yet, it becomes the default the moment it is turned on.
                // Not when the keys just can't be read: the default may be set up fine.
                if (on && Store.KeyProblem(c.DefaultProvider) is null && Store.SetupProblem(c.DefaultProvider) is not null) c.DefaultProvider = id;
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
    public static string StatusText(AiProviderInfo info, AiProviderSettings settings, bool hasKey, string endpoint, bool ready) =>
        AiSettingsState.EvaluateProvider(info, settings, hasKey, endpoint, ready, isDefault: false).StatusLine;

    /// <summary>"Claude (Anthropic)" becomes "Claude".</summary>
    public static string ShortName(AiProviderInfo info) => AiSettingsState.ShortName(info);

    private UIElement Card(AiProviderInfo info, AiProviderStore store, string defaultId)
    {
        var id = info.Id;
        var isClaude = id == AiProviderIds.Claude;
        var settings = store.Get(id);
        var problem = store.SetupProblem(id);
        var ready = problem is null;
        var cardModel = AiSettingsState.EvaluateProvider(info, settings, store.HasKey(id), store.EffectiveEndpoint(id), ready, id == defaultId, store.KeyProblem(id));

        var card = new Border { Style = Res("SurfaceCard"), Margin = new Thickness(0, 0, 0, 6) };
        var body = new StackPanel();
        card.Child = body;

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new StackPanel();
        var nameLine = new WrapPanel();
        nameLine.Children.Add(Text(info.Name, false, 14, FontWeights.SemiBold, wrap: true));
        if (id == defaultId)
        {
            var badge = new Border { CornerRadius = AutomationPortal.Editor.Radius.Card, Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            badge.SetResourceReference(Border.BackgroundProperty, "DsAccentBrush");
            var b = Text(Strings.Get("AiSettingsPanel_DefaultBadge"), false, 11, wrap: false);
            b.SetResourceReference(TextBlock.ForegroundProperty, "DsOnAccentTextBrush");
            badge.Child = b;
            nameLine.Children.Add(badge);
        }
        title.Children.Add(nameLine);
        title.Children.Add(Text(cardModel.StatusLine));
        head.Children.Add(title);

        var right = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        if (!isClaude)
        {
            var toggle = new ToggleSwitch { IsChecked = settings.Enabled };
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
        var expandLabel = _expanded.Contains(id) ? "Hide" : "Set up";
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

        // While keys can't be saved, the card at the top says why; a key box here couldn't work.
        if ((info.NeedsKey || info.OptionalKey) && store.KeysReadOnlyReason is null)
        {
            var row = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var key = new Wpf.Ui.Controls.PasswordBox { PlaceholderText = !store.HasKey(id) ? Strings.Get("AiSettingsPanel_PasteYourKeyHere") : "A key is saved. Paste a new one to replace it." };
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
            if (store.HasKey(id))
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

        if (info.NeedsEndpoint || info.IsLocal)
        {
            var box = new TextBox { Text = store.EffectiveEndpoint(id), PlaceholderText = info.DefaultEndpoint ?? "https://", Margin = new Thickness(0, 10, 0, 0), FlowDirection = FlowDirection.LeftToRight };
            System.Windows.Automation.AutomationProperties.SetName(box, info.Name + " address");
            box.LostFocus += (_, _) => Store.Update(c => { var s = Store.Get(id); s.Endpoint = box.Text.Trim(); c.Providers[id] = s; });
            form.Children.Add(Text("Address", true, 12, FontWeights.SemiBold));
            ((TextBlock)form.Children[^1]).Margin = new Thickness(0, 10, 0, 0);
            box.Margin = new Thickness(0, 4, 0, 0);
            form.Children.Add(box);
        }

        if (info.UsesDeployment)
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
        var refresh = new Button { Content = Strings.Get("AiSettingsPanel_FindModels"), IsEnabled = cardModel.CanFindModels, Margin = new Thickness(8, 0, 0, 0) };
        if (!cardModel.CanFindModels && cardModel.DisabledReason is not null)
        {
            refresh.ToolTip = cardModel.DisabledReason;
            System.Windows.Automation.AutomationProperties.SetHelpText(refresh, cardModel.DisabledReason);
        }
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
        var test = new Button { Content = "Test", IsEnabled = cardModel.CanTest, Margin = new Thickness(0, 2, 0, 2) };
        System.Windows.Automation.AutomationProperties.SetName(test, $"Test, {info.Name}");
        if (!cardModel.CanTest && cardModel.DisabledReason is not null)
        {
            test.ToolTip = cardModel.DisabledReason;
            System.Windows.Automation.AutomationProperties.SetHelpText(test, cardModel.DisabledReason);
        }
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
        if (cardModel.ShowUseAsDefault)
        {
            var make = new Button { Content = Strings.Get("AiSettingsPanel_UseAsDefault"), IsEnabled = cardModel.CanUseAsDefault, Margin = new Thickness(8, 2, 0, 2) };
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
