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
    private readonly Dictionary<string, ProviderCardHandle> _providerCards = new();
    private bool _built;

    private StackPanel _noticeHost = null!;
    private KeysNoticeHandle? _keysNotice;
    private System.Windows.Controls.TextBox? _keysNoteBox;
    private HostCardHandle? _hostCard;
    private WindowsAiCardHandle? _windowsAiCard;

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

    private void EnsureBuilt()
    {
        if (_built) return;
        _built = true;

        var intro = Text(Strings.Get("AiSettingsPanel_ChooseWhichAIThe"), wrap: true);
        intro.Margin = new Thickness(0, 0, 0, 10);
        _root.Children.Add(intro);

        _noticeHost = new StackPanel();
        _root.Children.Add(_noticeHost);

        var local = AiProviderRegistry.All.Where(p => p.IsLocal && p.Id != AiProviderIds.WindowsAi && p.Id != AiProviderIds.PortalAiHost).ToList();
        foreach (var info in AiProviderRegistry.All.Where(p => !p.IsLocal))
        {
            var handle = CreateProviderCard(info);
            _providerCards[info.Id] = handle;
            _root.Children.Add(handle.Card);
        }

        var header = Text(Strings.Get("AiSettingsPanel_OnThisPCFree"), false, 14, FontWeights.SemiBold);
        System.Windows.Automation.AutomationProperties.SetHeadingLevel(header, System.Windows.Automation.AutomationHeadingLevel.Level3);
        header.Margin = new Thickness(0, 12, 0, 2);
        _root.Children.Add(header);
        var hint = Text("Windows AI needs nothing to install on a Copilot+ PC. Otherwise install Ollama or LM Studio, start it, and download a model. Then turn it on here. Nothing leaves your PC.");
        hint.Margin = new Thickness(0, 0, 0, 8);
        _root.Children.Add(hint);

        _hostCard = CreateHostCard();
        _root.Children.Add(_hostCard.Card);

        if (AiProviderRegistry.Get(AiProviderIds.WindowsAi) is not null)
        {
            _windowsAiCard = CreateWindowsAiCard();
            _root.Children.Add(_windowsAiCard.Card);
        }

        foreach (var info in local)
        {
            var handle = CreateProviderCard(info);
            _providerCards[info.Id] = handle;
            _root.Children.Add(handle.Card);
        }
    }

    public void Rebuild()
    {
        EnsureBuilt();
        var store = Store;
        var defaultId = store.DefaultProviderId;

        UpdateNotice(store);
        UpdateHostCard(store, defaultId);
        UpdateWindowsAiCard(store, defaultId);
        foreach (var handle in _providerCards.Values)
            UpdateProviderCard(handle, store, defaultId);
    }

    // ---- saved keys that can't be used ---------------------------------------------------------------

    private string? _keysNote;

    private sealed class KeysNoticeHandle
    {
        public required Border Card;
        public required System.Windows.Controls.TextBox Text;
        public required WrapPanel Actions;
        public required Button LastGoodButton;
        public required Button StartAgainButton;
    }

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

    private void UpdateNotice(AiProviderStore store)
    {
        var secrets = _host.Secrets as DpapiSecretStore;
        var keys = AiSettingsState.EvaluateKeys(store.KeysReadOnlyReason, secrets?.CanStartAgain == true, secrets?.HasLastGoodKeys == true);

        if (keys is not null)
        {
            if (_keysNoteBox is not null) _keysNoteBox.Visibility = Visibility.Collapsed;
            if (_keysNotice is null)
            {
                _keysNotice = CreateKeysNotice();
                _noticeHost.Children.Add(_keysNotice.Card);
            }
            _keysNotice.Card.Visibility = Visibility.Visible;
            if (_keysNotice.Text.Text != keys.StatusLine)
            {
                _keysNotice.Text.Text = keys.StatusLine;
                System.Windows.Automation.AutomationProperties.SetName(_keysNotice.Text, keys.StatusLine);
            }
            _keysNotice.LastGoodButton.Visibility = keys.ShowLastGood ? Visibility.Visible : Visibility.Collapsed;
            _keysNotice.StartAgainButton.Visibility = keys.ShowStartAgain ? Visibility.Visible : Visibility.Collapsed;
            _keysNotice.Actions.Visibility = keys.ShowLastGood || keys.ShowStartAgain ? Visibility.Visible : Visibility.Collapsed;
            _keysNotice.Text.Margin = keys.ShowStartAgain ? new Thickness(0, 0, 0, 10) : new Thickness(0);
            return;
        }

        if (_keysNotice is not null) _keysNotice.Card.Visibility = Visibility.Collapsed;
        if (_keysNote is { } note)
        {
            if (_keysNoteBox is null)
            {
                _keysNoteBox = Note(note);
                _noticeHost.Children.Add(_keysNoteBox);
            }
            else if (_keysNoteBox.Text != note)
            {
                _keysNoteBox.Text = note;
                System.Windows.Automation.AutomationProperties.SetName(_keysNoteBox, note);
            }
            _keysNoteBox.Visibility = Visibility.Visible;
        }
        else if (_keysNoteBox is not null)
        {
            _keysNoteBox.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>One card above the providers: why keys can't be saved, and "Start again" when that is the only way on.</summary>
    private KeysNoticeHandle CreateKeysNotice()
    {
        var card = new Border { Style = Res("SurfaceCard"), Margin = new Thickness(0, 0, 0, 10) };
        card.SetResourceReference(Border.BackgroundProperty, "DsCautionBackgroundBrush");
        var body = new StackPanel();
        var text = Note("");
        body.Children.Add(text);
        var actions = new WrapPanel();

        var good = new Button { Content = Strings.Get("AiSettingsPanel_LastGood"), Appearance = ControlAppearance.Primary, Margin = new Thickness(0, 0, 8, 4), ToolTip = Strings.Get("AiSettingsPanel_LastGood_Tip") };
        System.Windows.Automation.AutomationProperties.SetName(good, Strings.Get("AiSettingsPanel_LastGood"));
        System.Windows.Automation.AutomationProperties.SetHelpText(good, Strings.Get("AiSettingsPanel_LastGood_Tip"));
        good.Click += (_, _) => _ = UseLastGoodAsync();
        actions.Children.Add(good);

        var again = new Button { Content = Strings.Get("AiSettingsPanel_StartAgain"), HorizontalAlignment = HorizontalAlignment.Left, ToolTip = Strings.Get("AiSettingsPanel_StartAgain_Tip") };
        System.Windows.Automation.AutomationProperties.SetName(again, Strings.Get("AiSettingsPanel_StartAgain"));
        System.Windows.Automation.AutomationProperties.SetHelpText(again, Strings.Get("AiSettingsPanel_StartAgain_Tip"));
        again.Click += (_, _) => _ = StartAgainAsync();
        actions.Children.Add(again);

        body.Children.Add(actions);
        card.Child = body;
        return new KeysNoticeHandle { Card = card, Text = text, Actions = actions, LastGoodButton = good, StartAgainButton = again };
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

    private sealed class HostCardHandle
    {
        public required Border Card;
        public required Border DefaultBadge;
        public required System.Windows.Controls.TextBox StatusText;
        public required TextBlock HintText;
        public required WrapPanel RightPanel;
        public required Button PrimaryButton;
        public required Button ForgetButton;
        public required Button RefreshButton;
        public HostPrimaryAction PrimaryAction;
    }

    private async Task RefreshHostAsync()
    {
        try { _hostState = await Store.Host.GetStateAsync(); }
        catch (Exception ex) { _hostState = AiSettingsState.HostCheckFailed(ex); }
        if (!_hostBusy) _hostNote = null;   // it was about the state before this look
        Rebuild();
    }

    private HostCardHandle CreateHostCard()
    {
        var id = AiProviderIds.PortalAiHost;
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

        var badge = new Border { CornerRadius = AutomationPortal.Editor.Radius.Card, Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        badge.SetResourceReference(Border.BackgroundProperty, "DsAccentBrush");
        var b = Text(Strings.Get("AiSettingsPanel_DefaultBadge"), false, 11, wrap: false);
        b.SetResourceReference(TextBlock.ForegroundProperty, "DsOnAccentTextBrush");
        badge.Child = b;
        nameLine.Children.Add(badge);

        texts.Children.Add(nameLine);
        var statusText = Ui.SelectableText("", size: 12, brush: "DsTextSecondaryBrush", isTabStop: false);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(statusText, System.Windows.Automation.AutomationLiveSetting.Polite);
        texts.Children.Add(statusText);
        var hintText = Text(Strings.Get("AiSettingsPanel_HostHint"));
        texts.Children.Add(hintText);
        grid.Children.Add(texts);

        var right = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };

        var primaryButton = new Button { Margin = new Thickness(0, 2, 8, 2), Appearance = ControlAppearance.Primary, Visibility = Visibility.Collapsed };
        var handle = new HostCardHandle
        {
            Card = card,
            DefaultBadge = badge,
            StatusText = statusText,
            HintText = hintText,
            RightPanel = right,
            PrimaryButton = primaryButton,
            ForgetButton = new Button { Content = Strings.Get("AiSettingsPanel_HostForget"), Margin = new Thickness(0, 2, 8, 2), Appearance = ControlAppearance.Secondary, Visibility = Visibility.Collapsed },
            RefreshButton = new Button { Content = Strings.Get("AiSettingsPanel_HostRefresh"), Margin = new Thickness(0, 2, 8, 2), Appearance = ControlAppearance.Secondary, Visibility = Visibility.Collapsed },
        };

        System.Windows.Automation.AutomationProperties.SetName(handle.ForgetButton, Strings.Get("AiSettingsPanel_HostForget") + ", " + name);
        handle.ForgetButton.Click += (_, _) => _ = HostRunAsync(null, async () => { await Store.Host.ForgetAsync(); return await Store.Host.GetStateAsync(); });

        System.Windows.Automation.AutomationProperties.SetName(handle.RefreshButton, Strings.Get("AiSettingsPanel_HostRefresh") + ", " + name);
        handle.RefreshButton.Click += (_, _) => _ = RefreshHostAsync();

        primaryButton.Click += (_, _) =>
        {
            switch (handle.PrimaryAction)
            {
                case HostPrimaryAction.Get:
                    OpenOutside.Link(PortalAiHostConstants.StoreUri, Window.GetWindow(this));
                    break;
                case HostPrimaryAction.Open:
                    OpenOutside.Link(PortalAiHostConstants.OpenUri, Window.GetWindow(this));
                    break;
                case HostPrimaryAction.Start:
                    _ = HostRunAsync(Strings.Get("GetAiReady_Starting"), () => Store.Host.StartAsync());
                    break;
                case HostPrimaryAction.Allow:
                    _ = HostRunAsync(Strings.Get("GetAiReady_Waiting"), async () =>
                    {
                        var session = Store.Host;
                        var result = await session.RequestAccessAsync(typeof(AiSettingsPanel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
                        var after = await session.GetStateAsync();
                        return result.Outcome == PortalAiHostAccessOutcome.Approved ? after : after with { Message = result.Message };
                    });
                    break;
                case HostPrimaryAction.UseAsDefault:
                    Store.Update(c => { c.DefaultProvider = id; c.DefaultChosen = true; });
                    Rebuild();
                    break;
            }
        };

        right.Children.Add(handle.PrimaryButton);
        right.Children.Add(handle.ForgetButton);
        right.Children.Add(handle.RefreshButton);
        grid.Children.Add(right);
        card.Child = grid;
        return handle;
    }

    private void UpdateHostCard(AiProviderStore store, string defaultId)
    {
        if (_hostCard is null) return;
        var id = AiProviderIds.PortalAiHost;
        var model = AiSettingsState.EvaluateHost(_hostState, id == defaultId, store.HasHostToken, _hostBusy, _hostNote, store.KeysReadOnlyReason);
        var name = Strings.Get("AiSettingsPanel_HostName");

        _hostCard.DefaultBadge.Visibility = id == defaultId ? Visibility.Visible : Visibility.Collapsed;
        _hostCard.StatusText.Text = model.StatusLine;
        _hostCard.HintText.Visibility = model.ShowHint ? Visibility.Visible : Visibility.Collapsed;

        _hostCard.PrimaryAction = model.PrimaryAction;
        if (model.PrimaryAction != HostPrimaryAction.None && model.PrimaryLabel is not null)
        {
            _hostCard.PrimaryButton.Visibility = Visibility.Visible;
            _hostCard.PrimaryButton.Content = model.PrimaryLabel;
            _hostCard.PrimaryButton.IsEnabled = model.PrimaryEnabled;
            System.Windows.Automation.AutomationProperties.SetName(_hostCard.PrimaryButton, model.PrimaryLabel + ", " + name);
            ApplyDisabledReason(_hostCard.PrimaryButton, !model.PrimaryEnabled ? model.DisabledReason : null);
        }
        else
        {
            _hostCard.PrimaryButton.Visibility = Visibility.Collapsed;
        }

        _hostCard.ForgetButton.Visibility = model.ShowForget ? Visibility.Visible : Visibility.Collapsed;
        _hostCard.ForgetButton.IsEnabled = model.SecondaryEnabled;
        ApplyDisabledReason(_hostCard.ForgetButton, !model.SecondaryEnabled ? model.DisabledReason : null);

        _hostCard.RefreshButton.Visibility = model.ShowRefresh ? Visibility.Visible : Visibility.Collapsed;
        _hostCard.RefreshButton.IsEnabled = model.SecondaryEnabled;
        ApplyDisabledReason(_hostCard.RefreshButton, !model.SecondaryEnabled ? model.DisabledReason : null);

        ApplyNarrowLayout(_hostCard.RightPanel);
    }

    private void ApplyNarrowLayout(WrapPanel right)
    {
        var narrow = ActualWidth > 0 && ActualWidth < 560;
        right.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        right.Margin = narrow ? new Thickness(0, 8, 0, 0) : new Thickness(8, 0, 0, 0);
        Grid.SetRow(right, narrow ? 1 : 0);
        Grid.SetColumn(right, narrow ? 0 : 1);
        Grid.SetColumnSpan(right, narrow ? 2 : 1);
    }

    private static void ApplyDisabledReason(FrameworkElement element, string? reason)
    {
        element.ToolTip = reason;
        System.Windows.Automation.AutomationProperties.SetHelpText(element, reason ?? string.Empty);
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

    private sealed class WindowsAiCardHandle
    {
        public required Border Card;
        public required Border Badge;
        public required TextBlock BadgeText;
        public required System.Windows.Controls.TextBox StatusText;
        public required WrapPanel RightPanel;
        public required Button ReadyButton;
        public required Button DefaultButton;
        public required ToggleSwitch Toggle;
    }

    private async Task RefreshWindowsAiAsync()
    {
        try { _windowsAiState = await _windowsAi.IsAvailableAsync(); }
        catch (Exception) { _windowsAiState = new AiAvailability(false, WindowsAiProvider.CheckFailedReason); }
        Rebuild();
    }

    private WindowsAiCardHandle CreateWindowsAiCard()
    {
        var id = AiProviderIds.WindowsAi;
        var card = new Border { Style = Res("SurfaceCard"), Margin = new Thickness(0, 0, 0, 6) };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel();
        var nameLine = new WrapPanel();
        nameLine.Children.Add(Text(WindowsAiProvider.Info.Name, false, 14, FontWeights.SemiBold, wrap: true));

        var badge = new Border { CornerRadius = AutomationPortal.Editor.Radius.Card, Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        badge.SetResourceReference(Border.BackgroundProperty, "DsAccentBrush");
        var badgeText = Text("", false, 11, wrap: false);
        badgeText.SetResourceReference(TextBlock.ForegroundProperty, "DsOnAccentTextBrush");
        badge.Child = badgeText;
        nameLine.Children.Add(badge);

        texts.Children.Add(nameLine);
        var statusText = Ui.SelectableText("", size: 12, brush: "DsTextSecondaryBrush", isTabStop: false);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(statusText, System.Windows.Automation.AutomationLiveSetting.Polite);
        texts.Children.Add(statusText);
        grid.Children.Add(texts);

        var right = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var ready = new Button { Margin = new Thickness(0, 0, 8, 0), Appearance = ControlAppearance.Primary, Visibility = Visibility.Collapsed };
        ready.Click += async (_, _) =>
        {
            _windowsAiBusy = true;
            _windowsAiProgress = Strings.Get("AiSettingsPanel_WindowsIsGettingOn");
            UpdateWindowsAiCard(Store, Store.DefaultProviderId);
            var progress = new Progress<double>(p =>
            {
                _windowsAiProgress = $"Windows is getting on-device AI ready… {Math.Round(p * 100)}%";
                UpdateWindowsAiCard(Store, Store.DefaultProviderId);
            });
            string? problem;
            try { problem = await _windowsAi.EnsureReadyAsync(progress); }
            catch (Exception ex) { problem = ex.Message; }
            _windowsAiBusy = false;
            _windowsAiProgress = problem;
            await RefreshWindowsAiAsync();
        };
        right.Children.Add(ready);

        var make = new Button { Margin = new Thickness(0, 0, 8, 0), Visibility = Visibility.Collapsed };
        make.Click += (_, _) => { Store.Update(c => { c.DefaultProvider = id; c.DefaultChosen = true; }); Rebuild(); };
        right.Children.Add(make);

        var toggle = new ToggleSwitch { VerticalAlignment = VerticalAlignment.Center };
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

        grid.Children.Add(right);
        card.Child = grid;
        return new WindowsAiCardHandle
        {
            Card = card,
            Badge = badge,
            BadgeText = badgeText,
            StatusText = statusText,
            RightPanel = right,
            ReadyButton = ready,
            DefaultButton = make,
            Toggle = toggle,
        };
    }

    private void UpdateWindowsAiCard(AiProviderStore store, string defaultId)
    {
        if (_windowsAiCard is null) return;
        var id = AiProviderIds.WindowsAi;
        var settings = store.Get(id);
        var model = AiSettingsState.EvaluateWindowsAi(
            _windowsAiState,
            settings.Enabled,
            id == defaultId,
            store.SetupProblem(defaultId) is not null,
            _windowsAiBusy,
            _windowsAiProgress);

        var showBadge = model.ShowDefaultBadge || model.ShowSuggestedBadge;
        _windowsAiCard.Badge.Visibility = showBadge ? Visibility.Visible : Visibility.Collapsed;
        if (showBadge)
            _windowsAiCard.BadgeText.Text = Strings.Get(model.ShowDefaultBadge ? "AiSettingsPanel_DefaultBadge" : "AiSettingsPanel_SuggestedBadge");
        _windowsAiCard.StatusText.Text = model.StatusLine;

        if (model.PrimaryAction == WindowsAiPrimaryAction.GetItReady && model.PrimaryLabel is not null)
        {
            _windowsAiCard.ReadyButton.Visibility = Visibility.Visible;
            _windowsAiCard.ReadyButton.Content = model.PrimaryLabel;
            _windowsAiCard.ReadyButton.IsEnabled = model.PrimaryEnabled;
        }
        else
        {
            _windowsAiCard.ReadyButton.Visibility = Visibility.Collapsed;
        }

        if (model.PrimaryAction == WindowsAiPrimaryAction.UseAsDefault && model.PrimaryLabel is not null)
        {
            _windowsAiCard.DefaultButton.Visibility = Visibility.Visible;
            _windowsAiCard.DefaultButton.Content = model.PrimaryLabel;
            _windowsAiCard.DefaultButton.IsEnabled = model.PrimaryEnabled;
        }
        else
        {
            _windowsAiCard.DefaultButton.Visibility = Visibility.Collapsed;
        }

        _windowsAiCard.Toggle.IsEnabled = model.ToggleEnabled;
        if (_windowsAiCard.Toggle.IsChecked != model.ToggleChecked)
            _windowsAiCard.Toggle.IsChecked = model.ToggleChecked;
        System.Windows.Automation.AutomationProperties.SetName(_windowsAiCard.Toggle,
            model.ToggleEnabled ? "Turn on " + WindowsAiProvider.Info.Name : WindowsAiProvider.Info.Name + ", " + model.ToggleDisabledReason);
        ApplyDisabledReason(_windowsAiCard.Toggle, !model.ToggleEnabled ? model.ToggleDisabledReason : null);

        ApplyNarrowLayout(_windowsAiCard.RightPanel);
    }

    /// <summary>The line under a provider's name. Wording for this page: it is already on Settings › AI, so it says what to do, not where.</summary>
    public static string StatusText(AiProviderInfo info, AiProviderSettings settings, bool hasKey, string endpoint, bool ready) =>
        AiSettingsState.EvaluateProvider(info, settings, hasKey, endpoint, ready, isDefault: false).StatusLine;

    /// <summary>"Claude (Anthropic)" becomes "Claude".</summary>
    public static string ShortName(AiProviderInfo info) => AiSettingsState.ShortName(info);

    private sealed class ProviderCardHandle
    {
        public required AiProviderInfo Info;
        public required Border Card;
        public required StackPanel Body;
        public required Border DefaultBadge;
        public required System.Windows.Controls.TextBox StatusText;
        public ToggleSwitch? Toggle;
        public required Button ExpandButton;
        public StackPanel? Form;
        public Grid? KeyRow;
        public Wpf.Ui.Controls.PasswordBox? KeyBox;
        public Button? SaveButton;
        public Button? RemoveButton;
        public TextBox? EndpointBox;
        public EditBaseline? EndpointShown;
        public TextBox? DeploymentBox;
        public EditBaseline? DeploymentShown;
        public System.Windows.Controls.ComboBox? ModelCombo;
        public EditBaseline? ModelShown;
        public Button? FindModelsButton;
        public System.Windows.Controls.TextBox? ModelNote;
        public Button? TestButton;
        public Button? MakeDefaultButton;
        public ProgressRing? TestBusyRing;
        public System.Windows.Controls.TextBox? ResultText;
        public bool ModelsBusy;
        public bool TestBusy;
    }

    private ProviderCardHandle CreateProviderCard(AiProviderInfo info)
    {
        var id = info.Id;
        var isClaude = id == AiProviderIds.Claude;

        var card = new Border { Style = Res("SurfaceCard"), Margin = new Thickness(0, 0, 0, 6) };
        var body = new StackPanel();
        card.Child = body;

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new StackPanel();
        var nameLine = new WrapPanel();
        nameLine.Children.Add(Text(info.Name, false, 14, FontWeights.SemiBold, wrap: true));

        var badge = new Border { CornerRadius = AutomationPortal.Editor.Radius.Card, Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        badge.SetResourceReference(Border.BackgroundProperty, "DsAccentBrush");
        var b = Text(Strings.Get("AiSettingsPanel_DefaultBadge"), false, 11, wrap: false);
        b.SetResourceReference(TextBlock.ForegroundProperty, "DsOnAccentTextBrush");
        badge.Child = b;
        nameLine.Children.Add(badge);

        title.Children.Add(nameLine);
        var statusText = Ui.SelectableText("", size: 12, brush: "DsTextSecondaryBrush", isTabStop: false);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(statusText, System.Windows.Automation.AutomationLiveSetting.Polite);
        title.Children.Add(statusText);
        head.Children.Add(title);

        var right = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        ToggleSwitch? toggle = null;
        if (!isClaude)
        {
            toggle = new ToggleSwitch();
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

        var expand = new Button { Content = "Set up", Margin = new Thickness(8, 2, 0, 2) };
        expand.Click += (_, _) => { if (!_expanded.Remove(id)) _expanded.Add(id); Rebuild(); };
        right.Children.Add(expand);
        Grid.SetColumn(right, 1);
        head.Children.Add(right);
        body.Children.Add(head);

        return new ProviderCardHandle
        {
            Info = info,
            Card = card,
            Body = body,
            DefaultBadge = badge,
            StatusText = statusText,
            Toggle = toggle,
            ExpandButton = expand,
        };
    }

    private void EnsureProviderForm(ProviderCardHandle handle, AiProviderStore store)
    {
        if (handle.Form is not null) return;
        var info = handle.Info;
        var id = info.Id;
        var isClaude = id == AiProviderIds.Claude;
        var settings = store.Get(id);

        var form = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        handle.Form = form;
        handle.Body.Children.Add(form);
        form.Children.Add(Text(info.Help));

        // While keys can't be saved, the card at the top says why; the row stays hidden so any unsaved typed input is preserved.
        if (info.NeedsKey || info.OptionalKey)
        {
            var row = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var key = new Wpf.Ui.Controls.PasswordBox();
            System.Windows.Automation.AutomationProperties.SetName(key, info.Name + " key");
            row.Children.Add(key);
            var buttons = new WrapPanel { Margin = new Thickness(8, 0, 0, 0) };
            var save = new Button { Content = "Save", Appearance = ControlAppearance.Primary };
            System.Windows.Automation.AutomationProperties.SetName(save, $"Save, {info.Name}");
            save.Click += (_, _) =>
            {
                if (key.Password.Trim().Length == 0) return;
                Store.SetKey(id, key.Password);
                key.Password = string.Empty;
                if (!isClaude) Store.Update(c => { var s = Store.Get(id); s.Enabled = true; c.Providers[id] = s; });
                _status[id] = Strings.Get("AiSettingsPanel_KeySaved");
                Rebuild();
            };
            buttons.Children.Add(save);
            var remove = new Button { Content = "Remove", Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
            System.Windows.Automation.AutomationProperties.SetName(remove, $"Remove, {info.Name}");
            remove.Click += (_, _) => { Store.SetKey(id, null); _status[id] = Strings.Get("AiSettingsPanel_TheKeyWasRemoved"); Rebuild(); };
            buttons.Children.Add(remove);
            Grid.SetColumn(buttons, 1);
            row.Children.Add(buttons);
            form.Children.Add(row);

            handle.KeyRow = row;
            handle.KeyBox = key;
            handle.SaveButton = save;
            handle.RemoveButton = remove;
        }

        if (info.NeedsEndpoint || info.IsLocal)
        {
            var box = new TextBox { Text = store.EffectiveEndpoint(id), PlaceholderText = info.DefaultEndpoint ?? "https://", Margin = new Thickness(0, 4, 0, 0), FlowDirection = FlowDirection.LeftToRight };
            System.Windows.Automation.AutomationProperties.SetName(box, info.Name + " address");
            var shown = handle.EndpointShown = new EditBaseline(box.Text);
            box.LostFocus += (_, _) => SaveIfEdited(shown, box.Text, () => Store.Update(c => { var s = Store.Get(id); s.Endpoint = box.Text.Trim(); c.Providers[id] = s; }), handle);
            var label = Text("Address", true, 12, FontWeights.SemiBold);
            label.Margin = new Thickness(0, 10, 0, 0);
            form.Children.Add(label);
            form.Children.Add(box);
            handle.EndpointBox = box;
        }

        if (info.UsesDeployment)
        {
            var box = new TextBox { Text = settings.Deployment ?? "", PlaceholderText = Strings.Get("AiSettingsPanel_ForExampleGpt4o") };
            System.Windows.Automation.AutomationProperties.SetName(box, "Deployment name");
            var shown = handle.DeploymentShown = new EditBaseline(box.Text);
            box.LostFocus += (_, _) => SaveIfEdited(shown, box.Text, () => Store.Update(c => { var s = Store.Get(id); s.Deployment = box.Text.Trim(); c.Providers[id] = s; }), handle);
            var label = Text(Strings.Get("AiSettingsPanel_DeploymentName"), true, 12, FontWeights.SemiBold);
            label.Margin = new Thickness(0, 10, 0, 4);
            form.Children.Add(label);
            form.Children.Add(box);
            handle.DeploymentBox = box;
        }

        // Model
        var modelLabel = Text(isClaude ? Strings.Get("AiSettingsPanel_ModelLeaveEmptyTo") : "Model", true, 12, FontWeights.SemiBold);
        modelLabel.Margin = new Thickness(0, 10, 0, 4);
        form.Children.Add(modelLabel);
        var modelRow = new Grid();
        modelRow.ColumnDefinitions.Add(new ColumnDefinition());
        modelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var model = new System.Windows.Controls.ComboBox { IsEditable = true, Text = settings.Model ?? "" };
        System.Windows.Automation.AutomationProperties.SetName(model, info.Name + " model");
        var modelShown = handle.ModelShown = new EditBaseline(settings.Model);
        void SaveModel() => SaveIfEdited(modelShown, model.Text, () => Store.Update(c => { var s = Store.Get(id); s.Model = string.IsNullOrWhiteSpace(model.Text) ? null : model.Text.Trim(); c.Providers[id] = s; }), handle);
        model.LostFocus += (_, _) => SaveModel();
        model.SelectionChanged += (_, _) => { if (model.SelectedItem is string) Dispatcher.BeginInvoke(SaveModel); };
        modelRow.Children.Add(model);
        var refresh = new Button { Content = Strings.Get("AiSettingsPanel_FindModels"), Margin = new Thickness(8, 0, 0, 0) };
        var modelNote = Ui.SelectableText("", size: 12, brush: "DsTextSecondaryBrush", isTabStop: false);
        refresh.Click += async (_, _) =>
        {
            if (Store.SetupProblem(id) is { } why) { modelNote.Text = why; return; }
            handle.ModelsBusy = true;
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
            finally
            {
                handle.ModelsBusy = false;
                UpdateProviderCard(handle, Store, Store.DefaultProviderId);
            }
        };
        Grid.SetColumn(refresh, 1);
        modelRow.Children.Add(refresh);
        form.Children.Add(modelRow);
        form.Children.Add(modelNote);
        handle.ModelCombo = model;
        handle.FindModelsButton = refresh;
        handle.ModelNote = modelNote;

        // Test + default
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var test = new Button { Content = "Test", Margin = new Thickness(0, 2, 0, 2) };
        System.Windows.Automation.AutomationProperties.SetName(test, $"Test, {info.Name}");
        var busy = new ProgressRing { IsIndeterminate = true, Width = 16, Height = 16, Visibility = Visibility.Collapsed, Margin = new Thickness(10, 0, 0, 0) };
        var result = Ui.SelectableText(_status.GetValueOrDefault(id) ?? "", size: 12, brush: "DsTextSecondaryBrush");
        result.VerticalAlignment = VerticalAlignment.Center;
        result.Margin = new Thickness(10, 0, 0, 0);
        test.Click += async (_, _) =>
        {
            handle.TestBusy = true;
            test.IsEnabled = false;
            busy.Visibility = Visibility.Visible;
            result.Text = Strings.Get("AiSettingsPanel_Checking");
            try
            {
                result.Text = await AiSettingsState.RunConnectionCheckAsync(
                    async () => { var r = await Store.TestConnectionAsync(id); return (r.Ok ? "It works. " : "") + r.Message; },
                    text => _status[id] = text);
            }
            finally
            {
                handle.TestBusy = false;
                busy.Visibility = Visibility.Collapsed;
                UpdateProviderCard(handle, Store, Store.DefaultProviderId);
            }
        };
        actions.Children.Add(test);
        var make = new Button { Content = Strings.Get("AiSettingsPanel_UseAsDefault"), Margin = new Thickness(8, 2, 0, 2), Visibility = Visibility.Collapsed };
        System.Windows.Automation.AutomationProperties.SetName(make, $"{Strings.Get("AiSettingsPanel_UseAsDefault")}, {info.Name}");
        make.Click += (_, _) => { Store.Update(c => { c.DefaultProvider = id; c.DefaultChosen = true; }); Rebuild(); };
        actions.Children.Add(make);
        actions.Children.Add(busy);
        actions.Children.Add(result);
        form.Children.Add(actions);

        handle.TestButton = test;
        handle.MakeDefaultButton = make;
        handle.TestBusyRing = busy;
        handle.ResultText = result;
    }

    /// <summary>True until the box is left. While another window is in front the box has no keyboard focus, but what was typed isn't saved yet.</summary>
    private static bool IsBeingEdited(FrameworkElement box) =>
        box.IsKeyboardFocusWithin ||
        (System.Windows.Input.FocusManager.GetFocusScope(box) is { } scope &&
         System.Windows.Input.FocusManager.GetFocusedElement(scope) is System.Windows.Media.Visual focused &&
         (ReferenceEquals(focused, box) || box.IsAncestorOf(focused)));

    /// <summary>A box that is left saves only what was typed in it; an unchanged one takes over what was stored meanwhile.</summary>
    private void SaveIfEdited(EditBaseline shown, string text, Action save, ProviderCardHandle handle) =>
        AiSettingsState.SaveIfEdited(shown, text, save, () => ShowStoredFields(handle, Store));

    private static void ShowStoredFields(ProviderCardHandle handle, AiProviderStore store)
    {
        var settings = store.Get(handle.Info.Id);
        if (handle.EndpointBox is { } endpointBox && handle.EndpointShown is { } endpointShown && endpointShown.MayFollowStore(endpointBox.Text, IsBeingEdited(endpointBox)))
        {
            var endpoint = store.EffectiveEndpoint(handle.Info.Id);
            endpointShown.Set(endpoint);
            if (endpointBox.Text != endpoint) endpointBox.Text = endpoint;
        }

        if (handle.DeploymentBox is { } deploymentBox && handle.DeploymentShown is { } deploymentShown && deploymentShown.MayFollowStore(deploymentBox.Text, IsBeingEdited(deploymentBox)))
        {
            var deployment = settings.Deployment ?? "";
            deploymentShown.Set(deployment);
            if (deploymentBox.Text != deployment) deploymentBox.Text = deployment;
        }

        if (handle.ModelCombo is { IsDropDownOpen: false } model && handle.ModelShown is { } modelShown && modelShown.MayFollowStore(model.Text, IsBeingEdited(model)))
        {
            var modelText = settings.Model ?? "";
            modelShown.Set(modelText);
            if (model.Text != modelText) model.Text = modelText;
        }
    }

    private void UpdateProviderCard(ProviderCardHandle handle, AiProviderStore store, string defaultId)
    {
        var info = handle.Info;
        var id = info.Id;
        var settings = store.Get(id);
        var problem = store.SetupProblem(id);
        var ready = problem is null;
        var cardModel = AiSettingsState.EvaluateProvider(info, settings, store.HasKey(id), store.EffectiveEndpoint(id), ready, id == defaultId, store.KeyProblem(id));

        handle.DefaultBadge.Visibility = id == defaultId ? Visibility.Visible : Visibility.Collapsed;
        handle.StatusText.Text = cardModel.StatusLine;

        if (handle.Toggle is not null && handle.Toggle.IsChecked != settings.Enabled)
            handle.Toggle.IsChecked = settings.Enabled;

        var isExpanded = _expanded.Contains(id);
        var expandLabel = isExpanded ? "Hide" : "Set up";
        handle.ExpandButton.Content = expandLabel;
        System.Windows.Automation.AutomationProperties.SetName(handle.ExpandButton, $"{expandLabel}, {info.Name}");

        if (isExpanded) EnsureProviderForm(handle, store);
        if (handle.Form is null) return;

        handle.Form.Visibility = isExpanded ? Visibility.Visible : Visibility.Collapsed;

        if (handle.KeyRow is not null && handle.KeyBox is not null && handle.RemoveButton is not null)
        {
            handle.KeyRow.Visibility = store.KeysReadOnlyReason is null ? Visibility.Visible : Visibility.Collapsed;
            handle.KeyBox.PlaceholderText = !store.HasKey(id) ? Strings.Get("AiSettingsPanel_PasteYourKeyHere") : "A key is saved. Paste a new one to replace it.";
            handle.RemoveButton.Visibility = store.HasKey(id) ? Visibility.Visible : Visibility.Collapsed;
        }

        ShowStoredFields(handle, store);

        if (handle.FindModelsButton is not null && !handle.ModelsBusy)
        {
            handle.FindModelsButton.IsEnabled = cardModel.CanFindModels;
            ApplyDisabledReason(handle.FindModelsButton, !cardModel.CanFindModels ? cardModel.DisabledReason : null);
        }

        if (handle.TestButton is not null && !handle.TestBusy)
        {
            handle.TestButton.IsEnabled = cardModel.CanTest;
            ApplyDisabledReason(handle.TestButton, !cardModel.CanTest ? cardModel.DisabledReason : null);
        }

        if (handle.ResultText is not null && !handle.TestBusy)
        {
            var st = _status.GetValueOrDefault(id) ?? "";
            if (handle.ResultText.Text != st) handle.ResultText.Text = st;
        }

        if (handle.MakeDefaultButton is not null)
        {
            handle.MakeDefaultButton.Visibility = cardModel.ShowUseAsDefault ? Visibility.Visible : Visibility.Collapsed;
            handle.MakeDefaultButton.IsEnabled = cardModel.CanUseAsDefault;
        }
    }
}
