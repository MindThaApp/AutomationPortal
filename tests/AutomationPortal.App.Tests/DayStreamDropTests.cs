using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using AutomationPortal.App.Controls;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>Dropping a tile on the day stream: the real drop and the test route both go through <see cref="DayStream.AcceptDroppedShortcut"/>.</summary>
[Collection("Wpf application")]
public sealed class DayStreamDropTests : IDisposable
{
    private const string Editor = "pack://application:,,,/AutomationPortal.Editor;component/Resources/";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ap-drop-" + Guid.NewGuid().ToString("N")[..8]);

    private sealed class Host : IScheduleHost
    {
        public ISettingsStore Settings { get; init; } = null!;
        public IShortcutLibrary Library { get; init; } = null!;
        public bool CanAddAutomation => true;
        public void ResumeAutomations() => Settings.Update(s => { s.AutomationsPaused = false; s.AutomationsPausedUntil = null; });
        public bool AllowNewAutomation(Window? owner) => true;
    }

    private static void NewApp()
    {
        _ = typeof(AutomationPortal.App.Services.ThemeService).Assembly;
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var d = new ResourceDictionary();
        d.MergedDictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Light });
        d.MergedDictionaries.Add(new ControlsDictionary());
        d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(Editor + "Tokens.xaml", UriKind.Absolute) });
        d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(Editor + "Tokens.Light.xaml", UriKind.Absolute) });
        d.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/AutomationPortal;component/Resources/Styles.xaml", UriKind.Absolute) });
        app.Resources = d;
    }

    private (DayStream Stream, Host Host, Shortcut Shortcut, JsonShortcutLibrary Lib) Setup()
    {
        NewApp();
        var paths = AutomationPortalPaths.ForRoot(_root);
        Directory.CreateDirectory(paths.RoamingRoot);
        Directory.CreateDirectory(paths.LocalRoot);
        var lib = new JsonShortcutLibrary(paths, null, watch: false);
        var shortcut = new Shortcut { Name = "Tidy downloads", Id = Guid.NewGuid() };
        lib.Save(shortcut);
        var host = new Host { Settings = new JsonSettingsStore(paths), Library = lib };
        var stream = new DayStream();
        stream.AttachScheduleHost(host);
        return (stream, host, shortcut, lib);
    }

    [Fact]
    public void A_dropped_shortcut_opens_the_card_ready_to_schedule()
    {
        SharedSta.Run(() =>
        {
            var (stream, _, shortcut, lib) = Setup();
            using (lib)
            {
                Assert.True(stream.AcceptDroppedShortcut(shortcut.Id));
                Assert.True(stream.IsScheduling);
                Assert.Equal(ScheduleDropState.Valid, stream.Card!.Model.State);
            }
        });
    }

    [Fact]
    public void A_shortcut_that_is_gone_opens_the_card_with_its_own_explanation()
    {
        SharedSta.Run(() =>
        {
            var (stream, _, _, lib) = Setup();
            using (lib)
            {
                Assert.True(stream.AcceptDroppedShortcut(Guid.NewGuid()));
                Assert.Equal(ScheduleDropState.ShortcutMissing, stream.Card!.Model.State);
            }
        });
    }

    [Fact]
    public void While_automations_are_paused_the_card_says_so_and_offers_to_resume()
    {
        SharedSta.Run(() =>
        {
            var (stream, host, shortcut, lib) = Setup();
            using (lib)
            {
                host.Settings.Update(s => { s.AutomationsPaused = true; s.AutomationsPausedUntil = null; });
                Assert.True(stream.AcceptDroppedShortcut(shortcut.Id));
                Assert.Equal(ScheduleDropState.Paused, stream.Card!.Model.State);
                Assert.Equal(ScheduleDropAction.Resume, stream.Card.Model.Primary);
            }
        });
    }

    [Fact]
    public void Without_an_app_to_ask_nothing_opens()
    {
        SharedSta.Run(() =>
        {
            NewApp();
            var stream = new DayStream();
            Assert.False(stream.AcceptDroppedShortcut(Guid.NewGuid()));
            Assert.False(stream.IsScheduling);
        });
    }

    [Fact]
    public void The_automation_route_does_not_exist_unless_developer_mode_switched_it_on()
    {
        SharedSta.Run(() =>
        {
            var (stream, _, shortcut, lib) = Setup();
            using (lib)
            {
                var peer = UIElementAutomationPeer.CreatePeerForElement(stream);
                Assert.Null(peer.GetPattern(PatternInterface.Value));
                Assert.Throws<InvalidOperationException>(() => ((IValueProvider)peer).SetValue("schedule shortcut " + shortcut.Name));
                Assert.False(stream.DropByAutomation("schedule shortcut " + shortcut.Name));
                Assert.False(stream.IsScheduling);
            }
        });
    }

    [Fact]
    public void In_developer_mode_the_route_drops_by_name_or_id_through_the_same_method_and_the_card_still_decides()
    {
        SharedSta.Run(() =>
        {
            var (stream, _, shortcut, lib) = Setup();
            using (lib)
            {
                stream.AutomationDropRouteEnabled = true;
                var peer = UIElementAutomationPeer.CreatePeerForElement(stream);
                var value = Assert.IsAssignableFrom<IValueProvider>(peer.GetPattern(PatternInterface.Value));
                Assert.False(value.IsReadOnly);

                value.SetValue("schedule shortcut " + shortcut.Name);
                Assert.Equal(ScheduleDropState.Valid, stream.Card!.Model.State);
                value.SetValue("schedule shortcut " + shortcut.Id);
                Assert.Equal(ScheduleDropState.Valid, stream.Card!.Model.State);

                value.SetValue("schedule shortcut No such shortcut");
                Assert.Equal(ScheduleDropState.ShortcutMissing, stream.Card!.Model.State);

                value.SetValue("schedule shortcut " + Guid.NewGuid());
                Assert.Equal(ScheduleDropState.ShortcutMissing, stream.Card!.Model.State);

                // Anything but the one command does nothing.
                Assert.False(stream.DropByAutomation("run shortcut " + shortcut.Id));
            }
        });
    }

    public void Dispose()
    {
        // Only this test's own throwaway folder.
        try { if (Path.GetFileName(_root).StartsWith("ap-drop-", StringComparison.Ordinal) && Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }
}
