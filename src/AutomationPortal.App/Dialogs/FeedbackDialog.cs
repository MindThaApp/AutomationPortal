using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Startup;
using Wpf.Ui.Controls;

namespace AutomationPortal.App.Dialogs;

/// <summary>
/// Send Feedback dialog: supports Idea / Problem / Praise, optional window-only screenshot via PrintWindow,
/// opt-in example context, live preview of the exact redacted payload, and Sentry user-feedback submission.
/// </summary>
internal sealed class FeedbackDialog : FluentWindow
{
    private readonly AppHost _host;
    private readonly Window? _captureTarget;
    private readonly CrashReportRedactor _redactor = CrashReportRedactor.ForThisPc(AppContext.BaseDirectory);
    private readonly RadioButton _ideaRadio;
    private readonly RadioButton _problemRadio;
    private readonly RadioButton _praiseRadio;
    private readonly Wpf.Ui.Controls.TextBox _messageBox;
    private readonly Wpf.Ui.Controls.TextBox _emailBox;
    private readonly CheckBox _screenshotCheck;
    private readonly System.Windows.Controls.Image _screenshotImage;
    private readonly Border _screenshotPreviewCard;
    private readonly CheckBox _exampleCheck;
    private readonly Wpf.Ui.Controls.TextBox _exampleBox;
    private readonly System.Windows.Controls.TextBox _previewBox;
    private readonly System.Windows.Controls.TextBlock _statusText;
    private readonly Wpf.Ui.Controls.Button _sendButton;
    private readonly Wpf.Ui.Controls.Button _cancelButton;
    private byte[]? _screenshotPng;
    private bool _sending;

    private FeedbackDialog(AppHost host, Window? owner, string? initialExample)
    {
        _host = host;
        _captureTarget = owner ?? host.MainWindow;
        Title = Strings.Get("FeedbackDialog_Title");
        Owner = owner;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Width = 560;
        MinWidth = 460;
        MaxHeight = 760;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowBackdropType = WindowBackdropType.Mica;
        ExtendsContentIntoTitleBar = false;
        SetResourceReference(BackgroundProperty, "ApplicationBackgroundBrush");
        SetResourceReference(ForegroundProperty, "DsTextPrimaryBrush");

        var root = new Grid { Margin = new Thickness(24, 18, 24, 20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new System.Windows.Controls.TextBlock
        {
            Text = Strings.Get("FeedbackDialog_Title"),
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12),
        };
        header.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "DsTextPrimaryBrush");
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var body = new StackPanel();

        // Type selection: Idea / Problem / Praise
        var typeLabel = MakeLabel(Strings.Get("FeedbackDialog_TypeLabel"));
        body.Children.Add(typeLabel);

        var typeRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 12) };
        _ideaRadio = MakeTypeRadio(Strings.Get("FeedbackDialog_TypeIdea"), Strings.Get("FeedbackDialog_TypeIdeaTip"), isChecked: true);
        _problemRadio = MakeTypeRadio(Strings.Get("FeedbackDialog_TypeProblem"), Strings.Get("FeedbackDialog_TypeProblemTip"), isChecked: false);
        _praiseRadio = MakeTypeRadio(Strings.Get("FeedbackDialog_TypePraise"), Strings.Get("FeedbackDialog_TypePraiseTip"), isChecked: false);
        typeRow.Children.Add(_ideaRadio);
        typeRow.Children.Add(_problemRadio);
        typeRow.Children.Add(_praiseRadio);
        body.Children.Add(typeRow);

        // Message
        body.Children.Add(MakeLabel(Strings.Get("FeedbackDialog_MessageLabel")));
        _messageBox = new Wpf.Ui.Controls.TextBox
        {
            PlaceholderText = Strings.Get("FeedbackDialog_MessagePlaceholder"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 88,
            MaxHeight = 160,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 4, 0, 12),
        };
        AutomationProperties.SetName(_messageBox, Strings.Get("FeedbackDialog_MessageLabel"));
        _messageBox.TextChanged += OnInputChanged;
        body.Children.Add(_messageBox);

        // Optional contact email
        body.Children.Add(MakeLabel(Strings.Get("FeedbackDialog_EmailLabel")));
        _emailBox = new Wpf.Ui.Controls.TextBox
        {
            PlaceholderText = Strings.Get("FeedbackDialog_EmailPlaceholder"),
            Margin = new Thickness(0, 4, 0, 12),
        };
        AutomationProperties.SetName(_emailBox, Strings.Get("FeedbackDialog_EmailLabel"));
        _emailBox.TextChanged += OnInputChanged;
        body.Children.Add(_emailBox);

        // Optional window-only screenshot (PrintWindow on AutomationPortal's own HWND only)
        _screenshotCheck = new CheckBox
        {
            Content = Strings.Get("FeedbackDialog_IncludeScreenshot"),
            ToolTip = Strings.Get("FeedbackDialog_IncludeScreenshotTip"),
            Margin = new Thickness(0, 0, 0, 8),
        };
        AutomationProperties.SetName(_screenshotCheck, Strings.Get("FeedbackDialog_IncludeScreenshot"));
        AutomationProperties.SetHelpText(_screenshotCheck, Strings.Get("FeedbackDialog_IncludeScreenshotTip"));
        _screenshotCheck.Checked += OnScreenshotChecked;
        _screenshotCheck.Unchecked += OnScreenshotUnchecked;
        body.Children.Add(_screenshotCheck);

        _screenshotImage = new System.Windows.Controls.Image
        {
            MaxHeight = 140,
            Stretch = Stretch.Uniform,
        };
        _screenshotPreviewCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6),
            Margin = new Thickness(0, 0, 0, 10),
            Visibility = Visibility.Collapsed,
            Child = _screenshotImage,
        };
        _screenshotPreviewCard.SetResourceReference(Border.BackgroundProperty, "DsCardBrush");
        _screenshotPreviewCard.SetResourceReference(Border.BorderBrushProperty, "DsStrokeBrush");
        body.Children.Add(_screenshotPreviewCard);

        // Optional opt-in example context (never sent unless explicitly checked)
        _exampleCheck = new CheckBox
        {
            Content = Strings.Get("FeedbackDialog_IncludeExample"),
            ToolTip = Strings.Get("FeedbackDialog_IncludeExampleTip"),
            IsChecked = false,
            Margin = new Thickness(0, 0, 0, 8),
        };
        AutomationProperties.SetName(_exampleCheck, Strings.Get("FeedbackDialog_IncludeExample"));
        AutomationProperties.SetHelpText(_exampleCheck, Strings.Get("FeedbackDialog_IncludeExampleTip"));
        _exampleCheck.Checked += OnExampleToggled;
        _exampleCheck.Unchecked += OnExampleToggled;
        body.Children.Add(_exampleCheck);

        _exampleBox = new Wpf.Ui.Controls.TextBox
        {
            PlaceholderText = Strings.Get("FeedbackDialog_ExamplePlaceholder"),
            Text = initialExample ?? "",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 64,
            MaxHeight = 120,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 0, 0, 12),
        };
        AutomationProperties.SetName(_exampleBox, Strings.Get("FeedbackDialog_IncludeExample"));
        _exampleBox.TextChanged += OnInputChanged;
        body.Children.Add(_exampleBox);

        // Preview of what will be sent
        body.Children.Add(MakeLabel(Strings.Get("FeedbackDialog_PreviewLabel")));
        _previewBox = new System.Windows.Controls.TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 96,
            MaxHeight = 160,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Padding = new Thickness(8),
            Margin = new Thickness(0, 4, 0, 10),
        };
        _previewBox.SetResourceReference(Control.BackgroundProperty, "DsCardBrush");
        _previewBox.SetResourceReference(Control.ForegroundProperty, "DsTextSecondaryBrush");
        _previewBox.SetResourceReference(Control.BorderBrushProperty, "DsStrokeBrush");
        AutomationProperties.SetName(_previewBox, Strings.Get("FeedbackDialog_PreviewLabel"));
        body.Children.Add(_previewBox);

        _statusText = new System.Windows.Controls.TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            Margin = new Thickness(0, 2, 0, 6),
            Visibility = Visibility.Collapsed,
        };
        _statusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "DsCriticalBrush");
        AutomationProperties.SetLiveSetting(_statusText, AutomationLiveSetting.Polite);
        body.Children.Add(_statusText);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 580,
            Content = body,
        };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        // Action buttons
        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0),
        };
        _cancelButton = new Wpf.Ui.Controls.Button
        {
            Content = Strings.Get("FeedbackDialog_Cancel"),
            Appearance = ControlAppearance.Transparent,
            IsCancel = true,
            Margin = new Thickness(0, 0, 8, 0),
        };
        AutomationProperties.SetName(_cancelButton, Strings.Get("FeedbackDialog_Cancel"));
        _cancelButton.Click += OnCancelClick;

        _sendButton = new Wpf.Ui.Controls.Button
        {
            Content = Strings.Get("FeedbackDialog_Send"),
            Icon = new SymbolIcon(SymbolRegular.Send24),
            Appearance = ControlAppearance.Primary,
            ToolTip = Strings.Get("FeedbackDialog_SendTip"),
        };
        AutomationProperties.SetName(_sendButton, Strings.Get("FeedbackDialog_Send"));
        AutomationProperties.SetHelpText(_sendButton, Strings.Get("FeedbackDialog_SendTip"));
        _sendButton.Click += OnSendClick;

        buttonRow.Children.Add(_cancelButton);
        buttonRow.Children.Add(_sendButton);
        Grid.SetRow(buttonRow, 2);
        root.Children.Add(buttonRow);

        Content = root;

        PreviewKeyDown += OnDialogKeyDown;
        Loaded += OnDialogLoaded;
        Closed += OnDialogClosed;
        UpdatePreviewAndState();
    }

    public static void Show(AppHost host, Window? owner, string? initialExample = null)
    {
        var dialog = new FeedbackDialog(host, owner, initialExample);
        dialog.ShowDialog();
    }

    private RadioButton MakeTypeRadio(string label, string tip, bool isChecked)
    {
        var rb = new RadioButton
        {
            Content = label,
            ToolTip = tip,
            GroupName = "FeedbackTypeGroup",
            IsChecked = isChecked,
            Margin = new Thickness(0, 0, 14, 4),
            MinWidth = 0,
        };
        AutomationProperties.SetName(rb, label);
        AutomationProperties.SetHelpText(rb, tip);
        rb.Checked += OnTypeChanged;
        return rb;
    }

    private static System.Windows.Controls.TextBlock MakeLabel(string text)
    {
        var tb = new System.Windows.Controls.TextBlock
        {
            Text = text,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
        };
        tb.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "DsTextPrimaryBrush");
        return tb;
    }

    private FeedbackType SelectedType =>
        _problemRadio.IsChecked == true ? FeedbackType.Problem
        : _praiseRadio.IsChecked == true ? FeedbackType.Praise
        : FeedbackType.Idea;

    private BuiltFeedbackPayload BuildPayload()
    {
        var ver = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "1.0.0";
        var draft = new FeedbackDraft(
            SelectedType,
            _messageBox.Text,
            IncludeScreenshot: _screenshotCheck.IsChecked == true,
            ScreenshotPng: _screenshotPng,
            IncludeExample: _exampleCheck.IsChecked == true,
            ExampleContext: _exampleBox.Text,
            ContactEmail: _emailBox.Text,
            AppVersion: ver,
            OsVersion: Environment.OSVersion.VersionString);
        return FeedbackPayloadBuilder.Build(draft, _redactor);
    }

    private void UpdatePreviewAndState()
    {
        var payload = BuildPayload();
        _previewBox.Text = payload.PreviewText;

        var optedOut = !_host.Settings.Current.SendCrashReports;
        var reporter = CrashReporting.Current;
        var canSend = !optedOut && (reporter?.CanSendFeedback ?? false);

        if (optedOut)
        {
            ShowStatus(Strings.Get("FeedbackDialog_OptedOutNotice"), isError: false);
        }
        else if (reporter is null || !CrashReporting.IsAvailable)
        {
            ShowStatus(Strings.Get("FeedbackDialog_UnavailableNotice"), isError: false);
        }
        else if (!_sending && _statusText.Visibility == Visibility.Visible && !_statusText.Text.Equals(Strings.Get("FeedbackDialog_SendFailed"), StringComparison.Ordinal))
        {
            _statusText.Visibility = Visibility.Collapsed;
        }

        _sendButton.IsEnabled = !_sending && canSend && payload.IsValid;
    }

    private void ShowStatus(string message, bool isError)
    {
        _statusText.Text = message;
        _statusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, isError ? "DsCriticalBrush" : "DsTextSecondaryBrush");
        _statusText.Visibility = Visibility.Visible;
    }

    private void OnDialogLoaded(object sender, RoutedEventArgs e) => _messageBox.Focus();

    private void OnDialogKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !_sending)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnTypeChanged(object sender, RoutedEventArgs e) => UpdatePreviewAndState();
    private void OnInputChanged(object sender, TextChangedEventArgs e) => UpdatePreviewAndState();

    private void OnExampleToggled(object sender, RoutedEventArgs e)
    {
        _exampleBox.Visibility = _exampleCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UpdatePreviewAndState();
    }

    private void OnScreenshotChecked(object sender, RoutedEventArgs e)
    {
        _screenshotPng = WindowScreenshot.CaptureOwnWindowPng(_captureTarget);
        if (_screenshotPng is { Length: > 0 } png)
        {
            try
            {
                var img = new BitmapImage();
                using var ms = new MemoryStream(png);
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.StreamSource = ms;
                img.EndInit();
                img.Freeze();
                _screenshotImage.Source = img;
                _screenshotPreviewCard.Visibility = Visibility.Visible;
            }
            catch
            {
                _screenshotImage.Source = null;
                _screenshotPreviewCard.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            _screenshotCheck.IsChecked = false;
            ShowStatus(Strings.Get("FeedbackDialog_ScreenshotFailed"), isError: true);
        }
        UpdatePreviewAndState();
    }

    private void OnScreenshotUnchecked(object sender, RoutedEventArgs e)
    {
        _screenshotPng = null;
        _screenshotImage.Source = null;
        _screenshotPreviewCard.Visibility = Visibility.Collapsed;
        UpdatePreviewAndState();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private async void OnSendClick(object sender, RoutedEventArgs e)
    {
        if (_sending) return;
        var payload = BuildPayload();
        if (!payload.IsValid) return;

        var reporter = CrashReporting.Current;
        if (reporter is null || !_host.Settings.Current.SendCrashReports)
        {
            UpdatePreviewAndState();
            return;
        }

        _sending = true;
        _sendButton.IsEnabled = false;
        _cancelButton.IsEnabled = false;
        ShowStatus(Strings.Get("FeedbackDialog_Sending"), isError: false);

        try
        {
            var status = await Task.Run(() => reporter.SendFeedback(payload));
            if (status == FeedbackSendStatus.Sent)
            {
                Close();
                _ = Prompts.MessageAsync(_captureTarget, Strings.Get("FeedbackDialog_SentTitle"), Strings.Get("FeedbackDialog_SentBody"));
                return;
            }

            ShowStatus(status == FeedbackSendStatus.OptedOut
                ? Strings.Get("FeedbackDialog_OptedOutNotice")
                : Strings.Get("FeedbackDialog_SendFailed"), isError: true);
        }
        finally
        {
            _sending = false;
            _cancelButton.IsEnabled = true;
            UpdatePreviewAndState();
        }
    }

    private void OnDialogClosed(object? sender, EventArgs e)
    {
        _ideaRadio.Checked -= OnTypeChanged;
        _problemRadio.Checked -= OnTypeChanged;
        _praiseRadio.Checked -= OnTypeChanged;
        _messageBox.TextChanged -= OnInputChanged;
        _emailBox.TextChanged -= OnInputChanged;
        _screenshotCheck.Checked -= OnScreenshotChecked;
        _screenshotCheck.Unchecked -= OnScreenshotUnchecked;
        _exampleCheck.Checked -= OnExampleToggled;
        _exampleCheck.Unchecked -= OnExampleToggled;
        _exampleBox.TextChanged -= OnInputChanged;
        _cancelButton.Click -= OnCancelClick;
        _sendButton.Click -= OnSendClick;
        PreviewKeyDown -= OnDialogKeyDown;
        Loaded -= OnDialogLoaded;
        Closed -= OnDialogClosed;
        _screenshotPng = null;
        _screenshotImage.Source = null;
    }
}
