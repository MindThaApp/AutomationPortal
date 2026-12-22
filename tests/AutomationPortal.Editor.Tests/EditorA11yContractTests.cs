using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using AutomationPortal.Editor.Logic;
using AutomationPortal.Editor.UI;
using AutomationPortal.Editor.ViewModels;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;
using Xunit;

namespace AutomationPortal.Editor.Tests;

public class EditorA11yContractTests
{
    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
                Application.ResourceAssembly ??= typeof(ActionPanelView).Assembly;
                AccessibleNames.Register();
                action();
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static Grid HostWithResources(FrameworkElement content, double width = 600, double height = 600)
    {
        var host = new Grid { Width = width, Height = height };
        host.Resources.MergedDictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Light });
        host.Resources.MergedDictionaries.Add(new ControlsDictionary());
        host.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/AutomationPortal.Editor;component/Resources/Tokens.xaml", UriKind.Relative) });
        host.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/AutomationPortal.Editor;component/Resources/EditorResources.xaml", UriKind.Relative) });
        host.Children.Add(content);
        host.Measure(new Size(width, height));
        host.Arrange(new Rect(0, 0, width, height));
        host.UpdateLayout();
        return host;
    }

    [Fact]
    public void HotkeyRecorder_exposes_tooltip_helptext_focus_visual_and_allows_Tab_navigation()
    {
        RunSta(() =>
        {
            var rec = new HotkeyRecorder();
            HostWithResources(rec, 300, 100);
            Assert.NotNull(rec.ToolTip);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(rec)));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(rec)));
            Assert.NotNull(rec.FocusVisualStyle);

            // Simulate PreviewKeyDown with Tab: must NOT mark e.Handled = true (would trap keyboard focus).
            var source = new PresentationSourceStub();
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Tab) { RoutedEvent = UIElement.PreviewKeyDownEvent };
            rec.RaiseEvent(args);
            Assert.False(args.Handled);

            var nonTab = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.A) { RoutedEvent = UIElement.PreviewKeyDownEvent };
            rec.RaiseEvent(nonTab);
            Assert.True(nonTab.Handled);
        });
    }

    [Fact]
    public void ActionPanelView_Get_and_StarButton_are_focusable_with_state_aware_StarButton_labels()
    {
        RunSta(() =>
        {
            var view = new ActionPanelView
            {
                DataContext = new ActionPanelViewModel(ActionRegistry.CreateWithBuiltIns(), new ActionPrefs(null)),
            };
            var host = HostWithResources(view, 340, 600);

            var list = (ListBox)view.FindName("PanelList");
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(list)));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(list)));

            // Instantiate the PanelAction template directly to verify Get and StarButton Focusable/UIA state.
            var sample = view.DataContext is ActionPanelViewModel vm
                ? vm.Items.OfType<PanelAction>().First()
                : throw new InvalidOperationException();
            var template = (DataTemplate)list.Resources[new DataTemplateKey(typeof(PanelAction))];
            var root = (FrameworkElement)template.LoadContent();
            root.DataContext = sample;
            host.Children.Add(root);
            host.Measure(new Size(340, 600));
            host.Arrange(new Rect(0, 0, 340, 600));
            host.UpdateLayout();

            var buttons = Ui.Descendants<Button>(root).ToList();
            var getBtn = Assert.Single(buttons, b => Equals(b.Tag, "get"));
            Assert.True(getBtn.Focusable);
            Assert.NotNull(getBtn.FocusVisualStyle);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(getBtn)));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(getBtn)));

            var star = Assert.Single(Ui.Descendants<ToggleButton>(root), b => Equals(b.Tag, "star"));
            Assert.True(star.Focusable);
            Assert.NotNull(star.FocusVisualStyle);
            Assert.Equal(Strings.Get("ActionPanelView_AddToFavourites"), AutomationProperties.GetName(star));
            Assert.Equal(Strings.Get("ActionPanelView_AddToFavourites"), AutomationProperties.GetHelpText(star));

            sample.IsFavourite = true;
            Assert.Equal(Strings.Get("ActionPanelView_RemoveFromFavourites"), AutomationProperties.GetName(star));
            Assert.Equal(Strings.Get("ActionPanelView_RemoveFromFavourites"), AutomationProperties.GetHelpText(star));
        });
    }

    [Fact]
    public void Interactive_editor_elements_use_real_button_and_toggle_automation_peers()
    {
        RunSta(() =>
        {
            var explain = new ExplainFixPanel(new ExplainFixSource(
                _ => Task.FromResult(new AiExplanation(null, "err", NeedsSetup: true)),
                _ => Task.FromResult(AiDraftResult.Failed("err")),
                _ => { }, () => { }, () => false, ""));
            var host = HostWithResources(explain, 600, 400);
            var setupBtn = Ui.Descendants<Wpf.Ui.Controls.HyperlinkButton>(explain).FirstOrDefault();
            Assert.NotNull(setupBtn);
            Assert.True(setupBtn!.Focusable);
            Assert.IsAssignableFrom<ButtonBaseAutomationPeer>(UIElementAutomationPeer.CreatePeerForElement(setupBtn));

            using var testHost = new TestHost();
            var registry = ActionRegistry.CreateWithBuiltIns();
            var shortcut = new Shortcut { Name = "Test" };
            var vm = new EditorViewModel(new EditorContext(testHost.Services, registry), shortcut, isNew: true);
            try
            {
                var drawer = new ResultsDrawer(vm);
                vm.Inspector.Add(new InspectorItem("count", "Number20", "DsAccentBrush", "Number", "1", ContentValue.Number(1)));
                host.Children.Add(drawer);
                host.Measure(new Size(600, 400));
                host.Arrange(new Rect(0, 0, 600, 400));
                host.UpdateLayout();
                var varsTab = Ui.Descendants<ToggleButton>(drawer).First(t => (t.Content as string)?.StartsWith("Variables") == true);
                varsTab.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                drawer.SetOpen(true);
                host.Measure(new Size(600, 400));
                host.Arrange(new Rect(0, 0, 600, 400));
                host.UpdateLayout();
                var toggle = Ui.Descendants<ToggleButton>(drawer).FirstOrDefault(t => Equals(AutomationProperties.GetHelpText(t), Strings.Get("ResultsDrawer_ExpandVariableTip")));
                Assert.NotNull(toggle);
                Assert.True(toggle!.Focusable);
                Assert.IsType<ToggleButtonAutomationPeer>(UIElementAutomationPeer.CreatePeerForElement(toggle));

                var colorParam = new ParameterDescriptor { Key = "c", Label = "Colour", Type = ParamType.Color };
                var colorForm = ValueEditors.Build(new EditorArgs(colorParam, null, vm.Env, () => Array.Empty<VariableOption>(), _ => { }), out _);
                host.Children.Add(colorForm);
                host.Measure(new Size(600, 400));
                host.Arrange(new Rect(0, 0, 600, 400));
                host.UpdateLayout();
                var swatches = Ui.Descendants<Button>(colorForm).Where(b => b.GetType() == typeof(Button)).ToList();
                Assert.Equal(16, swatches.Count);
                Assert.All(swatches, sw =>
                {
                    Assert.True(sw.Focusable);
                    Assert.NotNull(sw.FocusVisualStyle);
                    Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(sw)));
                    Assert.IsType<ButtonAutomationPeer>(UIElementAutomationPeer.CreatePeerForElement(sw));
                });

                var action = ActionInstance.Create("content.text");
                var row = new ActionRowView { DataContext = new ActionRowViewModel(action, registry.Describe("content.text"), vm) };
                host.Children.Add(row);
                host.Measure(new Size(600, 400));
                host.Arrange(new Rect(0, 0, 600, 400));
                host.UpdateLayout();
                var insertBtn = Ui.Descendants<Button>(row).FirstOrDefault(b => Equals(AutomationProperties.GetName(b), Strings.Get("ActionRowView_AddStepBelow")));
                Assert.NotNull(insertBtn);
                Assert.True(insertBtn!.Focusable);
                Assert.IsType<ButtonAutomationPeer>(UIElementAutomationPeer.CreatePeerForElement(insertBtn));

                var sel = Ui.SelectableText("Sample error", Ui.Critical, automationName: "Error");
                host.Children.Add(sel);
                host.Measure(new Size(600, 400));
                host.Arrange(new Rect(0, 0, 600, 400));
                host.UpdateLayout();
                Assert.True(sel.IsReadOnly);
                Assert.Equal("Error", AutomationProperties.GetName(sel));
                Assert.IsType<TextBoxAutomationPeer>(UIElementAutomationPeer.CreatePeerForElement(sel));
            }
            finally
            {
                vm.Detach();
            }
        });
    }

    private sealed class PresentationSourceStub : PresentationSource
    {
        public override System.Windows.Media.Visual RootVisual { get; set; } = new Border();
        public override bool IsDisposed => false;
        protected override System.Windows.Media.CompositionTarget GetCompositionTargetCore() => null!;
    }
}
