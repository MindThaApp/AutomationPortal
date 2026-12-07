using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AutomationPortal.Core;
using Wpf.Ui.Controls;

namespace AutomationPortal.App.Pages;

/// <summary>
/// Viewable and clearable list of local per-result AI thumbs up/down ratings in Settings › Feedback &amp; learning.
/// Subscribes to <see cref="LocalAiFeedbackStore.Changed"/> while loaded and unsubscribes on unload.
/// </summary>
internal sealed class AiFeedbackSettingsPanel : StackPanel
{
    private readonly AppHost _host;
    private readonly System.Windows.Controls.TextBlock _summary;
    private readonly Wpf.Ui.Controls.Button _clearButton;
    private readonly StackPanel _listHost;
    private bool _subscribed;

    public AiFeedbackSettingsPanel(AppHost host)
    {
        _host = host;

        var card = new Border
        {
            Padding = new Thickness(16, 14, 16, 14),
            Margin = new Thickness(0, 4, 0, 8),
            CornerRadius = AutomationPortal.Editor.Radius.Card,
            BorderThickness = new Thickness(1),
        };
        card.SetResourceReference(Border.BackgroundProperty, "DsCardBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "DsStrokeBrush");

        var content = new StackPanel();

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headerText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new System.Windows.Controls.TextBlock
        {
            Text = Strings.Get("SettingsPage_AiFeedbackTitle"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
        };
        title.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "DsTextPrimaryBrush");
        _summary = new System.Windows.Controls.TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            Margin = new Thickness(0, 2, 0, 0),
        };
        _summary.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "DsTextSecondaryBrush");
        headerText.Children.Add(title);
        headerText.Children.Add(_summary);
        Grid.SetColumn(headerText, 0);
        header.Children.Add(headerText);

        _clearButton = new Wpf.Ui.Controls.Button
        {
            Content = Strings.Get("SettingsPage_AiFeedbackClear"),
            Icon = new SymbolIcon(SymbolRegular.Delete20),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            ToolTip = Strings.Get("SettingsPage_AiFeedbackClearTip"),
        };
        AutomationProperties.SetName(_clearButton, Strings.Get("SettingsPage_AiFeedbackClear"));
        AutomationProperties.SetHelpText(_clearButton, Strings.Get("SettingsPage_AiFeedbackClearTip"));
        _clearButton.Click += OnClearClick;
        Grid.SetColumn(_clearButton, 1);
        header.Children.Add(_clearButton);
        content.Children.Add(header);

        _listHost = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 240,
            Content = _listHost,
        };
        content.Children.Add(scroll);

        card.Child = content;
        Children.Add(card);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        Refresh();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            _host.AiFeedback.Changed += OnStoreChanged;
            _subscribed = true;
        }
        Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            _host.AiFeedback.Changed -= OnStoreChanged;
            _subscribed = false;
        }
    }

    private void OnStoreChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(Refresh);

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        try { _host.AiFeedback.Clear(); }
        catch (Exception ex) { AppLog.Write("Clear local AI feedback failed: " + ex.Message); }
    }

    private void Refresh()
    {
        var entries = _host.AiFeedback.LoadAll();
        _clearButton.IsEnabled = entries.Count > 0;
        _listHost.Children.Clear();

        if (entries.Count == 0)
        {
            _summary.Text = Strings.Get("SettingsPage_AiFeedbackEmpty");
            return;
        }

        var up = entries.Count(e => e.Helpful);
        var down = entries.Count - up;
        _summary.Text = string.Format(Strings.Get("SettingsPage_AiFeedbackSummary"), entries.Count, up, down);

        foreach (var entry in entries.Take(50))
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new SymbolIcon(entry.Helpful ? SymbolRegular.ThumbLike20 : SymbolRegular.ThumbDislike20)
            {
                FontSize = 15,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 8, 0),
            };
            icon.SetResourceReference(Control.ForegroundProperty, entry.Helpful ? "DsAccentBrush" : "DsCriticalBrush");
            Grid.SetColumn(icon, 0);
            row.Children.Add(icon);

            var details = new StackPanel();
            var label = string.IsNullOrWhiteSpace(entry.ContextLabel) ? SourceLabel(entry.Source) : entry.ContextLabel;
            var heading = new System.Windows.Controls.TextBlock
            {
                Text = label,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            };
            heading.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "DsTextPrimaryBrush");
            details.Children.Add(heading);

            if (!string.IsNullOrWhiteSpace(entry.Reason))
            {
                var reason = new System.Windows.Controls.TextBlock
                {
                    Text = entry.Reason,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0),
                };
                reason.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "DsTextSecondaryBrush");
                details.Children.Add(reason);
            }
            Grid.SetColumn(details, 1);
            row.Children.Add(details);

            var when = new System.Windows.Controls.TextBlock
            {
                Text = entry.Timestamp.ToLocalTime().ToString("g"),
                FontSize = 11.5,
                Margin = new Thickness(10, 2, 0, 0),
                VerticalAlignment = VerticalAlignment.Top,
            };
            when.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "DsTextSecondaryBrush");
            Grid.SetColumn(when, 2);
            row.Children.Add(when);

            _listHost.Children.Add(row);
        }
    }

    private static string SourceLabel(AiFeedbackSourceKind kind) => kind switch
    {
        AiFeedbackSourceKind.AiDraft => Strings.Get("SettingsPage_AiFeedbackSourceDraft"),
        AiFeedbackSourceKind.ExplainError => Strings.Get("SettingsPage_AiFeedbackSourceExplain"),
        AiFeedbackSourceKind.ExplainShortcut => Strings.Get("SettingsPage_AiFeedbackSourceExplainShortcut"),
        AiFeedbackSourceKind.FixDraft => Strings.Get("SettingsPage_AiFeedbackSourceFix"),
        _ => Strings.Get("SettingsPage_AiFeedbackSourceDraft"),
    };
}
