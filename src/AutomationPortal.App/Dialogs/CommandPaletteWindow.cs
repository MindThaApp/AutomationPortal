using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AutomationPortal.App.Logic;
using AutomationPortal.Editor;
using Portal.Shell.Flyouts;
using Wpf.Ui.Controls;

namespace AutomationPortal.App.Dialogs;

/// <summary>
/// Ctrl+K: one box that finds a shortcut (Enter runs it, Ctrl+Enter edits it), a Gallery item, a page or a command.
/// Closes when it loses focus or on Esc. Never changes anything by itself; the owner decides what a choice does.
/// </summary>
public sealed class CommandPaletteWindow : LightDismissWindow
{
    private readonly IReadOnlyList<PaletteEntry> _all;
    private readonly Action<PaletteEntry, bool> _choose;
    private readonly Action<string>? _create;
    private readonly Wpf.Ui.Controls.TextBox _box;
    private readonly ListBox _list;
    private readonly StackPanel _emptyPanel;
    private readonly TextBlock _empty;
    private readonly Wpf.Ui.Controls.Button _emptyAction;
    private readonly TranslateTransform _slide;
    private CommandPaletteModel? _state;
    private bool _done;

    private CommandPaletteWindow(Window? owner, IReadOnlyList<PaletteEntry> all, Action<PaletteEntry, bool> choose, Action<string>? create)
    {
        _all = all;
        _choose = choose;
        _create = create;
        Title = Strings.Get("CommandPaletteWindow_CommandPalette");
        Width = Math.Min(620, SystemParameters.WorkArea.Width * 0.95);
        Height = Math.Min(480, SystemParameters.WorkArea.Height * 0.9);
        AutomationProperties.SetIsDialog(this, true);
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        // Acrylic like Quick Run and Quick Panel: this surface pops up and goes, so it lets the backdrop show through.
        WindowBackdropType = WindowBackdropType.Acrylic;
        ExtendsContentIntoTitleBar = true;
        UseLayoutRounding = true;
        SetResourceReference(ForegroundProperty, "DsTextPrimaryBrush");
        FontFamily = Application.Current?.TryFindResource("FlowFont") as FontFamily ?? new FontFamily(Strings.Get("CommandPaletteWindow_SegoeUIVariable"));
        if (owner is { IsVisible: true }) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(new TitleBar { Title = Strings.Get("CommandPaletteWindow_CommandPalette"), ShowMinimize = false, ShowMaximize = false, CanMaximize = false });

        _box = new Wpf.Ui.Controls.TextBox
        {
            PlaceholderText = Strings.Get("CommandPaletteWindow_TypeAShortcutA"),
            Margin = new Thickness(16, 4, 16, 8),
            FontSize = 16,
            ToolTip = Strings.Get("CommandPaletteWindow_Search_Tip"),
        };
        AutomationProperties.SetName(_box, "Command palette search");
        AutomationProperties.SetHelpText(_box, Strings.Get("CommandPaletteWindow_Search_Tip"));
        _box.TextChanged += (_, _) => Refresh();
        PreviewKeyDown += OnKeyDown;
        Grid.SetRow(_box, 1);
        root.Children.Add(_box);

        _list = new ListBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, Margin = new Thickness(8, 0, 8, 0), Focusable = false };
        AutomationProperties.SetName(_list, Strings.Get("CommandPaletteWindow_CommandPalette"));
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(_list, d) is ListBoxItem item) Choose(item.DataContext as PaletteEntry, false);
        };
        Grid.SetRow(_list, 2);
        root.Children.Add(_list);

        _emptyPanel = new StackPanel { Margin = new Thickness(24, 12, 24, 0), Visibility = Visibility.Collapsed };
        _empty = new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap };
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "DsTextSecondaryBrush");
        _emptyAction = new Wpf.Ui.Controls.Button { Appearance = ControlAppearance.Primary, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        _emptyAction.Click += (_, _) =>
        {
            if (_state is { PrimaryAction: CommandPalettePrimaryAction.CreateShortcut, CreateShortcutName: { } name } && _create is not null)
            {
                Finish();
                _create(name);
            }
            else if (_state is { CanClearSearch: true })
            {
                _box.Text = "";
                _box.Focus();
            }
        };
        _emptyPanel.Children.Add(_empty);
        _emptyPanel.Children.Add(_emptyAction);
        Grid.SetRow(_emptyPanel, 2);
        root.Children.Add(_emptyPanel);

        var hint = new TextBlock { Text = Strings.Get("CommandPaletteWindow_EnterRunOrOpen"), FontSize = 13, Margin = new Thickness(18, 8, 18, 12) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "DsTextTertiaryBrush");
        Grid.SetRow(hint, 3);
        root.Children.Add(hint);
        _slide = new TranslateTransform();
        root.RenderTransform = _slide;
        Content = root;

        _list.ItemTemplate = BuildTemplate();

        var flyout = InitializeFlyout(
            root,
            FlyoutWindowTeardown.DwmCornerRound,
            WindowBackdropType.Acrylic,
            topmost: false,
            closeOnHide: true);
        flyout.CancelAnimations = CancelSlideAndFade;
        flyout.Dismissed += _ => _done = true;
    }

    public static void Open(Window? owner, IReadOnlyList<PaletteEntry> all, Action<PaletteEntry, bool> choose, System.Diagnostics.Stopwatch? watch = null, Action<string>? create = null)
    {
        var window = new CommandPaletteWindow(owner, all, choose, create);
        if (watch is not null)
            window.ContentRendered += (_, _) => AutomationPortal.App.Infrastructure.SpeedBudget.Log("palette ready", watch, AutomationPortal.App.Infrastructure.SpeedBudget.PaletteReadyMs);

        window.Opacity = Motion.Reduced ? 1 : 0;
        window.Flyout.Show(
            layoutBeforeShow: () =>
            {
                if (owner is { IsVisible: true })
                {
                    window.Left = owner.Left + (owner.ActualWidth > 0 ? owner.ActualWidth : owner.Width) / 2 - window.Width / 2;
                    window.Top = owner.Top + (owner.ActualHeight > 0 ? owner.ActualHeight : owner.Height) / 2 - window.Height / 2;
                }
                else
                {
                    AutomationPortal.App.Infrastructure.WindowPlacement.CenterOnActiveMonitor(window, topmost: false);
                }
            },
            afterShow: () =>
            {
                window._box.Focus();
                Keyboard.Focus(window._box);
                window.Refresh();
                Motion.Animate(window._slide, TranslateTransform.YProperty, -10, 0, MotionRole.Enter);
                Motion.Animate(window, OpacityProperty, 0, 1, MotionRole.Enter);
            });
    }

    private void CancelSlideAndFade()
    {
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        _slide.BeginAnimation(TranslateTransform.YProperty, null);
        _slide.Y = 0;
    }

    private static DataTemplate BuildTemplate()
    {
        // Built in code like the rest of this window: a title, with a plain-words kind and detail under it.
        var template = new DataTemplate(typeof(PaletteEntry));
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 6, 10, 6));
        var title = new FrameworkElementFactory(typeof(TextBlock));
        title.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(PaletteEntry.Title)));
        title.SetValue(TextBlock.FontSizeProperty, 14.0);
        title.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        var detail = new FrameworkElementFactory(typeof(TextBlock));
        detail.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(PaletteEntry.Detail)));
        detail.SetValue(TextBlock.FontSizeProperty, TypeRamp.Readable);
        detail.SetResourceReference(TextBlock.ForegroundProperty, "DsTextSecondaryBrush");
        detail.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        panel.AppendChild(title);
        panel.AppendChild(detail);
        template.VisualTree = panel;
        return template;
    }

    private void Refresh()
    {
        var matches = PaletteSearch.Rank(_all, _box.Text).ToList();
        _list.ItemsSource = matches;
        if (matches.Count > 0) _list.SelectedIndex = 0;

        var model = CommandPaletteStateModel.Evaluate(new CommandPaletteInput(
            TotalCount: _all.Count,
            MatchCount: matches.Count,
            Query: _box.Text,
            SelectedEntry: _list.SelectedItem as PaletteEntry,
            CanCreate: _create is not null));
        _state = model;

        _list.Visibility = model.ShowList ? Visibility.Visible : Visibility.Collapsed;
        _emptyPanel.Visibility = model.ShowEmptyState ? Visibility.Visible : Visibility.Collapsed;
        _empty.Text = model.StatusLine;
        _emptyAction.Visibility = model.ShowEmptyActionButton ? Visibility.Visible : Visibility.Collapsed;
        _emptyAction.Content = model.PrimaryActionLabel;
        _emptyAction.ToolTip = model.PrimaryActionLabel;
        AutomationProperties.SetName(_emptyAction, model.PrimaryActionLabel);
        AutomationProperties.SetHelpText(_emptyAction, model.PrimaryActionLabel);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: e.Handled = true; Finish(FlyoutDismissReason.EscapeKey); break;
            case Key.Down: Move(1); e.Handled = true; break;
            case Key.Up: Move(-1); e.Handled = true; break;
            case Key.Enter:
                e.Handled = true;
                var enter = PaletteEnter.Decide(_list.SelectedItem as PaletteEntry, _box.Text);
                if (enter.NewShortcutName is { } name && _create is not null) { Finish(); _create(name); }
                else Choose(enter.Entry, Keyboard.Modifiers == ModifierKeys.Control);
                break;
        }
    }

    private void Move(int delta)
    {
        if (_list.Items.Count == 0) return;
        var i = (_list.SelectedIndex + delta + _list.Items.Count) % _list.Items.Count;
        _list.SelectedIndex = i;
        _list.ScrollIntoView(_list.SelectedItem);
    }

    private void Choose(PaletteEntry? entry, bool secondary)
    {
        if (entry is null) return;
        Finish();
        _choose(entry, secondary);
    }

    private void Finish(FlyoutDismissReason reason = FlyoutDismissReason.ProgrammaticHide)
    {
        if (_done) return;
        _done = true;
        HideFlyout(reason);
    }
}
