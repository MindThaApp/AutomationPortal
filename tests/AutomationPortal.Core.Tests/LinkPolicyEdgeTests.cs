using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class LinkPolicyEdgeTests
{
    private sealed class MemorySettingsStore(AppSettings initial) : ISettingsStore
    {
        public AppSettings Current { get; private set; } = initial;
        public event EventHandler<AppSettings>? Changed;
        public void Update(Action<AppSettings> mutate) { mutate(Current); Changed?.Invoke(this, Current); }
    }

    [Theory]
    [InlineData(LinkMode.Never, false, false, false, false, LinkDecision.Block)]
    [InlineData(LinkMode.Never, true, true, true, true, LinkDecision.Block)]
    [InlineData(LinkMode.Ask, false, false, false, true, LinkDecision.Ask)]
    [InlineData(LinkMode.PerShortcut, false, false, false, false, LinkDecision.Ask)]
    [InlineData(LinkMode.PerShortcut, false, false, false, true, LinkDecision.Run)]
    [InlineData(LinkMode.PerShortcut, true, false, false, true, LinkDecision.Ask)]
    [InlineData(LinkMode.PerShortcut, false, true, false, true, LinkDecision.Ask)]
    [InlineData(LinkMode.PerShortcut, false, false, true, true, LinkDecision.Ask)]
    public void Decide_EnforcesFullSecurityMatrix(
        LinkMode mode, bool carriesPaths, bool controlsApps, bool rateLimited, bool trusted, LinkDecision expected)
    {
        var id = Guid.NewGuid();
        var store = new MemorySettingsStore(new AppSettings { LinksMode = mode });
        if (trusted) LinkPolicy.SetTrusted(store, id, true, "hash-1");

        var actual = LinkPolicy.Decide(store.Current, id, carriesPaths, controlsApps, "hash-1", rateLimited);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Decide_InvalidatesTrustWhenStepsHashChanges()
    {
        var id = Guid.NewGuid();
        var store = new MemorySettingsStore(new AppSettings { LinksMode = LinkMode.PerShortcut });
        LinkPolicy.SetTrusted(store, id, true, "hash-v1");

        Assert.Equal(LinkDecision.Run, LinkPolicy.Decide(store.Current, id, carriesPaths: false, stepsHash: "hash-v1"));
        Assert.Equal(LinkDecision.Ask, LinkPolicy.Decide(store.Current, id, carriesPaths: false, stepsHash: "hash-v2"));
        Assert.Equal(LinkDecision.Ask, LinkPolicy.Decide(store.Current, id, carriesPaths: false, stepsHash: null));
    }

    [Fact]
    public void ModeFor_PrefersPerShortcutOverrideOverGlobal()
    {
        var id = Guid.NewGuid();
        var other = Guid.NewGuid();
        var store = new MemorySettingsStore(new AppSettings { LinksMode = LinkMode.Ask });

        LinkPolicy.SetMode(store, id, LinkMode.Never);
        Assert.Equal(LinkMode.Never, LinkPolicy.ModeFor(store.Current, id));
        Assert.Equal(LinkMode.Ask, LinkPolicy.ModeFor(store.Current, other));
    }

    [Fact]
    public void ApplyDefaultToNew_DoesNotOverwriteExistingPerShortcutMode()
    {
        var id = Guid.NewGuid();
        var store = new MemorySettingsStore(new AppSettings { LinksMode = LinkMode.PerShortcut });

        LinkPolicy.SetMode(store, id, LinkMode.Never);
        LinkPolicy.ApplyDefaultToNew(store, id);
        Assert.Equal(LinkMode.Never, LinkPolicy.ModeFor(store.Current, id));

        var fresh = Guid.NewGuid();
        LinkPolicy.ApplyDefaultToNew(store, fresh);
        Assert.Equal(LinkMode.PerShortcut, LinkPolicy.ModeFor(store.Current, fresh));
    }

    [Fact]
    public void SetTrusted_FalseRemovesTrustAndStepHash()
    {
        var id = Guid.NewGuid();
        var store = new MemorySettingsStore(new AppSettings { LinksMode = LinkMode.PerShortcut });

        LinkPolicy.SetTrusted(store, id, true, "hash-abc");
        Assert.True(LinkPolicy.IsTrusted(store.Current, id));
        Assert.True(LinkPolicy.IsTrustedFor(store.Current, id, "hash-abc"));

        LinkPolicy.SetTrusted(store, id, false);
        Assert.False(LinkPolicy.IsTrusted(store.Current, id));
        Assert.False(LinkPolicy.IsTrustedFor(store.Current, id, "hash-abc"));
    }

    [Theory]
    [InlineData(LinkMode.PerShortcut, false, false, true)]
    [InlineData(LinkMode.PerShortcut, true, false, false)]
    [InlineData(LinkMode.PerShortcut, false, true, false)]
    [InlineData(LinkMode.Ask, true, true, false)]
    [InlineData(LinkMode.Ask, false, false, false)]
    [InlineData(LinkMode.Never, false, false, false)]
    [InlineData(LinkMode.Never, true, false, false)]
    [InlineData(LinkMode.Never, false, true, false)]
    public void CanRemember_OnlyAllowsSafePerShortcutLinks(LinkMode mode, bool carriesPaths, bool controlsApps, bool expected)
    {
        var id = Guid.NewGuid();
        var settings = new AppSettings { LinksMode = mode };
        Assert.Equal(expected, LinkPolicy.CanRemember(settings, carriesPaths, controlsApps, id));
        Assert.Equal(expected, LinkPolicy.CanRemember(settings, carriesPaths, controlsApps, shortcutId: null));
    }
}
