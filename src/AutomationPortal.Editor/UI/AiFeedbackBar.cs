using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using AutomationPortal.Core;
using Wpf.Ui.Controls;

namespace AutomationPortal.Editor.UI;

/// <summary>
/// Compact thumbs up / thumbs down + optional reason control for per-AI-result local feedback.
/// Stores ratings in <see cref="LocalAiFeedbackStore"/> inside Automation Portal's data root.
/// </summary>
public sealed class AiFeedbackBar : StackPanel
{
    private readonly LocalAiFeedbackStore _store;
    private readonly AiFeedbackSourceKind _source;
    private readonly string? _contextLabel;
    private readonly Wpf.Ui.Controls.Button _upButton;
    private readonly Wpf.Ui.Controls.Button _downButton;
    private readonly Grid _reasonRow;
    private readonly Wpf.Ui.Controls.TextBox _reasonBox;
    private readonly Wpf.Ui.Controls.Button _saveButton;
    private readonly System.Windows.Controls.TextBlock _savedText;
    private string? _entryId;
    private bool? _helpful;

    public AiFeedbackBar(LocalAiFeedbackStore store, AiFeedbackSourceKind source, string? contextLabel = null)
    {
        _store = store;
        _source = source;
        _contextLabel = contextLabel;
        Margin = new Thickness(0, 8, 0, 0);

        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        var prompt = Ui.Text(Strings.Get("AiFeedback_Prompt"), Ui.Secondary, 12);
        prompt.VerticalAlignment = VerticalAlignment.Center;
        prompt.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(prompt);

        _upButton = new Wpf.Ui.Controls.Button
        {
            Icon = new SymbolIcon(SymbolRegular.ThumbLike20),
            Appearance = ControlAppearance.Transparent,
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(0, 0, 4, 0),
            ToolTip = Strings.Get("AiFeedback_HelpfulTip"),
        };
        AutomationProperties.SetName(_upButton, Strings.Get("AiFeedback_HelpfulName"));
        AutomationProperties.SetHelpText(_upButton, Strings.Get("AiFeedback_HelpfulTip"));
        _upButton.Click += OnUpClick;
        row.Children.Add(_upButton);

        _downButton = new Wpf.Ui.Controls.Button
        {
            Icon = new SymbolIcon(SymbolRegular.ThumbDislike20),
            Appearance = ControlAppearance.Transparent,
            Padding = new Thickness(6, 4, 6, 4),
            ToolTip = Strings.Get("AiFeedback_NotHelpfulTip"),
        };
        AutomationProperties.SetName(_downButton, Strings.Get("AiFeedback_NotHelpfulName"));
        AutomationProperties.SetHelpText(_downButton, Strings.Get("AiFeedback_NotHelpfulTip"));
        _downButton.Click += OnDownClick;
        row.Children.Add(_downButton);

        _savedText = Ui.Text(Strings.Get("AiFeedback_Saved"), Ui.Secondary, 12);
        _savedText.VerticalAlignment = VerticalAlignment.Center;
        _savedText.Margin = new Thickness(8, 0, 0, 0);
        _savedText.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(_savedText, AutomationLiveSetting.Polite);
        row.Children.Add(_savedText);

        Children.Add(row);

        _reasonRow = new Grid { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        _reasonRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _reasonRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _reasonBox = new Wpf.Ui.Controls.TextBox
        {
            PlaceholderText = Strings.Get("AiFeedback_ReasonPlaceholder"),
            MaxLength = LocalAiFeedbackStore.MaxReasonLength,
            Margin = new Thickness(0, 0, 6, 0),
        };
        AutomationProperties.SetName(_reasonBox, Strings.Get("AiFeedback_ReasonName"));
        _reasonBox.KeyDown += OnReasonKeyDown;
        Grid.SetColumn(_reasonBox, 0);
        _reasonRow.Children.Add(_reasonBox);

        _saveButton = new Wpf.Ui.Controls.Button
        {
            Content = Strings.Get("AiFeedback_SaveReason"),
            ToolTip = Strings.Get("AiFeedback_SaveReasonTip"),
        };
        AutomationProperties.SetName(_saveButton, Strings.Get("AiFeedback_SaveReason"));
        AutomationProperties.SetHelpText(_saveButton, Strings.Get("AiFeedback_SaveReasonTip"));
        _saveButton.Click += OnSaveReasonClick;
        Grid.SetColumn(_saveButton, 1);
        _reasonRow.Children.Add(_saveButton);

        Children.Add(_reasonRow);

        Unloaded += OnUnloaded;
    }

    private void OnUpClick(object sender, RoutedEventArgs e) => Vote(true);
    private void OnDownClick(object sender, RoutedEventArgs e) => Vote(false);

    private void Vote(bool helpful)
    {
        _helpful = helpful;
        _upButton.Appearance = helpful ? ControlAppearance.Primary : ControlAppearance.Transparent;
        _downButton.Appearance = helpful ? ControlAppearance.Transparent : ControlAppearance.Primary;
        _reasonRow.Visibility = Visibility.Visible;
        _savedText.Text = Strings.Get("AiFeedback_Saved");
        _savedText.Visibility = Visibility.Visible;

        try
        {
            var reason = _reasonBox.Text;
            if (_entryId is null)
            {
                var entry = _store.Record(_source, helpful, reason, _contextLabel);
                _entryId = entry.Id;
            }
            else
            {
                _store.Update(_entryId, helpful, reason);
            }
        }
        catch (Exception ex)
        {
            StoreDiagnostics.Report("Couldn't save local AI feedback: " + ex.Message, ex);
        }
    }

    private void OnReasonKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SaveReason();
        }
    }

    private void OnSaveReasonClick(object sender, RoutedEventArgs e) => SaveReason();

    private void SaveReason()
    {
        if (_helpful is not { } helpful) return;
        try
        {
            if (_entryId is null)
            {
                var entry = _store.Record(_source, helpful, _reasonBox.Text, _contextLabel);
                _entryId = entry.Id;
            }
            else
            {
                _store.Update(_entryId, helpful, _reasonBox.Text);
            }
            _savedText.Text = Strings.Get("AiFeedback_Saved");
            _savedText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            StoreDiagnostics.Report("Couldn't update local AI feedback: " + ex.Message, ex);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _upButton.Click -= OnUpClick;
        _downButton.Click -= OnDownClick;
        _reasonBox.KeyDown -= OnReasonKeyDown;
        _saveButton.Click -= OnSaveReasonClick;
        Unloaded -= OnUnloaded;
    }
}
