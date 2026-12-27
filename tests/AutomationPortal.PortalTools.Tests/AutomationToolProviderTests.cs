using System.Text.Json;
using AutomationPortal.Core;
using Portal.Tools;
using Xunit;

namespace AutomationPortal.PortalTools.Tests;

public sealed class FakeBackend : IAutomationToolBackend
{
    public List<AutomationInfo> Items { get; } = [];
    public List<AutomationRunInfo> Runs { get; } = [];
    public int RunCalls { get; private set; }
    public string? LastText { get; private set; }
    public AutomationRunResult Result { get; set; } = new("succeeded", "done", null, 12, "r1", []);

    public IReadOnlyList<AutomationInfo> List() => Items;
    public AutomationInfo? Find(string idOrName) => Items.Find(a => a.Id.ToString() == idOrName || a.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase));
    public IReadOnlyList<AutomationRunInfo> History(Guid? id, int limit) => Runs.Where(r => id is null || r.AutomationId == id).Take(limit).ToList();
    public Task<AutomationRunResult> RunAsync(AutomationInfo a, string? text, CancellationToken ct) { RunCalls++; LastText = text; return Task.FromResult(Result); }
}

public sealed class AutomationToolProviderTests
{
    private static readonly Guid TidyId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly FakeBackend _backend = new();
    private readonly AutomationToolProvider _provider;

    public AutomationToolProviderTests()
    {
        _provider = new AutomationToolProvider(_backend, "1.0.8");
        _backend.Items.Add(new AutomationInfo(TidyId, "Tidy Downloads", "Home", "Sorts files", null, "Changes files"));
        _backend.Runs.Add(new AutomationRunInfo("r0", TidyId, "Tidy Downloads", DateTimeOffset.UtcNow, 40, "Succeeded", null, new string('x', 500), "aiportal"));
    }

    private Task<ToolOutcome> Call(string tool, string json = "{}")
        => _provider.InvokeAsync(tool, JsonDocument.Parse(json).RootElement, new Progress<ToolProgress>(), "j1", CancellationToken.None);

    [Fact]
    public void Manifest_marks_only_run_as_modify_and_the_others_as_read()
    {
        var m = _provider.Manifest;
        Assert.Equal("automation", m.App);
        Assert.Equal(SideEffect.Read, m.Find(AutomationTools.List)!.SideEffect);
        Assert.Equal(SideEffect.Read, m.Find(AutomationTools.Status)!.SideEffect);
        Assert.Equal(SideEffect.Modify, m.Find(AutomationTools.Run)!.SideEffect);
        Assert.Equal(3, m.Tools.Count);
        Assert.All(m.Tools, t => Assert.Null(ArgumentValidator.CheckSchema(t.Parameters)));
        Assert.All(m.Tools, t => Assert.Empty(t.Outputs ?? []));
    }

    [Fact]
    public void Manifest_round_trips_through_the_shared_parser()
    {
        var json = ManifestParser.ToJson(_provider.Manifest).ToJsonString();
        var parsed = ManifestParser.Parse(JsonDocument.Parse(json).RootElement);
        Assert.Equal(3, parsed.Tools.Count);
    }

    [Fact]
    public void A_program_that_only_has_the_name_and_marker_of_the_portable_app_is_refused()
    {
        string? Check(bool signed) => PeerVerifier.Evaluate(new PeerIdentity(1, "me", null, "/x/AIPortal.exe", AuthenticodeTrusted: signed), AutomationTools.CallerPolicy, "me", _ => true);
        Assert.Equal(PeerRejection.UntrustedSignature, Check(signed: false));
        Assert.Null(Check(signed: true));
    }

    [Fact]
    public void Pipe_name_and_caller_policy_name_AI_Portal_only()
    {
        Assert.StartsWith("PortalTools.2.automation.", AutomationTools.PipeName("S-1-5-21-1"));
        Assert.Equal("AIPortal.exe", AutomationTools.CallerPolicy.PortableExeName);
        Assert.Single(AutomationTools.CallerPolicy.PackageFamilyNames);
    }

    [Fact]
    public async Task List_returns_automations_and_marks_text_untrusted_without_running_anything()
    {
        var json = (await Call(AutomationTools.List)).Output;
        Assert.Equal("Tidy Downloads", json.GetProperty("automations")[0].GetProperty("name").GetString());
        Assert.Equal("Changes files", json.GetProperty("automations")[0].GetProperty("badge").GetString());
        Assert.Contains("description", json.GetProperty("untrusted_fields").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(0, _backend.RunCalls);
    }

    [Fact]
    public async Task List_with_nothing_says_so()
    {
        _backend.Items.Clear();
        var json = (await Call(AutomationTools.List)).Output;
        Assert.Equal(0, json.GetProperty("automations").GetArrayLength());
        Assert.Contains("No automations yet", json.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Status_drops_previews_and_filters_by_automation()
    {
        var json = (await Call(AutomationTools.Status, """{"automation":"tidy downloads"}""")).Output;
        var run = json.GetProperty("runs")[0];
        Assert.Equal("succeeded", run.GetProperty("status").GetString());
        Assert.False(run.TryGetProperty("output_preview", out _));
        Assert.Equal(0, _backend.RunCalls);
    }

    [Fact]
    public async Task Status_for_an_unknown_automation_is_not_found()
    {
        var ex = await Assert.ThrowsAsync<ToolCallException>(() => Call(AutomationTools.Status, """{"automation":"nope"}"""));
        Assert.Equal(ToolErrorCodes.NotFound, ex.Error.Code);
    }

    [Fact]
    public async Task Run_passes_text_and_reports_the_result_with_names_only()
    {
        _backend.Result = new AutomationRunResult("succeeded", "ok", null, 5, "r9", [new RunFile("a (2).txt", "new")]);
        var json = (await Call(AutomationTools.Run, """{"automation":"Tidy Downloads","text":"hello"}""")).Output;
        Assert.Equal(1, _backend.RunCalls);
        Assert.Equal("hello", _backend.LastText);
        Assert.True(json.GetProperty("ran").GetBoolean());
        Assert.Equal("a (2).txt", json.GetProperty("files")[0].GetProperty("name").GetString());
        Assert.DoesNotContain("path", json.GetRawText());
    }

    [Fact]
    public async Task Run_declined_by_the_person_is_not_ran_and_not_an_error()
    {
        _backend.Result = new AutomationRunResult("declined", null, "You chose Don't run.", 0, null, []);
        var json = (await Call(AutomationTools.Run, "{\"automation\":\"" + TidyId + "\"}")).Output;
        Assert.False(json.GetProperty("ran").GetBoolean());
        Assert.Equal("declined", json.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("""{"automation":"Tidy"}""")]
    [InlineData("""{"automation":"   "}""")]
    [InlineData("""{}""")]
    public async Task Run_refuses_when_the_automation_is_not_named_exactly(string args)
    {
        await Assert.ThrowsAsync<ToolCallException>(() => Call(AutomationTools.Run, args));
        Assert.Equal(0, _backend.RunCalls);
    }

    [Fact]
    public async Task Run_refuses_overlong_text_and_clips_long_output()
    {
        var big = new string('a', AutomationTools.MaxTextChars + 1);
        await Assert.ThrowsAsync<ToolCallException>(() => Call(AutomationTools.Run, "{\"automation\":\"Tidy Downloads\",\"text\":\"" + big + "\"}"));
        Assert.Equal(0, _backend.RunCalls);
        _backend.Result = new AutomationRunResult("succeeded", new string('b', AutomationTools.MaxOutputChars + 50), null, 1, "r", []);
        var json = (await Call(AutomationTools.Run, """{"automation":"Tidy Downloads"}""")).Output;
        Assert.True(json.GetProperty("output_truncated").GetBoolean());
        Assert.Equal(AutomationTools.MaxOutputChars, json.GetProperty("output").GetString()!.Length);
    }

    [Fact]
    public async Task Unknown_tool_is_refused()
    {
        var ex = await Assert.ThrowsAsync<ToolCallException>(() => Call("automation.delete"));
        Assert.Equal(ToolErrorCodes.UnknownTool, ex.Error.Code);
    }

    [Fact]
    public void Run_reply_parsing_maps_the_apps_own_statuses()
    {
        var ok = CommandsToolBackend.Parse(PipeResponse.Done("""{"status":"succeeded","output":"hi","durationMs":7,"runId":"x","files":[{"path":"C:\\a\\b.txt","kind":"new"}]}"""));
        Assert.Equal("succeeded", ok.Status);
        Assert.Equal("b.txt", ok.Files[0].Name);
        Assert.Equal("declined", CommandsToolBackend.Parse(new PipeResponse { ExitCode = 6, Output = """{"status":"declined","error":"no"}""", Message = "no" }).Status);
        Assert.Equal("timed_out", CommandsToolBackend.Parse(new PipeResponse { ExitCode = 6, Output = """{"status":"timedOut"}""" }).Status);
        Assert.Equal("busy", CommandsToolBackend.Parse(new PipeResponse { ExitCode = 6, Output = """{"status":"rateLimited"}""" }).Status);
        var nf = CommandsToolBackend.Parse(PipeResponse.Error(3, "Could not find it."));
        Assert.Equal("not_run", nf.Status);
        Assert.Equal("Could not find it.", nf.Error);
    }
}
