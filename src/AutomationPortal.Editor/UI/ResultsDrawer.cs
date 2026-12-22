using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using AutomationPortal.Core;
using AutomationPortal.Editor.ViewModels;
using Wpf.Ui.Controls;

namespace AutomationPortal.Editor.UI;

/// <summary>Bottom drawer: run status, the final output and a live variables inspector.</summary>
internal sealed class ResultsDrawer : Border
{
    private const double OpenHeight = 250;
    private readonly EditorViewModel _vm;
    private readonly Border _body = new() { Height = 0, ClipToBounds = true };
    private readonly ContentControl _content = new() { Focusable = false };
    private readonly SymbolIcon _chevron;
    private readonly TextBlock _status;
    private readonly ContentControl _statusIcon = new() { Focusable = false };
    private readonly ToggleButton _resultTab;
    private readonly ToggleButton _varsTab;
    private readonly ToggleButton _activityTab;
    private readonly ScrollViewer _scroll;
    private readonly Wpf.Ui.Controls.Button _details;
    private readonly Wpf.Ui.Controls.Button _undo;
    private readonly HashSet<string> _expandedVars = new();
    private readonly NotifyCollectionChangedEventHandler _onInspectorChanged;
    private readonly Action _onActivityChanged;
    private bool _subscribed;
    private bool _open;
    private bool _showVars;
    private bool _showActivity;
    private bool _autoShown;

    public ResultsDrawer(EditorViewModel vm)
    {
        _vm = vm;
        BorderThickness = new Thickness(0, 1, 0, 0);
        this.Dyn(BorderBrushProperty, Ui.CardStroke).Dyn(BackgroundProperty, "LayerFillColorDefaultBrush");

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid { Height = 42, Background = System.Windows.Media.Brushes.Transparent, Cursor = Cursors.Hand };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _statusIcon.Margin = new Thickness(16, 0, 8, 0);
        header.Children.Add(_statusIcon);
        _status = Ui.Text("Ready", Ui.Primary, 13.5);
        System.Windows.Documents.Typography.SetNumeralAlignment(_status, FontNumeralAlignment.Tabular);
        Grid.SetColumn(_status, 1);
        header.Children.Add(_status);
        var right = new WrapPanel { Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        _details = Ui.TextButton(Strings.Get("ResultsDrawer_SeeRunDetails"), () =>
        {
            if (_vm.LastResult is { } r) _vm.Context.Host.ShowRunDetails(r.RunId);
        }, null, ControlAppearance.Transparent);
        _details.Visibility = Visibility.Collapsed;
        _undo = Ui.TextButton(Strings.Get("ResultsDrawer_UndoFileChanges"), async () =>
        {
            if (_vm.LastResult is not { } r || !_undo.IsEnabled) return;
            _undo.IsEnabled = false;
            try { await _vm.Context.Host.UndoRunAsync(r.RunId, Window.GetWindow(this)); }
            catch (Exception ex) { StoreDiagnostics.Report("Undo file changes failed: " + ex.Message, ex); }
            finally { _undo.IsEnabled = true; }
            UpdateStatus();
        }, null, ControlAppearance.Transparent);
        _undo.ToolTip = Strings.Get("ResultsDrawer_PutBackTheFiles");
        _undo.Visibility = Visibility.Collapsed;
        right.Children.Add(_undo);
        right.Children.Add(_details);
        _chevron = Ui.Icon(SymbolRegular.ChevronUp20, 16, Ui.Secondary);
        _chevron.Margin = new Thickness(6, 0, 6, 0);
        right.Children.Add(_chevron);
        Grid.SetColumn(right, 2);
        header.Children.Add(right);
        header.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && Ui.FindAncestor<Wpf.Ui.Controls.Button>(d) is not null) return;
            SetOpen(!_open);
        };
        header.ToolTip = Strings.Get("ResultsDrawer_ShowOrHideThe");
        root.Children.Add(header);

        var bodyGrid = new Grid();
        bodyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bodyGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var tabs = new WrapPanel { Margin = new Thickness(16, 0, 16, 6) };
        _resultTab = Tab("Result", () => { _showVars = false; _showActivity = false; Render(); });
        _varsTab = Tab("Variables", () => { _showVars = true; _showActivity = false; Render(); });
        _activityTab = Tab(Strings.Get("ResultsDrawer_ActivityTab"), () => { _showVars = false; _showActivity = true; Render(); });
        tabs.Children.Add(_resultTab);
        tabs.Children.Add(_varsTab);
        tabs.Children.Add(_activityTab);
        bodyGrid.Children.Add(tabs);
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(16, 4, 16, 12), Content = _content, Height = OpenHeight - 46 };
        Grid.SetRow(_scroll, 1);
        bodyGrid.Children.Add(_scroll);
        _body.Child = bodyGrid;
        Grid.SetRow(_body, 1);
        root.Children.Add(_body);
        Child = root;

        _onInspectorChanged = (_, _) => { if (_open && _showVars) RenderVariables(); UpdateTabs(); };
        _onActivityChanged = () => { if (_open && _showActivity) RenderActivity(); };
        Subscribe();
        Loaded += (_, _) => Subscribe();
        Unloaded += (_, _) => Unsubscribe();
        UpdateStatus();
        Render();
    }

    private void Subscribe()
    {
        if (_subscribed) return;
        _subscribed = true;
        _vm.PropertyChanged += OnVmChanged;
        _vm.Inspector.CollectionChanged += _onInspectorChanged;
        _vm.ActivityChanged += _onActivityChanged;
        _vm.PropertyChanged += OnPausedForActivity;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        _vm.PropertyChanged -= OnVmChanged;
        _vm.Inspector.CollectionChanged -= _onInspectorChanged;
        _vm.ActivityChanged -= _onActivityChanged;
        _vm.PropertyChanged -= OnPausedForActivity;
    }

    /// <summary>A step-by-step run waits for the user, so the log opens by itself to show what has happened so far.</summary>
    private void OnPausedForActivity(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EditorViewModel.IsRunning) && !_vm.IsRunning) _autoShown = false;
        if (e.PropertyName != nameof(EditorViewModel.IsPaused) || !_vm.IsPaused || _autoShown) return;
        _autoShown = true;   // once per run: after that the user's own tab choice stays
        _showVars = false;
        _showActivity = true;
        Render();
        SetOpen(true);
    }

    private ToggleButton Tab(string text, Action click)
    {
        var b = new ToggleButton { Content = text, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 6, 0), FontSize = 13 };
        System.Windows.Documents.Typography.SetNumeralAlignment(b, FontNumeralAlignment.Tabular);
        b.Click += (_, _) => click();
        return b;
    }

    public void SetOpen(bool open)
    {
        if (_open == open) return;
        _open = open;
        Motion.Animate(_body, HeightProperty, null, open ? OpenHeight : 0, 180, Motion.Settle);
        _chevron.Symbol = open ? SymbolRegular.ChevronDown20 : SymbolRegular.ChevronUp20;
        if (open) Render();
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(EditorViewModel.StatusText):
            case nameof(EditorViewModel.IsRunning):
                UpdateStatus();
                break;
            case nameof(EditorViewModel.LastResult):
                UpdateStatus();
                _showVars = false;
                _showActivity = false;
                Render();
                if (_vm.LastResult is { } r && (r.IsDryRun || r.Status == RunStatus.Failed || (r.Status == RunStatus.Succeeded && r.Output.Count > 0))) SetOpen(true);
                break;
        }
    }

    private void UpdateStatus()
    {
        _status.Text = _vm.StatusText;
        FrameworkElement icon;
        if (_vm.IsRunning) icon = new ProgressRing { IsIndeterminate = true, Width = 18, Height = 18 };
        else if (_vm.LastResult is { } r)
            icon = r.Status switch
            {
                RunStatus.Succeeded => Ui.Icon(SymbolRegular.CheckmarkCircle20, 18, Ui.Success),
                RunStatus.Failed => Ui.Icon(SymbolRegular.DismissCircle20, 18, Ui.Critical),
                _ => Ui.Icon(SymbolRegular.Stop20, 18, Ui.Secondary),
            };
        else icon = Ui.Icon(SymbolRegular.Play20, 18, Ui.Tertiary);
        _statusIcon.Content = icon;
        _details.Visibility = _vm.LastResult is not null && !_vm.IsRunning ? Visibility.Visible : Visibility.Collapsed;
        _undo.Visibility = _vm.LastResult is { } last && !_vm.IsRunning && _vm.Context.Host.CanUndoRun(last.RunId) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateTabs()
    {
        _resultTab.IsChecked = !_showVars && !_showActivity;
        _varsTab.IsChecked = _showVars;
        _activityTab.IsChecked = _showActivity;
        _varsTab.Content = _vm.Inspector.Count > 0 ? $"Variables ({_vm.Inspector.Count})" : "Variables";
    }

    private void Render()
    {
        UpdateTabs();
        if (_showActivity) RenderActivity();
        else if (_showVars) RenderVariables();
        else RenderResult();
    }

    /// <summary>One line per step as it starts and finishes, newest at the bottom, scrolled to the end as lines arrive.</summary>
    private void RenderActivity()
    {
        var lines = _vm.ActivityLines();
        var stack = new StackPanel();
        if (lines.Count == 0)
        {
            stack.Children.Add(Ui.Text(Strings.Get("ResultsDrawer_ActivityEmpty"), Ui.Secondary, 13.5, wrap: true));
            _content.Content = stack;
            return;
        }
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var copy = Ui.IconButton(SymbolRegular.Copy20, Strings.Get("ResultsDrawer_CopyActivity"), () =>
        {
            try { Clipboard.SetText(string.Join(Environment.NewLine, _vm.ActivityLines())); } catch { }
        }, 28, 14);
        DockPanel.SetDock(copy, Dock.Right);
        head.Children.Add(copy);
        head.Children.Add(Ui.Text(Strings.Get("ResultsDrawer_ActivityTab"), Ui.Secondary, 12, FontWeights.SemiBold));
        stack.Children.Add(head);
        var activityLineName = Strings.Get("ResultsDrawer_ActivityLine");
        foreach (var line in lines) stack.Children.Add(Ui.SelectableText(line, Ui.Primary, 13, wrap: true, automationName: activityLineName));
        _content.Content = stack;
        _scroll.Dispatcher.BeginInvoke(new Action(_scroll.ScrollToEnd), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void RenderResult()
    {
        var r = _vm.LastResult;
        var stack = new StackPanel();
        if (r is null)
        {
            stack.Children.Add(Ui.Text(_vm.IsRunning ? "Running… the result appears here when it's done." : Strings.Get("ResultsDrawer_RunTheShortcutTo"), Ui.Secondary, 13.5, wrap: true));
        }
        else
        {
            if (r.IsDryRun)
            {
                var banner = new Border { CornerRadius = Radius.Card, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 10), BorderThickness = new Thickness(1) };
                banner.SetResourceReference(Border.BackgroundProperty, Ui.CardFill);
                banner.SetResourceReference(Border.BorderBrushProperty, "DsAccentBrush");
                var bs = new StackPanel();
                bs.Children.Add(Ui.Text(Strings.Get("ResultsDrawer_DryRunBanner"), Ui.Primary, 13.5, FontWeights.SemiBold, wrap: true));
                if (r.DryRunPlan is { } plan)
                {
                    bs.Children.Add(Ui.Text(plan.Summary(), Ui.Secondary, 13, wrap: true));
                    foreach (var c in plan.Changes.Where(c => c.ChangesFiles).Take(20))
                        bs.Children.Add(Ui.Text("• " + c.Describe(), Ui.Primary, 12.5, wrap: true));
                }
                banner.Child = bs;
                stack.Children.Add(banner);
            }
            if (r.Status == RunStatus.Failed)
            {
                var b = new Border { CornerRadius = Radius.Card, Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 12) };
                b.SetResourceReference(Border.BackgroundProperty, "DsCriticalBackgroundBrush");
                var s = new StackPanel();
                s.Children.Add(Ui.SelectableText(Strings.Get("ResultsDrawer_ItDidntFinish"), Ui.Primary, 14, FontWeights.SemiBold, automationName: Strings.Get("ResultsDrawer_ErrorTitle")));
                s.Children.Add(Ui.SelectableText(r.ErrorMessage ?? Strings.Get("ResultsDrawer_SomethingWentWrong"), Ui.Primary, 13.5, wrap: true, automationName: Strings.Get("ResultsDrawer_ErrorTitle")));
                s.Children.Add(ExplainPanelFor(r));
                b.Child = s;
                stack.Children.Add(b);
            }
            if (r.Output.Count > 0)
            {
                var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var copy = Ui.TextButton("Copy", () =>
                {
                    try { Clipboard.SetText(r.Output.AsText()); } catch { }
                }, SymbolRegular.Copy20);
                DockPanel.SetDock(copy, Dock.Right);
                head.Children.Add(copy);
                head.Children.Add(Ui.Text("Result", Ui.Secondary, 12, FontWeights.SemiBold));
                stack.Children.Add(head);
                stack.Children.Add(ContentView.Build(r.Output));
            }
            else if (r.Status != RunStatus.Failed && !r.IsDryRun)
                stack.Children.Add(Ui.Text(r.Status == RunStatus.Cancelled ? "You stopped it before it finished." : "It finished without a result. Add \"Show Result\" at the end to see something here.", Ui.Secondary, 13.5, wrap: true));
        }
        _content.Content = stack;
    }

    private ExplainFixPanel? _explainPanel;
    private RunResult? _explainFor;

    /// <summary>Kept per run so an explanation stays on screen when the drawer switches tabs.</summary>
    private ExplainFixPanel ExplainPanelFor(RunResult run)
    {
        if (_explainPanel is null || !ReferenceEquals(_explainFor, run))
        {
            var host = _vm.Context.Host;
            var shortcut = _vm.Shortcut.Clone();
            _explainFor = run;
            _explainPanel = new ExplainFixPanel(new ExplainFixSource(
                ct => host.ExplainRunAsync(shortcut, run, ct),
                ct => host.FixRunAsync(shortcut, run, ct),
                fix => ShortcutEditor.OpenSuggestedFix(shortcut, fix, _vm.Context, Window.GetWindow(this)),
                host.OpenAiSettings, () => host.CanDescribeWithAi, host.AiPrivacyLine, FixPrivacyLine: host.AiFixPrivacyLine));
        }
        (_explainPanel.Parent as Panel)?.Children.Remove(_explainPanel);
        return _explainPanel;
    }

    private void RenderVariables()
    {
        var stack = new StackPanel();
        if (_vm.Inspector.Count == 0)
        {
            stack.Children.Add(Ui.Text(Strings.Get("ResultsDrawer_RunTheShortcutAnd"), Ui.Secondary, 13.5, wrap: true));
            _content.Content = stack;
            return;
        }
        foreach (var item in _vm.Inspector)
        {
            var card = new Border { CornerRadius = Radius.Card, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 6), BorderThickness = new Thickness(1) };
            card.SetResourceReference(Border.BorderBrushProperty, Ui.CardStroke);
            card.SetResourceReference(Border.BackgroundProperty, Ui.CardFill);
            var cardStack = new StackPanel();
            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 140, MaxWidth = 260 });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition());
            var chip = Ui.IconChip(item.Icon, item.ColorKey, 24, 14, 6);
            chip.Margin = new Thickness(0, 0, 10, 0);
            headerGrid.Children.Add(chip);
            var name = Ui.Text(item.Name, Ui.Primary, 13.5, FontWeights.SemiBold);
            Grid.SetColumn(name, 1);
            headerGrid.Children.Add(name);
            var kind = Ui.Text(item.Kind, Ui.Tertiary, 12);
            kind.Margin = new Thickness(8, 0, 12, 0);
            Grid.SetColumn(kind, 2);
            headerGrid.Children.Add(kind);
            var preview = Ui.Text(item.Preview, Ui.Secondary, 13);
            Grid.SetColumn(preview, 3);
            headerGrid.Children.Add(preview);
            var expanded = _expandedVars.Contains(item.Name);
            var tip = Strings.Get(expanded ? "ResultsDrawer_CollapseVariableTip" : "ResultsDrawer_ExpandVariableTip");
            var toggle = new ToggleButton
            {
                Template = Ui.TransparentButtonTemplate(),
                Content = headerGrid,
                IsChecked = expanded,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = tip,
            };
            toggle.SetResourceReference(FocusVisualStyleProperty, "DsFocusVisual");
            System.Windows.Automation.AutomationProperties.SetName(toggle, $"{item.Name}, {item.Kind}, {item.Preview}");
            System.Windows.Automation.AutomationProperties.SetHelpText(toggle, tip);
            var varName = item.Name;
            toggle.Click += (_, _) =>
            {
                if (!_expandedVars.Remove(varName)) _expandedVars.Add(varName);
                RenderVariables();
            };
            cardStack.Children.Add(toggle);
            if (expanded)
            {
                var detail = ContentView.Build(item.Value, 160);
                detail.Margin = new Thickness(34, 8, 0, 0);
                cardStack.Children.Add(detail);
            }
            card.Child = cardStack;
            stack.Children.Add(card);
        }
        _content.Content = stack;
    }
}
