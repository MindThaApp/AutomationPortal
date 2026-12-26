using AutomationPortal.Actions.Documents;
using AutomationPortal.Ai.Windows;
using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class AiSettingsStateTests
{
    [Fact]
    public void Host_checking_hides_actions_and_explains_state()
    {
        var model = AiSettingsState.EvaluateHost(null, isDefault: false, hasHostToken: false, busy: false, note: null);

        Assert.Equal(HostCardPhase.Checking, model.Phase);
        Assert.Equal(HostPrimaryAction.None, model.PrimaryAction);
        Assert.False(model.ShowRefresh);
        Assert.False(model.ShowForget);
        Assert.False(string.IsNullOrWhiteSpace(model.StatusLine));
    }

    [Theory]
    [InlineData(PortalAiHostPhase.NotInstalled, HostCardPhase.NotInstalled, HostPrimaryAction.Get)]
    [InlineData(PortalAiHostPhase.NotRunning, HostCardPhase.NotRunning, HostPrimaryAction.Start)]
    [InlineData(PortalAiHostPhase.NoModel, HostCardPhase.NoModel, HostPrimaryAction.Open)]
    [InlineData(PortalAiHostPhase.NeedsAccess, HostCardPhase.NeedsAccess, HostPrimaryAction.Allow)]
    [InlineData(PortalAiHostPhase.AccessRemoved, HostCardPhase.AccessRemoved, HostPrimaryAction.Allow)]
    [InlineData(PortalAiHostPhase.Ready, HostCardPhase.Ready, HostPrimaryAction.UseAsDefault)]
    public void Host_each_phase_maps_to_expected_primary_action(
        PortalAiHostPhase rawPhase,
        HostCardPhase expectedPhase,
        HostPrimaryAction expectedAction)
    {
        var state = new PortalAiHostState(rawPhase, "Detail");
        var model = AiSettingsState.EvaluateHost(state, isDefault: false, hasHostToken: false, busy: false, note: null);

        Assert.Equal(expectedPhase, model.Phase);
        Assert.Equal(expectedAction, model.PrimaryAction);
        Assert.False(string.IsNullOrWhiteSpace(model.PrimaryLabel));
        Assert.True(model.PrimaryEnabled);
        Assert.True(model.ShowRefresh);
        Assert.False(string.IsNullOrWhiteSpace(model.StatusLine));
    }

    [Fact]
    public void A_host_that_does_not_answer_is_not_called_stopped_and_can_be_checked_again()
    {
        var state = AiSettingsState.HostCheckFailed(new TaskCanceledException("too slow"));
        Assert.Equal(PortalAiHostPhase.NotAnswering, state.Phase);
        Assert.Contains("too slow", state.Message);

        var model = AiSettingsState.EvaluateHost(state, isDefault: false, hasHostToken: true, busy: false, note: null);
        Assert.Equal(HostCardPhase.NotAnswering, model.Phase);
        Assert.Equal(HostPrimaryAction.None, model.PrimaryAction);
        Assert.True(model.ShowRefresh);
        Assert.False(model.ShowHint);
        Assert.DoesNotContain("isn't running", model.StatusLine);
    }

    [Fact]
    public void Host_ready_and_default_has_no_primary_action_and_hides_hint()
    {
        var state = new PortalAiHostState(PortalAiHostPhase.Ready, "");
        var model = AiSettingsState.EvaluateHost(state, isDefault: true, hasHostToken: true, busy: false, note: null);

        Assert.Equal(HostCardPhase.ReadyDefault, model.Phase);
        Assert.Equal(HostPrimaryAction.None, model.PrimaryAction);
        Assert.False(model.ShowHint);
        Assert.True(model.ShowForget);
        Assert.True(model.SecondaryEnabled);
    }

    [Fact]
    public void Host_busy_disables_actions_with_reason_tooltip()
    {
        var state = new PortalAiHostState(PortalAiHostPhase.NotRunning, "Not running");
        var model = AiSettingsState.EvaluateHost(state, isDefault: false, hasHostToken: true, busy: true, note: "Starting Portal AI Host…");

        Assert.False(model.PrimaryEnabled);
        Assert.False(model.SecondaryEnabled);
        Assert.Equal("Starting Portal AI Host…", model.DisabledReason);
        Assert.False(model.ShowHint);
    }

    [Fact]
    public void WindowsAi_checking_disables_toggle_with_reason()
    {
        var model = AiSettingsState.EvaluateWindowsAi(null, enabled: false, isDefault: false, defaultHasProblem: true, busy: false, progressNote: null);

        Assert.Equal(WindowsAiCardPhase.Checking, model.Phase);
        Assert.Equal(WindowsAiPrimaryAction.None, model.PrimaryAction);
        Assert.False(model.ToggleEnabled);
        Assert.False(string.IsNullOrWhiteSpace(model.ToggleDisabledReason));
    }

    [Fact]
    public void WindowsAi_unavailable_disables_toggle_with_reason_and_no_primary_action()
    {
        var availability = new AiAvailability(false, WindowsAiProvider.NotSupportedReason);
        var model = AiSettingsState.EvaluateWindowsAi(availability, enabled: false, isDefault: false, defaultHasProblem: true, busy: false, progressNote: null);

        Assert.Equal(WindowsAiCardPhase.Unavailable, model.Phase);
        Assert.Equal(WindowsAiPrimaryAction.None, model.PrimaryAction);
        Assert.False(model.ToggleEnabled);
        Assert.Equal(model.StatusLine, model.ToggleDisabledReason);
    }

    [Fact]
    public void WindowsAi_available_off_enables_toggle_and_suggests_when_default_broken()
    {
        var availability = new AiAvailability(true, "");
        var model = AiSettingsState.EvaluateWindowsAi(availability, enabled: false, isDefault: false, defaultHasProblem: true, busy: false, progressNote: null);

        Assert.Equal(WindowsAiCardPhase.AvailableOff, model.Phase);
        Assert.True(model.ToggleEnabled);
        Assert.False(model.ToggleChecked);
        Assert.Null(model.ToggleDisabledReason);
        Assert.True(model.ShowSuggestedBadge);
        Assert.Equal(WindowsAiPrimaryAction.None, model.PrimaryAction);
    }

    [Fact]
    public void WindowsAi_ready_non_default_offers_use_as_default()
    {
        var availability = new AiAvailability(true, "");
        var model = AiSettingsState.EvaluateWindowsAi(availability, enabled: true, isDefault: false, defaultHasProblem: false, busy: false, progressNote: null);

        Assert.Equal(WindowsAiCardPhase.Ready, model.Phase);
        Assert.Equal(WindowsAiPrimaryAction.UseAsDefault, model.PrimaryAction);
        Assert.True(model.PrimaryEnabled);
        Assert.True(model.ToggleEnabled);
        Assert.True(model.ToggleChecked);
    }

    [Fact]
    public void WindowsAi_ready_default_hides_use_as_default()
    {
        var availability = new AiAvailability(true, "");
        var model = AiSettingsState.EvaluateWindowsAi(availability, enabled: true, isDefault: true, defaultHasProblem: false, busy: false, progressNote: null);

        Assert.Equal(WindowsAiCardPhase.ReadyDefault, model.Phase);
        Assert.Equal(WindowsAiPrimaryAction.None, model.PrimaryAction);
        Assert.True(model.ShowDefaultBadge);
        Assert.False(model.ShowSuggestedBadge);
    }

    [Fact]
    public void WindowsAi_busy_disables_toggle_and_hides_primary_action()
    {
        var availability = new AiAvailability(false, WindowsAiProvider.NotSupportedReason);
        var model = AiSettingsState.EvaluateWindowsAi(availability, enabled: false, isDefault: false, defaultHasProblem: false, busy: true, progressNote: "Windows is getting on-device AI ready… 42%");

        Assert.Equal(WindowsAiCardPhase.Busy, model.Phase);
        Assert.Equal(WindowsAiPrimaryAction.None, model.PrimaryAction);
        Assert.False(model.ToggleEnabled);
        Assert.Equal("Windows is getting on-device AI ready… 42%", model.ToggleDisabledReason);
    }

    [Fact]
    public void Provider_not_ready_states_disable_test_and_models_with_distinct_reasons_and_hide_default()
    {
        var openAi = AiProviderRegistry.Get(AiProviderIds.OpenAi)!;
        var turnedOff = AiSettingsState.EvaluateProvider(openAi, new AiProviderSettings { Enabled = false }, hasKey: false, endpoint: "", ready: false, isDefault: false);
        var needsKey = AiSettingsState.EvaluateProvider(openAi, new AiProviderSettings { Enabled = true }, hasKey: false, endpoint: "", ready: false, isDefault: false);

        Assert.Equal(ProviderCardPhase.TurnedOff, turnedOff.Phase);
        Assert.Equal(ProviderCardPhase.NeedsKey, needsKey.Phase);
        Assert.NotEqual(turnedOff.StatusLine, needsKey.StatusLine);

        foreach (var model in new[] { turnedOff, needsKey })
        {
            Assert.False(model.CanFindModels);
            Assert.False(model.CanTest);
            Assert.False(model.ShowUseAsDefault);
            Assert.Equal(model.StatusLine, model.DisabledReason);
        }
    }

    [Fact]
    public void Provider_ready_enables_test_models_and_use_as_default_only_when_not_default()
    {
        var openAi = AiProviderRegistry.Get(AiProviderIds.OpenAi)!;
        var settings = new AiProviderSettings { Enabled = true };

        var ready = AiSettingsState.EvaluateProvider(openAi, settings, hasKey: true, endpoint: "https://api.openai.com/v1", ready: true, isDefault: false);
        Assert.Equal(ProviderCardPhase.Ready, ready.Phase);
        Assert.True(ready.CanFindModels);
        Assert.True(ready.CanTest);
        Assert.True(ready.ShowUseAsDefault);
        Assert.True(ready.CanUseAsDefault);
        Assert.Null(ready.DisabledReason);

        var readyDefault = AiSettingsState.EvaluateProvider(openAi, settings, hasKey: true, endpoint: "https://api.openai.com/v1", ready: true, isDefault: true);
        Assert.Equal(ProviderCardPhase.ReadyDefault, readyDefault.Phase);
        Assert.True(readyDefault.ShowDefaultBadge);
        Assert.False(readyDefault.ShowUseAsDefault);
    }
}
