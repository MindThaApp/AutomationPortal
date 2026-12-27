using System.Windows;
using System.Windows.Controls;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;

namespace AutomationPortal.App.Dialogs;

/// <summary>"Choose a shortcut to run on these items": lists the shortcuts and returns the one the user picks, or null.</summary>
public static class PickShortcutDialog
{
    private const int NamesShown = 5;

    /// <summary>The item count and the first few names, for the top of the picker.</summary>
    public static string Describe(IReadOnlyList<string> items)
    {
        var names = items.Take(NamesShown).Select(p => Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } n ? n : p).ToList();
        var text = $"{items.Count} item{(items.Count == 1 ? "" : "s")}: {string.Join(", ", names)}";
        return items.Count > NamesShown ? text + $" and {items.Count - NamesShown} more" : text;
    }

    public static async Task<Shortcut?> ShowAsync(Window? owner, IReadOnlyList<string> items, IEnumerable<Shortcut> shortcuts)
    {
        var list = shortcuts.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var itemsSummary = items.Count > 0 ? Describe(items) : string.Empty;
        var initialState = PickShortcutDialogStateModel.Evaluate(new PickShortcutDialogInput(
            ItemCount: items.Count,
            ItemsSummary: itemsSummary,
            ShortcutCount: list.Count,
            SelectedShortcutName: list.Count > 0 ? list[0].Name : null));

        var body = new StackPanel();
        var statusText = Ui.SelectableText(initialState.StatusLine, isTabStop: false);
        body.Children.Add(statusText);

        var summaryText = Ui.SelectableText(initialState.ItemsSummaryLine ?? string.Empty, size: 12, brush: "DsTextSecondaryBrush", isTabStop: false);
        summaryText.Visibility = initialState.ShowItemsSummary ? Visibility.Visible : Visibility.Collapsed;
        body.Children.Add(summaryText);

        var box = new ListBox
        {
            MaxHeight = 280,
            Margin = new Thickness(0, 12, 0, 0),
            DisplayMemberPath = nameof(Shortcut.Name),
            ItemsSource = list,
            Visibility = initialState.ShowShortcutList ? Visibility.Visible : Visibility.Collapsed,
            IsEnabled = initialState.CanSelectShortcut,
        };
        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(System.Windows.Automation.AutomationProperties.NameProperty, new System.Windows.Data.Binding(nameof(Shortcut.Name))));
        box.ItemContainerStyle = itemStyle;
        if (initialState.ShowShortcutList)
        {
            box.SelectedIndex = 0;
            body.Children.Add(box);
        }

        var dlg = new FlowDialog(
            Strings.Get("PickShortcutDialog_RunAShortcutOn"),
            body,
            initialState.ShowPrimaryButton ? initialState.PrimaryButtonText : null,
            initialState.SecondaryButtonText,
            width: 460);

        PickShortcutDialogViewState CurrentState() => PickShortcutDialogStateModel.Evaluate(new PickShortcutDialogInput(
            ItemCount: items.Count,
            ItemsSummary: itemsSummary,
            ShortcutCount: list.Count,
            SelectedShortcutName: (box.SelectedItem as Shortcut)?.Name));

        void ApplyState(PickShortcutDialogViewState state)
        {
            statusText.Text = state.StatusLine;
            summaryText.Text = state.ItemsSummaryLine ?? string.Empty;
            summaryText.Visibility = state.ShowItemsSummary ? Visibility.Visible : Visibility.Collapsed;
            box.Visibility = state.ShowShortcutList ? Visibility.Visible : Visibility.Collapsed;
            box.IsEnabled = state.CanSelectShortcut;
            if (state.ShowPrimaryButton)
            {
                dlg.SetPrimaryEnabled(state.CanRunShortcut);
            }
        }

        ApplyState(initialState);
        box.SelectionChanged += (_, _) => ApplyState(CurrentState());
        dlg.Validate = () => CurrentState().CanRunShortcut;
        if (initialState.ShowShortcutList)
        {
            dlg.FocusWhenShown(box);
            box.MouseDoubleClick += (_, _) => { if (CurrentState().CanRunShortcut) dlg.Accept(); };
        }

        return await dlg.ShowTopmostAsync(default, owner) ? box.SelectedItem as Shortcut : null;
    }
}
