using System.Net;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;

namespace AutomationPortal.Actions.Documents.Tests;

[CollectionDefinition("PortalAiHostState", DisableParallelization = true)]
public sealed class PortalAiHostStateCollection { }

[Collection("PortalAiHostState")]
public sealed class PortalAiHostTests : IDisposable
{
    private const string Instance = "6f1c2a9e4b7d4c0f9a51d3e8b2c47a10";
    private const string Caps = """
        {"api_version":"1","capabilities_revision":7,"chat":{"available":true,
         "model":{"id":"qwen3","display_name":"Qwen3 30B"},"context_tokens":32768,"max_output_tokens":8192,
         "features":{"streaming":true,"json_object":true,"json_schema":false,"tools":true}}}
        """;

    public PortalAiHostTests() => PortalAiHostStatus.Reset();
    public void Dispose() => PortalAiHostStatus.Reset();

    private static HttpResponseMessage Ping(string instance = Instance) =>
        StubHandler.Json($"{{\"service\":\"portal-ai-host\",\"api_version\":\"1\",\"host_version\":\"1.0.0\",\"instance_id\":\"{instance}\"}}");

    private static PortalAiHostDiscovery Discovery(HttpClient http, string? env = null, string? localAppData = null, bool listening = false) =>
        new(http, name => name == PortalAiHostConstants.UrlEnvironmentVariable ? env : null,
            localAppData ?? Path.Combine(Path.GetTempPath(), "ap-no-such-" + Guid.NewGuid().ToString("N")), () => Task.FromResult(true), _ => Task.FromResult(listening));

    private static string TempPackages(string json, string? package = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "ap-host-" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(root, "Packages", package ?? PortalAiHostConstants.PackageFamilyNames[0], "LocalState", "discovery");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "host.json"), json);
        return root;
    }

    [Theory]
    [InlineData(true, PortalAiHostPhase.NotAnswering)]
    [InlineData(false, PortalAiHostPhase.NotRunning)]   // Windows can take as long as the timeout to refuse a connection
    public async Task A_ping_that_times_out_only_counts_as_silent_when_something_listens(bool listening, PortalAiHostPhase expected)
    {
        var http = new HttpClient(new StubHandler { Respond = _ => throw new TaskCanceledException() });
        var state = await PortalAiHostSession.EvaluateAsync(http, Discovery(http, env: "http://127.0.0.1:50000", listening: listening), "token", null, default);
        Assert.Equal(expected, state.Phase);
    }

    [Theory]
    [InlineData("slow")]
    [InlineData("error")]
    [InlineData("garbage")]
    public async Task A_running_host_without_a_usable_answer_is_not_called_stopped(string how)
    {
        var http = new HttpClient(new StubHandler
        {
            Respond = r => r.RequestUri!.AbsolutePath == "/host/ping" ? Ping()
                : how == "slow" ? throw new TaskCanceledException()
                : how == "error" ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : StubHandler.Json("{oops"),
        });
        var state = await PortalAiHostSession.EvaluateAsync(http, Discovery(http, env: "http://127.0.0.1:50000"), "token", null, default);
        Assert.Equal(PortalAiHostPhase.NotAnswering, state.Phase);
    }

    // ---- discovery ---------------------------------------------------------------------------------

    [Fact]
    public async Task EnvironmentOverrideWinsAndMustBeLoopback()
    {
        var h = new StubHandler { Respond = r => r.RequestUri!.Port == 50000 ? Ping() : new HttpResponseMessage(HttpStatusCode.NotFound) };
        var found = await Discovery(new HttpClient(h), env: "http://127.0.0.1:50000").DiscoverAsync();
#if DEBUG
        Assert.Equal("http://127.0.0.1:50000", found?.BaseUrl);
#else
        Assert.Null(found);   // the override is honoured in debug builds only, so a release build never trusts it
#endif

        var elsewhere = new StubHandler { Respond = _ => Ping() };
        var remote = await Discovery(new HttpClient(elsewhere), env: "http://example.com:50000").DiscoverAsync();
        Assert.DoesNotContain(elsewhere.Calls, c => c.Request.RequestUri!.Host == "example.com");
        Assert.Equal($"http://127.0.0.1:{PortalAiHostConstants.DefaultPort}", remote?.BaseUrl);
    }

    [Fact]
    public async Task DiscoveryFileIsReadAndTheInstanceMustMatch()
    {
        var root = TempPackages($"{{\"schema\":1,\"service\":\"portal-ai-host\",\"base_url\":\"http://127.0.0.1:41875\",\"port\":41875,\"instance_id\":\"{Instance}\"}}");
        try
        {
            var h = new StubHandler { Respond = r => r.RequestUri!.Port == 41875 ? Ping() : new HttpResponseMessage(HttpStatusCode.NotFound) };
            var found = await Discovery(new HttpClient(h), localAppData: root).DiscoverAsync();
            Assert.Equal("http://127.0.0.1:41875", found?.BaseUrl);
            Assert.Equal(Instance, found?.InstanceId);

            var stale = new StubHandler { Respond = r => r.RequestUri!.Port == 41875 ? Ping("another-instance") : new HttpResponseMessage(HttpStatusCode.NotFound) };
            Assert.Null(await Discovery(new HttpClient(stale), localAppData: root).DiscoverAsync());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Only_the_hosts_own_package_folder_is_looked_in()
    {
        var root = TempPackages($"{{\"service\":\"portal-ai-host\",\"port\":41875,\"instance_id\":\"{Instance}\"}}", "Some.Other_abc123");
        try
        {
            var h = new StubHandler { Respond = r => r.RequestUri!.Port == 41875 ? Ping() : new HttpResponseMessage(HttpStatusCode.NotFound) };
            Assert.Null(await Discovery(new HttpClient(h), localAppData: root).DiscoverAsync());
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class Owner(Func<Portal.AiHostGuard.AiHostTrust> verdict, Portal.AiHostGuard.AiHostTrust? connection = null) : Portal.AiHostGuard.IAiHostVerifier
    {
        public Portal.AiHostGuard.AiHostTrust? Verify(int port) => verdict();
        public Portal.AiHostGuard.AiHostTrust VerifyConnection(IPEndPoint local, IPEndPoint remote) => connection ?? verdict();
    }

    /// <summary>What decides is which program has the port, not what it says about itself.</summary>
    [Theory]
    [InlineData("store-host:", Portal.AiHostGuard.AiHostTrust.Verified, PortalAiHostPhase.Ready)]
    [InlineData("portable-host:", Portal.AiHostGuard.AiHostTrust.Portable, PortalAiHostPhase.Ready)]
    [InlineData("", Portal.AiHostGuard.AiHostTrust.Verified, PortalAiHostPhase.Ready)]   // saved by an earlier version
    [InlineData("", Portal.AiHostGuard.AiHostTrust.Portable, PortalAiHostPhase.NeedsAccess)]
    [InlineData("store-host:", Portal.AiHostGuard.AiHostTrust.Portable, PortalAiHostPhase.NeedsAccess)]
    [InlineData("portable-host:", Portal.AiHostGuard.AiHostTrust.Verified, PortalAiHostPhase.NeedsAccess)]
    [InlineData("store-host:", Portal.AiHostGuard.AiHostTrust.Refused, PortalAiHostPhase.NotRunning)]
    public async Task Saved_access_is_used_with_the_kind_of_host_that_gave_it(string mark, Portal.AiHostGuard.AiHostTrust owner, PortalAiHostPhase expected)
    {
        var id = Instance;
        var h = new StubHandler
        {
            Respond = r => r.RequestUri!.AbsolutePath switch
            {
                "/host/ping" => Ping(id),
                "/host/capabilities" => StubHandler.Json(Caps),
                _ => StubHandler.Json(StubHandler.Chat("Hello")),
            },
        };
        var http = new HttpClient(new PortalAiHostGuardHandler(h, verifier: new Owner(() => owner)));
        var secrets = new InMemorySecretStore();
        secrets.Set(PortalAiHostSession.TokenName, mark + "pah_tok");
        var session = new PortalAiHostSession(http, secrets, Discovery(http), (_, _) => Task.CompletedTask);

        Assert.Equal(expected, (await session.GetStateAsync()).Phase);
        id = "the-id-after-a-restart";   // the host makes a new one each time it starts
        Assert.Equal(expected, (await session.GetStateAsync()).Phase);

        var provider = new PortalAiHostProvider(Context(http, mark + "pah_tok"), Discovery(http));
        var ask = () => provider.CompleteAsync("", new AiRequest("sys", new AiPart[] { new AiPart.Text("hi") }, AiEffort.None, AiShape.Text), default);
        if (expected == PortalAiHostPhase.Ready) Assert.Equal("Hello", await ask());
        else await Assert.ThrowsAsync<ActionException>(ask);

        Assert.Equal(owner != Portal.AiHostGuard.AiHostTrust.Refused, h.Calls.Any());
        // The host never sees the mark, and the other kind never sees the token.
        var tokens = h.Calls.Select(c => c.Request.Headers.Authorization?.ToString()).Where(t => t is not null).Distinct();
        Assert.Equal(expected == PortalAiHostPhase.Ready ? ["Bearer pah_tok"] : [], tokens);
        Assert.Equal(mark + "pah_tok", secrets.Get(PortalAiHostSession.TokenName));
    }

    [Theory]
    [InlineData(Portal.AiHostGuard.AiHostTrust.Verified, Portal.AiHostGuard.AiHostTrust.Portable)]
    [InlineData(Portal.AiHostGuard.AiHostTrust.Portable, Portal.AiHostGuard.AiHostTrust.Verified)]
    public async Task Access_is_asked_again_from_the_other_kind_of_host(Portal.AiHostGuard.AiHostTrust gives, Portal.AiHostGuard.AiHostTrust other)
    {
        var now = gives;
        var h = new StubHandler
        {
            Respond = r => r.RequestUri!.AbsolutePath switch
            {
                "/host/ping" => Ping(),
                "/host/capabilities" => StubHandler.Json(Caps),
                "/host/auth/token" => new HttpResponseMessage(HttpStatusCode.NoContent),
                _ => StubHandler.Json("""{"request_id":"ar_1","status":"approved","token":"pah_secret"}"""),
            },
        };
        var http = new HttpClient(new PortalAiHostGuardHandler(h, verifier: new Owner(() => now)));
        var secrets = new InMemorySecretStore();
        PortalAiHostSession Session() => new(http, secrets, Discovery(http), (_, _) => Task.CompletedTask);
        Assert.Equal(PortalAiHostAccessOutcome.Approved, (await Session().RequestAccessAsync("1")).Outcome);
        Assert.True((await Session().GetStateAsync()).IsReady);

        now = other;
        Assert.Equal(PortalAiHostPhase.NeedsAccess, (await Session().GetStateAsync()).Phase);
        Assert.Equal(PortalAiHostAccessOutcome.Approved, (await Session().RequestAccessAsync("1")).Outcome);
        Assert.True((await Session().GetStateAsync()).IsReady);

        // Forgetting tells only the one that gave it.
        now = gives;
        await Session().ForgetAsync();
        Assert.Null(secrets.Get(PortalAiHostSession.TokenName));
        Assert.DoesNotContain(h.Calls, c => c.Request.Method == HttpMethod.Delete);
    }

    [Theory]
    [InlineData("models")]
    [InlineData("answer")]
    public async Task The_other_kind_of_host_taking_over_during_a_request_is_not_called_stopped(string what)
    {
        var now = Portal.AiHostGuard.AiHostTrust.Verified;
        var h = new StubHandler
        {
            Respond = r =>
            {
                if (r.RequestUri!.AbsolutePath == "/host/ping") return Ping();
                now = Portal.AiHostGuard.AiHostTrust.Portable;   // right after this answer
                return StubHandler.Json(Caps);
            },
        };
        var http = new HttpClient(new PortalAiHostGuardHandler(h, verifier: new Owner(() => now)));
        var provider = new PortalAiHostProvider(Context(http, "store-host:pah_tok"), Discovery(http));

        var error = await Assert.ThrowsAsync<ActionException>(() => what == "models" ? provider.ListModelsAsync(default)
            : provider.CompleteAsync("", new AiRequest("sys", new AiPart[] { new AiPart.Text("hi") }, AiEffort.None, AiShape.Text), default));

        Assert.Equal(PortalAiHostProvider.Describe(new PortalAiHostState(PortalAiHostPhase.NeedsAccess, "")), error.Message);
        Assert.False(PortalAiHostStatus.ReadyHint);
        Assert.Equal(2, h.Calls.Count);   // nothing went to the other one
    }

    [Theory]
    [InlineData("store-host:pah_tok", Portal.AiHostGuard.AiHostTrust.Verified, Portal.AiHostGuard.AiHostTrust.Portable)]
    [InlineData("pah_tok", Portal.AiHostGuard.AiHostTrust.Verified, Portal.AiHostGuard.AiHostTrust.Portable)]
    public async Task Embedder_tells_the_other_kind_of_host_taking_over_apart_from_not_running(
        string token, Portal.AiHostGuard.AiHostTrust first, Portal.AiHostGuard.AiHostTrust second)
    {
        const string capsWithEmbeddings = """
            {"api_version":"1","capabilities_revision":7,"chat":{"available":true,
             "model":{"id":"qwen3","display_name":"Qwen3 30B"},"context_tokens":32768,"max_output_tokens":8192,
             "features":{"streaming":true,"json_object":true,"json_schema":false,"tools":true}},
             "embeddings":{"available":true,"max_batch_inputs":16,"max_input_tokens":512}}
            """;
        var now = first;
        var h = new StubHandler
        {
            Respond = r =>
            {
                if (r.RequestUri!.AbsolutePath == "/host/ping") return Ping();
                now = second;   // right after capabilities, before /v1/embeddings
                return StubHandler.Json(capsWithEmbeddings);
            },
        };
        var http = new HttpClient(new PortalAiHostGuardHandler(h, verifier: new Owner(() => now)));
        var discovery = Discovery(http);
        var embedder = new PortalAiHostEmbedder(
            ct => PortalAiHostSession.EvaluateAsync(http, discovery, token, null, ct),
            () => token, http);

        var error = await Assert.ThrowsAsync<ActionException>(() => embedder.EmbedAsync(["hello"], default));

        Assert.Equal(PortalAiHostProvider.Describe(new PortalAiHostState(PortalAiHostPhase.NeedsAccess, "")), error.Message);
        Assert.False(PortalAiHostStatus.ReadyHint);
        Assert.DoesNotContain(h.Calls, c => c.Request.RequestUri!.AbsolutePath == "/v1/embeddings");
    }

    [Fact]
    public async Task Embedder_treats_other_kind_error_from_state_check_as_not_ready()
    {
        PortalAiHostStatus.SetReady(true);
        var embedder = new PortalAiHostEmbedder(
            _ => Task.FromException<PortalAiHostState>(new InvalidOperationException("wrapped", new OtherPortalAiHostException())),
            () => "store-host:pah_tok");

        Assert.False(await embedder.IsAvailableAsync(default));
        Assert.False(PortalAiHostStatus.ReadyHint);
    }

    [Fact]
    public async Task Asking_for_access_stays_with_the_kind_of_host_that_was_asked()
    {
        var now = Portal.AiHostGuard.AiHostTrust.Verified;
        var h = new StubHandler
        {
            Respond = r =>
            {
                if (r.RequestUri!.AbsolutePath == "/host/ping") return Ping();
                if (r.Method == HttpMethod.Post)
                {
                    now = Portal.AiHostGuard.AiHostTrust.Portable;   // right after the question
                    return StubHandler.Json("""{"request_id":"ar_1"}""");
                }
                return StubHandler.Json("""{"status":"approved","token":"pah_secret"}""");
            },
        };
        var http = new HttpClient(new PortalAiHostGuardHandler(h, verifier: new Owner(() => now)));
        var secrets = new InMemorySecretStore();
        var result = await new PortalAiHostSession(http, secrets, Discovery(http), (_, _) => Task.CompletedTask).RequestAccessAsync("1");

        Assert.Equal(PortalAiHostAccessOutcome.Failed, result.Outcome);
        Assert.DoesNotContain(h.Calls, c => c.Request.RequestUri!.AbsolutePath == "/host/auth/requests/ar_1");
        Assert.Null(secrets.Get(PortalAiHostSession.TokenName));
    }

    [Fact]
    public async Task Access_from_a_host_of_unknown_kind_is_not_saved()
    {
        var (session, secrets, h) = Session(r => r.RequestUri!.AbsolutePath == "/host/ping" ? Ping() : StubHandler.Json("""{"request_id":"ar_1","status":"approved","token":"pah_secret"}"""), check: false);
        Assert.Equal(PortalAiHostAccessOutcome.Failed, (await session.RequestAccessAsync("1")).Outcome);
        Assert.DoesNotContain(h.Calls, c => c.Request.RequestUri!.AbsolutePath == "/host/auth/requests/ar_1");
        Assert.Null(secrets.Get(PortalAiHostSession.TokenName));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("store-host:")]
    [InlineData("store-host:   ")]
    [InlineData("portable-host:")]
    [InlineData("portable-host:   ")]
    public void Bare_or_empty_token_reads_as_none(string? saved)
    {
        Assert.Null(PortalAiHostToken.Read(saved));
    }

    [Theory]
    [InlineData("store-host:pah_tok", Portal.AiHostGuard.AiHostTrust.Verified, "pah_tok")]
    [InlineData("  portable-host: pah_tok  ", Portal.AiHostGuard.AiHostTrust.Portable, "pah_tok")]
    [InlineData("  pah_tok  ", Portal.AiHostGuard.AiHostTrust.Verified, "pah_tok")]
    public void Saved_token_reads_kind_and_trimmed_value(string saved, Portal.AiHostGuard.AiHostTrust kind, string token)
    {
        var read = PortalAiHostToken.Read(saved);
        Assert.NotNull(read);
        Assert.Equal(kind, read.Value.Kind);
        Assert.Equal(token, read.Value.Token);
    }

    [Theory]
    [InlineData("store-host:", Portal.AiHostGuard.AiHostTrust.Verified)]
    [InlineData("store-host:   ", Portal.AiHostGuard.AiHostTrust.Verified)]
    [InlineData("portable-host:", Portal.AiHostGuard.AiHostTrust.Portable)]
    [InlineData("portable-host:   ", Portal.AiHostGuard.AiHostTrust.Portable)]
    public async Task A_mark_without_a_token_is_no_access(string saved, Portal.AiHostGuard.AiHostTrust owner)
    {
        var h = new StubHandler { Respond = r => r.RequestUri!.AbsolutePath == "/host/ping" ? Ping() : StubHandler.Json(Caps) };
        var http = new HttpClient(new PortalAiHostGuardHandler(h, verifier: new Owner(() => owner)));
        var secrets = new InMemorySecretStore();
        secrets.Set(PortalAiHostSession.TokenName, saved);
        var session = new PortalAiHostSession(http, secrets, Discovery(http), (_, _) => Task.CompletedTask);
        Assert.False(session.HasToken);
        var state = await PortalAiHostSession.EvaluateAsync(http, Discovery(http), saved, null, default);
        Assert.Equal(PortalAiHostPhase.NeedsAccess, state.Phase);
        Assert.DoesNotContain(h.Calls, c => c.Request.RequestUri!.AbsolutePath == "/host/capabilities");
        var embedder = new PortalAiHostEmbedder(ct => session.GetStateAsync(ct), () => saved, http);
        Assert.False(await embedder.IsAvailableAsync(default));
    }

    [Theory]
    [InlineData(Portal.AiHostGuard.AiHostTrust.Verified, true)]
    [InlineData(Portal.AiHostGuard.AiHostTrust.Portable, false)]   // another kind took the port between the two checks
    public async Task Every_connection_is_held_to_the_kind_that_was_checked(Portal.AiHostGuard.AiHostTrust connection, bool sent)
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var received = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var buffer = new byte[4096];
            var n = await client.GetStream().ReadAsync(buffer);
            await client.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}"u8.ToArray());
            return System.Text.Encoding.ASCII.GetString(buffer, 0, n);
        });
        using var http = new HttpClient(PortalAiHostGuardHandler.CreateDefault(verifier: new Owner(() => Portal.AiHostGuard.AiHostTrust.Verified, connection)));

        var error = await Record.ExceptionAsync(() => PortalAiHostApi.SendAsync(http, HttpMethod.Get,
            $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/host/capabilities", "store-host:pah_tok", null, TimeSpan.FromSeconds(10), default));

        Assert.Equal(sent, error is null);
        var text = await received.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(sent, text.Contains("Bearer pah_tok\r\n"));
        if (!sent) Assert.Equal("", text);
    }

    [Fact]
    public async Task FileWithOnlyAPortStillWorks()
    {
        var root = TempPackages($"{{\"schema\":1,\"service\":\"portal-ai-host\",\"port\":41877,\"instance_id\":\"{Instance}\"}}");
        try
        {
            var h = new StubHandler { Respond = r => r.RequestUri!.Port == 41877 ? Ping() : new HttpResponseMessage(HttpStatusCode.NotFound) };
            Assert.Equal("http://127.0.0.1:41877", (await Discovery(new HttpClient(h), localAppData: root).DiscoverAsync())?.BaseUrl);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task DefaultPortIsTheLastResortAndAWrongServiceIsRefused()
    {
        var h = new StubHandler { Respond = _ => Ping() };
        Assert.Equal("http://127.0.0.1:41870", (await Discovery(new HttpClient(h)).DiscoverAsync())?.BaseUrl);

        var other = new StubHandler { Respond = _ => StubHandler.Json("{\"service\":\"something-else\"}") };
        Assert.Null(await Discovery(new HttpClient(other)).DiscoverAsync());
    }

    private sealed class PortOwner(Func<int, Portal.AiHostGuard.AiHostTrust?> verdict) : Portal.AiHostGuard.IAiHostVerifier
    {
        public Portal.AiHostGuard.AiHostTrust? Verify(int port) => verdict(port);
        public Portal.AiHostGuard.AiHostTrust VerifyConnection(IPEndPoint local, IPEndPoint remote) =>
            verdict(remote.Port) ?? Portal.AiHostGuard.AiHostTrust.Refused;
    }

    [Theory]
    [InlineData(Portal.AiHostGuard.AiHostTrust.Verified, Portal.AiHostGuard.AiHostTrust.Verified, true, true)]
    [InlineData(Portal.AiHostGuard.AiHostTrust.Portable, Portal.AiHostGuard.AiHostTrust.Portable, true, true)]
    [InlineData(null, Portal.AiHostGuard.AiHostTrust.Verified, true, true)]
    [InlineData(Portal.AiHostGuard.AiHostTrust.Portable, Portal.AiHostGuard.AiHostTrust.Verified, true, false)]
    [InlineData(Portal.AiHostGuard.AiHostTrust.Verified, Portal.AiHostGuard.AiHostTrust.Portable, false, true)]
    public async Task With_both_kinds_running_the_one_that_gave_access_is_found(
        Portal.AiHostGuard.AiHostTrust? kept, Portal.AiHostGuard.AiHostTrust expected, bool storeRuns, bool portableRuns)
    {
        const int storePort = 41875;
        var defaultPort = PortalAiHostConstants.DefaultPort;
        var root = TempPackages($"{{\"schema\":1,\"service\":\"portal-ai-host\",\"base_url\":\"http://127.0.0.1:{storePort}\",\"port\":{storePort},\"instance_id\":\"{Instance}\"}}");
        try
        {
            var h = new StubHandler { Respond = _ => Ping() };
            var verifier = new PortOwner(p =>
                p == storePort && storeRuns ? Portal.AiHostGuard.AiHostTrust.Verified
                : p == defaultPort && portableRuns ? Portal.AiHostGuard.AiHostTrust.Portable
                : null);
            var http = new HttpClient(new PortalAiHostGuardHandler(h, verifier: verifier));

            var found = await Discovery(http, localAppData: root).DiscoverAsync(default, kept);

            Assert.NotNull(found);
            Assert.Equal(expected, found.Kind);
            Assert.Equal(expected == Portal.AiHostGuard.AiHostTrust.Verified ? storePort : defaultPort, new Uri(found.BaseUrl).Port);
            Assert.DoesNotContain(h.Calls, c => c.Request.Headers.Authorization is not null);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Evaluate_uses_the_kind_that_gave_the_saved_token_when_both_run()
    {
        const int storePort = 41875;
        var defaultPort = PortalAiHostConstants.DefaultPort;
        var root = TempPackages($"{{\"schema\":1,\"service\":\"portal-ai-host\",\"base_url\":\"http://127.0.0.1:{storePort}\",\"port\":{storePort},\"instance_id\":\"{Instance}\"}}");
        try
        {
            var h = new StubHandler { Respond = r => r.RequestUri!.AbsolutePath == "/host/ping" ? Ping() : StubHandler.Json(Caps) };
            var verifier = new PortOwner(p => p == storePort ? Portal.AiHostGuard.AiHostTrust.Verified : p == defaultPort ? Portal.AiHostGuard.AiHostTrust.Portable : null);
            var http = new HttpClient(new PortalAiHostGuardHandler(h, verifier: verifier));

            var state = await PortalAiHostSession.EvaluateAsync(http, Discovery(http, localAppData: root), "portable-host:pah_tok", null, default);

            Assert.Equal(PortalAiHostPhase.Ready, state.Phase);
            Assert.Equal($"http://127.0.0.1:{defaultPort}", state.Endpoint?.BaseUrl);
            Assert.Equal(Portal.AiHostGuard.AiHostTrust.Portable, state.Endpoint?.Kind);
            Assert.DoesNotContain(h.Calls, c => c.Request.RequestUri!.Port == storePort && c.Request.Headers.Authorization is not null);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Forget_with_both_kinds_running_tells_only_the_one_that_gave_access()
    {
        const int storePort = 41875;
        var defaultPort = PortalAiHostConstants.DefaultPort;
        var root = TempPackages($"{{\"schema\":1,\"service\":\"portal-ai-host\",\"base_url\":\"http://127.0.0.1:{storePort}\",\"port\":{storePort},\"instance_id\":\"{Instance}\"}}");
        try
        {
            var h = new StubHandler { Respond = r => r.RequestUri!.AbsolutePath == "/host/ping" ? Ping() : new HttpResponseMessage(HttpStatusCode.NoContent) };
            var verifier = new PortOwner(p => p == storePort ? Portal.AiHostGuard.AiHostTrust.Verified : p == defaultPort ? Portal.AiHostGuard.AiHostTrust.Portable : null);
            var http = new HttpClient(new PortalAiHostGuardHandler(h, verifier: verifier));
            var secrets = new InMemorySecretStore();
            secrets.Set(PortalAiHostSession.TokenName, "portable-host:pah_tok");

            await new PortalAiHostSession(http, secrets, Discovery(http, localAppData: root), (_, _) => Task.CompletedTask).ForgetAsync();

            Assert.Null(secrets.Get(PortalAiHostSession.TokenName));
            Assert.DoesNotContain(h.Calls, c => c.Request.RequestUri!.Port == storePort && c.Request.Method == HttpMethod.Delete);
            Assert.Contains(h.Calls, c => c.Request.RequestUri!.Port == defaultPort && c.Request.Method == HttpMethod.Delete
                && c.Request.RequestUri.AbsolutePath == "/host/auth/token" && c.Request.Headers.Authorization?.ToString() == "Bearer pah_tok");
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Old_unprefixed_token_prefers_the_store_host_when_both_run()
    {
        const int portablePort = 41875;
        var defaultPort = PortalAiHostConstants.DefaultPort;
        var root = TempPackages($"{{\"schema\":1,\"service\":\"portal-ai-host\",\"base_url\":\"http://127.0.0.1:{portablePort}\",\"port\":{portablePort},\"instance_id\":\"{Instance}\"}}");
        try
        {
            var h = new StubHandler { Respond = r => r.RequestUri!.AbsolutePath == "/host/ping" ? Ping() : StubHandler.Json(Caps) };
            var verifier = new PortOwner(p => p == portablePort ? Portal.AiHostGuard.AiHostTrust.Portable : p == defaultPort ? Portal.AiHostGuard.AiHostTrust.Verified : null);
            var http = new HttpClient(new PortalAiHostGuardHandler(h, verifier: verifier));

            var state = await PortalAiHostSession.EvaluateAsync(http, Discovery(http, localAppData: root), "pah_tok", null, default);

            Assert.Equal(PortalAiHostPhase.Ready, state.Phase);
            Assert.Equal($"http://127.0.0.1:{defaultPort}", state.Endpoint?.BaseUrl);
            Assert.Equal(Portal.AiHostGuard.AiHostTrust.Verified, state.Endpoint?.Kind);
            Assert.DoesNotContain(h.Calls, c => c.Request.RequestUri!.Port == portablePort && c.Request.Headers.Authorization is not null);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Default_port_is_not_pinged_twice_and_sandbox_returns_other_kind_fallback()
    {
        var defaultPort = PortalAiHostConstants.DefaultPort;
        var samePortRoot = TempPackages($"{{\"schema\":1,\"service\":\"portal-ai-host\",\"base_url\":\"http://127.0.0.1:{defaultPort}\",\"port\":{defaultPort},\"instance_id\":\"{Instance}\"}}");
        const int otherPort = 41875;
        var sandboxRoot = TempPackages($"{{\"schema\":1,\"service\":\"portal-ai-host\",\"base_url\":\"http://127.0.0.1:{otherPort}\",\"port\":{otherPort},\"instance_id\":\"{Instance}\"}}");
        try
        {
            var h1 = new StubHandler { Respond = _ => Ping() };
            var http1 = new HttpClient(new PortalAiHostGuardHandler(h1, verifier: new PortOwner(p => p == defaultPort ? Portal.AiHostGuard.AiHostTrust.Verified : null)));
            var found1 = await Discovery(http1, localAppData: samePortRoot).DiscoverAsync(default, Portal.AiHostGuard.AiHostTrust.Portable);
            Assert.Equal($"http://127.0.0.1:{defaultPort}", found1?.BaseUrl);
            Assert.Equal(Portal.AiHostGuard.AiHostTrust.Verified, found1?.Kind);
            Assert.Single(h1.Calls);

            var h2 = new StubHandler { Respond = _ => Ping() };
            var http2 = new HttpClient(new PortalAiHostGuardHandler(h2, verifier: new PortOwner(p => p == otherPort ? Portal.AiHostGuard.AiHostTrust.Verified : p == defaultPort ? Portal.AiHostGuard.AiHostTrust.Portable : null)));
            using (UserFolders.Scope(sandboxRoot))
            {
                var found2 = await Discovery(http2, localAppData: sandboxRoot).DiscoverAsync(default, Portal.AiHostGuard.AiHostTrust.Portable);
                Assert.Equal($"http://127.0.0.1:{otherPort}", found2?.BaseUrl);
                Assert.Equal(Portal.AiHostGuard.AiHostTrust.Verified, found2?.Kind);
                Assert.DoesNotContain(h2.Calls, c => c.Request.RequestUri!.Port == defaultPort);
            }
        }
        finally
        {
            Directory.Delete(samePortRoot, true);
            Directory.Delete(sandboxRoot, true);
        }
    }

    [Fact]
    public async Task Provider_and_embedder_follow_the_preferred_host_when_both_run()
    {
        const int storePort = 41875;
        var defaultPort = PortalAiHostConstants.DefaultPort;
        const string capsWithEmbeddings = """
            {"api_version":"1","capabilities_revision":7,"chat":{"available":true,
             "model":{"id":"qwen3","display_name":"Qwen3 30B"},"context_tokens":32768,"max_output_tokens":8192,
             "features":{"streaming":true,"json_object":true,"json_schema":false,"tools":true}},
             "embeddings":{"available":true,"max_batch_inputs":16,"max_input_tokens":512}}
            """;
        var root = TempPackages($"{{\"schema\":1,\"service\":\"portal-ai-host\",\"base_url\":\"http://127.0.0.1:{storePort}\",\"port\":{storePort},\"instance_id\":\"{Instance}\"}}");
        try
        {
            var h = new StubHandler
            {
                Respond = r => r.RequestUri!.AbsolutePath switch
                {
                    "/host/ping" => Ping(),
                    "/host/capabilities" => StubHandler.Json(capsWithEmbeddings),
                    "/v1/models" => StubHandler.Json("""{"data":[{"id":"qwen3","kind":"chat"}]}"""),
                    "/v1/embeddings" => StubHandler.Json("""{"model":"bge","data":[{"index":0,"embedding":[1.0,0.0]}]}"""),
                    _ => new HttpResponseMessage(HttpStatusCode.NotFound),
                },
            };
            var verifier = new PortOwner(p => p == storePort ? Portal.AiHostGuard.AiHostTrust.Verified : p == defaultPort ? Portal.AiHostGuard.AiHostTrust.Portable : null);
            var http = new HttpClient(new PortalAiHostGuardHandler(h, verifier: verifier));
            var discovery = Discovery(http, localAppData: root);
            var secrets = new InMemorySecretStore();
            secrets.Set(PortalAiHostSession.TokenName, "portable-host:pah_tok");

            var provider = new PortalAiHostProvider(Context(http, "portable-host:pah_tok"), discovery);
            Assert.Equal(["qwen3"], await provider.ListModelsAsync(default));

            var session = new PortalAiHostSession(http, secrets, discovery, (_, _) => Task.CompletedTask);
            var embedder = new PortalAiHostEmbedder(ct => session.GetStateAsync(ct), () => secrets.Get(PortalAiHostSession.TokenName), http);
            var batch = await embedder.EmbedAsync(["hello"], default);
            Assert.NotNull(batch);
            Assert.Equal("bge", batch.Model);

            Assert.Contains(h.Calls, c => c.Request.RequestUri!.Port == defaultPort && c.Request.RequestUri.AbsolutePath == "/v1/models");
            Assert.Contains(h.Calls, c => c.Request.RequestUri!.Port == defaultPort && c.Request.RequestUri.AbsolutePath == "/v1/embeddings");
            Assert.DoesNotContain(h.Calls, c => c.Request.RequestUri!.Port == storePort && c.Request.Headers.Authorization is not null);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Bare_prefix_does_not_prefer_a_host_when_both_run()
    {
        const int storePort = 41875;
        var defaultPort = PortalAiHostConstants.DefaultPort;
        var root = TempPackages($"{{\"schema\":1,\"service\":\"portal-ai-host\",\"base_url\":\"http://127.0.0.1:{storePort}\",\"port\":{storePort},\"instance_id\":\"{Instance}\"}}");
        try
        {
            var h = new StubHandler { Respond = r => r.RequestUri!.AbsolutePath == "/host/ping" ? Ping() : StubHandler.Json(Caps) };
            var verifier = new PortOwner(p => p == storePort ? Portal.AiHostGuard.AiHostTrust.Verified : p == defaultPort ? Portal.AiHostGuard.AiHostTrust.Portable : null);
            var http = new HttpClient(new PortalAiHostGuardHandler(h, verifier: verifier));

            var state = await PortalAiHostSession.EvaluateAsync(http, Discovery(http, localAppData: root), "portable-host:", null, default);

            Assert.Equal(PortalAiHostPhase.NeedsAccess, state.Phase);
            Assert.Equal($"http://127.0.0.1:{storePort}", state.Endpoint?.BaseUrl);
            Assert.DoesNotContain(h.Calls, c => c.Request.RequestUri!.Port == defaultPort);
            Assert.DoesNotContain(h.Calls, c => c.Request.Headers.Authorization is not null);
        }
        finally { Directory.Delete(root, true); }
    }

    // ---- capabilities ------------------------------------------------------------------------------

    [Fact]
    public void CapabilitiesAreReadAndMissingFeaturesAreNotAssumed()
    {
        var c = PortalAiHostCapabilities.Parse(Caps);
        Assert.True(c.ChatAvailable);
        Assert.Equal(32768, c.ContextTokens);
        Assert.Equal("Qwen3 30B", c.ModelName);
        Assert.True(c.Tools);
        Assert.Equal(AiJsonMode.JsonObject, c.JsonMode);

        var bare = PortalAiHostCapabilities.Parse("""{"chat":{"available":true}}""");
        Assert.Equal(AiJsonMode.None, bare.JsonMode);
        Assert.False(bare.Streaming);
        Assert.Equal(0, bare.ContextTokens);

        var none = PortalAiHostCapabilities.Parse("""{"chat":{"available":false,"reason":"no_model"}}""");
        Assert.False(none.ChatAvailable);
        Assert.Equal("no_model", none.UnavailableReason);
    }

    // ---- approval ----------------------------------------------------------------------------------

    private static (PortalAiHostSession Session, InMemorySecretStore Secrets, StubHandler Handler) Session(Func<HttpRequestMessage, HttpResponseMessage> respond, bool check = true)
    {
        var h = new StubHandler { Respond = respond };
        var http = new HttpClient(check ? new PortalAiHostGuardHandler(h, verifier: new Owner(() => Portal.AiHostGuard.AiHostTrust.Verified)) : h);
        var secrets = new InMemorySecretStore();
        return (new PortalAiHostSession(http, secrets, Discovery(http), (_, _) => Task.CompletedTask), secrets, h);
    }

    [Fact]
    public async Task AccessIsRequestedThenPolledUntilApprovedAndTheTokenIsStored()
    {
        var polls = 0;
        var (session, secrets, h) = Session(r =>
        {
            var path = r.RequestUri!.AbsolutePath;
            if (path == "/host/ping") return Ping();
            if (r.Method == HttpMethod.Post && path == "/host/auth/requests")
                return StubHandler.Json("""{"request_id":"ar_1","status":"pending","poll_wait_ms":25000}""", HttpStatusCode.Accepted);
            if (path == "/host/auth/requests/ar_1")
                return StubHandler.Json(++polls < 3 ? """{"status":"pending"}""" : """{"status":"approved","token":"pah_secret","token_id":"tk_1"}""");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var result = await session.RequestAccessAsync("1.2.3");

        Assert.Equal(PortalAiHostAccessOutcome.Approved, result.Outcome);
        Assert.Equal(3, polls);
        Assert.Equal("store-host:pah_secret", secrets.Get(PortalAiHostSession.TokenName));
        Assert.False(PortalAiHostStatus.Pending);
        var post = h.Calls.Single(c => c.Request.Method == HttpMethod.Post).Body;
        Assert.Contains("\"app_id\":\"" + PortalAiHostConstants.AppId + "\"", post);
        Assert.Contains("wait_ms=25000", h.Calls.First(c => c.Request.RequestUri!.AbsolutePath.EndsWith("ar_1")).Request.RequestUri!.Query);
        Assert.DoesNotContain(h.Calls, c => c.Request.Headers.Authorization is not null);
    }

    [Theory]
    [InlineData("denied", PortalAiHostAccessOutcome.Denied)]
    [InlineData("expired", PortalAiHostAccessOutcome.Expired)]
    public async Task DeniedOrExpiredRequestsStoreNothing(string status, PortalAiHostAccessOutcome expected)
    {
        var (session, secrets, _) = Session(r => r.RequestUri!.AbsolutePath switch
        {
            "/host/ping" => Ping(),
            "/host/auth/requests" => StubHandler.Json("""{"request_id":"ar_2","status":"pending"}""", HttpStatusCode.Accepted),
            _ => StubHandler.Json($"{{\"status\":\"{status}\"}}"),
        });
        Assert.Equal(expected, (await session.RequestAccessAsync("1.0.0")).Outcome);
        Assert.Null(secrets.Get(PortalAiHostSession.TokenName));
    }

    [Fact]
    public async Task AccessIsNeverRequestedWhenOnlyLookingAtTheState()
    {
        var (session, _, h) = Session(r => r.RequestUri!.AbsolutePath == "/host/ping" ? Ping() : new HttpResponseMessage(HttpStatusCode.NotFound));
        var state = await session.GetStateAsync();
        Assert.Equal(PortalAiHostPhase.NeedsAccess, state.Phase);
        Assert.DoesNotContain(h.Calls, c => c.Request.Method == HttpMethod.Post);
    }

    // ---- revocation --------------------------------------------------------------------------------

    private static string Err(string code) => $"{{\"error\":{{\"message\":\"x\",\"type\":\"authentication_error\",\"code\":\"{code}\"}}}}";

    [Theory]
    [InlineData("token_revoked")]
    [InlineData("token_invalid")]
    public async Task A401OnTheStateCheckDeletesTheTokenAndSaysSo(string code)
    {
        var (session, secrets, _) = Session(r => r.RequestUri!.AbsolutePath == "/host/ping" ? Ping() : StubHandler.Json(Err(code), HttpStatusCode.Unauthorized));
        secrets.Set(PortalAiHostSession.TokenName, "pah_old");

        var state = await session.GetStateAsync();

        Assert.Equal(PortalAiHostPhase.AccessRemoved, state.Phase);
        Assert.Equal(PortalAiHostStatus.AccessRemovedMessage, state.Message);
        Assert.Null(secrets.Get(PortalAiHostSession.TokenName));
        Assert.Equal(PortalAiHostPhase.AccessRemoved, (await session.GetStateAsync()).Phase);
    }

    [Fact]
    public async Task A401OnARequestDeletesTheTokenThroughTheStoreAndMarksTheProviderNotReady()
    {
        var h = new StubHandler
        {
            Respond = r => r.RequestUri!.AbsolutePath switch
            {
                "/host/ping" => Ping(),
                "/host/capabilities" => StubHandler.Json(Caps),
                _ => StubHandler.Json(Err("token_revoked"), HttpStatusCode.Unauthorized),
            },
        };
        var secrets = new InMemorySecretStore();
        var dir = Path.Combine(Path.GetTempPath(), "ap-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AiProviderStore(Path.Combine(dir, "ai-providers.json"), secrets, hostHttp: () => new HttpClient(h));
            store.SetKey(AiProviderIds.PortalAiHost, "pah_old");
            Assert.True(store.HasHostToken);

            var provider = store.Create(AiProviderIds.PortalAiHost);
            Assert.True((await provider.IsAvailableAsync()).IsAvailable);
            var ex = await Assert.ThrowsAsync<ActionException>(() =>
                provider.CompleteAsync("", new AiRequest("sys", new AiPart[] { new AiPart.Text("hi") }, AiEffort.None, AiShape.Text), default));

            Assert.Equal(PortalAiHostStatus.AccessRemovedMessage, ex.Message);
            Assert.False(store.HasHostToken);
            Assert.NotNull(store.SetupProblem(AiProviderIds.PortalAiHost));
            Assert.False(PortalAiHostStatus.ReadyHint);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    /// <summary>Access was given again while the host was still answering for the old token.</summary>
    [Fact]
    public async Task ALateRefusalOfAnOldTokenKeepsTheNewOne()
    {
        InMemorySecretStore saved = null!;
        var (session, secrets, h) = Session(r =>
        {
            if (r.RequestUri!.AbsolutePath == "/host/ping") return Ping();
            if (r.Headers.Authorization?.Parameter != "pah_old") return StubHandler.Json(Caps);
            saved.Set(PortalAiHostSession.TokenName, "pah_new");
            return StubHandler.Json(Err("token_revoked"), HttpStatusCode.Unauthorized);
        });
        saved = secrets;
        secrets.Set(PortalAiHostSession.TokenName, "pah_old");

        var state = await session.GetStateAsync();

        Assert.Equal("pah_new", secrets.Get(PortalAiHostSession.TokenName));
        Assert.True(state.IsReady);
        Assert.Null(PortalAiHostStatus.AccessRemoved);
    }

    /// <summary>The saved access can be read until the new one is there, and not after that.</summary>
    private sealed class SecretsThatLock : ISecretStore
    {
        private int _reads;
        public string? Get(string name) => ++_reads switch { 1 => "pah_old", 2 => "pah_new", _ => throw new LibraryException("keys are locked") };
        public void Set(string name, string value) { }
        public void Remove(string name) => throw new InvalidOperationException("nothing may be removed");
        public string? LoadError => null;
    }

    [Fact]
    public async Task NewAccessThatCantBeReadIsNamedAsThat()
    {
        var h = new StubHandler { Respond = r => r.RequestUri!.AbsolutePath == "/host/ping" ? Ping() : StubHandler.Json(Err("token_revoked"), HttpStatusCode.Unauthorized) };
        var http = new HttpClient(h);
        var session = new PortalAiHostSession(http, new SecretsThatLock(), Discovery(http), (_, _) => Task.CompletedTask);

        var state = await session.GetStateAsync();

        Assert.Equal(PortalAiHostPhase.KeysUnreadable, state.Phase);
        Assert.Equal("keys are locked", state.Message);
    }

    [Fact]
    public async Task ALateRefusalOfARequestKeepsTheNewToken()
    {
        var secrets = new InMemorySecretStore();
        var h = new StubHandler
        {
            Respond = r =>
            {
                if (r.RequestUri!.AbsolutePath == "/host/ping") return Ping();
                if (r.RequestUri!.AbsolutePath == "/host/capabilities") return StubHandler.Json(Caps);
                secrets.Set(PortalAiHostSession.TokenName, "pah_new");
                return StubHandler.Json(Err("token_revoked"), HttpStatusCode.Unauthorized);
            },
        };
        var dir = Path.Combine(Path.GetTempPath(), "ap-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AiProviderStore(Path.Combine(dir, "ai-providers.json"), secrets, hostHttp: () => new HttpClient(h));
            store.SetKey(AiProviderIds.PortalAiHost, "pah_old");
            var ex = await Assert.ThrowsAsync<ActionException>(() => store.Create(AiProviderIds.PortalAiHost)
                .CompleteAsync("", new AiRequest("sys", new AiPart[] { new AiPart.Text("hi") }, AiEffort.None, AiShape.Text), default));

            Assert.NotEqual(PortalAiHostStatus.AccessRemovedMessage, ex.Message);
            Assert.Equal("pah_new", secrets.Get(PortalAiHostSession.TokenName));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    // ---- provider ----------------------------------------------------------------------------------

    private static AiProviderContext Context(HttpClient http, string? key) =>
        new(PortalAiHostProvider.Info, new AiProviderSettings { Enabled = true }, key, http);

    [Fact]
    public async Task ProviderExplainsWhyItCannotAnswer()
    {
        var down = new HttpClient(new StubHandler { Respond = _ => new HttpResponseMessage(HttpStatusCode.NotFound) });
        var gone = new PortalAiHostProvider(Context(down, "tok"), Discovery(down));
        Assert.Equal("Portal AI Host isn't running", (await gone.IsAvailableAsync()).Reason);

        var up = new HttpClient(new StubHandler { Respond = r => r.RequestUri!.AbsolutePath == "/host/ping" ? Ping() : new HttpResponseMessage(HttpStatusCode.NotFound) });
        Assert.Contains("allow", (await new PortalAiHostProvider(Context(up, null), Discovery(up)).IsAvailableAsync()).Reason, StringComparison.OrdinalIgnoreCase);

        PortalAiHostStatus.SetPending(true);
        Assert.Equal("Waiting for you to allow Automation Portal in Portal AI Host", (await new PortalAiHostProvider(Context(up, null), Discovery(up)).IsAvailableAsync()).Reason);
        PortalAiHostStatus.SetPending(false);

        var noModel = new HttpClient(new StubHandler
        {
            Respond = r => r.RequestUri!.AbsolutePath == "/host/ping" ? Ping() : StubHandler.Json("""{"chat":{"available":false,"reason":"no_model"}}"""),
        });
        Assert.Equal("No model is loaded in Portal AI Host", (await new PortalAiHostProvider(Context(noModel, "tok"), Discovery(noModel)).IsAvailableAsync()).Reason);
    }

    [Fact]
    public async Task ProviderSendsTheBearerTokenAndAsksForTheDefaultModel()
    {
        var h = new StubHandler
        {
            Respond = r => r.RequestUri!.AbsolutePath switch
            {
                "/host/ping" => Ping(),
                "/host/capabilities" => StubHandler.Json(Caps),
                _ => StubHandler.Json(StubHandler.Chat("Hello")),
            },
        };
        var http = new HttpClient(h);
        var provider = new PortalAiHostProvider(Context(http, "pah_tok"), Discovery(http));

        var reply = await provider.CompleteAsync("", new AiRequest("sys", new AiPart[] { new AiPart.Text("hi") }, AiEffort.None, AiShape.Text), default);

        Assert.Equal("Hello", reply);
        var chat = h.Calls.Single(c => c.Request.RequestUri!.AbsolutePath == "/v1/chat/completions");
        Assert.Equal("Bearer pah_tok", chat.Request.Headers.Authorization?.ToString());
        Assert.Contains("\"model\":\"default\"", chat.Body);
        Assert.Equal("127.0.0.1", chat.Request.RequestUri!.Host);
        Assert.True(PortalAiHostStatus.ReadyHint);
    }

    [Fact]
    public async Task EveryRequestCarriesTheClientAppHeader()
    {
        var h = new StubHandler
        {
            Respond = r => r.RequestUri!.AbsolutePath switch
            {
                "/host/ping" => Ping(),
                "/host/capabilities" => StubHandler.Json(Caps),
                _ => StubHandler.Json(StubHandler.Chat("Hello")),
            },
        };
        var http = new HttpClient(h);
        var provider = new PortalAiHostProvider(Context(http, "pah_tok"), Discovery(http));
        await provider.CompleteAsync("", new AiRequest("sys", new AiPart[] { new AiPart.Text("hi") }, AiEffort.None, AiShape.Text), default);

        Assert.NotEmpty(h.Calls);
        Assert.All(h.Calls, c => Assert.Equal("Automation Portal", Assert.Single(c.Request.Headers.GetValues("X-Portal-Client-App"))));
    }

    [Theory]
    [InlineData("device_paused", "paused Automation Portal on this PC")]
    [InlineData("device_quiet_hours", "quiet hours")]
    [InlineData("host_busy_gaming", "while a game is running")]
    [InlineData("device_limit_reached", "reached its limit for this device")]
    [InlineData("remote_unreachable", "can't reach the home PC")]
    public async Task NewHostErrorCodesGetFriendlyMessages(string code, string expected)
    {
        var h = new StubHandler
        {
            Respond = r => r.RequestUri!.AbsolutePath switch
            {
                "/host/ping" => Ping(),
                "/host/capabilities" => StubHandler.Json(Caps),
                _ => StubHandler.Json(Err(code), HttpStatusCode.Forbidden),
            },
        };
        var http = new HttpClient(h);
        var provider = new PortalAiHostProvider(Context(http, "pah_tok"), Discovery(http));
        var ex = await Assert.ThrowsAsync<ActionException>(() =>
            provider.CompleteAsync("", new AiRequest("sys", new AiPart[] { new AiPart.Text("hi") }, AiEffort.None, AiShape.Text), default));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public async Task ForgetAsksTheHostToDropTheTokenAndDeletesIt()
    {
        var (session, secrets, h) = Session(r => r.RequestUri!.AbsolutePath == "/host/ping" ? Ping() : new HttpResponseMessage(HttpStatusCode.NoContent));
        secrets.Set(PortalAiHostSession.TokenName, "pah_tok");
        await session.ForgetAsync();
        Assert.Null(secrets.Get(PortalAiHostSession.TokenName));
        Assert.Contains(h.Calls, c => c.Request.Method == HttpMethod.Delete && c.Request.RequestUri!.AbsolutePath == "/host/auth/token");
    }

    /// <summary>A keys file that can be read but not changed, as one from a newer version.</summary>
    private sealed class ReadOnlySecrets(string token) : ISecretStore
    {
        public string? LoadError => "keys can't be changed";
        public string? Get(string name) => name == PortalAiHostSession.TokenName ? token : null;
        public void Set(string name, string value) => throw new LibraryException(LoadError!);
        public void Remove(string name) => throw new LibraryException(LoadError!);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, true)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    public async Task Forget_tells_the_host_also_when_the_keys_cant_be_changed_and_says_why_the_token_stays(HttpStatusCode answer, bool gone)
    {
        var h = new StubHandler { Respond = r => r.RequestUri!.AbsolutePath == "/host/ping" ? Ping() : new HttpResponseMessage(answer) };
        var http = new HttpClient(h);
        PortalAiHostStatus.SetReady(true);
        var session = new PortalAiHostSession(http, new ReadOnlySecrets("pah_tok"), Discovery(http), (_, _) => Task.CompletedTask);

        Assert.Equal("keys can't be changed", (await Assert.ThrowsAsync<LibraryException>(() => session.ForgetAsync())).Message);
        Assert.Contains(h.Calls, c => c.Request.Method == HttpMethod.Delete);
        Assert.Equal(gone, PortalAiHostStatus.AccessRemoved is not null);
        Assert.False(PortalAiHostStatus.ReadyHint);
    }

    /// <summary>A keys file that can't be read at all.</summary>
    private sealed class UnreadableSecrets(string message) : ISecretStore
    {
        public string? LoadError => message;
        public string? Get(string name) => throw new LibraryException(message);
        public void Set(string name, string value) => throw new LibraryException(message);
        public void Remove(string name) => throw new LibraryException(message);
    }

    [Fact]
    public async Task Forget_clears_ready_hint_and_keeps_the_message_when_the_keys_cant_be_read()
    {
        var h = new StubHandler { Respond = _ => Ping() };
        var http = new HttpClient(h);
        PortalAiHostStatus.SetReady(true);
        var session = new PortalAiHostSession(http, new UnreadableSecrets("keys can't be read"), Discovery(http), (_, _) => Task.CompletedTask);

        Assert.Equal("keys can't be read", (await Assert.ThrowsAsync<LibraryException>(() => session.ForgetAsync())).Message);
        Assert.False(PortalAiHostStatus.ReadyHint);
        Assert.Empty(h.Calls);
    }

    [Fact]
    public async Task Forget_keeps_access_that_was_given_meanwhile()
    {
        var secrets = new InMemorySecretStore();
        var h = new StubHandler
        {
            Respond = r =>
            {
                if (r.RequestUri!.AbsolutePath == "/host/ping") return Ping();
                secrets.Set(PortalAiHostSession.TokenName, "store-host:pah_new");
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            },
        };
        var http = new HttpClient(new PortalAiHostGuardHandler(h, verifier: new Owner(() => Portal.AiHostGuard.AiHostTrust.Verified)));
        PortalAiHostStatus.SetReady(true);
        secrets.Set(PortalAiHostSession.TokenName, "store-host:pah_old");
        await new PortalAiHostSession(http, secrets, Discovery(http), (_, _) => Task.CompletedTask).ForgetAsync();
        Assert.Equal("store-host:pah_new", secrets.Get(PortalAiHostSession.TokenName));
        Assert.True(PortalAiHostStatus.ReadyHint);

        // AccessRemoved is also left alone when a newer token is kept.
        PortalAiHostStatus.Reset();
        PortalAiHostStatus.SetRemoved("previous status");
        secrets.Set(PortalAiHostSession.TokenName, "store-host:pah_old");
        await new PortalAiHostSession(http, secrets, Discovery(http), (_, _) => Task.CompletedTask).ForgetAsync();
        Assert.Equal("store-host:pah_new", secrets.Get(PortalAiHostSession.TokenName));
        Assert.Equal("previous status", PortalAiHostStatus.AccessRemoved);
    }

    // ---- default choice and privacy ----------------------------------------------------------------

    [Fact]
    public void TheHostIsTheDefaultOnlyWhenReadyAndNothingWasPicked()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ap-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AiProviderStore(Path.Combine(dir, "ai-providers.json"), new InMemorySecretStore());
            Assert.Equal("claude", store.DefaultProviderId);

            store.SetKey(AiProviderIds.PortalAiHost, "pah_tok");
            Assert.Equal("claude", store.DefaultProviderId);   // token but not known to be ready
            PortalAiHostStatus.SetReady(true);
            Assert.Equal(AiProviderIds.PortalAiHost, store.DefaultProviderId);

            store.Update(c => { c.DefaultProvider = AiProviderIds.Claude; c.DefaultChosen = true; });
            Assert.Equal("claude", store.DefaultProviderId);   // an explicit pick is kept

            store.Update(c => { c.DefaultProvider = "openai"; c.DefaultChosen = false; });
            Assert.Equal("openai", store.DefaultProviderId);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void PrivacyLabelFollowsTheProvider()
    {
        foreach (var id in new[] { AiProviderIds.PortalAiHost, AiProviderIds.Ollama, AiProviderIds.LmStudio })
            Assert.Equal("Stays on this PC", AiPrivacy.Label(AiProviderRegistry.Get(id)!));
        Assert.Equal("Stays on this PC", AiPrivacy.Label(AiProviderRegistry.Get(AiProviderIds.Ollama)! with { Id = AiProviderIds.WindowsAi, IsLocal = true }));

        Assert.Equal("Sends text to Claude", AiPrivacy.Label(AiProviderRegistry.Get(AiProviderIds.Claude)!));
        Assert.Equal("Sends text to ChatGPT", AiPrivacy.Label(AiProviderRegistry.Get(AiProviderIds.OpenAi)!));
        Assert.Equal("Sends text to the AI service you set up", AiPrivacy.Label(AiProviderRegistry.Get(AiProviderIds.Custom)!));
    }

    [Fact]
    public void OnlyAiActionsGetAPrivacyNote()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ap-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ai = new AutomationPortal.Core.ActionDescriptor { Id = "ai.summarize", Title = "Summarize", Category = "AI", NeedsInternet = true };
            var web = new AutomationPortal.Core.ActionDescriptor { Id = "web.getUrl", Title = "Get", Category = "Web", NeedsInternet = true };
            Assert.True(AiPrivacy.IsAiAction(ai));
            Assert.False(AiPrivacy.IsAiAction(web));
            Assert.Null(AiPrivacy.NoteFor(web, null!));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
