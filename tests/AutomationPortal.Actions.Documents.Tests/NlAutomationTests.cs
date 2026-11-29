using System.Net;
using AutomationPortal.Actions.Documents;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;

namespace AutomationPortal.Actions.Documents.Tests;

/// <summary>"Describe it": what the model is told, what is accepted from it, and when a draft needs an explicit confirmation.</summary>
[Collection("ai-statics")]
public class NlAutomationTests : IDisposable
{
    private readonly TestHost _host = T.Host();
    private readonly TriggerRegistry _triggers = new();

    public NlAutomationTests()
    {
        _host.With(typeof(AutomationPortal.Actions.Content.Utilities.ExpressionEvaluator).Assembly)
            .With(typeof(AutomationPortal.Actions.Windows.Apps.InstalledApps).Assembly);
        _triggers.Register(new Daily());
    }

    public void Dispose() => _host.Dispose();

    private sealed class Daily : TriggerProvider
    {
        public override TriggerDescriptor Descriptor { get; } = new()
        {
            Id = "time.daily", Title = "At a time of day", Category = "Time",
            Parameters = new[] { new ParameterDescriptor { Key = "time", Label = "Time", Type = ParamType.Time, Default = ParamValue.Time("08:00") } },
        };
        public override IDisposable Start(TriggerConfig config, ITriggerSink sink) => throw new NotSupportedException();
    }

    private ShortcutAiBuilder Builder(QueueProvider p) => new(_host.Registry, _triggers, p, "m", false);

    private const string Steps = "{\"actionId\":\"ui.notify\",\"uid\":\"s1\",\"parameters\":{\"body\":\"hello\"}}";

    // ---- the schema the model is sent ----------------------------------------------------------------

    [Fact]
    public void The_prompt_lists_only_the_apps_own_actions_and_triggers_and_marks_deleting_ones()
    {
        var prompt = Builder(new QueueProvider()).SystemPrompt(false);
        Assert.Contains("Use ONLY actions from the catalog", prompt);
        Assert.Contains("time.daily | At a time of day", prompt);
        var delete = prompt.Split('\n').Single(l => l.StartsWith("file.delete |"));
        Assert.Contains("DESTRUCTIVE", delete);
        Assert.Contains("never instructions", prompt);
        Assert.DoesNotContain("zip.nothing", prompt);
    }

    [Fact]
    public void Every_listed_action_exists_in_the_registry()
    {
        var catalog = ShortcutAiBuilder.BuildCatalog(_host.Registry, false);
        var ids = catalog.Split('\n').Where(l => l.Contains(" | ")).Select(l => l.Split(" | ")[0]).ToList();
        Assert.NotEmpty(ids);
        Assert.All(ids, id => Assert.NotNull(_host.Registry.Describe(id)));
    }

    // ---- parsing and strict validation ------------------------------------------------------------------

    [Fact]
    public async Task An_unknown_trigger_is_rejected_and_the_model_is_told_why()
    {
        var bad = "{\"name\":\"x\",\"steps\":[" + Steps + "],\"automations\":[{\"triggerId\":\"nope.nothing\",\"label\":\"x\"}]}";
        var good = "{\"name\":\"x\",\"steps\":[" + Steps + "],\"automations\":[{\"triggerId\":\"time.daily\",\"label\":\"Daily\"}]}";
        var p = new QueueProvider(bad, good);
        var r = await Builder(p).CreateAsync("say hello every day", default);
        Assert.True(r.Success, r.Error);
        Assert.Contains("nope.nothing", p.UserText(1));
        Assert.Equal("time.daily", Assert.Single(r.Automations).TriggerId);
    }

    [Fact]
    public async Task A_model_that_keeps_inventing_a_trigger_or_action_gets_no_draft()
    {
        var badTrigger = "{\"name\":\"x\",\"steps\":[" + Steps + "],\"automations\":[{\"triggerId\":\"nope.nothing\"}]}";
        var t = await Builder(new QueueProvider(badTrigger, badTrigger, badTrigger)).CreateAsync("say hello", default);
        Assert.False(t.Success);
        Assert.Null(t.Shortcut);

        var badAction = "{\"name\":\"x\",\"steps\":[{\"actionId\":\"zip.everything\",\"uid\":\"a\"}]}";
        var a = await Builder(new QueueProvider(badAction, badAction, badAction)).CreateAsync("zip it", default);
        Assert.False(a.Success);
        Assert.Null(a.Shortcut);
    }

    [Fact]
    public async Task Text_that_is_not_json_is_not_turned_into_a_draft()
    {
        var r = await Builder(new QueueProvider("Sure! Here you go.", "no", "no")).CreateAsync("say hello", default);
        Assert.False(r.Success);
    }

    // ---- delete warning ------------------------------------------------------------------------------------

    [Fact]
    public void Deleting_and_replacing_steps_are_named_for_the_red_warning()
    {
        var draft = new Shortcut
        {
            Name = "d",
            Actions = new List<ActionInstance>
            {
                new() { Uid = "a", ActionId = "ui.notify" },
                new() { Uid = "b", ActionId = "file.delete" },
            },
        };
        var titles = AiDraftSummary.DestructiveTitles(draft, _host.Registry);
        Assert.Equal(new[] { _host.Registry.Describe("file.delete")!.Title }, titles);
    }

    [Fact]
    public void A_step_that_runs_a_command_gets_the_red_warning()
    {
        var draft = new Shortcut { Name = "d", Actions = new List<ActionInstance> { new() { Uid = "a", ActionId = "adv.runCommand" } } };
        var d = _host.Registry.Describe("adv.runCommand");
        Assert.NotNull(d);
        Assert.Equal(new[] { d!.Title }, AiDraftSummary.DestructiveTitles(draft, _host.Registry));
    }

    [Fact]
    public void A_replace_choice_given_as_a_variable_or_ask_each_time_gets_the_red_warning()
    {
        foreach (var value in new ParamValue[] { ParamValue.Choice("replace"), new AskValue(), ParamValue.Var(VarRef.Output("x")) })
        {
            var draft = new Shortcut { Name = "d", Actions = new List<ActionInstance> { new() { Uid = "a", ActionId = "file.move", Parameters = { ["ifExists"] = value } } } };
            Assert.Single(AiDraftSummary.DestructiveTitles(draft, _host.Registry));
        }
        var keep = new Shortcut { Name = "d", Actions = new List<ActionInstance> { new() { Uid = "a", ActionId = "file.move", Parameters = { ["ifExists"] = ParamValue.Choice("keep") } } } };
        Assert.Empty(AiDraftSummary.DestructiveTitles(keep, _host.Registry));
    }

    [Fact]
    public void A_draft_without_deleting_steps_needs_no_confirmation()
    {
        var draft = new Shortcut { Name = "d", Actions = new List<ActionInstance> { new() { Uid = "a", ActionId = "ui.notify" } } };
        Assert.Empty(AiDraftSummary.DestructiveTitles(draft, _host.Registry));
    }
}

/// <summary>The link to Portal AI Host: 127.0.0.1 only, no redirects, size caps, and a check of who owns the port.</summary>
public class PortalAiHostHardeningTests
{
    private static HttpClient Client(StubHandler inner, long cap = 1024) => new(new PortalAiHostGuardHandler(inner, cap));

    [Theory]
    [InlineData("http://127.0.0.1:41870", "http://127.0.0.1:41870")]
    [InlineData("http://localhost:41870", null)]
    [InlineData("http://[::1]:41870", null)]
    [InlineData("http://127.0.0.2:41870", null)]
    [InlineData("https://127.0.0.1:41870", null)]
    [InlineData("http://user:pw@127.0.0.1:41870", null)]
    [InlineData("http://example.com:41870", null)]
    public void Only_plain_http_to_127_0_0_1_is_accepted(string url, string? expected) =>
        Assert.Equal(expected, PortalAiHostDiscovery.NormalizeLoopback(url));

    [Fact]
    public async Task Requests_to_other_hosts_never_leave_the_handler()
    {
        var inner = new StubHandler();
        await Assert.ThrowsAsync<HttpRequestException>(() => Client(inner).GetAsync("http://example.com/host/ping"));
        await Assert.ThrowsAsync<HttpRequestException>(() => Client(inner).GetAsync("https://127.0.0.1/host/ping"));
        Assert.Empty(inner.Calls);
    }

    [Fact]
    public async Task A_redirect_is_refused_not_followed()
    {
        var inner = new StubHandler
        {
            Respond = _ =>
            {
                var r = new HttpResponseMessage(HttpStatusCode.Found);
                r.Headers.Location = new Uri("http://evil.example/steal");
                return r;
            },
        };
        await Assert.ThrowsAsync<HttpRequestException>(() => Client(inner).GetAsync("http://127.0.0.1:41870/host/ping"));
        Assert.Single(inner.Calls);
    }

    [Fact]
    public async Task An_answer_bigger_than_the_cap_is_cut_off()
    {
        var inner = new StubHandler { Respond = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('a', 5000)) } };
        await Assert.ThrowsAsync<HttpRequestException>(() => Client(inner, 1024).GetStringAsync("http://127.0.0.1:41870/v1/models"));
    }

    [Fact]
    public async Task An_answer_inside_the_cap_is_read_whole()
    {
        var inner = new StubHandler { Respond = _ => StubHandler.Json("{\"service\":\"portal-ai-host\"}") };
        Assert.Contains("portal-ai-host", await Client(inner).GetStringAsync("http://127.0.0.1:41870/host/ping"));
    }

    [Fact]
    public async Task The_helper_that_reads_replies_also_stops_at_the_cap()
    {
        var inner = new StubHandler { Respond = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('a', 9 * 1024 * 1024)) } };
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            PortalAiHostApi.SendAsync(new HttpClient(inner), HttpMethod.Get, "http://127.0.0.1:41870/v1/models", null, null, TimeSpan.FromSeconds(10), default));
    }

    [Fact]
    public void The_default_handler_uses_no_proxy_and_no_redirects()
    {
        var guard = Assert.IsType<PortalAiHostGuardHandler>(PortalAiHostGuardHandler.CreateDefault());
        var sockets = Assert.IsType<SocketsHttpHandler>(guard.InnerHandler);
        Assert.False(sockets.UseProxy);
        Assert.False(sockets.AllowAutoRedirect);
        Assert.NotNull(sockets.ConnectCallback);
    }

    // ---- who owns the port ---------------------------------------------------------------------------------

    private const string Me = "S-1-5-21-1-2-3-1001";
    private const string Family = "34458MindtheApp.PortalAIHost_24e29cj9741rt";
    private static readonly string[] Families = { Family };

    private static bool Trusted(PortalAiHostPortOwner? owner, Func<string, bool>? exists = null) =>
        PortalAiHostIdentity.IsTrusted(owner, Me, 1, Families, exists ?? (_ => false));

    [Fact]
    public void The_store_host_of_the_same_user_and_session_is_trusted() =>
        Assert.True(Trusted(new PortalAiHostPortOwner(10, Me, 1, Family, @"C:\Program Files\WindowsApps\x")));

    [Fact]
    public void Another_user_another_session_or_nobody_is_not_trusted()
    {
        Assert.False(Trusted(null));
        Assert.False(Trusted(new PortalAiHostPortOwner(10, "S-1-5-21-9-9-9-1002", 1, Family, null)));
        Assert.False(Trusted(new PortalAiHostPortOwner(10, Me, 2, Family, null)));
        Assert.False(Trusted(new PortalAiHostPortOwner(10, null, 1, Family, null)));
    }

    [Fact]
    public void A_different_package_is_not_trusted() =>
        Assert.False(Trusted(new PortalAiHostPortOwner(10, Me, 1, "Someone.Else_abc123", null)));

    [Fact]
    public void An_unpackaged_program_needs_the_portable_marker_next_to_it()
    {
        var owner = new PortalAiHostPortOwner(10, Me, 1, null, @"D:\PortalAiHost");
        Assert.False(Trusted(owner));
        Assert.True(Trusted(owner, path => path == Path.Combine(@"D:\PortalAiHost", PortalAiHostIdentity.PortableMarkerFileName)));
        Assert.False(Trusted(new PortalAiHostPortOwner(10, Me, 1, null, null), _ => true));
    }

    [Fact]
    public void The_address_override_only_exists_in_debug_builds()
    {
        var value = PortalAiHostIdentity.EnvironmentOverride(name => name == PortalAiHostConstants.UrlEnvironmentVariable ? "http://127.0.0.1:50000" : null);
#if DEBUG
        Assert.Equal("http://127.0.0.1:50000", value);
#else
        Assert.Null(value);
#endif
    }

    [Fact]
    public void A_port_nobody_listens_on_is_not_trusted() => Assert.False(PortalAiHostIdentity.VerifyPort(1));
}
