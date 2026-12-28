using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Integration;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Wpf.Ui.Controls;

namespace AutomationPortal.App.Dialogs;

/// <summary>
/// The New Automation sheet: one sentence, "When … run …". The first blank opens on a Popular row of the most common
/// triggers, with "More…" for the full grouped list. Choosing a card fills the sentence; there is no Next button.
/// Options (conditions, ask first, notification, pauses) sit in a collapsed row. Also edits an existing automation.
/// </summary>
public sealed class AutomationWizardWindow : FluentWindow
{
    private static readonly string[] CategoryOrder =
        { "Time", "Calls & Screen", "Web & Weather", "System", "Apps", "Files & Drives", "Network", "Power", "Devices", "Keyboard", "Clipboard" };

    private static readonly Dictionary<string, string> CategoryColors = new()
    {
        ["Time"] = "red", ["Calls & Screen"] = "pink", ["Web & Weather"] = "cyan", ["System"] = "graphite", ["Apps"] = "indigo",
        ["Files & Drives"] = "teal", ["Network"] = "blue", ["Power"] = "green", ["Devices"] = "slate", ["Keyboard"] = "purple", ["Clipboard"] = "orange",
    };

    private readonly AppHost _host;
    private readonly AutomationWizardState _state;
    private readonly Automation? _editing;
    private readonly TaskCompletionSource<bool> _closed = new();
    private bool _saved;

    private readonly ContentControl _body = new();
    private readonly ContentControl _sentenceHost = new();
    private readonly System.Windows.Controls.RichTextBox _sentenceText;
    private readonly System.Windows.Documents.Paragraph _sentenceParagraph = new() { Margin = new Thickness(0) };
    private readonly System.Windows.Controls.TextBox _message;
    private readonly Wpf.Ui.Controls.Button _turnOn;
    private string _category = "";
    private string _search = "";
    private bool _showAll;
    private bool _optionsOpen;
    private bool _built;

    private FrameworkElement? _whenSection, _runSection, _shortcutField;
    private StackPanel _pickerPanel = null!;
    private Wpf.Ui.Controls.Button? _moreButton;
    private StackPanel _morePanel = null!;
    private Wpf.Ui.Controls.TextBox _searchBox = null!;
    private WrapPanel _pillsPanel = null!;
    private WrapPanel _cardsPanel = null!;
    private System.Windows.Controls.TextBox _emptyCardsText = null!;
    private readonly Dictionary<string, Wpf.Ui.Controls.Button> _categoryPills = new();
    private readonly Dictionary<string, FrameworkElement> _triggerCards = new();

    private StackPanel _selectedTriggerPanel = null!;
    private ContentControl _triggerChipHost = null!;
    private TextBlock _triggerTitle = null!;
    private TextBlock _triggerDesc = null!;
    private ContentControl _triggerFormHost = null!;
    private IParameterForm? _triggerForm;
    private string? _builtTriggerId;
    private string? _shownTriggerHeaderId;
    private WrapPanel _scheduleChipsPanel = null!;
    private readonly List<(ScheduleChip Chip, Wpf.Ui.Controls.Button Button)> _scheduleButtons = new();
    private TextBlock _nextRunText = null!;
    private Wpf.Ui.Controls.Button _testNowButton = null!;
    private TextBlock _outputDescText = null!;

    private RadioButton _existingRadio = null!;
    private RadioButton _createRadio = null!;
    private System.Windows.Controls.ComboBox _shortcutPicker = null!;
    private List<(Shortcut Shortcut, string Name)>? _listedShortcuts;
    private Wpf.Ui.Controls.TextBox _newShortcutNameBox = null!;
    private bool _syncingRun;

    private Expander _optionsExpander = null!;
    private StackPanel _conditionHost = null!;
    private readonly Dictionary<ConditionDraft, (Border Card, IParameterForm? Form)> _conditionCards = new();
    private StackPanel _missedPanel = null!;

    private readonly WizardFocus _focus;

    private AutomationWizardWindow(AppHost host, Automation? editing, Guid? presetShortcutId, string? presetTriggerId = null, IReadOnlyDictionary<string, ParamValue>? presetValues = null, WizardFocus focus = WizardFocus.None)
    {
        _host = host;
        _focus = focus;
        _editing = editing;
        _state = editing is null ? new AutomationWizardState() : AutomationWizardState.FromAutomation(editing);
        if (presetShortcutId is { } id) _state.ExistingShortcutId = id;
        if (editing is null && presetTriggerId is not null && host.Triggers.Get(presetTriggerId) is not null)
        {
            _state.ChooseTrigger(presetTriggerId);
            foreach (var (key, value) in presetValues ?? new Dictionary<string, ParamValue>()) _state.TriggerValues[key] = value;
        }
        if (_state.TriggerId is { } tid) _category = host.Triggers.Get(tid)?.Descriptor.Category ?? "";
        if (_category.Length == 0) _category = Categories().FirstOrDefault() ?? "";
        if (_host.Library.All.Count == 0) _state.CreateNewShortcut = true;
        else if (editing is null && _state.ExistingShortcutId is null && _host.Library.All.Count == 1) _state.ExistingShortcutId = _host.Library.All[0].Id;

        _sentenceText = new System.Windows.Controls.RichTextBox
        {
            Style = null,
            FocusVisualStyle = null,
            IsReadOnly = true,
            IsTabStop = false,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            FontSize = 17,
            Margin = new Thickness(0, 0, 0, 4),
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Document = new System.Windows.Documents.FlowDocument(_sentenceParagraph) { PagePadding = new Thickness(0) },
        };
        _sentenceText.SetResourceReference(Control.ForegroundProperty, "DsTextPrimaryBrush");
        _sentenceHost.Content = _sentenceText;

        Title = editing is null ? Strings.Get("AutomationWizardWindow_NewAutomation") : Strings.Get("AutomationWizardWindow_EditAutomation");
        Width = Math.Min(640, SystemParameters.WorkArea.Width * 0.95);
        Height = Math.Min(700, SystemParameters.WorkArea.Height * 0.92);
        MinWidth = Math.Min(460, Width);
        MinHeight = Math.Min(520, Height);
        System.Windows.Automation.AutomationProperties.SetIsDialog(this, true);
        ShowInTaskbar = false;
        WindowBackdropType = WindowBackdropType.Mica;
        ExtendsContentIntoTitleBar = true;
        UseLayoutRounding = true;
        SetResourceReference(ForegroundProperty, "DsTextPrimaryBrush");
        FontFamily = (FontFamily)Application.Current.FindResource("FlowFont");

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(new TitleBar { Title = Title, ShowMinimize = false, ShowMaximize = false, CanMaximize = false });

        var heading = new TextBlock { Text = Title, FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap };
        System.Windows.Automation.AutomationProperties.SetHeadingLevel(heading, System.Windows.Automation.AutomationHeadingLevel.Level1);
        heading.SetResourceReference(TextBlock.ForegroundProperty, "DsTextPrimaryBrush");
        heading.FontFamily = (FontFamily)Application.Current.FindResource("FlowDisplayFont");
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 14, 0) };
        var content = new StackPanel { Margin = new Thickness(28, 36, 14, 12) };
        content.Children.Add(heading);
        content.Children.Add(_body);
        scroll.Content = content;
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        var footer = new Grid { Margin = new Thickness(28, 8, 28, 20) };
        footer.ColumnDefinitions.Add(new ColumnDefinition());
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _message = Ui.SelectableText("", size: 13, brush: "DsTextSecondaryBrush", isTabStop: false);
        _message.VerticalAlignment = VerticalAlignment.Center;
        _message.Margin = new Thickness(0, 0, 16, 0);
        footer.Children.Add(_message);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Wpf.Ui.Controls.Button { Content = "Cancel", MinWidth = 90, IsCancel = true };
        cancel.Click += (_, _) => Close();
        _turnOn = new Wpf.Ui.Controls.Button
        {
            Content = editing is null ? Strings.Get("AutomationWizardWindow_TurnOn") : "Save", MinWidth = 110, Margin = new Thickness(8, 0, 0, 0),
            Appearance = ControlAppearance.Primary, IsDefault = true, Icon = new SymbolIcon(SymbolRegular.Checkmark20),
        };
        _turnOn.Click += async (_, _) => await SaveAsync();
        buttons.Children.Add(cancel);
        buttons.Children.Add(_turnOn);
        AutomationPortal.Editor.UI.AccessKeys.Apply(new[] { _turnOn, cancel });
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(buttons);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        Content = root;
        Closed += (_, _) => _closed.TrySetResult(_saved);
        DialogMotion.Attach(this);
        if (_focus != WizardFocus.None) Loaded += (_, _) => Dispatcher.BeginInvoke(new Action(ApplyFocus), System.Windows.Threading.DispatcherPriority.Loaded);
        Rebuild();
    }

    /// <summary>Scrolls the section that needs fixing into view and puts the cursor in its field.</summary>
    private void ApplyFocus()
    {
        var section = _focus == WizardFocus.Shortcut ? _runSection : _whenSection;
        section?.BringIntoView();
        var first = new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First);
        var firstForm = _triggerForm ?? _conditionCards.Values.Select(v => v.Form).FirstOrDefault(f => f is not null);
        if (_focus == WizardFocus.Shortcut) _shortcutField?.Focus();
        else if (firstForm is not null) firstForm.Element.MoveFocus(first);
        else section?.MoveFocus(first);
    }

    private static async Task<bool> SayWhyAsync(Window? owner, string why)
    {
        await Prompts.MessageAsync(owner, Strings.Get("AutomationsPage_NewAutomation"), why);
        return false;
    }

    /// <summary>Opens the sheet. Completes with true when an automation was saved.</summary>
    /// <param name="presetTriggerId">Start with this trigger chosen and its options filled in.</param>
    public static Task<bool> ShowAsync(AppHost host, Window? owner, Guid? presetShortcutId = null, Automation? editing = null,
        string? presetTriggerId = null, IReadOnlyDictionary<string, ParamValue>? presetValues = null, WizardFocus focus = WizardFocus.None)
    {
        // Nothing made here could be saved: say why now, not after the last step.
        if (host.Library.WhyReadOnly(LibraryChange.Automations) is { } why) return SayWhyAsync(owner, why);
        // Every new automation starts here (Automations page, palette, editor, gallery, suggestions). Editing one that exists is
        // always allowed, on every plan.
        if (editing is null && !host.AllowNewAutomation(owner)) return Task.FromResult(false);
        var w = new AutomationWizardWindow(host, editing, presetShortcutId, presetTriggerId, presetValues, focus);
        host.Theme.Refresh(w);
        if (owner is { IsVisible: true })
        {
            w.Owner = owner;
            w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            w.Show();
        }
        else WindowPlacement.ShowCentered(w);
        return w._closed.Task;
    }

    // ---- chrome ----------------------------------------------------------------------------

    private IReadOnlyList<string> Categories()
    {
        var cats = _host.Triggers.Categories.ToList();
        return CategoryOrder.Where(cats.Contains).Concat(cats.Where(c => !CategoryOrder.Contains(c))).ToList();
    }

    private void EnsureBuilt()
    {
        if (_built) return;
        _built = true;
        var root = new StackPanel();
        root.Children.Add(_sentenceHost);
        root.Children.Add(_whenSection = BuildWhenSection());
        root.Children.Add(_runSection = BuildRunSection());
        root.Children.Add(_optionsExpander = BuildOptionsRow());
        _body.Content = root;
    }

    private void Rebuild()
    {
        EnsureBuilt();
        RefreshSentence();
        RefreshWhenSection();
        SyncRunSection();
        RefreshOptionsSection();
        RefreshFooter();
    }

    private void RefreshFooter()
    {
        var block = _state.ReadyMessage(_host.Triggers, _host.Conditions, _host.Library);
        _message.Text = block ?? "";
        _turnOn.IsEnabled = block is null;
    }

    private static TextBlock SectionLabel(string text)
    {
        var t = Ui.Text(text, size: 14, weight: FontWeights.SemiBold);
        t.Margin = new Thickness(0, 18, 0, 8);
        System.Windows.Automation.AutomationProperties.SetHeadingLevel(t, System.Windows.Automation.AutomationHeadingLevel.Level2);
        return t;
    }

    private static void SyncChildren(Panel panel, IReadOnlyList<UIElement> desired)
    {
        var keep = new HashSet<UIElement>(desired);
        for (var i = panel.Children.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(panel.Children[i]))
                panel.Children.RemoveAt(i);
        }
        for (var i = 0; i < desired.Count; i++)
        {
            var el = desired[i];
            if (i < panel.Children.Count && ReferenceEquals(panel.Children[i], el)) continue;
            var existing = panel.Children.IndexOf(el);
            if (existing >= 0) panel.Children.RemoveAt(existing);
            panel.Children.Insert(i, el);
        }
    }

    // ---- the sentence ----------------------------------------------------------------------

    private void RefreshSentence()
    {
        _sentenceParagraph.Inlines.Clear();
        string whenText = "";
        if (_state.TriggerId is { } id) whenText = WhenSummary.Text(id, _state.TriggerValues, _host.Triggers);
        var runText = _state.CreateNewShortcut
            ? (string.IsNullOrWhiteSpace(_state.NewShortcutName) ? "a new shortcut" : _state.NewShortcutName.Trim())
            : _host.Library.All.FirstOrDefault(s => s.Id == _state.ExistingShortcutId)?.Name ?? "";
        void Token(string text, string placeholder)
        {
            var empty = text.Length == 0;
            var run = new System.Windows.Documents.Run(empty ? placeholder : text) { FontWeight = FontWeights.SemiBold };
            if (empty) run.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "DsTextTertiaryBrush");
            else run.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "DsAccentTextBrush");
            _sentenceParagraph.Inlines.Add(run);
        }
        _sentenceParagraph.Inlines.Add(new System.Windows.Documents.Run("When: "));
        Token(whenText, "choose what starts it");
        _sentenceParagraph.Inlines.Add(new System.Windows.Documents.Run(",  run: "));
        Token(runText, "choose a shortcut");
    }

    // ---- when ------------------------------------------------------------------------------

    private FrameworkElement BuildWhenSection()
    {
        var root = new StackPanel();
        root.Children.Add(SectionLabel("When"));

        _pickerPanel = BuildPicker();
        root.Children.Add(_pickerPanel);

        _selectedTriggerPanel = new StackPanel { Visibility = Visibility.Collapsed };
        var head = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _triggerChipHost = new ContentControl { VerticalAlignment = VerticalAlignment.Top };
        head.Children.Add(_triggerChipHost);
        var titles = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _triggerTitle = Ui.Text("", weight: FontWeights.SemiBold, size: 15);
        _triggerDesc = Ui.Text("", secondary: true, size: 12);
        titles.Children.Add(_triggerTitle);
        titles.Children.Add(_triggerDesc);
        Grid.SetColumn(titles, 1);
        head.Children.Add(titles);
        var change = new Wpf.Ui.Controls.Button { Content = "Change", VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, 0, 0, 0) };
        change.Click += (_, _) => { _showAll = false; _state.ClearTrigger(); Rebuild(); };
        AutomationProperties.SetName(change, "Change what starts it");
        Grid.SetColumn(change, 2);
        head.Children.Add(change);
        _selectedTriggerPanel.Children.Add(head);

        _triggerFormHost = new ContentControl();
        _selectedTriggerPanel.Children.Add(_triggerFormHost);

        _scheduleChipsPanel = new WrapPanel { Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
        foreach (var sc in ScheduleChip.All)
        {
            var b = new Wpf.Ui.Controls.Button
            {
                Content = sc.Label, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(12, 4, 12, 4),
                Appearance = ControlAppearance.Secondary,
            };
            AutomationProperties.SetName(b, sc.Days is null ? "Set the time to " + sc.Label : "Set the days to " + sc.Label.ToLowerInvariant());
            var picked = sc;
            b.Click += (_, _) =>
            {
                picked.Apply(_state.TriggerValues);
                RefreshSentence();
                RefreshWhenSection(forceReloadForm: true);
                RefreshFooter();
            };
            _scheduleButtons.Add((sc, b));
            _scheduleChipsPanel.Children.Add(b);
        }
        _selectedTriggerPanel.Children.Add(_scheduleChipsPanel);

        _nextRunText = Ui.Text("", secondary: true, size: 12);
        _nextRunText.Visibility = Visibility.Collapsed;
        _selectedTriggerPanel.Children.Add(_nextRunText);

        _testNowButton = new Wpf.Ui.Controls.Button { Content = Strings.Get("AutomationWizardWindow_TestItNow"), Icon = new SymbolIcon(SymbolRegular.Play20), Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(_testNowButton, "Test it now: run this shortcut once");
        _testNowButton.Click += (_, _) =>
        {
            if (!_state.CreateNewShortcut && _state.ExistingShortcutId is { } testId && _host.Library.GetById(testId) is { } testShortcut)
                _ = _host.Runs.RunAsync(testShortcut, null, RunSource.Library);
        };
        _selectedTriggerPanel.Children.Add(_testNowButton);

        _outputDescText = Ui.Text("", secondary: true, size: 12);
        _outputDescText.Visibility = Visibility.Collapsed;
        _selectedTriggerPanel.Children.Add(_outputDescText);

        root.Children.Add(_selectedTriggerPanel);
        return root;
    }

    private void RefreshWhenSection(bool forceReloadForm = false)
    {
        var trigger = _state.TriggerId is null ? null : _host.Triggers.Get(_state.TriggerId)?.Descriptor;
        var showPicker = trigger is null || _showAll;

        _pickerPanel.Visibility = showPicker ? Visibility.Visible : Visibility.Collapsed;
        _selectedTriggerPanel.Visibility = showPicker ? Visibility.Collapsed : Visibility.Visible;

        if (showPicker)
        {
            var hasPopular = WhenSummary.AvailablePopular(_host.Triggers).Count > 0;
            if (!hasPopular) _showAll = true;
            if (_moreButton is not null) _moreButton.Visibility = !_showAll && hasPopular ? Visibility.Visible : Visibility.Collapsed;
            _morePanel.Visibility = _showAll ? Visibility.Visible : Visibility.Collapsed;
            if (_showAll) FillTriggerFilter();
            return;
        }

        if (_shownTriggerHeaderId != trigger!.Id)
        {
            _shownTriggerHeaderId = trigger.Id;
            var chip = Ui.Chip(trigger.Icon, CategoryColors.GetValueOrDefault(trigger.Category, "gray"), 40, 20);
            chip.VerticalAlignment = VerticalAlignment.Top;
            _triggerChipHost.Content = chip;
            _triggerTitle.Text = trigger.Title;
            _triggerDesc.Text = trigger.Description;
        }

        if (trigger.Parameters.Count > 0)
        {
            if (forceReloadForm || _builtTriggerId != trigger.Id)
            {
                _builtTriggerId = trigger.Id;
                _triggerForm = _host.ParameterForms.Create(trigger.Parameters, _state.TriggerValues, _host.Services);
                _triggerForm.Changed += (_, _) =>
                {
                    RefreshSentence();
                    RefreshScheduleAndNextRun();
                    RefreshFooter();
                };
                _triggerFormHost.Content = _triggerForm.Element;
            }
            _triggerFormHost.Visibility = Visibility.Visible;
        }
        else
        {
            _builtTriggerId = trigger.Id;
            _triggerForm = null;
            _triggerFormHost.Content = null;
            _triggerFormHost.Visibility = Visibility.Collapsed;
        }

        RefreshScheduleAndNextRun();
        UpdateTestNowButton();

        if (!string.IsNullOrWhiteSpace(trigger.OutputDescription))
        {
            _outputDescText.Text = "Your shortcut receives: " + trigger.OutputDescription;
            _outputDescText.Visibility = Visibility.Visible;
        }
        else
        {
            _outputDescText.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshScheduleAndNextRun()
    {
        var showSchedule = ScheduleChip.AppliesTo(_state.TriggerId);
        _scheduleChipsPanel.Visibility = showSchedule ? Visibility.Visible : Visibility.Collapsed;
        if (showSchedule)
        {
            foreach (var (sc, button) in _scheduleButtons)
                button.Appearance = sc.IsOn(_state.TriggerValues) ? ControlAppearance.Primary : ControlAppearance.Secondary;
        }

        if (_state.TriggerId is { } tid && NextRunText.For(tid, _state.TriggerValues, DateTime.Now) is { } nextRun)
        {
            _nextRunText.Text = nextRun;
            _nextRunText.Visibility = Visibility.Visible;
        }
        else
        {
            _nextRunText.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateTestNowButton()
    {
        var canTest = !_state.CreateNewShortcut && _state.ExistingShortcutId is { } testId && _host.Library.GetById(testId) is not null;
        _testNowButton.Visibility = canTest ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The Popular row, with "More…" for the full grouped list and search.</summary>
    private StackPanel BuildPicker()
    {
        var root = new StackPanel();
        var popular = WhenSummary.AvailablePopular(_host.Triggers);
        _cardsPanel = new WrapPanel();
        _morePanel = new StackPanel { Visibility = _showAll ? Visibility.Visible : Visibility.Collapsed };
        _emptyCardsText = Ui.SelectableText("", brush: "DsTextSecondaryBrush", isTabStop: false);

        if (popular.Count > 0)
        {
            var pop = Ui.Text("Popular", secondary: true, size: 12);
            pop.Margin = new Thickness(0, 0, 0, 6);
            root.Children.Add(pop);
            var row = new WrapPanel();
            foreach (var p in popular)
            {
                var d = _host.Triggers.Get(p.TriggerId)!.Descriptor;
                row.Children.Add(TriggerCard(d, p.Title, p.Hint));
            }
            root.Children.Add(row);

            _moreButton = new Wpf.Ui.Controls.Button { Content = "More…", Icon = new SymbolIcon(SymbolRegular.ChevronDown20), Margin = new Thickness(0, 4, 0, 0) };
            _moreButton.Click += (_, _) =>
            {
                _showAll = true;
                _moreButton.Visibility = Visibility.Collapsed;
                _morePanel.Visibility = Visibility.Visible;
                FillTriggerFilter();
            };
            root.Children.Add(_moreButton);
        }
        else
        {
            _showAll = true;
        }

        _searchBox = new Wpf.Ui.Controls.TextBox { PlaceholderText = Strings.Get("AutomationWizardWindow_SearchAllWaysTo"), Icon = new SymbolIcon(SymbolRegular.Search20), Text = _search, Margin = new Thickness(0, 14, 0, 12) };
        AutomationProperties.SetName(_searchBox, Strings.Get("AutomationWizardWindow_SearchAllWaysTo"));
        _pillsPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (var c in Categories())
        {
            var cat = c;
            var pill = new Wpf.Ui.Controls.Button
            {
                Content = cat, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(14, 6, 14, 6),
                Appearance = cat == _category ? ControlAppearance.Primary : ControlAppearance.Secondary,
            };
            pill.Click += (_, _) => { _category = cat; FillTriggerFilter(); };
            _categoryPills[cat] = pill;
            _pillsPanel.Children.Add(pill);
        }

        _searchBox.TextChanged += (_, _) => { _search = _searchBox.Text; FillTriggerFilter(); };
        _morePanel.Children.Add(_searchBox);
        _morePanel.Children.Add(_pillsPanel);
        _morePanel.Children.Add(_cardsPanel);
        root.Children.Add(_morePanel);
        return root;
    }

    private void FillTriggerFilter()
    {
        var searching = _search.Trim().Length > 0;
        _pillsPanel.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        foreach (var (cat, pill) in _categoryPills)
        {
            var selected = cat == _category;
            pill.Appearance = selected ? ControlAppearance.Primary : ControlAppearance.Secondary;
            AutomationProperties.SetName(pill, selected ? cat + ", selected" : cat);
            AutomationProperties.SetItemStatus(pill, selected ? "Selected" : "");
        }

        var list = searching ? _host.Triggers.Search(_search) : _host.Triggers.ByCategory(_category);
        var desired = new List<UIElement>(Math.Max(1, list.Count));
        foreach (var d in list)
        {
            if (!_triggerCards.TryGetValue(d.Id, out var card))
            {
                card = TriggerCard(d, d.Title, d.Description);
                _triggerCards[d.Id] = card;
            }
            desired.Add(card);
        }
        if (desired.Count == 0)
        {
            _emptyCardsText.Text = searching ? Strings.Get("AutomationWizardWindow_NothingMatchesYourSearch") : Strings.Get("AutomationWizardWindow_ThereIsNothingIn");
            desired.Add(_emptyCardsText);
        }
        SyncChildren(_cardsPanel, desired);
    }

    private FrameworkElement TriggerCard(TriggerDescriptor d, string title, string hint)
    {
        var button = new System.Windows.Controls.Button { Style = (Style)FindResource("BigCardButton"), Width = 266, Margin = new Thickness(0, 0, 10, 10), MinHeight = 76, VerticalContentAlignment = VerticalAlignment.Top };
        AutomationProperties.SetName(button, title);
        if (hint.Length > 0) button.ToolTip = hint;
        AutomationProperties.SetHelpText(button, hint);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var chip = Ui.Chip(d.Icon, CategoryColors.GetValueOrDefault(d.Category, "gray"), 36, 18);
        chip.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(chip);
        var text = Ui.Text(title, weight: FontWeights.SemiBold, size: 14);
        text.Margin = new Thickness(12, 0, 4, 0);
        text.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        button.Content = grid;
        button.Click += (_, _) =>
        {
            _state.ChooseTrigger(d.Id);
            _builtTriggerId = null;
            _showAll = false;
            Rebuild();
        };
        return button;
    }

    // ---- run -------------------------------------------------------------------------------

    private FrameworkElement BuildRunSection()
    {
        var root = new StackPanel();
        root.Children.Add(SectionLabel("Run"));
        _existingRadio = new RadioButton { Content = Strings.Get("AutomationWizardWindow_AShortcutIAlready"), GroupName = "which", IsChecked = !_state.CreateNewShortcut, Margin = new Thickness(0, 0, 0, 6), FontSize = 14 };
        _createRadio = new RadioButton { Content = Strings.Get("AutomationWizardWindow_ANewShortcutIll"), GroupName = "which", IsChecked = _state.CreateNewShortcut, FontSize = 14 };
        _shortcutPicker = new System.Windows.Controls.ComboBox { Margin = new Thickness(28, 0, 0, 12), HorizontalAlignment = HorizontalAlignment.Left, Width = 380, DisplayMemberPath = nameof(Shortcut.Name) };
        // Shortcuts can be added, renamed or deleted while this window is open.
        _shortcutPicker.DropDownOpened += (_, _) => SyncRunSection();
        AutomationProperties.SetName(_shortcutPicker, "Shortcut to run");
        _newShortcutNameBox = new Wpf.Ui.Controls.TextBox { PlaceholderText = Strings.Get("AutomationWizardWindow_NameTheNewShortcut"), Text = _state.NewShortcutName, Margin = new Thickness(28, 8, 0, 8), Width = 380, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(_newShortcutNameBox, Strings.Get("AutomationWizardWindow_NameTheNewShortcut"));

        _existingRadio.Checked += (_, _) =>
        {
            if (_syncingRun) return;
            _state.CreateNewShortcut = false;
            SyncRunSection();
            RefreshSentence();
            UpdateTestNowButton();
            RefreshFooter();
        };
        _createRadio.Checked += (_, _) =>
        {
            if (_syncingRun) return;
            _state.CreateNewShortcut = true;
            SyncRunSection();
            RefreshSentence();
            UpdateTestNowButton();
            RefreshFooter();
        };
        _shortcutPicker.SelectionChanged += (_, _) =>
        {
            if (_syncingRun) return;
            _state.ExistingShortcutId = (_shortcutPicker.SelectedItem as Shortcut)?.Id;
            RefreshSentence();
            UpdateTestNowButton();
            RefreshFooter();
        };
        _newShortcutNameBox.TextChanged += (_, _) =>
        {
            if (_syncingRun) return;
            _state.NewShortcutName = _newShortcutNameBox.Text;
            RefreshSentence();
            RefreshFooter();
        };
        if (_host.Library.All.Count == 0) ReadOnlyUi.Disable(_existingRadio, Strings.Get("AutomationWizardWindow_YouDontHaveAny"));

        _shortcutField = _shortcutPicker;
        root.Children.Add(_existingRadio);
        root.Children.Add(_shortcutPicker);
        root.Children.Add(_createRadio);
        root.Children.Add(_newShortcutNameBox);
        SyncRunSection();
        return root;
    }

    private void SyncRunSection()
    {
        var clearedDeleted = false;
        _syncingRun = true;
        try
        {
            var createNew = _state.CreateNewShortcut;
            if (_existingRadio.IsChecked != !createNew) _existingRadio.IsChecked = !createNew;
            if (_createRadio.IsChecked != createNew) _createRadio.IsChecked = createNew;

            var shortcuts = _host.Library.All;
            var listed = shortcuts.Select(s => (s, s.Name)).ToList();
            if (_listedShortcuts is null || !listed.SequenceEqual(_listedShortcuts))
            {
                _listedShortcuts = listed;
                _shortcutPicker.ItemsSource = shortcuts;
            }
            var selected = shortcuts.FirstOrDefault(s => s.Id == _state.ExistingShortcutId);
            if (!ReferenceEquals(_shortcutPicker.SelectedItem, selected))
                _shortcutPicker.SelectedItem = selected;
            if (_state.SyncExistingShortcut(shortcuts))
                clearedDeleted = true;

            if (!_newShortcutNameBox.IsKeyboardFocusWithin && _newShortcutNameBox.Text != _state.NewShortcutName)
                _newShortcutNameBox.Text = _state.NewShortcutName;

            _shortcutPicker.IsEnabled = !createNew;
            _newShortcutNameBox.IsEnabled = createNew;
            _newShortcutNameBox.Visibility = createNew ? Visibility.Visible : Visibility.Collapsed;
            _shortcutPicker.Visibility = createNew ? Visibility.Collapsed : Visibility.Visible;
        }
        finally
        {
            _syncingRun = false;
        }
        if (clearedDeleted)
        {
            RefreshSentence();
            UpdateTestNowButton();
            RefreshFooter();
        }
    }

    // ---- options (collapsed) ---------------------------------------------------------------

    private Expander BuildOptionsRow()
    {
        var expander = new Expander
        {
            Header = "Options", IsExpanded = _optionsOpen, Margin = new Thickness(0, 22, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch,
            Visibility = _state.TriggerId is not null ? Visibility.Visible : Visibility.Collapsed,
        };
        AutomationProperties.SetName(expander, "Options");
        expander.Expanded += (_, _) => _optionsOpen = true;
        expander.Collapsed += (_, _) => _optionsOpen = false;
        var root = new StackPanel { Margin = new Thickness(4, 4, 4, 4) };

        // Only if…
        var onlyIf = Ui.Text(Strings.Get("AutomationWizardWindow_OnlyIfOptional"), size: 14, weight: FontWeights.SemiBold);
        onlyIf.Margin = new Thickness(0, 4, 0, 4);
        root.Children.Add(onlyIf);
        root.Children.Add(Ui.Text(Strings.Get("AutomationWizardWindow_AddConditionsToRun"), secondary: true, size: 12));
        _conditionHost = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        root.Children.Add(_conditionHost);
        SyncConditions();

        var add = new Wpf.Ui.Controls.Button { Content = Strings.Get("AutomationWizardWindow_AddACondition"), Icon = new SymbolIcon(SymbolRegular.Add20), Margin = new Thickness(0, 4, 0, 0) };
        add.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            foreach (var d in _host.Conditions.Search(""))
            {
                var desc = d;
                var item = new Wpf.Ui.Controls.MenuItem { Header = d.Title, Icon = new SymbolIcon(Icons.Parse(d.Icon)), ToolTip = d.Description };
                item.Click += (_, _) => { _state.AddCondition(desc.Id); SyncConditions(); RefreshFooter(); };
                menu.Items.Add(item);
            }
            menu.PlacementTarget = add;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        };
        root.Children.Add(add);

        // How it runs
        var whenHeading = Ui.Text(Strings.Get("AutomationWizardWindow_WhenItHappens"), size: 14, weight: FontWeights.SemiBold, wrap: false);
        whenHeading.Margin = new Thickness(0, 20, 0, 0);
        root.Children.Add(whenHeading);
        var now = new RadioButton { Content = Strings.Get("AutomationWizardWindow_RunItRightAway"), GroupName = "mode", IsChecked = _state.RunMode == RunMode.Immediately, Margin = new Thickness(0, 8, 0, 4) };
        var ask = new RadioButton { Content = Strings.Get("AutomationWizardWindow_AskMeFirstA"), GroupName = "mode", IsChecked = _state.RunMode == RunMode.AskFirst };
        now.Checked += (_, _) => _state.RunMode = RunMode.Immediately;
        ask.Checked += (_, _) => _state.RunMode = RunMode.AskFirst;
        root.Children.Add(now);
        root.Children.Add(ask);

        var notify = new ToggleSwitch { Content = Strings.Get("AutomationWizardWindow_TellMeWhenIt"), IsChecked = _state.NotifyWhenRun, Margin = new Thickness(0, 14, 0, 0) };
        notify.Click += (_, _) => _state.NotifyWhenRun = notify.IsChecked == true;
        root.Children.Add(notify);

        var cool = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        cool.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        cool.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        cool.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var l1 = Ui.Text("Don't run more than once every", wrap: false);
        l1.VerticalAlignment = VerticalAlignment.Center;
        var minutes = new NumberBox { Minimum = 0, Maximum = 1440, SmallChange = 1, Value = _state.CooldownMinutes, Width = 110, Margin = new Thickness(10, 0, 10, 0), MaxDecimalPlaces = 0, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var l2 = Ui.Text("minutes", wrap: false);
        l2.VerticalAlignment = VerticalAlignment.Center;
        minutes.ValueChanged += (_, _) => _state.CooldownMinutes = (int)(minutes.Value ?? 0);
        AutomationProperties.SetName(minutes, "Minutes between runs");
        cool.Children.Add(l1);
        Grid.SetColumn(minutes, 1); cool.Children.Add(minutes);
        Grid.SetColumn(l2, 2); cool.Children.Add(l2);
        root.Children.Add(cool);
        root.Children.Add(Ui.Text(Strings.Get("AutomationWizardWindow_LeaveItAt0"), secondary: true, size: 12));

        var frequent = new ToggleSwitch { Content = Strings.Get("AutomationWizardWindow_DontPauseThisAutomation"), IsChecked = _state.AllowFrequentRuns, Margin = new Thickness(0, 14, 0, 0) };
        frequent.Click += (_, _) => _state.AllowFrequentRuns = frequent.IsChecked == true;
        root.Children.Add(frequent);
        root.Children.Add(Ui.Text(Strings.Get("AutomationWizardWindow_NormallyAutomationPortalPauses"), secondary: true, size: 12));

        _missedPanel = new StackPanel();
        var missed = new ToggleSwitch { Content = Strings.Get("AutomationWizardWindow_IfMissedRunWhen"), IsChecked = _state.RunIfMissed, Margin = new Thickness(0, 14, 0, 0) };
        missed.Click += (_, _) => _state.RunIfMissed = missed.IsChecked == true;
        AutomationProperties.SetName(missed, "If missed, run when Automation Portal next starts or the PC wakes");
        _missedPanel.Children.Add(missed);
        _missedPanel.Children.Add(Ui.Text(Strings.Get("AutomationWizardWindow_IfThePCWas"), secondary: true, size: 12));
        root.Children.Add(_missedPanel);

        expander.Content = root;
        return expander;
    }

    private void RefreshOptionsSection()
    {
        _optionsExpander.Visibility = _state.TriggerId is not null ? Visibility.Visible : Visibility.Collapsed;
        _optionsExpander.IsExpanded = _optionsOpen;
        _missedPanel.Visibility = AutomationWizardState.IsScheduleTrigger(_state.TriggerId) ? Visibility.Visible : Visibility.Collapsed;
        SyncConditions();
    }

    private void SyncConditions()
    {
        var active = new HashSet<ConditionDraft>(_state.Conditions);
        foreach (var stale in _conditionCards.Keys.Where(k => !active.Contains(k)).ToList())
        {
            _conditionHost.Children.Remove(_conditionCards[stale].Card);
            _conditionCards.Remove(stale);
        }

        var desired = new List<UIElement>();
        foreach (var draft in _state.Conditions)
        {
            if (!_conditionCards.TryGetValue(draft, out var entry))
            {
                var d = _host.Conditions.Get(draft.ConditionId)?.Descriptor;
                if (d is null) continue;
                var card = new Border { Style = (Style)FindResource("SurfaceCard"), Margin = new Thickness(0, 0, 0, 8) };
                var inner = new StackPanel();
                var top = new Grid();
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                top.ColumnDefinitions.Add(new ColumnDefinition());
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                top.Children.Add(Ui.Icon(d.Icon, 20));
                var name = Ui.Text(d.Title, weight: FontWeights.SemiBold);
                name.Margin = new Thickness(10, 0, 0, 0);
                name.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(name, 1);
                top.Children.Add(name);
                var remove = new Wpf.Ui.Controls.Button { Icon = new SymbolIcon(SymbolRegular.Dismiss16), Appearance = ControlAppearance.Transparent, ToolTip = Strings.Get("AutomationWizardWindow_RemoveThisCondition") };
                System.Windows.Automation.AutomationProperties.SetName(remove, Strings.Get("AutomationWizardWindow_RemoveThisCondition"));
                remove.Click += (_, _) => { _state.Conditions.Remove(draft); SyncConditions(); RefreshFooter(); };
                AutomationProperties.SetName(remove, "Remove condition");
                Grid.SetColumn(remove, 2);
                top.Children.Add(remove);
                inner.Children.Add(top);
                IParameterForm? form = null;
                if (d.Parameters.Count > 0)
                {
                    form = _host.ParameterForms.Create(d.Parameters, draft.Values, _host.Services);
                    form.Element.Margin = new Thickness(0, 10, 0, -10);
                    form.Changed += (_, _) => RefreshFooter();
                    inner.Children.Add(form.Element);
                }
                card.Child = inner;
                entry = (card, form);
                _conditionCards[draft] = entry;
            }
            desired.Add(entry.Card);
        }
        SyncChildren(_conditionHost, desired);
    }

    // ---- save ------------------------------------------------------------------------------

    private Guid? _createdId;

    private async Task SaveAsync()
    {
        try
        {
            Guid shortcutId;
            if (_state.CreateNewShortcut)
            {
                if (!_host.AllowNewShortcut(this)) return;   // nothing saved; the upgrade window says why
                var s = new Shortcut
                {
                    Name = _state.NewShortcutName.Trim(), Icon = "Flash24", Color = "blue",
                    SortOrder = _host.Library.All.Count == 0 ? 0 : _host.Library.All.Max(x => x.SortOrder) + 1,
                };
                _host.Library.Save(s);
                shortcutId = s.Id;
                // Made only once, however often Save is pressed after a problem with the automation itself.
                _createdId = s.Id;
                _state.ExistingShortcutId = s.Id;
                _state.CreateNewShortcut = false;
            }
            else shortcutId = _state.ResolveExistingShortcutId(_host.Library.GetById) is { } existing
                ? existing
                : throw new LibraryException("Choose a shortcut to run.");

            if (_editing is null) _host.Library.SaveAutomation(_state.Build(shortcutId));
            else if (!await SaveEditAsync(shortcutId, _editing)) return;   // the sheet stays open with everything in it
            _saved = true;
            Close();
            if (_createdId is { } id) _host.EditorLauncher.Open(id);
        }
        catch (LibraryException ex)
        {
            await Prompts.MessageAsync(this, "Couldn't save the automation", ex.Message);
        }
    }

    /// <summary>False when the person chose not to save over what changed meanwhile.</summary>
    private async Task<bool> SaveEditAsync(Guid shortcutId, Automation opened)
    {
        var result = AutomationEdit.Save(_host.Library, _state, shortcutId, opened, overOther: false);
        if (result is { Outcome: AutomationEditOutcome.ChangedElsewhere, Other: { } other })
        {
            var mine = _state.Build(shortcutId, other);
            var message = Strings.Format("AutomationEdit_Changed_Message",
                AutomationEdit.Describe(other, _host.Triggers, _host.Conditions, _host.Library), AutomationEdit.Describe(mine, _host.Triggers, _host.Conditions, _host.Library));
            if (!await Prompts.ConfirmAsync(this, Strings.Get("AutomationEdit_Changed_Title"), message, Strings.Get("AutomationEdit_SaveMine"), cancelIsDefault: true)) return false;
            result = AutomationEdit.Save(_host.Library, _state, shortcutId, opened, overOther: true);
        }
        if (result.Outcome == AutomationEditOutcome.DeletedElsewhere)
        {
            // It never comes back by itself. As a new one it is the person's own decision.
            if (!await Prompts.ConfirmAsync(this, Strings.Get("AutomationEdit_Deleted_Title"), Strings.Get("AutomationEdit_Deleted_Message"), Strings.Get("AutomationEdit_AddNew"), cancelIsDefault: true)) return false;
            _host.Library.SaveAutomation(_state.Build(shortcutId));
        }
        return true;
    }
}
