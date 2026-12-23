using AutomationPortal.Core;
using AutomationPortal.Editor.ViewModels;
using Xunit;

namespace AutomationPortal.Editor.Tests;

public class EditorDiscoverabilityTests
{
    private sealed class AdvancedTestAction : ShortcutAction
    {
        public override ActionDescriptor Descriptor { get; } = new()
        {
            Id = "test.advancedOnly",
            Title = "Zebra Advanced Diagnostics",
            Category = ActionCategories.Scripting,
            IsAdvanced = true,
        };

        public override Task<ContentValue> RunAsync(ActionContext ctx) =>
            Task.FromResult(ContentValue.Empty);
    }

    private static ActionRegistry RegistryWithAdvanced()
    {
        var r = ActionRegistry.CreateWithBuiltIns();
        r.Register(new AdvancedTestAction());
        return r;
    }

    /// <summary>Keeps the last change, so a test can make it again.</summary>
    private sealed class LastChange : ISettingsStore
    {
        public Action<AppSettings>? Change { get; private set; }
        public AppSettings Current { get; } = new();
        public event EventHandler<AppSettings>? Changed;
        public void Update(Action<AppSettings> change) { Change = change; change(Current); Changed?.Invoke(this, Current); }
    }

    [Fact]
    public void A_favourite_change_made_again_on_other_settings_never_does_the_opposite()
    {
        var store = new LastChange();
        var prefs = new ActionPrefs(new AutomationPortalServices { Settings = store });
        var other = new AppSettings { FavoriteActionIds = { "a", "b" } };

        prefs.ToggleFavourite("a");
        Assert.Equal(new[] { "a" }, store.Current.FavoriteActionIds);
        store.Change!(other);
        Assert.Equal(new[] { "a", "b" }, other.FavoriteActionIds);

        prefs.ToggleFavourite("a");
        Assert.Empty(store.Current.FavoriteActionIds);
        store.Change!(other);
        store.Change!(other);
        Assert.Equal(new[] { "b" }, other.FavoriteActionIds);
    }

    [Fact]
    public void ActionPanel_filtered_empty_state_exposes_reveal_advanced_when_only_advanced_matches()
    {
        var prefs = new ActionPrefs(null) { ShowAdvanced = false };
        var vm = new ActionPanelViewModel(RegistryWithAdvanced(), prefs);

        vm.Query = "Zebra Advanced Diagnostics";
        Assert.True(vm.HasNoSearchResults);
        Assert.True(vm.CanRevealAdvanced);
        Assert.Empty(vm.Items);

        vm.ShowAdvanced = true;
        Assert.False(vm.HasNoSearchResults);
        Assert.False(vm.CanRevealAdvanced);
        Assert.Contains(vm.Items.OfType<PanelAction>(), a => a.Descriptor.Id == "test.advancedOnly");

        vm.Query = "NoSuchActionAnywhere";
        Assert.True(vm.HasNoSearchResults);
        Assert.False(vm.CanRevealAdvanced);
        Assert.Empty(vm.Items);

        vm.Query = "";
        Assert.False(vm.HasNoSearchResults);
        Assert.False(vm.CanRevealAdvanced);
    }

    [Theory]
    [InlineData(0x0F, 0x6C, 0xBD, 255, 255, 255)]
    [InlineData(0x4C, 0xC2, 0xFF, 0, 0, 0)]
    [InlineData(0xFC, 0xE1, 0x00, 0, 0, 0)]
    public void ContrastTextOn_picks_accessible_foreground_for_accent_badges(byte br, byte bg, byte bb, byte er, byte eg, byte eb)
    {
        var fg = AppearanceMath.ContrastTextOn((br, bg, bb));
        Assert.Equal((er, eg, eb), fg);
        Assert.True(AppearanceMath.ContrastRatio(fg, (br, bg, bb)) >= 4.5);
    }
}
