using AutomationPortal.TestSupport;

namespace AutomationPortal.Triggers.Tests;

public class RealSessionFactTests
{
    [Fact]
    public void Tests_that_touch_the_session_are_skipped_with_a_reason_that_names_the_switch()
    {
        var skip = new RealSessionFactAttribute("Registers a real keyboard shortcut").Skip;
        if (Environment.GetEnvironmentVariable("AP_REAL_SCREEN_TESTS") == "1") Assert.Null(skip);
        else Assert.Equal("Registers a real keyboard shortcut. Set AP_REAL_SCREEN_TESTS=1 to run it.", skip);
    }

    [Fact]
    public void Every_real_hotkey_hook_and_recorder_test_is_opt_in()
    {
        foreach (var type in new[] { typeof(SystemServiceSmokeTests), typeof(ShortcutBindingTests), typeof(TriggerHostTests) })
            foreach (var method in type.GetMethods().Where(m => m.IsDefined(typeof(FactAttribute), true)))
            {
                var optIn = method.IsDefined(typeof(RealSessionFactAttribute), true);
                Assert.True(optIn || NothingReal.Contains(method.Name), $"{type.Name}.{method.Name} may use real keys or hooks: mark it [RealSessionFact].");
            }
    }

    /// <summary>These use a hidden window at most: every shortcut in them is refused before Windows is asked.</summary>
    private static readonly string[] NothingReal =
    {
        nameof(SystemServiceSmokeTests.The_event_window_starts_runs_work_on_its_thread_and_stops_cleanly),
        nameof(SystemServiceSmokeTests.Bad_or_unsafe_shortcuts_are_refused_with_a_reason),
        nameof(SystemServiceSmokeTests.The_recorder_stop_shortcut_is_configurable_and_validated),
        nameof(ShortcutBindingTests.An_invalid_keyboard_shortcut_on_a_shortcut_is_reported),
    };
}
