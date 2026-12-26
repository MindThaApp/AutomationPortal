using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>The one Peek classification table: every registered action is listed, and nothing that writes can run in a preview.</summary>
public class PeekClassificationTests
{
    /// <summary>The actions the app registers: Core's built-ins and the three action libraries (the same set the app and the command line add).</summary>
    private static ActionRegistry AllActions()
    {
        var actions = ActionRegistry.CreateWithBuiltIns();
        actions.RegisterAssembly(typeof(AutomationPortal.Actions.Content.Utilities.ExpressionEvaluator).Assembly);
        actions.RegisterAssembly(typeof(AutomationPortal.Actions.Windows.Apps.InstalledApps).Assembly);
        actions.RegisterAssembly(typeof(AutomationPortal.Actions.Documents.AiService).Assembly);
        return actions;
    }

    /// <summary>A frozen copy of the allowlist before the table existed: the ids that ran for real in a preview.</summary>
    private static readonly HashSet<string> OldAllowlist = new(StringComparer.OrdinalIgnoreCase)
    {
        "file.getFolder", "file.get", "file.contents", "file.filter", "file.find", "file.details", "file.selected", "file.hash",
        "file.compare", "file.readText", "img.details", "pdf.details", "pdf.text", "sheet.read",
        "content.count", "content.dict", "content.list", "content.number", "content.text",
        "date.adjust", "date.between", "date.current", "date.date", "date.format", "date.parse",
        "dict.fromInput", "dict.getValue", "dict.setValue", "dict.toJson",
        "list.filter", "list.getItem", "list.sort", "list.unique",
        "num.calculate", "num.convertUnits", "num.expression", "num.format", "num.round", "num.stats",
        "text.case", "text.cleanup", "text.combine", "text.encode", "text.find", "text.fromInput", "text.getPart", "text.hash",
        "text.replace", "text.split",
        "var.get", "var.set", "var.add", "var.loadValue",
        "app.list", "app.isRunning", "win.list",
        FlowIds.Stop, FlowIds.Output, FlowIds.Nothing,
    };

    [Fact]
    public void Every_registered_action_is_classified_explicitly()
    {
        var unclassified = AllActions().All.Select(a => a.Descriptor.Id).Where(id => !PeekClassification.IsClassified(id)).OrderBy(x => x).ToList();
        Assert.True(unclassified.Count == 0,
            "These actions have no entry in PeekClassification; decide whether a preview may run them: " + string.Join(", ", unclassified));
    }

    [Fact]
    public void Every_action_that_plans_file_changes_is_classified_plans_only()
    {
        var planners = AllActions().All.Where(a => a is IPlansFileChanges).Select(a => a.Descriptor.Id).ToList();
        Assert.NotEmpty(planners);
        Assert.All(planners, id => Assert.Equal(PeekClass.PlansOnly, PeekClassification.Of(id)));
        // and the reverse: PlansOnly ids are planners
        var registry = AllActions();
        foreach (var id in PeekClassification.ClassifiedIds.Where(i => PeekClassification.Of(i) == PeekClass.PlansOnly))
            Assert.True(registry.Get(id) is IPlansFileChanges, id + " is listed as PlansOnly but has no planner");
    }

    [Fact]
    public void Nothing_that_runs_for_real_is_a_planner_or_a_known_writer()
    {
        var registry = AllActions();
        var knownWriters = new[] { "clip.set", "file.save", "file.append", "file.zip", "file.unzip", "var.saveValue", "web.fetch", "sheet.addRow", "pdf.split", "file.write" };
        foreach (var id in PeekClassification.ClassifiedIds.Where(PeekClassification.RunsForReal))
        {
            Assert.False(registry.Get(id) is IPlansFileChanges, id + " plans file changes, so it must not run for real");
            Assert.DoesNotContain(id, knownWriters, StringComparer.OrdinalIgnoreCase);
            Assert.True(PeekClassification.Of(id) is PeekClass.ExecutesReadOnly or PeekClass.PureFlow);
        }
        foreach (var id in new[] { "clip.set", "file.save", "file.append", "file.zip", "file.unzip", "web.fetch" })
            Assert.Equal(PeekClass.NeverRun, PeekClassification.Of(id));
    }

    [Fact]
    public void Unlisted_actions_are_never_run()
    {
        Assert.Equal(PeekClass.NeverRun, PeekClassification.Of("brand.newAction"));
        Assert.False(PeekClassification.IsClassified("brand.newAction"));
        Assert.False(PeekClassification.RunsForReal("brand.newAction"));
    }

    [Fact]
    public void The_table_reproduces_the_old_allowlist_for_every_id()
    {
        var ids = AllActions().All.Select(a => a.Descriptor.Id)
            .Concat(PeekClassification.ClassifiedIds).Concat(OldAllowlist).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Assert.All(ids, id =>
        {
            Assert.Equal(OldAllowlist.Contains(id), PeekClassification.RunsForReal(id));
            Assert.Equal(OldAllowlist.Contains(id), FilePreview.ReadOnlyActionIds.Contains(id));
        });
        Assert.Equal(OldAllowlist.OrderBy(x => x), FilePreview.ReadOnlyActionIds.OrderBy(x => x));
    }

    [Fact]
    public void The_flow_and_simulated_ids_are_classified_as_reviewed()
    {
        Assert.Equal(PeekClass.Simulated, PeekClassification.Of(FlowIds.Wait));
        Assert.Equal(PeekClass.Simulated, PeekClassification.Of("var.saveValue"));
        foreach (var id in new[] { FlowIds.If, FlowIds.Repeat, FlowIds.RepeatEach, FlowIds.RunShortcut, FlowIds.Comment })
            Assert.Equal(PeekClass.FlowControl, PeekClassification.Of(id));
        foreach (var id in new[] { FlowIds.Stop, FlowIds.Output, FlowIds.Nothing })
            Assert.Equal(PeekClass.PureFlow, PeekClassification.Of(id));
    }

    // ---- clipboard image in a peek ---------------------------------------------------------------------

    private sealed class ImageClipboard : IClipboardService
    {
        public int RealReads, QuietReads;
        public Task<ContentValue> GetAsync() { RealReads++; return Task.FromResult(ContentValue.Text("would have saved a png")); }
        public Task<ContentValue> GetWithoutWritingAsync() { QuietReads++; return Task.FromResult(ClipboardPlaceholder.ImageOnClipboard()); }
        public Task SetAsync(ContentValue value) => Task.CompletedTask;
        public Task ClearAsync() => Task.CompletedTask;
        public Task<object?> SnapshotAsync() => Task.FromResult<object?>(null);
        public Task RestoreAsync(object? snapshot) => Task.CompletedTask;
    }

    [Fact]
    public async Task A_peek_reads_the_clipboard_without_writing_a_file_and_a_real_run_still_does()
    {
        using var host = new TestHost(AllActions());
        var clipboard = new ImageClipboard();
        host.Services.Clipboard = clipboard;
        var s = new ShortcutBuilder("Clip") { };
        s.Shortcut.WhenNoInput = WhenNoInput.UseClipboard;
        s.Add(FlowIds.Nothing);
        var shortcut = s.Build();

        var peek = await ShortcutPeek.RunAsync(host.Runner, host.Registry, shortcut, ContentValue.Empty);
        Assert.Equal(PeekOutcome.Done, peek.Outcome);
        Assert.Equal(1, clipboard.QuietReads);
        Assert.Equal(0, clipboard.RealReads);
        Assert.Equal(0, peek.Picks?.Count ?? 0);   // the placeholder is not kept for the real run

        await host.Runner.RunAsync(shortcut, ContentValue.Empty, new RunOptions { Source = RunSource.Editor, RecordHistory = false });
        Assert.Equal(1, clipboard.RealReads);
    }
}
