using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;

namespace AutomationPortal.Actions.Documents.Tests;

/// <summary>Saved AI keys and ai-providers.json that can't be read: the real reason shows, and nothing that was set up is lost.</summary>
public sealed class AiFileStateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", "ai-" + Guid.NewGuid().ToString("N")[..8]);
    private string File_ => Path.Combine(_root, "ai-providers.json");
    public AiFileStateTests() { Directory.CreateDirectory(_root); }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private sealed class LockedSecrets : ISecretStore
    {
        public string? Get(string name) => throw new LibraryException("keys are locked");
        public void Set(string name, string value) => throw new LibraryException("keys are locked");
        public void Remove(string name) => throw new LibraryException("keys are locked");
        public string? LoadError => "keys are locked";
    }

    [Fact]
    public async Task Keys_that_cant_be_read_are_not_called_missing()
    {
        var store = new AiProviderStore(File_, new LockedSecrets());
        Assert.Equal("keys are locked", store.SetupProblem(AiProviderIds.Claude));
        Assert.Equal("keys are locked", store.SetupProblem(AiProviderIds.PortalAiHost));
        Assert.False(store.HasKey(AiProviderIds.Claude));
        Assert.False(store.HasHostToken);
        Assert.False(store.Get(AiProviderIds.Claude).Enabled);
        Assert.Throws<LibraryException>(() => store.GetKey(AiProviderIds.Claude));
        Assert.Equal("keys are locked", Assert.Throws<ActionException>(() => store.ContextFor(AiProviderIds.Claude)).Message);
        Assert.Equal("keys are locked", store.KeysReadOnlyReason);

        var state = await store.Host.GetStateAsync();
        Assert.Equal(PortalAiHostPhase.KeysUnreadable, state.Phase);
        Assert.Equal("keys are locked", state.Message);
    }

    [Fact]
    public async Task Host_is_not_asked_for_access_that_couldnt_be_saved()
    {
        var calls = 0;
        using var http = new HttpClient(new Counting(() => calls++));
        var session = new PortalAiHostSession(http, new LockedSecrets());
        var result = await session.RequestAccessAsync("1.0.0");
        Assert.Equal(PortalAiHostAccessOutcome.Failed, result.Outcome);
        Assert.Equal("keys are locked", result.Message);
        Assert.Equal(0, calls);
    }

    private sealed class Counting(Action called) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { called(); throw new HttpRequestException("not reachable"); }
    }

    [Fact]
    public void Locked_provider_settings_are_not_replaced_by_defaults()
    {
        var secrets = new InMemorySecretStore();
        new AiProviderStore(File_, secrets).Update(c => { c.DefaultProvider = AiProviderIds.OpenAi; c.Providers[AiProviderIds.OpenAi] = new AiProviderSettings { Enabled = true, Model = "mine" }; });
        var original = File.ReadAllBytes(File_);
        var store = new AiProviderStore(File_, secrets);
        using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<LibraryException>(() => store.Update(c => c.DefaultChosen = true));
            Assert.NotNull(store.SetupProblem(AiProviderIds.OpenAi));
        }
        Assert.Equal(original, File.ReadAllBytes(File_));
        store.Update(c => c.DefaultChosen = true);
        Assert.Equal("mine", new AiProviderStore(File_, secrets).Get(AiProviderIds.OpenAi).Model);
    }

    [Fact]
    public void Provider_settings_keep_unknown_fields_and_a_copy_of_a_damaged_file()
    {
        File.WriteAllText(File_, "{ \"defaultProvider\": \"openai\", \"future\": 5, \"providers\": { \"openai\": { \"enabled\": true, \"futureLimit\": 7 } } }");
        var secrets = new InMemorySecretStore();
        new AiProviderStore(File_, secrets).Update(c => c.DefaultChosen = true);
        var text = File.ReadAllText(File_);
        Assert.Contains("\"future\": 5", text);
        Assert.Contains("\"futureLimit\": 7", text);

        File.WriteAllText(File_, "{ \"defa");
        new AiProviderStore(File_, secrets).Update(c => c.DefaultChosen = true);
        Assert.Equal("{ \"defa", File.ReadAllText(Assert.Single(Directory.GetFiles(_root, "ai-providers.json.corrupt-*"))));
    }
}
