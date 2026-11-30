using System.Text.Json;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Portal.Tools;
using Xunit;

namespace AutomationPortal.PortalTools.Tests;

public sealed class SecurityReviewTests
{
    private static readonly Guid Id = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private readonly FakeBackend _backend = new();

    public SecurityReviewTests()
    {
        _backend.Items.Add(new AutomationInfo(Id, "Tidy", "Home", "Sorts files", null, "Changes files"));
    }

    private static Task<ToolOutcome> Call(AutomationToolProvider p, string tool, string json = "{}")
        => p.InvokeAsync(tool, JsonDocument.Parse(json).RootElement, new Progress<ToolProgress>(), "j1", CancellationToken.None);

    [Fact]
    public async Task Status_shows_only_runs_AI_Portal_started_and_redacts_paths_in_errors()
    {
        _backend.Runs.Add(new AutomationRunInfo("r1", Id, "Tidy", DateTimeOffset.UtcNow, 5, "Failed", @"Could not read C:\Users\me\Secret\plan.docx today", "preview", "aiportal"));
        _backend.Runs.Add(new AutomationRunInfo("r2", Id, "Tidy", DateTimeOffset.UtcNow, 5, "Succeeded", null, "", "cli"));
        var p = new AutomationToolProvider(_backend, "1.0.8");
        var runs = (await Call(p, AutomationTools.Status)).Output.GetProperty("runs");
        Assert.Equal(1, runs.GetArrayLength());
        Assert.Equal("Could not read plan.docx today", runs[0].GetProperty("error").GetString());
        Assert.False(runs[0].TryGetProperty("output_preview", out _));
    }

    [Fact]
    public async Task List_does_not_return_folders()
    {
        var p = new AutomationToolProvider(_backend, "1.0.8");
        var item = (await Call(p, AutomationTools.List)).Output.GetProperty("automations")[0];
        Assert.False(item.TryGetProperty("folder", out _));
        Assert.Equal("Sorts files", item.GetProperty("description").GetString());
    }

    [Theory]
    [InlineData(@"C:\Users\me\secret.txt")]
    [InlineData(@"\\host\share\file.txt")]
    public async Task Run_refuses_input_text_that_is_a_path(string text)
    {
        var p = new AutomationToolProvider(_backend, "1.0.8");
        var args = JsonSerializer.Serialize(new { automation = "Tidy", text });
        var ex = await Assert.ThrowsAsync<ToolCallException>(() => Call(p, AutomationTools.Run, args));
        Assert.Equal(ToolErrorCodes.InvalidArgs, ex.Error.Code);
        Assert.Equal(0, _backend.RunCalls);
    }

    [Fact]
    public async Task Settings_are_checked_on_every_call()
    {
        var on = true;
        var p = new AutomationToolProvider(_backend, "1.0.8", () => on);
        await Call(p, AutomationTools.List);
        on = false;
        await Assert.ThrowsAsync<ToolCallException>(() => Call(p, AutomationTools.List));
        await Assert.ThrowsAsync<ToolCallException>(() => Call(p, AutomationTools.Run, """{"automation":"Tidy"}"""));
        Assert.Equal(0, _backend.RunCalls);
    }

    [Fact]
    public async Task Settings_are_checked_again_right_before_the_run()
    {
        var on = true;
        var p = new AutomationToolProvider(new FlipBackend(_backend, () => on = false), "1.0.8", () => on);
        await Assert.ThrowsAsync<ToolCallException>(() => Call(p, AutomationTools.Run, """{"automation":"Tidy"}"""));
        Assert.Equal(0, _backend.RunCalls);
    }

    [Fact]
    public void The_share_setting_is_off_by_default()
    {
        Assert.False(new AppSettings().ShareWithPortalApps);
    }

    [Fact]
    public void Duplicate_names_are_not_found_by_name()
    {
        var library = new InMemoryShortcutLibrary();
        library.Save(new ShortcutBuilder("Twin").Build());
        library.Save(new ShortcutBuilder("Twin two").Build());
        library.All.First(x => x.Name == "Twin two").Name = "Twin";
        var commands = new ShortcutCommands(library, (s, i, src, ct) => Task.FromResult<RunResult?>(null));
        var backend = new CommandsToolBackend(commands, library, new InMemoryRunHistory(), null);
        Assert.Null(backend.Find("twin"));
    }

    [Fact]
    public async Task Text_from_an_AI_caller_never_becomes_a_file_path()
    {
        var library = new InMemoryShortcutLibrary();
        var s = new ShortcutBuilder("Echo").Build();
        library.Save(s);
        ContentValue? seen = null;
        RunSource? source = null;
        var commands = new ShortcutCommands(library, (sc, input, src, ct) =>
        {
            seen = input; source = src;
            return Task.FromResult<RunResult?>(new RunResult { ShortcutId = sc.Id, ShortcutName = sc.Name, Status = RunStatus.Succeeded });
        })
        {
            Consent = new CallerConsent(new InMemorySettingsStore(), (p, ct) => Task.FromResult(CallerDecision.AllowOnce), TimeSpan.FromSeconds(5)),
        };
        var backend = new CommandsToolBackend(commands, library, new InMemoryRunHistory(), null);
        await backend.RunAsync(new AutomationInfo(s.Id, s.Name, null, null, null, ""), @"C:\Users\me\secret.txt", CancellationToken.None);
        Assert.Equal(RunSource.Ai, source);
        var item = Assert.IsType<TextItem>(seen!.FirstItem);
        Assert.True(item.NeverPath);

        var plain = new TextItem(@"C:\x\y.txt");
        Assert.False(plain.NeverPath);
    }

    private sealed class FlipBackend(FakeBackend inner, Action afterFind) : IAutomationToolBackend
    {
        public IReadOnlyList<AutomationInfo> List() => inner.List();
        public AutomationInfo? Find(string n) { var r = inner.Find(n); afterFind(); return r; }
        public IReadOnlyList<AutomationRunInfo> History(Guid? id, int limit) => inner.History(id, limit);
        public Task<AutomationRunResult> RunAsync(AutomationInfo a, string? text, CancellationToken ct) => inner.RunAsync(a, text, ct);
    }
}
