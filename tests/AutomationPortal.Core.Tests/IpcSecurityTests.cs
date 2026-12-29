using System.IO.Pipes;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class IpcSecurityTests
{
    private static string UniquePipeName() => "AutomationPortal-sec-test-" + Guid.NewGuid().ToString("N");

    [Fact]
    public void PipeServer_SecondStartOnSameNameFailsInsteadOfSharingPipe()
    {
        if (!OperatingSystem.IsWindows()) return;

        var name = UniquePipeName();
        using var first = new PipeServer(name, (_, _) => Task.FromResult(PipeResponse.Done()));
        first.Start();

        using var second = new PipeServer(name, (_, _) => Task.FromResult(PipeResponse.Done()));
        Assert.ThrowsAny<IOException>(() => second.Start());
    }

    [Fact]
    public async Task PipeServer_AcceptsSameUserSameSessionClient()
    {
        var name = UniquePipeName();
        var handled = 0;
        using var server = new PipeServer(name, (req, _) =>
        {
            Interlocked.Increment(ref handled);
            return Task.FromResult(PipeResponse.Done("ok"));
        });
        server.Start();

        var reply = await PipeClient.TrySendAsync(name, new PipeRequest { Kind = "ping" }, TimeSpan.FromSeconds(2));
        Assert.NotNull(reply);
        Assert.Equal(CliExit.Ok, reply!.ExitCode);
        Assert.Equal("ok", reply.Output);
        Assert.Equal(1, handled);
    }

    [Fact]
    public void PipeClients_IsSameSession_FailsClosedForDisposedPipeOnWindows()
    {
        if (!OperatingSystem.IsWindows()) return;

        var name = UniquePipeName();
        var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
        pipe.Dispose();

        Assert.False(PipeClients.IsSameSession(pipe));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-valid-path\0here")]
    public void PipeClients_IsOwnLauncher_RejectsNullEmptyOrInvalidPaths(string? imagePath)
    {
        var folder = Path.Combine(Path.GetTempPath(), "ap-app-folder");
        Assert.False(PipeClients.IsOwnLauncher(imagePath, folder));
    }

    [Fact]
    public void PipeClients_IsOwnLauncher_AcceptsOnlyOwnExecutablesInAppFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "ap-sec-" + Guid.NewGuid().ToString("N"));
        var appFolder = Path.Combine(root, "app");
        var otherFolder = Path.Combine(root, "other");

        Assert.True(PipeClients.IsOwnLauncher(Path.Combine(appFolder, "AutomationPortal.exe"), appFolder));
        Assert.True(PipeClients.IsOwnLauncher(Path.Combine(appFolder, "ap.exe"), appFolder));

        Assert.False(PipeClients.IsOwnLauncher(Path.Combine(appFolder, "other.exe"), appFolder));
        Assert.False(PipeClients.IsOwnLauncher(Path.Combine(otherFolder, "AutomationPortal.exe"), appFolder));
        Assert.False(PipeClients.IsOwnLauncher(Path.Combine(otherFolder, "ap.exe"), appFolder));
        Assert.False(PipeClients.IsOwnLauncher(Path.Combine(appFolder, "..", "other", "ap.exe"), appFolder));
    }

    [Fact]
    public void LaunchTokens_RejectsTokenFromDifferentInstallKey()
    {
        var storeA = new InMemorySecretStore();
        var storeB = new InMemorySecretStore();
        var tokensA = new LaunchTokens(storeA);
        var tokensB = new LaunchTokens(storeB);
        var id = Guid.NewGuid();
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        var token = tokensA.For(id, "sendto");
        Assert.Null(tokensB.KindOf(id, token));
        Assert.False(tokensB.Accepts(id, token, hasInput: false, hasFiles: true, launcherParent: explorer));
    }

    [Fact]
    public void PipeServer_DoesNotRejectSameUserFromAnotherSession()
    {
        var root = FindRepoRoot();
        var pipeSource = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.Core", "Integration", "Pipe.cs"));
        Assert.DoesNotContain("IsSameSession(pipe)", pipeSource, StringComparison.Ordinal);
        Assert.DoesNotContain("only accepts connections from this Windows session", pipeSource, StringComparison.Ordinal);
    }

    [Fact]
    public void AppStartup_GuardsPipeServerStartAgainstIoAndAccessErrors()
    {
        var root = FindRepoRoot();
        var appSource = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "App.xaml.cs"));
        var idx = appSource.IndexOf("instance.StartServer(", StringComparison.Ordinal);
        Assert.True(idx > 0);
        var window = appSource.Substring(Math.Max(0, idx - 60), Math.Min(appSource.Length - Math.Max(0, idx - 60), 600));
        Assert.Contains("IOException or UnauthorizedAccessException", window, StringComparison.Ordinal);
    }

    [Fact]
    public void PipeServer_UsesGetNamedPipeClientComputerNameToRefuseRemoteClients()
    {
        var root = FindRepoRoot();
        var pipeSource = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.Core", "Integration", "Pipe.cs"));
        Assert.Contains("GetNamedPipeClientComputerName", pipeSource, StringComparison.Ordinal);
        Assert.Contains("IsLocalClient", pipeSource, StringComparison.Ordinal);
    }

    [Fact]
    public void LaunchHandoff_RefusesCrossSessionLaunch_AndChecksServerSessionAndReplyCode()
    {
        var root = FindRepoRoot();
        var launchSource = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "AppHost.Launch.cs"));
        var coordSource = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "Integration", "InstanceCoordinator.cs"));
        Assert.Contains("request.IsSameSession", launchSource, StringComparison.Ordinal);
        Assert.Contains("requireSameSession: true", coordSource, StringComparison.Ordinal);
        Assert.Contains("reply.ExitCode == CliExit.Ok", coordSource, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PipeServer_RefusesRemoteClientFromNetwork()
    {
        var name = UniquePipeName();
        var handled = 0;
        using var server = new PipeServer(name, (_, _) =>
        {
            Interlocked.Increment(ref handled);
            return Task.FromResult(PipeResponse.Done("ok"));
        })
        {
            IsLocalClientCheck = _ => false,
        };
        server.Start();

        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(2000);
        using var reader = new StreamReader(client, new System.Text.UTF8Encoding(false), false, 4096, leaveOpen: true);
        var line = await reader.ReadLineAsync();
        Assert.NotNull(line);
        var reply = System.Text.Json.JsonSerializer.Deserialize<PipeResponse>(line!, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.NotNull(reply);
        Assert.Equal(CliExit.Problem, reply!.ExitCode);
        Assert.Contains("this PC", reply.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, handled);
    }

    [Fact]
    public async Task PipeClient_RequireSameSession_RefusesServerInAnotherSessionWithoutSending()
    {
        var name = UniquePipeName();
        var handled = 0;
        using var server = new PipeServer(name, (_, _) =>
        {
            Interlocked.Increment(ref handled);
            return Task.FromResult(PipeResponse.Done("ok"));
        });
        server.Start();

        var reply = await PipeClient.TrySendAsync(
            name,
            new PipeRequest { Kind = "launch" },
            TimeSpan.FromSeconds(2),
            requireSameSession: true,
            isServerSameSession: _ => false);

        Assert.NotNull(reply);
        Assert.Equal(CliExit.Problem, reply!.ExitCode);
        Assert.Contains("another Windows session", reply.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, handled);
    }

    [Fact]
    public async Task PipeServer_SetsIsSameSessionFalseOnCrossSessionRequestsWithoutBlockingNonLaunch()
    {
        var name = UniquePipeName();
        bool? seenSameSession = null;
        using var server = new PipeServer(name, (req, _) =>
        {
            seenSameSession = req.IsSameSession;
            return Task.FromResult(PipeResponse.Done("ok"));
        })
        {
            IsSameSessionCheck = _ => false,
        };
        server.Start();

        var reply = await PipeClient.TrySendAsync(name, new PipeRequest { Kind = "ping" }, TimeSpan.FromSeconds(2));
        Assert.NotNull(reply);
        Assert.Equal(CliExit.Ok, reply!.ExitCode);
        Assert.False(seenSameSession);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "AutomationPortal.Core")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate AutomationPortal repo root.");
    }
}
