using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Pages;
using AutomationPortal.Core;
using AutomationPortal.Editor;
using AutomationPortal.Editor.UI;
using AutomationPortal.Editor.ViewModels;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Wpf.Ui.Markup;
using Xunit;
using Button = System.Windows.Controls.Button;
using TextBox = Wpf.Ui.Controls.TextBox;

namespace AutomationPortal.App.Tests;

[Collection("Wpf application")]
public class KeyboardAndGalleryUiTests
{
    private const string EditorPack = "pack://application:,,,/AutomationPortal.Editor;component/Resources/";

    private static void EnsureAppResources()
    {
        _ = typeof(Services.ThemeService).Assembly;
        _ = typeof(Motion).Assembly;
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        if (!app.Resources.Contains("Gd24UiTestResources"))
        {
            var d = new ResourceDictionary();
            d.MergedDictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Light });
            d.MergedDictionaries.Add(new ControlsDictionary());
            d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(EditorPack + "Tokens.xaml", UriKind.Absolute) });
            d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(EditorPack + "Tokens.Light.xaml", UriKind.Absolute) });
            d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/AutomationPortal;component/Resources/Styles.xaml", UriKind.Absolute) });
            d["Gd24UiTestResources"] = true;
            app.Resources = d;
            AppearanceTokens.Apply(app, new AppSettings());
            EditorResources.Ensure();
        }
        if (app.TryFindResource("FmPlainListStyle") is null)
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(EditorPack + "EditorResources.xaml", UriKind.Absolute) });
    }

    private static IEnumerable<T> FindAllVisuals<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var deep in FindAllVisuals<T>(child)) yield return deep;
        }
    }

    [Fact]
    public void HotkeyRecorder_does_not_trap_Tab_and_moves_focus_to_next_control()
    {
        SharedSta.Run(() =>
        {
            EnsureAppResources();
            var before = new Button { Content = "Before" };
            var recorder = new HotkeyRecorder();
            var after = new Button { Content = "After" };
            var panel = new StackPanel { Children = { before, recorder, after } };

            using var source = new HwndSource(new HwndSourceParameters("HotkeyTabTest")
            {
                WindowStyle = 0,
                ExtendedWindowStyle = 0,
                Width = 320,
                Height = 200,
            }) { RootVisual = panel };
            panel.Measure(new Size(320, 200));
            panel.Arrange(new Rect(0, 0, 320, 200));
            panel.UpdateLayout();

            Assert.True(recorder.Focus());
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Tab)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent,
            };
            recorder.RaiseEvent(args);
            Assert.False(args.Handled, "HotkeyRecorder must not swallow Tab.");

            Assert.True(recorder.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)));
            Assert.Same(after, Keyboard.FocusedElement);
        });
    }

    [Fact]
    public void ActionPanelView_Get_and_Star_buttons_are_focusable_reachable_by_Tab_and_Star_toggles_on_keyboard()
    {
        SharedSta.Run(() =>
        {
            EnsureAppResources();
            var registry = ActionRegistry.CreateWithBuiltIns();
            var prefs = new ActionPrefs(null);
            var vm = new ActionPanelViewModel(registry, prefs);
            var descriptor = new ActionDescriptor
            {
                Id = "ppm.testPlan",
                Title = "Switch power plan",
                Category = ActionCategories.Advanced,
            };
            vm.Items.Clear();
            vm.Items.Add(new PanelAction(descriptor, favourite: false, showDescription: false, showGet: true));

            var view = new ActionPanelView { DataContext = vm, Width = 320, Height = 360 };
            var host = new StackPanel();
            host.Children.Add(view);

            using var source = new HwndSource(new HwndSourceParameters("EditorTabTest")
            {
                WindowStyle = 0,
                ExtendedWindowStyle = 0,
                Width = 320,
                Height = 400,
            }) { RootVisual = host };

            host.Measure(new Size(320, 400));
            host.Arrange(new Rect(0, 0, 320, 400));
            host.UpdateLayout();

            var item = Assert.IsType<ListBoxItem>(view.PanelList.ItemContainerGenerator.ContainerFromIndex(0));
            var getButton = FindAllVisuals<Button>(item).FirstOrDefault(b => Equals(b.Tag, "get"));
            var starButton = FindAllVisuals<ToggleButton>(item).FirstOrDefault(b => Equals(b.Tag, "star"));
            Assert.NotNull(getButton);
            Assert.NotNull(starButton);

            Assert.True(getButton!.Focusable, "Get button must be focusable for keyboard users.");
            Assert.True(starButton!.Focusable, "Star button must be focusable for keyboard users.");

            Assert.True(item.Focus());
            Assert.True(item.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)));
            Assert.Same(getButton, Keyboard.FocusedElement);

            Assert.True(getButton.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)));
            Assert.Same(starButton, Keyboard.FocusedElement);

            var toggleProvider = Assert.IsAssignableFrom<IToggleProvider>(UIElementAutomationPeer.CreatePeerForElement(starButton).GetPattern(PatternInterface.Toggle));
            toggleProvider.Toggle();
            Assert.Contains(descriptor.Id, prefs.Favorites);

            var enterArgs = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
            {
                RoutedEvent = UIElement.KeyDownEvent,
            };
            starButton.RaiseEvent(enterArgs);
            Assert.True(enterArgs.Handled);
            Assert.DoesNotContain(descriptor.Id, prefs.Favorites);
        });
    }

    [Fact]
    public void CommandPalette_empty_action_button_is_focusable_and_reachable_by_Tab()
    {
        SharedSta.Run(() =>
        {
            EnsureAppResources();
            var entries = new[] { new PaletteEntry(PaletteKind.Command, "Open Settings", "Command", "page:settings") };
            var ctor = typeof(CommandPaletteWindow).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                new[] { typeof(Window), typeof(IReadOnlyList<PaletteEntry>), typeof(Action<PaletteEntry, bool>), typeof(Action<string>) },
                null);
            Assert.NotNull(ctor);

            var window = (CommandPaletteWindow)ctor!.Invoke(new object?[] { null, entries, new Action<PaletteEntry, bool>((_, _) => { }), null });
            try
            {
                var box = Assert.IsType<TextBox>(typeof(CommandPaletteWindow).GetField("_box", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window));
                var emptyAction = Assert.IsType<Wpf.Ui.Controls.Button>(typeof(CommandPaletteWindow).GetField("_emptyAction", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window));

                var root = (Grid)window.Content;
                window.Content = null;
                foreach (var titleBar in root.Children.OfType<TitleBar>().ToList())
                    root.Children.Remove(titleBar);
                using var source = new HwndSource(new HwndSourceParameters("PaletteTabTest")
                {
                    WindowStyle = 0,
                    ExtendedWindowStyle = 0,
                    Width = 600,
                    Height = 460,
                }) { RootVisual = root };

                box.Text = "no-such-command-xyz";
                root.Measure(new Size(600, 460));
                root.Arrange(new Rect(0, 0, 600, 460));
                root.UpdateLayout();

                Assert.Equal(Visibility.Visible, emptyAction.Visibility);
                Assert.True(emptyAction.Focusable, "CommandPaletteWindow._emptyAction must be focusable.");
                Assert.True(KeyboardNavigation.GetIsTabStop(emptyAction));

                Assert.True(box.Focus());
                Assert.True(box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)));
                Assert.Same(emptyAction, Keyboard.FocusedElement);

                var enterArgs = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                };
                emptyAction.RaiseEvent(enterArgs);
                Assert.False(enterArgs.Handled, "CommandPaletteWindow must not intercept Enter when the empty-state button is focused.");

                ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(emptyAction).GetPattern(PatternInterface.Invoke)!).Invoke();
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
                Assert.Equal("", box.Text);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void GalleryPage_add_button_is_visible_at_rest_localized_and_shows_disabled_tooltip()
    {
        SharedSta.Run(() =>
        {
            EnsureAppResources();
            var tempRoot = Path.Combine(Path.GetTempPath(), "ap-gd24-gallery-" + Guid.NewGuid().ToString("N")[..8]);
            var prevActivation = WindowActivation.Suppressed;
            var prevLogPath = AppLog.FilePath;
            AppHost? host = null;
            try
            {
                host = AppHost.Create(new[] { "--data-root", tempRoot, "--no-global-input", Services.SimulatedPlan.Switch, "free" }, Dispatcher.CurrentDispatcher);
                var page = new GalleryPage(host) { Width = 900, Height = 700 };
                page.Navigated(new NavTarget(AppPage.Gallery));
                page.Measure(new Size(900, 700));
                page.Arrange(new Rect(0, 0, 900, 700));
                page.UpdateLayout();

                var tileButtons = FindAllVisuals<Button>(page.Sections).Where(b => Equals(b.Tag, "tile")).ToList();
                Assert.NotEmpty(tileButtons);

                var addButtons = new List<Wpf.Ui.Controls.Button>();
                foreach (var tile in tileButtons)
                {
                    var quick = FindAllVisuals<Wpf.Ui.Controls.Button>(tile).FirstOrDefault();
                    if (quick is null) continue;
                    addButtons.Add(quick);
                    Assert.Equal(1.0, quick.Opacity);
                    Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(quick)));
                    Assert.NotNull(quick.Icon);
                    Assert.True(
                        Equals(quick.Content, Strings.Get("GalleryPage_Add")) ||
                        Equals(quick.Content, Strings.Get("GalleryPage_AddEllipsis")),
                        $"Expected localized Add label on Gallery card, got '{quick.Content}'.");
                }
                Assert.NotEmpty(addButtons);

                // Reach the Free plan shortcut cap so Gallery Add buttons enter the disabled state.
                var cap = host.Plan.ShortcutCap ?? 8;
                for (var i = 0; i < cap; i++)
                    host.LibraryStore.Save(new Shortcut { Name = "Cap Filler " + i });

                page.Navigated(new NavTarget(AppPage.Gallery));
                page.Measure(new Size(900, 700));
                page.Arrange(new Rect(0, 0, 900, 700));
                page.UpdateLayout();

                var disabledButtons = FindAllVisuals<Button>(page.Sections)
                    .Where(b => Equals(b.Tag, "tile"))
                    .Select(b => FindAllVisuals<Wpf.Ui.Controls.Button>(b).FirstOrDefault())
                    .Where(b => b is not null)
                    .Cast<Wpf.Ui.Controls.Button>()
                    .ToList();
                Assert.NotEmpty(disabledButtons);
                foreach (var quick in disabledButtons)
                {
                    Assert.False(quick.IsEnabled);
                    Assert.Equal(1.0, quick.Opacity);
                    Assert.Equal(Strings.Get("GalleryPage_AddDisabledCap_Tip"), quick.ToolTip);
                    Assert.True(ToolTipService.GetShowOnDisabled(quick));
                }
            }
            finally
            {
                host?.Dispose();
                AppLog.FilePath = prevLogPath;
                WindowActivation.Set(prevActivation);
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        });
    }
}
