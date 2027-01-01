namespace AutomationPortal.Core;

public enum LaunchForwardStatus
{
    Delivered,
    NoServer,
    RefusedOtherSession,
    Refused,
}

public sealed record LaunchForwardResult(LaunchForwardStatus Status, int ExitCode, string? Message = null);

/// <summary>
/// Decision logic for single-instance launch hand-off and pipe server startup, kept in Core so it can be tested directly.
/// </summary>
public static class LaunchHandoff
{
    public const string OtherSessionMessage = "Automation Portal is already running in another Windows session.";

    public static bool IsOtherSessionRefusal(PipeResponse? reply) =>
        reply is not null
        && reply.ExitCode != CliExit.Ok
        && string.Equals(reply.Message, OtherSessionMessage, StringComparison.Ordinal);

    public static LaunchForwardResult EvaluateReply(PipeResponse? reply)
    {
        if (reply is null) return new LaunchForwardResult(LaunchForwardStatus.NoServer, CliExit.Problem);
        if (reply.ExitCode == CliExit.Ok) return new LaunchForwardResult(LaunchForwardStatus.Delivered, CliExit.Ok, reply.Message);
        if (IsOtherSessionRefusal(reply))
            return new LaunchForwardResult(LaunchForwardStatus.RefusedOtherSession, reply.ExitCode, reply.Message);
        return new LaunchForwardResult(LaunchForwardStatus.Refused, reply.ExitCode, reply.Message);
    }

    public static async Task<LaunchForwardResult> ForwardAsync(
        string pipeName,
        string[] args,
        string? parentImage,
        TimeSpan connectTimeout,
        Func<string, PipeRequest, TimeSpan, bool, CancellationToken, Task<PipeResponse?>>? sendAsync = null,
        CancellationToken ct = default)
    {
        var request = new PipeRequest { Kind = "launch", Args = args, ParentImage = parentImage };
        try
        {
            var reply = sendAsync is not null
                ? await sendAsync(pipeName, request, connectTimeout, true, ct).ConfigureAwait(false)
                : await PipeClient.TrySendAsync(pipeName, request, connectTimeout, requireSameSession: true, ct).ConfigureAwait(false);
            return EvaluateReply(reply);
        }
        catch (IOException)
        {
            return new LaunchForwardResult(LaunchForwardStatus.NoServer, CliExit.Problem);
        }
    }

    public static PipeResponse? ValidateLaunchRequest(
        PipeRequest request,
        string appFolder,
        Func<int, string?>? imagePathOf = null)
    {
        if (!request.IsSameSession)
            return PipeResponse.Error(CliExit.Problem, OtherSessionMessage);
        var image = (imagePathOf ?? PipeClients.ImagePathOf)(request.ClientProcessId);
        if (!PipeClients.IsOwnLauncher(image, appFolder))
            return PipeResponse.Error(CliExit.Usage, "Only Automation Portal and ap.exe can send a launch request.");
        return null;
    }

    public static bool TryStartPipeServer(Action startServer, Action<Exception>? logError = null)
    {
        try
        {
            startServer();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logError?.Invoke(ex);
            return false;
        }
    }

    public static string NoticeResourceKey(LaunchForwardStatus status) => status switch
    {
        LaunchForwardStatus.RefusedOtherSession => "App_AutomationPortalOtherSession",
        LaunchForwardStatus.Refused => "App_AutomationPortalLaunchRefused",
        _ => "App_AutomationPortalIsAlready",
    };

    public static int RunCliLaunch(
        string[] args,
        Func<LaunchForwardResult> forward,
        Func<bool, bool> startApp,
        Action freeConsole,
        TextWriter error,
        TimeSpan waitTimeout,
        Action<TimeSpan> sleep,
        Func<DateTime>? utcNow = null)
    {
        var clock = utcNow ?? (() => DateTime.UtcNow);
        var first = forward();
        if (first.Status == LaunchForwardStatus.Delivered) { freeConsole(); return CliExit.Ok; }
        if (first.Status is LaunchForwardStatus.RefusedOtherSession or LaunchForwardStatus.Refused)
        {
            error.WriteLine(string.IsNullOrWhiteSpace(first.Message) ? "Automation Portal refused the launch request." : first.Message);
            return first.ExitCode == CliExit.Ok ? CliExit.Problem : first.ExitCode;
        }

        var hasToken = args.Any(a => a.Equals("--token", StringComparison.OrdinalIgnoreCase));
        if (!hasToken)
        {
            freeConsole();
            return startApp(false) ? CliExit.Ok : CliExit.Problem;
        }

        if (!startApp(true)) return CliExit.Problem;
        var until = clock() + waitTimeout;
        while (clock() < until)
        {
            var next = forward();
            if (next.Status == LaunchForwardStatus.Delivered) { freeConsole(); return CliExit.Ok; }
            if (next.Status is LaunchForwardStatus.RefusedOtherSession or LaunchForwardStatus.Refused)
            {
                error.WriteLine(string.IsNullOrWhiteSpace(next.Message) ? "Automation Portal refused the launch request." : next.Message);
                return next.ExitCode == CliExit.Ok ? CliExit.Problem : next.ExitCode;
            }
            sleep(TimeSpan.FromMilliseconds(200));
        }
        return CliExit.Problem;
    }
}
