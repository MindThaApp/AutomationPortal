using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;

namespace AutomationPortal.App.Dialogs;

/// <summary>Upcoming reminders and timers: inspect scheduled items and cancel them before they fire.</summary>
public static class RemindersDialog
{
    public static Task ShowAsync(Window? owner, AppHost host)
    {
        var body = new StackPanel();
        body.Children.Add(Ui.Text(Strings.Get("RemindersDialog_Intro")));
        var list = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        body.Children.Add(list);

        var dlg = new FlowDialog(
            Strings.Get("RemindersDialog_Title"),
            body,
            Strings.Get("RemindersDialog_Close"),
            secondaryText: null,
            width: 580);

        Wpf.Ui.Controls.Button? cancelAllButton = null;
        var strings = ReminderFormatStrings.FromResources();

        static FrameworkElement EmptyNote()
        {
            var chip = new Border { Width = 56, Height = 56, CornerRadius = new CornerRadius(16), HorizontalAlignment = HorizontalAlignment.Center };
            chip.SetResourceReference(Border.BackgroundProperty, "FlowEmptyGradient");
            var glyph = Ui.Icon("Clock24", 28);
            glyph.SetResourceReference(Control.ForegroundProperty, "FlowChipForeground");
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            glyph.VerticalAlignment = VerticalAlignment.Center;
            chip.Child = glyph;
            var text = Ui.Text(Strings.Get("RemindersDialog_Empty"), secondary: true);
            text.TextAlignment = TextAlignment.Center;
            text.Margin = new Thickness(0, 12, 0, 0);
            var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 8) };
            panel.Children.Add(chip);
            panel.Children.Add(text);
            panel.Visibility = Visibility.Collapsed;
            panel.Dispatcher.BeginInvoke(() => EmptyReveal.Set(panel, true));
            return panel;
        }

        void Refresh()
        {
            list.Children.Clear();
            var rows = ReminderFormatting.BuildRows(
                host.TriggerHost.Reminders.List(),
                DateTimeOffset.Now,
                id => host.Library.GetById(id)?.Name,
                strings);
            if (cancelAllButton is not null) cancelAllButton.IsEnabled = rows.Count > 0;
            if (rows.Count == 0)
            {
                list.Children.Add(EmptyNote());
                return;
            }
            foreach (var row in rows) list.Children.Add(BuildRow(row));
        }

        FrameworkElement BuildRow(ReminderRowModel row)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var chip = Ui.Chip("Clock24", row.IsOverdue ? "orange" : "blue", 36, 18);
            chip.Margin = new Thickness(0, 0, 12, 0);
            chip.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(chip);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Ui.Text(row.Title, weight: FontWeights.SemiBold));
            if (row.Body is not null)
                text.Children.Add(Ui.Text(row.Body, secondary: true, size: 12.5));
            text.Children.Add(Ui.Text(row.Detail, secondary: true, size: 12));
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            var cancel = new Wpf.Ui.Controls.Button
            {
                Content = Strings.Get("RemindersDialog_Cancel"),
                MinWidth = 84,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
                ToolTip = Strings.Get("RemindersDialog_Cancel_Tip"),
            };
            AutomationProperties.SetName(cancel, Strings.Format("RemindersDialog_Cancel_Name", row.Title));
            AutomationProperties.SetHelpText(cancel, Strings.Get("RemindersDialog_Cancel_Tip"));
            cancel.Click += async (_, _) => await CancelOneAsync(row);
            Grid.SetColumn(cancel, 2);
            grid.Children.Add(cancel);
            return grid;
        }

        async Task CancelOneAsync(ReminderRowModel row)
        {
            try
            {
                host.TriggerHost.Reminders.Cancel(row.Id);
            }
            catch (Exception ex) when (ex is LibraryException or IOException or UnauthorizedAccessException)
            {
                if (ex is not LibraryException) AppLog.Write("Cancel reminder failed: " + ex);
                await Prompts.MessageAsync(
                    dlg,
                    Strings.Get("RemindersDialog_CouldntCancel"),
                    ex is LibraryException ? ex.Message : Strings.Get("Error_SomethingWentWrong"));
            }
            Refresh();
        }

        async void CancelAll()
        {
            try
            {
                var items = host.TriggerHost.Reminders.List();
                if (items.Count == 0) return;
                var bodyText = items.Count == 1
                    ? Strings.Get("RemindersDialog_CancelAllConfirmOne")
                    : Strings.Format("RemindersDialog_CancelAllConfirmMany", items.Count);
                if (!await Prompts.ConfirmAsync(
                        dlg,
                        Strings.Get("RemindersDialog_CancelAllTitle"),
                        bodyText,
                        Strings.Get("RemindersDialog_CancelAll"),
                        danger: true)) return;

                foreach (var item in items) host.TriggerHost.Reminders.Cancel(item.Id);
                Refresh();
            }
            catch (Exception ex)
            {
                try
                {
                    if (ex is not LibraryException) AppLog.Write("Cancel all reminders failed: " + ex);
                    Refresh();
                    await Prompts.MessageAsync(
                        dlg,
                        Strings.Get("RemindersDialog_CouldntCancel"),
                        ex is LibraryException ? ex.Message : Strings.Get("Error_SomethingWentWrong"));
                }
                catch (Exception) { }
            }
        }

        void OnRemindersChanged(object? sender, EventArgs e) => dlg.Dispatcher.BeginInvoke(Refresh);
        var refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        void OnTick(object? sender, EventArgs e) => Refresh();

        host.TriggerHost.Reminders.Changed += OnRemindersChanged;
        refreshTimer.Tick += OnTick;
        refreshTimer.Start();

        dlg.Closed += (_, _) =>
        {
            refreshTimer.Stop();
            refreshTimer.Tick -= OnTick;
            host.TriggerHost.Reminders.Changed -= OnRemindersChanged;
        };

        cancelAllButton = dlg.AddLeftButton(Strings.Get("RemindersDialog_CancelAll"), CancelAll);
        Refresh();
        return dlg.ShowTopmostAsync(default, owner);
    }
}
