using System.Net;
using System.Text;
using AutomationPortal.Actions.Documents;
using Portal.AiHostGuard;
using Xunit;

namespace AutomationPortal.Actions.Documents.Tests;

internal sealed class AllowAllVerifier(AiHostTrust? verdict = AiHostTrust.Verified) : IAiHostVerifier
{
    public int Calls { get; private set; }

    public AiHostTrust? Verify(int port)
    {
        Calls++;
        return verdict;
    }

    public AiHostTrust VerifyConnection(IPEndPoint local, IPEndPoint remote) => verdict ?? AiHostTrust.Refused;
}

internal sealed class FakeProbe(params AiPortOwner[] owners) : IAiPortOwnerProbe
{
    public IReadOnlyList<AiPortOwner> Listeners(int port) => owners;

    public AiPortOwner? ConnectionPeer(IPEndPoint local, IPEndPoint remote) => owners.Length == 1 ? owners[0] : null;
}

public class HostHardeningTests
{
    private const string Store = AiHostVerifier.StorePackageFamilyName;

    private static AiPortOwner Owner(int pid = 10, bool user = true, bool session = true, string? family = null, string? image = null)
        => new(pid, user, session, family, image);

    private static AiHostVerifier Verifier(Func<string, bool>? exists = null, params AiPortOwner[] owners) => new(new FakeProbe(owners), exists);

    [Fact]
    public void Store_host_of_this_user_and_session_is_verified()
        => Assert.Equal(AiHostTrust.Verified, Verifier(null, Owner(family: Store)).Verify(41870));

    [Fact]
    public void Nobody_listening_is_null()
        => Assert.Null(Verifier().Verify(41870));

    [Fact]
    public void Other_user_other_session_or_other_package_is_refused()
    {
        Assert.Equal(AiHostTrust.Refused, Verifier(null, Owner(user: false, family: Store)).Verify(41870));
        Assert.Equal(AiHostTrust.Refused, Verifier(null, Owner(session: false, family: Store)).Verify(41870));
        Assert.Equal(AiHostTrust.Refused, Verifier(null, Owner(family: "Evil.App_abc")).Verify(41870));
        Assert.Equal(AiHostTrust.Refused, Verifier(null, Owner(family: "34458MindtheApp.PortalAIHost_")).Verify(41870));
        Assert.Equal(AiHostTrust.Refused, Verifier(null, Owner(family: "34458MindtheApp.PortalAIHost_otherpublisher")).Verify(41870));
    }

    [Fact]
    public void The_connection_check_judges_the_server_end_of_that_connection()
    {
        var local = new IPEndPoint(IPAddress.Loopback, 50000);
        var remote = new IPEndPoint(IPAddress.Loopback, 41870);
        Assert.Equal(AiHostTrust.Verified, Verifier(null, Owner(family: Store)).VerifyConnection(local, remote));
        Assert.Equal(AiHostTrust.Refused, Verifier(null, Owner(family: "Evil.App_abc")).VerifyConnection(local, remote));
        Assert.Equal(AiHostTrust.Refused, Verifier().VerifyConnection(local, remote));
        Assert.Equal(AiHostTrust.Refused, Verifier(null, Owner(10, family: Store), Owner(11, family: Store)).VerifyConnection(local, remote));
        Assert.Equal(AiHostTrust.Refused, Verifier(null, Owner(family: Store)).VerifyConnection(local, new IPEndPoint(IPAddress.Parse("192.168.1.9"), 41870)));
    }

    [Fact]
    public async Task Real_handler_refuses_a_listener_that_is_not_the_host()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var accepting = listener.AcceptTcpClientAsync();
        // The real probe finds this test process: unpackaged and with no portable marker, so it is refused.
        await Assert.ThrowsAsync<HttpRequestException>(async () =>
            await AiHostVerifier.ConnectVerifiedAsync(new DnsEndPoint("127.0.0.1", port), AiHostVerifier.ForThisPc(), null, default));
        await Assert.ThrowsAsync<HttpRequestException>(async () =>
            await AiHostVerifier.ConnectVerifiedAsync(new DnsEndPoint("localhost", port), AiHostVerifier.ForThisPc(), null, default));
        _ = accepting;
    }

    [Fact]
    public void Real_probe_finds_the_server_end_of_a_connection()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new System.Net.Sockets.TcpClient();
        client.Connect((IPEndPoint)listener.LocalEndpoint);
        var peer = new WindowsPortOwnerProbe().ConnectionPeer((IPEndPoint)client.Client.LocalEndPoint!, (IPEndPoint)client.Client.RemoteEndPoint!);
        Assert.Equal(Environment.ProcessId, peer?.ProcessId);
    }

    [Fact]
    public void Real_probe_finds_this_process_listening_on_ipv4_loopback_and_a_dual_mode_loopback()
    {
        // Loopback only: binding to any address makes Windows Firewall ask for permission on every new test path.
        foreach (var address in new[] { System.Net.IPAddress.Loopback, System.Net.IPAddress.Loopback.MapToIPv6() })
        {
            using var listener = new System.Net.Sockets.TcpListener(address, 0);
            if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6) listener.Server.DualMode = true;
            listener.Start();
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            var owners = new WindowsPortOwnerProbe().Listeners(port);
            Assert.Contains(owners, o => o.ProcessId == Environment.ProcessId && o.SameUser && o.SameSession);
        }
    }

    [Fact]
    public void Two_processes_on_the_port_are_refused()
        => Assert.Equal(AiHostTrust.Refused, Verifier(null, Owner(10, family: Store), Owner(11, family: Store)).Verify(41870));

    [Fact]
    public void Portable_host_needs_its_name_and_the_marker()
    {
        var image = @"C:\Apps\PortalAIHost\PortalAIHost.exe";
        Assert.Equal(AiHostTrust.Portable, Verifier(p => p == @"C:\Apps\PortalAIHost\portable.marker", Owner(image: image)).Verify(41870));
        Assert.Equal(AiHostTrust.Refused, Verifier(_ => false, Owner(image: image)).Verify(41870));
        Assert.Equal(AiHostTrust.Refused, Verifier(_ => true, Owner(image: @"C:\Apps\Other\other.exe")).Verify(41870));
        Assert.Equal(AiHostTrust.Refused, Verifier(_ => true, Owner()).Verify(41870));
    }

    [Theory]
    [InlineData("http://127.0.0.1:41870", true)]
    [InlineData("http://localhost:41870", false)]
    [InlineData("http://[::1]:41870", false)]
    [InlineData("https://127.0.0.1:41870", false)]
    [InlineData("http://127.0.0.1", false)]
    [InlineData("http://user@127.0.0.1:41870", false)]
    [InlineData("http://192.168.1.5:41870", false)]
    public void Only_127_0_0_1_with_a_port_is_accepted(string url, bool ok)
        => Assert.Equal(ok, AiHostGuard.IsLoopbackHttp(url, out _));

    [Fact]
    public void Real_handler_never_redirects_and_never_uses_a_proxy()
    {
        using var handler = AiHostGuard.CreateHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseProxy);
    }

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public int Sent { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent++;
            return Task.FromResult(answer(request));
        }
    }

    [Fact]
    public async Task Handler_sends_nothing_when_the_port_owner_is_refused_or_missing()
    {
        foreach (var verdict in new AiHostTrust?[] { AiHostTrust.Refused, null })
        {
            var inner = new Stub(_ => new HttpResponseMessage(HttpStatusCode.OK));
            using var http = new HttpClient(new PortalAiHostGuardHandler(inner, 1024, new AllowAllVerifier(verdict)));
            await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("http://127.0.0.1:41870/host/status"));
            Assert.Equal(0, inner.Sent);
        }
    }

    [Fact]
    public async Task Handler_checks_the_owner_before_every_request()
    {
        var verifier = new AllowAllVerifier();
        var inner = new Stub(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        using var http = new HttpClient(new PortalAiHostGuardHandler(inner, 1024, verifier));
        await http.GetAsync("http://127.0.0.1:41870/host/status");
        await http.GetAsync("http://127.0.0.1:41870/host/status");
        Assert.Equal(2, verifier.Calls);
        Assert.Equal(2, inner.Sent);
    }

    [Fact]
    public async Task Handler_refuses_localhost_and_the_default_port()
    {
        var inner = new Stub(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var http = new HttpClient(new PortalAiHostGuardHandler(inner, 1024, new AllowAllVerifier()));
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("http://localhost:41870/x"));
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("http://127.0.0.1/x"));
        Assert.Equal(0, inner.Sent);
    }

    [Fact]
    public void The_host_never_gets_the_shared_app_client()
    {
        var shared = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true });
        var store = new AiProviderStore(Path.Combine(Path.GetTempPath(), "ap-hh-" + Guid.NewGuid().ToString("N"), "ai-providers.json"),
            new AutomationPortal.Core.Testing.InMemorySecretStore(), () => shared);
        Assert.Null(store.ContextFor(AiProviderIds.PortalAiHost).Http);
        Assert.Same(shared, store.ContextFor(AiProviderIds.OpenAi).Http);
    }
}
