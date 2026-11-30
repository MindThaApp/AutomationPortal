using System.Text.Json;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Portal.Tools;
using Xunit;

namespace AutomationPortal.PortalTools.Tests;

/// <summary>The real backend against Automation Portal's own run gate, with an in-memory library and a counting run handler. Nothing real runs.</summary>
public sealed class CommandsToolBackendTests
{
    private readonly InMemoryShortcutLibrary _library = new();
    private readonly InMemorySettingsStore _settings = new();
    private readonly InMemoryRunHistory _history = new();
    private readonly List<string> _runs = [];
    private readonly List<CallerPrompt> _asked = [];
    private CallerDecision _answer = CallerDecision.DontRun;
    private readonly AutomationToolProvider _provider;
    private readonly Shortcut _plain;

    public CommandsToolBackendTests()
    {
        var registry = ActionRegistry.CreateWithBuiltIns();
        var commands = new ShortcutCommands(_library, (s, input, source, ct) =>
        {
            _runs.Add(s.Name);
            return Task.FromResult<RunResult?>(new RunResult { ShortcutId = s.Id, ShortcutName = s.Name, Status = RunStatus.Succeeded, Output = ContentValue.Text("ok") });
        })
        {
            Actions = registry,
            Consent = new CallerConsent(_settings, (p, ct) => { _asked.Add(p); return Task.FromResult(_answer); }, TimeSpan.FromSeconds(5)),
        };
        _plain = new ShortcutBuilder("Notes").Build();
        _library.Save(_plain);
        _provider = new AutomationToolProvider(new CommandsToolBackend(commands, _library, _history, registry), "1.0.8");
    }

    private Task<ToolOutcome> Call(string tool, string json)
        => _provider.InvokeAsync(tool, JsonDocument.Parse(json).RootElement, new Progress<ToolProgress>(), "j1", CancellationToken.None);

    [Fact]
    public async Task An_AI_run_is_always_asked_even_for_a_plain_automation_and_Dont_run_runs_nothing()
    {
        var json = (await Call(AutomationTools.Run, "{\"automation\":\"Notes\"}")).Output;
        Assert.Single(_asked);
        Assert.True(_asked[0].IsAi);
        Assert.False(_asked[0].CanRemember);
        Assert.Equal("AI Portal", _asked[0].CallerName);
        Assert.Empty(_runs);
        Assert.False(json.GetProperty("ran").GetBoolean());
        Assert.Equal("declined", json.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Always_allow_on_the_list_never_lets_an_AI_skip_the_question()
    {
        _settings.Current.AllowedCallers = new() { CommandsToolBackend.CallerId };
        await Call(AutomationTools.Run, "{\"automation\":\"Notes\"}");
        Assert.Single(_asked);
        Assert.Empty(_runs);
    }

    [Fact]
    public async Task Allowing_once_runs_it_exactly_once_and_reports_success()
    {
        _answer = CallerDecision.AllowOnce;
        var json = (await Call(AutomationTools.Run, "{\"automation\":\"" + _plain.Id + "\"}")).Output;
        Assert.Equal(["Notes"], _runs);
        Assert.True(json.GetProperty("ran").GetBoolean());
        Assert.Equal("succeeded", json.GetProperty("status").GetString());
        Assert.Equal("ok", json.GetProperty("output").GetString());
    }

    [Fact]
    public async Task List_and_status_ask_nobody_and_run_nothing()
    {
        var list = (await Call(AutomationTools.List, "{}")).Output;
        Assert.Equal("Notes", list.GetProperty("automations")[0].GetProperty("name").GetString());
        await Call(AutomationTools.Status, "{}");
        Assert.Empty(_asked);
        Assert.Empty(_runs);
    }

    [Fact]
    public async Task A_partial_name_does_not_find_an_automation()
    {
        await Assert.ThrowsAsync<ToolCallException>(() => Call(AutomationTools.Run, "{\"automation\":\"Not\"}"));
        Assert.Empty(_asked);
        Assert.Empty(_runs);
    }
}
