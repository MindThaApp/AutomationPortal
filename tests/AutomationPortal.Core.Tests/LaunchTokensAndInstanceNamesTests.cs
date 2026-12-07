using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class LaunchTokensAndInstanceNamesTests
{
    private sealed class MemorySecretStore : ISecretStore
    {
        private readonly Dictionary<string, string> _map = new(StringComparer.Ordinal);
        public string? Get(string name) => _map.TryGetValue(name, out var v) ? v : null;
        public void Set(string name, string value) => _map[name] = value;
        public void Remove(string name) => _map.Remove(name);
    }

    [Theory]
    [InlineData("sendto")]
    [InlineData("verb")]
    [InlineData("desktop")]
    [InlineData("start")]
    [InlineData("jumplist")]
    public void LaunchTokens_ForAndKindOfRoundTripForAllEntryKinds(string kind)
    {
        var store = new MemorySecretStore();
        var tokens = new LaunchTokens(store);
        var id = Guid.NewGuid();

        var token = tokens.For(id, kind);
        Assert.Equal(32, token.Length);
        Assert.Equal(token.ToLowerInvariant(), token);
        Assert.Equal(kind, tokens.KindOf(id, token));
        Assert.Equal(kind, tokens.KindOf(id, token.ToUpperInvariant()));
    }

    [Fact]
    public void LaunchTokens_UnknownEntryKindThrows()
    {
        var tokens = new LaunchTokens(new MemorySecretStore());
        Assert.Throws<ArgumentException>(() => tokens.For(Guid.NewGuid(), "unknown"));
    }

    [Fact]
    public void LaunchTokens_PersistsKeyAcrossInstancesAndRejectsOtherShortcuts()
    {
        var store = new MemorySecretStore();
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();

        var token1 = new LaunchTokens(store).For(id1, "desktop");
        var second = new LaunchTokens(store);

        Assert.Equal("desktop", second.KindOf(id1, token1));
        Assert.Null(second.KindOf(id2, token1));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("0123456789abcdef0123456789abcdef0")]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public void LaunchTokens_KindOfRejectsMalformedTokens(string? bad)
    {
        var tokens = new LaunchTokens(new MemorySecretStore());
        Assert.Null(tokens.KindOf(Guid.NewGuid(), bad));
    }

    [Fact]
    public void LaunchTokens_RegeneratesCorruptOrShortStoredKey()
    {
        var store = new MemorySecretStore();
        store.Set(LaunchTokens.SecretName, "not-valid-base64!!!");
        var id = Guid.NewGuid();
        var tokens = new LaunchTokens(store);
        var token = tokens.For(id, "start");
        Assert.Equal("start", tokens.KindOf(id, token));

        // Short key (<32 bytes) is also replaced
        store.Set(LaunchTokens.SecretName, Convert.ToBase64String(new byte[8]));
        var tokens2 = new LaunchTokens(store);
        var token2 = tokens2.For(id, "start");
        Assert.Equal("start", tokens2.KindOf(id, token2));
        Assert.NotEqual(token, token2);
    }

    [Theory]
    [InlineData("sendto", true)]
    [InlineData("verb", true)]
    [InlineData("desktop", false)]
    [InlineData("start", false)]
    [InlineData("jumplist", false)]
    public void LaunchTokens_MayCarryFilesOnlyForSendToAndVerb(string kind, bool expected)
    {
        Assert.Equal(expected, LaunchTokens.MayCarryFiles(kind));
    }

    [Fact]
    public void LaunchTokens_IsExplorerMatchesOnlyWindowsExplorer()
    {
        var realExplorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Assert.True(LaunchTokens.IsExplorer(realExplorer));
        Assert.True(LaunchTokens.IsExplorer(realExplorer.ToUpperInvariant()));
        Assert.False(LaunchTokens.IsExplorer(null));
        Assert.False(LaunchTokens.IsExplorer(""));
        Assert.False(LaunchTokens.IsExplorer(@"C:\Temp\explorer.exe"));
        Assert.False(LaunchTokens.IsExplorer(@"C:\Windows\notepad.exe"));
    }

    [Fact]
    public void LaunchTokens_AcceptsFailsClosedOnInputFilesOrNonExplorer()
    {
        var tokens = new LaunchTokens(new MemorySecretStore());
        var id = Guid.NewGuid();
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        var sendto = tokens.For(id, "sendto");
        var desktop = tokens.For(id, "desktop");

        Assert.True(tokens.Accepts(id, sendto, hasInput: false, hasFiles: true, launcherParent: explorer));
        Assert.True(tokens.Accepts(id, desktop, hasInput: false, hasFiles: false, launcherParent: explorer));
        Assert.False(tokens.Accepts(id, desktop, hasInput: false, hasFiles: true, launcherParent: explorer));
        Assert.False(tokens.Accepts(id, sendto, hasInput: true, hasFiles: false, launcherParent: explorer));
        Assert.False(tokens.Accepts(id, sendto, hasInput: false, hasFiles: false, launcherParent: @"C:\Temp\cmd.exe"));
        Assert.False(tokens.Accepts(id, sendto, hasInput: false, hasFiles: false, launcherParent: null));
    }

    [Fact]
    public void InstanceNames_ForNormalizesPathCaseAndTrailingSeparators()
    {
        if (!OperatingSystem.IsWindows()) return;
        var baseName = InstanceNames.For(null);
        Assert.StartsWith("AutomationPortal-", baseName);
        Assert.Equal(baseName, InstanceNames.For("   "));

        var a = InstanceNames.For(@"C:\Temp\PortalTest");
        var b = InstanceNames.For(@"c:\temp\portaltest\");
        var c = InstanceNames.For(@"C:\Temp\PortalTest2");

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.NotEqual(baseName, a);
    }
}
