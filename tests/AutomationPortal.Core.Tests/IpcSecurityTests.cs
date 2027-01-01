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
        var ex = Assert.ThrowsAny<Exception>(() => second.Start());
        Assert.True(ex is IOException or UnauthorizedAccessException, $"Expected IOException or UnauthorizedAccessException, got {ex.GetType().FullName}: {ex.Message}");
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
        Assert.Equal(LaunchHandoff.OtherSessionMessage, reply.Message);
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

    [Fact]
    public void LaunchHandoff_ValidateLaunchRequest_RefusesOtherSessionEvenForOwnLauncher()
    {
        var appFolder = Path.Combine(Path.GetTempPath(), "ap-app-" + Guid.NewGuid().ToString("N"));
        var ownExe = Path.Combine(appFolder, "AutomationPortal.exe");

        var refused = LaunchHandoff.ValidateLaunchRequest(
            new PipeRequest { Kind = "launch", ClientProcessId = 42, IsSameSession = false },
            appFolder,
            _ => ownExe);
        Assert.NotNull(refused);
        Assert.Equal(CliExit.Problem, refused!.ExitCode);
        Assert.Equal(LaunchHandoff.OtherSessionMessage, refused.Message);

        var accepted = LaunchHandoff.ValidateLaunchRequest(
            new PipeRequest { Kind = "launch", ClientProcessId = 42, IsSameSession = true },
            appFolder,
            _ => ownExe);
        Assert.Null(accepted);

        var foreign = LaunchHandoff.ValidateLaunchRequest(
            new PipeRequest { Kind = "launch", ClientProcessId = 42, IsSameSession = true },
            appFolder,
            _ => Path.Combine(appFolder, "other.exe"));
        Assert.NotNull(foreign);
        Assert.Equal(CliExit.Usage, foreign!.ExitCode);
    }

    [Fact]
    public async Task LaunchHandoff_ForwardAsync_DistinguishesDeliveredRefusedOtherSessionAndNoServer()
    {
        bool? sawRequireSameSession = null;
        var otherSession = await LaunchHandoff.ForwardAsync(
            "pipe",
            ["--open"],
            null,
            TimeSpan.FromMilliseconds(50),
            (_, _, _, requireSameSession, _) =>
            {
                sawRequireSameSession = requireSameSession;
                return Task.FromResult<PipeResponse?>(PipeResponse.Error(CliExit.Problem, LaunchHandoff.OtherSessionMessage));
            });
        Assert.True(sawRequireSameSession);
        Assert.Equal(LaunchForwardStatus.RefusedOtherSession, otherSession.Status);
        Assert.Equal(CliExit.Problem, otherSession.ExitCode);
        Assert.Equal(LaunchHandoff.OtherSessionMessage, otherSession.Message);

        var refused = await LaunchHandoff.ForwardAsync(
            "pipe",
            ["--open"],
            null,
            TimeSpan.FromMilliseconds(50),
            (_, _, _, _, _) => Task.FromResult<PipeResponse?>(PipeResponse.Error(CliExit.Usage, "Only Automation Portal and ap.exe can send a launch request.")));
        Assert.Equal(LaunchForwardStatus.Refused, refused.Status);
        Assert.Equal(CliExit.Usage, refused.ExitCode);
        Assert.Contains("Only Automation Portal", refused.Message, StringComparison.Ordinal);

        var noServer = await LaunchHandoff.ForwardAsync(
            "pipe",
            ["--open"],
            null,
            TimeSpan.FromMilliseconds(50),
            (_, _, _, _, _) => Task.FromResult<PipeResponse?>(null));
        Assert.Equal(LaunchForwardStatus.NoServer, noServer.Status);

        var delivered = await LaunchHandoff.ForwardAsync(
            "pipe",
            ["--open"],
            null,
            TimeSpan.FromMilliseconds(50),
            (_, _, _, _, _) => Task.FromResult<PipeResponse?>(PipeResponse.Done()));
        Assert.Equal(LaunchForwardStatus.Delivered, delivered.Status);
        Assert.Equal(CliExit.Ok, delivered.ExitCode);
    }

    [Fact]
    public void LaunchHandoff_TryStartPipeServer_GuardsIoAndUnauthorizedAccess_AndRethrowsOtherErrors()
    {
        Exception? logged = null;
        Assert.False(LaunchHandoff.TryStartPipeServer(() => throw new IOException("pipe busy"), ex => logged = ex));
        Assert.IsType<IOException>(logged);

        logged = null;
        Assert.False(LaunchHandoff.TryStartPipeServer(() => throw new UnauthorizedAccessException("denied"), ex => logged = ex));
        Assert.IsType<UnauthorizedAccessException>(logged);

        Assert.True(LaunchHandoff.TryStartPipeServer(() => { }));
        Assert.Throws<InvalidOperationException>(() => LaunchHandoff.TryStartPipeServer(() => throw new InvalidOperationException("bug")));
    }

    [Fact]
    public void AppStrings_OtherSessionMessageExistsInAllLanguages()
    {
        var root = FindRepoRoot();
        var appDir = Path.Combine(root, "src", "AutomationPortal.App");
        var resxFiles = Directory.EnumerateFiles(appDir, "Strings*.resx").ToList();
        Assert.True(resxFiles.Count >= 20, $"Expected at least 20 Strings*.resx files, found {resxFiles.Count}.");
        foreach (var file in resxFiles)
        {
            var text = File.ReadAllText(file);
            Assert.Contains("name=\"App_AutomationPortalOtherSession\"", text, StringComparison.Ordinal);
            Assert.Contains("name=\"App_AutomationPortalLaunchRefused\"", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void LaunchHandoff_NoticeResourceKey_ReturnsLocalizedKeyForEveryFailure()
    {
        Assert.Equal("App_AutomationPortalOtherSession", LaunchHandoff.NoticeResourceKey(LaunchForwardStatus.RefusedOtherSession));
        Assert.Equal("App_AutomationPortalLaunchRefused", LaunchHandoff.NoticeResourceKey(LaunchForwardStatus.Refused));
        Assert.Equal("App_AutomationPortalIsAlready", LaunchHandoff.NoticeResourceKey(LaunchForwardStatus.NoServer));
    }

    [Fact]
    public void LaunchHandoff_RunCliLaunch_TokenPath_KeepsConsoleAttachedWhenRefused()
    {
        var calls = 0;
        var freedConsole = false;
        var stderr = new StringWriter();
        var exit = LaunchHandoff.RunCliLaunch(
            ["--run", "Tidy", "--token", "abc"],
            forward: () => ++calls == 1
                ? new LaunchForwardResult(LaunchForwardStatus.NoServer, CliExit.Problem)
                : new LaunchForwardResult(LaunchForwardStatus.RefusedOtherSession, CliExit.Problem, LaunchHandoff.OtherSessionMessage),
            startApp: _ => true,
            freeConsole: () => freedConsole = true,
            error: stderr,
            waitTimeout: TimeSpan.FromSeconds(5),
            sleep: _ => { });

        Assert.Equal(CliExit.Problem, exit);
        Assert.False(freedConsole);
        Assert.Contains(LaunchHandoff.OtherSessionMessage, stderr.ToString(), StringComparison.Ordinal);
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
