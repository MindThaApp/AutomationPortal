using System.Collections.Concurrent;
using System.Diagnostics;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class DryRunMutatingProbeAction : ShortcutAction
{
    internal static readonly ConcurrentDictionary<string, int> Executions = new();

    public override ActionDescriptor Descriptor { get; } = new()
    {
        Id = "test.dryMutate",
        Title = "Mutate Probe",
        Category = ActionCategories.FilesAndFolders,
        Parameters = new[]
        {
            ParameterDescriptor.Text("tag", "Tag", ""),
            ParameterDescriptor.Text("path", "Path", ""),
        },
    };

    public override Task<ContentValue> RunAsync(ActionContext ctx)
    {
        var tag = ctx.PeekLiteral("tag") ?? "";
        Executions.AddOrUpdate(tag, 1, (_, n) => n + 1);
        var path = ctx.PeekLiteral("path") ?? "";
        if (!string.IsNullOrEmpty(path)) File.WriteAllText(path, "MUTATED");
        return Task.FromResult(ContentValue.Text("mutated:" + tag));
    }
}

public sealed class DryRunPlannedMoveAction : ShortcutAction, IPlansFileChanges
{
    internal static readonly ConcurrentDictionary<string, int> RealExecutions = new();

    public override ActionDescriptor Descriptor { get; } = new()
    {
        Id = "test.dryPlannedMove",
        Title = "Planned Move",
        Category = ActionCategories.FilesAndFolders,
        Parameters = new[]
        {
            ParameterDescriptor.Text("tag", "Tag", ""),
            ParameterDescriptor.Text("src", "Source", ""),
            ParameterDescriptor.Text("dst", "Target", ""),
        },
    };

    public override Task<ContentValue> RunAsync(ActionContext ctx)
    {
        var tag = ctx.PeekLiteral("tag") ?? "";
        RealExecutions.AddOrUpdate(tag, 1, (_, n) => n + 1);
        return Task.FromResult(ContentValue.Text("real-moved"));
    }

    public async Task<ContentValue> PlanAsync(ActionContext ctx, FileChangePlan plan)
    {
        var src = await ctx.GetTextAsync("src");
        var dst = await ctx.GetTextAsync("dst");
        var target = plan.UniquePath(Path.GetDirectoryName(dst) ?? "", Path.GetFileName(dst));
        plan.Add(new PlannedChange(PlannedChangeKind.Move, Descriptor.Title, src, target));
        return ContentValue.FileOrFolder(target);
    }
}

public sealed class DryRunWebProbeAction : ShortcutAction
{
    public override ActionDescriptor Descriptor { get; } = new()
    {
        Id = "test.dryDownload",
        Title = "Dry Download Probe",
        Category = ActionCategories.Web,
        Parameters = new[] { ParameterDescriptor.Text("url", "Url", "https://example.invalid/file.txt") },
    };

    public override async Task<ContentValue> RunAsync(ActionContext ctx)
    {
        var url = await ctx.GetTextAsync("url");
        var item = await ctx.DownloadAsync(new Uri(url));
        return ContentValue.From(item);
    }
}

public sealed class DryRunStepThroughTests : IDisposable
{
    private readonly TestHost _host = new TestHost().With(typeof(EngineTests).Assembly);
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "ap-dryrun-tests-" + Guid.NewGuid().ToString("N")[..8]);

    public DryRunStepThroughTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        _host.Dispose();
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }

    private static string Tag() => Guid.NewGuid().ToString("N");

    private Task<RunResult> DryRunAsync(Shortcut s, ContentValue? input = null, RunOptions? options = null)
    {
        options ??= new RunOptions { Source = RunSource.Editor };
        options.DryRun = true;
        return _host.Runner.RunAsync(s, input ?? ContentValue.Empty, options);
    }

    private sealed class CapturingObserver : IRunObserver
    {
        public List<string> Started { get; } = new();
        public List<(string Uid, ContentValue Output, string? Error)> Finished { get; } = new();
        public List<(string Name, ContentValue Value)> Variables { get; } = new();
        public List<(string Uid, string Note)> StepNotes { get; } = new();
        public List<string> Logs { get; } = new();

        public void OnStepStarted(string uid) => Started.Add(uid);
        public void OnStepFinished(string uid, ContentValue output, TimeSpan duration, string? error) => Finished.Add((uid, output, error));
        public void OnVariableSet(string name, ContentValue value) => Variables.Add((name, value));
        public void OnLog(string message) => Logs.Add(message);
        public void OnStepNote(string uid, string note) => StepNotes.Add((uid, note));
    }

    [Fact]
    public async Task DryRun_NeverExecutesMutatingAction_AndLeavesFileUntouched()
    {
        var tag = Tag();
        var file = Path.Combine(_tempDir, "keep.txt");
        File.WriteAllText(file, "ORIGINAL");

        var b = new ShortcutBuilder("Mutate");
        b.Add("test.dryMutate", ("tag", tag), ("path", file));
        var r = await DryRunAsync(b.Build());

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.True(r.IsDryRun);
        Assert.False(DryRunMutatingProbeAction.Executions.ContainsKey(tag));
        Assert.Equal("ORIGINAL", File.ReadAllText(file));
        Assert.Single(r.Steps);
        Assert.NotNull(r.Steps[0].DryRunNote);
    }

    [Fact]
    public async Task DryRun_PlansFileChangesWithoutCallingRealRunAsync()
    {
        var tag = Tag();
        var src = Path.Combine(_tempDir, "a.txt");
        var dst = Path.Combine(_tempDir, "b.txt");
        File.WriteAllText(src, "hello");

        var b = new ShortcutBuilder("Move");
        b.Add("test.dryPlannedMove", ("tag", tag), ("src", src), ("dst", dst));
        var r = await DryRunAsync(b.Build());

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.False(DryRunPlannedMoveAction.RealExecutions.ContainsKey(tag));
        Assert.True(File.Exists(src));
        Assert.False(File.Exists(dst));
        Assert.NotNull(r.DryRunPlan);
        Assert.Single(r.DryRunPlan!.Changes);
        Assert.Equal(PlannedChangeKind.Move, r.DryRunPlan.Changes[0].Kind);
        Assert.Equal(dst, r.DryRunPlan.Changes[0].Target);
        Assert.Contains("Move", r.Steps[0].DryRunNote);
    }

    [Fact]
    public async Task DryRun_PlannedFileOutputFlowsToDownstreamReadOnlyStep()
    {
        var tag = Tag();
        var src = Path.Combine(_tempDir, "in.txt");
        var dst = Path.Combine(_tempDir, "out.txt");
        File.WriteAllText(src, "x");

        var b = new ShortcutBuilder("Chain");
        var move = b.Add("test.dryPlannedMove", ("tag", tag), ("src", src), ("dst", dst));
        b.Add("content.text", ("text", ParamValue.Text("Target: ", VarRef.Output(move))));
        var r = await DryRunAsync(b.Build());

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Equal("Target: " + dst, r.Output.AsText());
    }

    [Fact]
    public async Task DryRun_DoesNotRecordRunHistory_EvenWhenRecordHistoryIsTrue()
    {
        var b = new ShortcutBuilder("NoHistory");
        b.Add("content.text", ("text", "abc"));
        var r = await DryRunAsync(b.Build(), options: new RunOptions { Source = RunSource.Editor, RecordHistory = true });

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Empty(_host.History.Records);
    }

    [Fact]
    public async Task DryRun_IfTrue_SimulatesThenBranchAndSkipsOtherwise()
    {
        var thenTag = Tag();
        var elseTag = Tag();
        var b = new ShortcutBuilder("IfTrue");
        b.If(ParamValue.AllOf(ConditionRow.Of(ParamValue.ShortcutInput(), ConditionOperators.Is, "yes")),
            t =>
            {
                t.Add("test.dryMutate", ("tag", thenTag));
                t.Add("content.text", ("text", "took-then"));
            },
            e =>
            {
                e.Add("test.dryMutate", ("tag", elseTag));
                e.Add("content.text", ("text", "took-else"));
            });

        var r = await DryRunAsync(b.Build(), ContentValue.Text("yes"));

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Equal("took-then", r.Output.AsText());
        Assert.False(DryRunMutatingProbeAction.Executions.ContainsKey(thenTag));
        Assert.False(DryRunMutatingProbeAction.Executions.ContainsKey(elseTag));
        Assert.Contains(r.Steps, s => s.ActionId == "test.dryMutate");
        Assert.DoesNotContain(r.Steps, s => s.OutputPreview == "took-else");
    }

    [Fact]
    public async Task DryRun_IfFalse_SimulatesOtherwiseBranchAndSkipsThen()
    {
        var b = new ShortcutBuilder("IfFalse");
        b.If(ParamValue.AllOf(ConditionRow.Of(ParamValue.ShortcutInput(), ConditionOperators.Is, "yes")),
            t => t.Add("content.text", ("text", "took-then")),
            e => e.Add("content.text", ("text", "took-else")));

        var r = await DryRunAsync(b.Build(), ContentValue.Text("no"));

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Equal("took-else", r.Output.AsText());
        Assert.DoesNotContain(r.Steps, s => s.OutputPreview == "took-then");
        Assert.Contains(r.Steps, s => s.OutputPreview == "took-else");
    }

    [Fact]
    public async Task DryRun_IfConditionEvaluatesUpdatedNamedVariable()
    {
        var b = new ShortcutBuilder("VarBranch");
        b.Add("var.set", ("name", "Mode"), ("value", "safe"));
        b.If(ParamValue.AllOf(ConditionRow.Of(ParamValue.Var(VarRef.Named("Mode")), ConditionOperators.Is, "safe")),
            t => t.Add("content.text", ("text", "branch-safe")),
            e => e.Add("content.text", ("text", "branch-other")));

        var r = await DryRunAsync(b.Build());

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Equal("branch-safe", r.Output.AsText());
    }

    [Fact]
    public async Task DryRun_NestedIfBranchesCorrectly()
    {
        var b = new ShortcutBuilder("NestedIf");
        b.Add("var.set", ("name", "A"), ("value", "1"));
        b.Add("var.set", ("name", "B"), ("value", "2"));
        b.If(ParamValue.AllOf(ConditionRow.Of(ParamValue.Var(VarRef.Named("A")), ConditionOperators.Is, "1")),
            outer => outer.If(ParamValue.AllOf(ConditionRow.Of(ParamValue.Var(VarRef.Named("B")), ConditionOperators.Is, "99")),
                inner => inner.Add("content.text", ("text", "inner-then")),
                inner => inner.Add("content.text", ("text", "inner-else"))));

        var r = await DryRunAsync(b.Build());

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Equal("inner-else", r.Output.AsText());
    }

    [Fact]
    public async Task DryRun_RepeatLoopEvaluatesIndicesWithoutSideEffects()
    {
        var tag = Tag();
        var b = new ShortcutBuilder("Repeat");
        b.Repeat(3, body =>
        {
            body.Add("test.dryMutate", ("tag", tag));
            body.Add("content.text", ("text", ParamValue.Text("item-", VarRef.RepeatIndex)));
        });

        var r = await DryRunAsync(b.Build());

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.False(DryRunMutatingProbeAction.Executions.ContainsKey(tag));
        Assert.Equal(new[] { "item-1", "item-2", "item-3" }, r.Output.AsTexts());
    }

    [Fact]
    public async Task DryRun_RepeatEachIteratesItemsWithoutSideEffects()
    {
        var tag = Tag();
        var b = new ShortcutBuilder("RepeatEach");
        var list = b.Add("content.list", ("items", ParamValue.List("alpha", "beta", "gamma")));
        b.RepeatEach(ParamValue.Output(list), body =>
        {
            body.Add("test.dryMutate", ("tag", tag));
            body.Add("content.text", ("text", ParamValue.Text(VarRef.RepeatIndex, ":", VarRef.RepeatItem)));
        });

        var r = await DryRunAsync(b.Build());

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.False(DryRunMutatingProbeAction.Executions.ContainsKey(tag));
        Assert.Equal(new[] { "1:alpha", "2:beta", "3:gamma" }, r.Output.AsTexts());
    }

    [Fact]
    public async Task DryRun_RepeatExceedingMaxLoopIterationsFailsSafely()
    {
        var tag = Tag();
        var b = new ShortcutBuilder("TooManyLoops");
        b.Repeat(ShortcutRunner.MaxLoopIterations + 1, body => body.Add("test.dryMutate", ("tag", tag)));

        var r = await DryRunAsync(b.Build());

        Assert.Equal(RunStatus.Failed, r.Status);
        Assert.False(DryRunMutatingProbeAction.Executions.ContainsKey(tag));
    }

    [Fact]
    public async Task DryRun_SetAndAddToVariableNotifyObserverAndAccumulate()
    {
        var obs = new CapturingObserver();
        var b = new ShortcutBuilder("Variables");
        b.Add("var.set", ("name", "Items"), ("value", "one"));
        b.Add("var.add", ("name", "Items"), ("value", "two"));
        b.Add("var.get", ("name", "Items"));

        var r = await DryRunAsync(b.Build(), options: new RunOptions { Source = RunSource.Editor, Observer = obs });

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Equal(new[] { "one", "two" }, r.Output.AsTexts());
        Assert.Contains(obs.Variables, v => v.Name == "Items" && v.Value.AsText() == "one");
        Assert.Contains(obs.Variables, v => v.Name == "Items" && v.Value.AsTexts().SequenceEqual(new[] { "one", "two" }));
    }

    [Fact]
    public async Task DryRun_SaveValueDoesNotMutateKeyValueStore_ButLoadValueReadsSimulatedValue()
    {
        _host.KeyValues.Set("counter", ContentValue.Text("real-10"));

        var b = new ShortcutBuilder("SavedValues");
        b.Add("var.saveValue", ("key", "counter"), ("value", "dry-99"));
        b.Add("var.loadValue", ("key", "counter"), ("fallback", "none"));

        var r = await DryRunAsync(b.Build());

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Equal("dry-99", r.Output.AsText());
        Assert.Equal("real-10", _host.KeyValues.Get("counter")!.AsText());
    }

    [Fact]
    public async Task DryRun_LoadValueReadsExistingStoreReadOnlyWhenNotOverwritten()
    {
        _host.KeyValues.Set("persisted", ContentValue.Text("existing-value"));

        var b = new ShortcutBuilder("LoadExisting");
        b.Add("var.loadValue", ("key", "persisted"), ("fallback", "fallback"));

        var r = await DryRunAsync(b.Build());

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Equal("existing-value", r.Output.AsText());
    }

    [Fact]
    public async Task DryRun_WaitCompletesImmediatelyWithoutSleeping()
    {
        var b = new ShortcutBuilder("Wait");
        b.Add("content.text", ("text", "kept"));
        b.Add("flow.wait", ("seconds", 30.0));

        var sw = Stopwatch.StartNew();
        var r = await DryRunAsync(b.Build());
        sw.Stop();

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Wait took {sw.Elapsed}");
        Assert.Equal("kept", r.Output.AsText());
        Assert.Contains(r.Steps, s => s.ActionId == FlowIds.Wait && s.DryRunNote is not null);
    }

    [Fact]
    public async Task DryRun_StepByStepBeforeStep_PausesAtEveryStepIncludingSkippedMutatingActions()
    {
        var tag = Tag();
        var b = new ShortcutBuilder("StepDry");
        b.Add(ActionInstance.Create("content.text", ("text", "step1")).WithUid("s1"));
        b.Add(ActionInstance.Create("test.dryMutate", ("tag", tag)).WithUid("s2"));
        b.Add(ActionInstance.Create("content.text", ("text", "step3")).WithUid("s3"));

        var reached = new List<string>();
        var gates = new Dictionary<string, TaskCompletionSource>
        {
            ["s1"] = new(TaskCreationOptions.RunContinuationsAsynchronously),
            ["s2"] = new(TaskCreationOptions.RunContinuationsAsynchronously),
            ["s3"] = new(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        var entered = new Dictionary<string, TaskCompletionSource>
        {
            ["s1"] = new(TaskCreationOptions.RunContinuationsAsynchronously),
            ["s2"] = new(TaskCreationOptions.RunContinuationsAsynchronously),
            ["s3"] = new(TaskCreationOptions.RunContinuationsAsynchronously),
        };

        var runTask = DryRunAsync(b.Build(), options: new RunOptions
        {
            Source = RunSource.Editor,
            BeforeStep = async info =>
            {
                reached.Add(info.Uid);
                entered[info.Uid].TrySetResult();
                await gates[info.Uid].Task;
            },
        });

        await entered["s1"].Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { "s1" }, reached);
        gates["s1"].SetResult();

        await entered["s2"].Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { "s1", "s2" }, reached);
        gates["s2"].SetResult();

        await entered["s3"].Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { "s1", "s2", "s3" }, reached);
        gates["s3"].SetResult();

        var r = await runTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Equal("step3", r.Output.AsText());
        Assert.False(DryRunMutatingProbeAction.Executions.ContainsKey(tag));
    }

    [Fact]
    public async Task DryRun_CancelMidStep_StopsWithoutRunningPausedOrLaterSteps()
    {
        var tag = Tag();
        using var cts = new CancellationTokenSource();
        var atStep2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var b = new ShortcutBuilder("CancelMidStep");
        b.Add(ActionInstance.Create("content.text", ("text", "ok")).WithUid("s1"));
        b.Add(ActionInstance.Create("test.dryMutate", ("tag", tag)).WithUid("s2"));
        b.Add(ActionInstance.Create("content.text", ("text", "never")).WithUid("s3"));

        var runTask = DryRunAsync(b.Build(), options: new RunOptions
        {
            Source = RunSource.Editor,
            CancellationToken = cts.Token,
            BeforeStep = async info =>
            {
                if (info.Uid == "s2")
                {
                    atStep2.TrySetResult();
                    await Task.Delay(Timeout.Infinite, cts.Token);
                }
            },
        });

        await atStep2.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();

        var r = await runTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(RunStatus.Cancelled, r.Status);
        Assert.Single(r.Steps);
        Assert.Equal("s1", r.Steps[0].Uid);
        Assert.False(DryRunMutatingProbeAction.Executions.ContainsKey(tag));
    }

    [Fact]
    public async Task DryRun_SkipsDisabledAndCommentSteps()
    {
        var tag = Tag();
        var s = new Shortcut { Name = "Comments" };
        s.Actions.Add(ActionInstance.Create(FlowIds.Comment, ("text", "note")).WithUid("c1"));
        var off = ActionInstance.Create("test.dryMutate", ("tag", tag)).WithUid("m1");
        off.Disabled = true;
        s.Actions.Add(off);
        s.Actions.Add(ActionInstance.Create("content.text", ("text", "final")).WithUid("t1"));

        var seen = new List<string>();
        var r = await DryRunAsync(s, options: new RunOptions
        {
            Source = RunSource.Editor,
            BeforeStep = i => { seen.Add(i.Uid); return Task.CompletedTask; },
        });

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Equal(new[] { "t1" }, seen);
        Assert.Equal("final", r.Output.AsText());
    }

    [Fact]
    public async Task DryRun_StopAndOutput_HaltsEarlyWithEvaluatedOutput()
    {
        var tag = Tag();
        var b = new ShortcutBuilder("StopOut");
        b.Add("content.text", ("text", "early-output"));
        b.Add("flow.output");
        b.Add("test.dryMutate", ("tag", tag));

        var r = await DryRunAsync(b.Build());

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Equal("early-output", r.Output.AsText());
        Assert.DoesNotContain(r.Steps, s => s.ActionId == "test.dryMutate");
        Assert.False(DryRunMutatingProbeAction.Executions.ContainsKey(tag));
    }

    [Fact]
    public async Task DryRun_StopThisShortcut_EndsWithStoppedStatus()
    {
        var b = new ShortcutBuilder("Stop");
        b.Add("content.text", ("text", "one"));
        b.Add("flow.stop");
        b.Add("content.text", ("text", "two"));

        var r = await DryRunAsync(b.Build());

        Assert.Equal(RunStatus.Stopped, r.Status);
        Assert.DoesNotContain(r.Steps, s => s.OutputPreview == "two");
    }

    [Fact]
    public async Task DryRun_UiAndNotificationActions_NeverShowDialogsOrToasts()
    {
        var b = new ShortcutBuilder("UiSafe");
        b.Add("content.text", ("text", "hello"));
        b.Add("ui.showResult");
        b.Add("ui.alert", ("message", "Should not pop"));
        b.Add("ui.notify", ("body", "Should not toast"));
        b.Add("ui.preview");

        var r = await DryRunAsync(b.Build());

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Empty(_host.UI.Calls);
        Assert.Empty(_host.Notifications.Shown);
        Assert.Equal(5, r.Steps.Count);
    }

    [Fact]
    public async Task DryRun_MenuAction_DoesNotPromptAndLogsNote()
    {
        var b = new ShortcutBuilder("Menu");
        b.Menu("Pick", ("One", s => s.Add("content.text", ("text", "1"))), ("Two", s => s.Add("content.text", ("text", "2"))));

        var obs = new CapturingObserver();
        var r = await DryRunAsync(b.Build(), options: new RunOptions { Source = RunSource.Editor, Observer = obs });

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Empty(_host.UI.Calls);
        Assert.Single(r.Steps);
        Assert.NotNull(r.Steps[0].DryRunNote);
        Assert.Contains(obs.StepNotes, n => n.Uid == r.Steps[0].Uid);
    }

    [Fact]
    public async Task DryRun_NestedRunShortcut_PropagatesDryRunAndNeverMutatesChild()
    {
        var childTag = Tag();
        var child = new ShortcutBuilder("ChildDry");
        child.Add("test.dryMutate", ("tag", childTag));
        child.Add("content.text", ("text", "from-child"));
        _host.Library.Save(child.Build());

        var parent = new ShortcutBuilder("ParentDry");
        parent.Add("flow.runShortcut", ("shortcut", ParamValue.Choice("ChildDry")));

        var r = await DryRunAsync(parent.Build());

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Equal("from-child", r.Output.AsText());
        Assert.False(DryRunMutatingProbeAction.Executions.ContainsKey(childTag));
    }

    [Fact]
    public async Task DryRun_WhenNoInputStopAndSay_StopsWithoutShowingAlert()
    {
        var s = new Shortcut { Name = "NeedsInput", WhenNoInput = WhenNoInput.StopAndSay };
        s.Actions.Add(ActionInstance.Create("content.text", ("text", "hi")));

        var r = await DryRunAsync(s, ContentValue.Empty);

        Assert.Equal(RunStatus.Stopped, r.Status);
        Assert.Empty(_host.UI.Calls);
    }

    [Fact]
    public async Task DryRun_ObserverReceivesStepNotesAndLogs()
    {
        var tag = Tag();
        var obs = new CapturingObserver();
        var b = new ShortcutBuilder("Observer");
        b.Add(ActionInstance.Create("test.dryMutate", ("tag", tag)).WithUid("m1"));

        var r = await DryRunAsync(b.Build(), options: new RunOptions { Source = RunSource.Editor, Observer = obs });

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Contains("m1", obs.Started);
        Assert.Contains(obs.Finished, f => f.Uid == "m1" && f.Error is null);
        Assert.Contains(obs.StepNotes, n => n.Uid == "m1" && !string.IsNullOrEmpty(n.Note));
        Assert.NotEmpty(obs.Logs);
    }

    [Fact]
    public async Task DryRun_DownloadActionIsSkippedWithoutNetworkCall()
    {
        var b = new ShortcutBuilder("WebProbe");
        b.Add("test.dryDownload", ("url", "https://example.invalid/data.txt"));

        var r = await DryRunAsync(b.Build());

        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Contains(r.Steps, s => s.ActionId == "test.dryDownload" && s.DryRunNote is not null);
    }
}
