using System.IO;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class CrashReportsStateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);
    public CrashReportsStateTests() => Directory.CreateDirectory(Paths.RoamingRoot);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_known_choice_shows_as_it_is_with_nothing_to_explain(bool on)
    {
        var s = CrashReportsState.For(CrashChoiceProblem.None, on);
        Assert.Equal(new CrashReportsState(on, true, null, null, true), s);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_file_that_cannot_be_opened_disables_the_switch_and_says_why(bool stored)
    {
        var s = CrashReportsState.For(CrashChoiceProblem.CantOpen, stored);
        Assert.False(s.IsOn);
        Assert.False(s.IsEnabled);
        Assert.False(s.WelcomeDecides);
        Assert.Equal(Strings.Get("SettingsPage_CrashReports_Reason_CantOpen"), s.Reason);
        Assert.Equal(s.Reason, s.DisabledReason);
    }

    [Fact]
    public void A_damaged_or_missing_file_leaves_the_switch_usable_and_says_why()
    {
        var s = CrashReportsState.For(CrashChoiceProblem.DamagedOrMissing, false);
        Assert.False(s.IsOn);
        Assert.True(s.IsEnabled);
        Assert.False(s.WelcomeDecides);
        Assert.Null(s.DisabledReason);
        Assert.Equal(Strings.Get("SettingsPage_CrashReports_Reason_Damaged"), s.Reason);
        Assert.NotEqual(Strings.Get("SettingsPage_CrashReports_Reason_CantOpen"), s.Reason);
    }

    [Fact]
    public void The_reasons_exist_as_texts()
    {
        foreach (var k in new[] { "SettingsPage_CrashReports_Reason_CantOpen", "SettingsPage_CrashReports_Reason_Damaged" })
            Assert.NotEqual(k, Strings.Get(k));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_new_choice_after_damage_ends_the_explanation(bool on)
    {
        File.WriteAllText(Paths.SettingsFile, "{\"cut");
        var store = new JsonSettingsStore(Paths);
        Assert.NotNull(CrashReportsState.For(store.Current).Reason);
        store.Update(s => s.Theme = ThemeSetting.Dark);
        Assert.NotNull(CrashReportsState.For(store.Current).Reason);   // another setting is no choice
        store.Update(s => s.SendCrashReports = on);
        Assert.Equal(new CrashReportsState(on, true, null, null, true), CrashReportsState.For(store.Current));
    }

    [Fact]
    public void A_file_that_was_locked_at_start_stays_explained_after_it_became_readable()
    {
        File.WriteAllText(Paths.SettingsFile, "{\"crashReportsChoice\":true}");
        JsonSettingsStore store;
        using (new FileStream(Paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None)) store = new JsonSettingsStore(Paths);
        Assert.Equal(CrashChoiceProblem.CantOpen, store.Current.CrashChoiceProblem);
        store.Update(s => s.WelcomeShown = true);
        Assert.False(CrashReportsState.For(store.Current).IsEnabled);
        Assert.False(store.Current.SendCrashReports);
        Assert.True(new JsonSettingsStore(Paths).Current.SendCrashReports);
    }

    [Fact]
    public void A_first_start_lets_the_welcome_decide()
    {
        var s = CrashReportsState.For(new JsonSettingsStore(Paths).Current);
        Assert.True(s.IsOn);
        Assert.True(s.WelcomeDecides);
    }
}
