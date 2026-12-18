using System.IO;
using System.Xml.Linq;
using AutomationPortal.App.Infrastructure;
using Xunit;

namespace AutomationPortal.App.Tests;

public class VisualFirstCommandTests
{
    [Fact]
    public async Task RunAsync_applies_visual_immediately_before_async_work_finishes()
    {
        var cmd = new VisualFirstCommand();
        var visualApplied = false;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runTask = cmd.RunAsync(
            applyVisual: () => visualApplied = true,
            workAsync: async _ => await gate.Task,
            rollbackVisual: () => visualApplied = false);

        // Visual state must already be applied synchronously before async work finishes.
        Assert.True(visualApplied);
        Assert.True(cmd.IsBusy);
        Assert.Equal(VisualFirstState.Running, cmd.State);

        gate.SetResult();
        var outcome = await runTask;

        Assert.Equal(VisualFirstState.Succeeded, outcome.State);
        Assert.False(outcome.WasIgnored);
        Assert.Null(outcome.Error);
        Assert.True(visualApplied);
        Assert.False(cmd.IsBusy);
        Assert.Equal(VisualFirstState.Succeeded, cmd.State);
    }

    [Fact]
    public async Task RunAsync_rolls_back_honestly_and_reports_error_on_failure()
    {
        var cmd = new VisualFirstCommand();
        var value = "before";
        Exception? reported = null;
        var rollbackObservedFlag = false;

        var outcome = await cmd.RunAsync(
            applyVisual: () => value = "after",
            workAsync: _ => Task.FromException(new InvalidOperationException("Disk busy")),
            rollbackVisual: () =>
            {
                rollbackObservedFlag = cmd.IsRollingBack;
                value = "before";
            },
            onError: ex => reported = ex);

        Assert.Equal("before", value);
        Assert.True(rollbackObservedFlag);
        Assert.False(cmd.IsRollingBack);
        Assert.False(cmd.IsBusy);
        Assert.Equal(VisualFirstState.RolledBack, outcome.State);
        Assert.IsType<InvalidOperationException>(outcome.Error);
        Assert.Same(outcome.Error, reported);
    }

    [Fact]
    public async Task RunAsync_ignores_reentrant_calls_while_running()
    {
        var cmd = new VisualFirstCommand();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workCount = 0;

        var first = cmd.RunAsync(
            applyVisual: () => { },
            workAsync: async _ =>
            {
                Interlocked.Increment(ref workCount);
                await gate.Task;
            },
            rollbackVisual: () => { });

        var second = await cmd.RunAsync(
            applyVisual: () => { },
            workAsync: _ =>
            {
                Interlocked.Increment(ref workCount);
                return Task.CompletedTask;
            },
            rollbackVisual: () => { });

        Assert.True(second.WasIgnored);
        Assert.Equal(1, workCount);

        gate.SetResult();
        var firstOutcome = await first;
        Assert.Equal(VisualFirstState.Succeeded, firstOutcome.State);
    }

    [Fact]
    public async Task RunToggleAsync_reverts_toggle_value_on_failure_and_keeps_it_on_success()
    {
        var cmd = new VisualFirstCommand();
        var isChecked = true;
        var reentrantRollbackIgnored = false;

        var failed = await cmd.RunToggleAsync(
            newValue: true,
            setVisual: v =>
            {
                isChecked = v;
                // Simulate WPF Checked/Unchecked firing synchronously when IsChecked is reverted
                if (cmd.IsRollingBack) reentrantRollbackIgnored = true;
            },
            workAsync: (_, _) => Task.FromException(new UnauthorizedAccessException("Access denied")));

        Assert.Equal(VisualFirstState.RolledBack, failed.State);
        Assert.False(isChecked);
        Assert.True(reentrantRollbackIgnored);

        isChecked = true;
        var succeeded = await cmd.RunToggleAsync(
            newValue: true,
            setVisual: v => isChecked = v,
            workAsync: (_, _) => Task.CompletedTask);

        Assert.Equal(VisualFirstState.Succeeded, succeeded.State);
        Assert.True(isChecked);
    }

    [Fact]
    public async Task RunBusyAsync_sets_busy_immediately_and_clears_on_success_and_failure()
    {
        var cmd = new VisualFirstCommand();
        var busyStates = new List<bool>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var run = cmd.RunBusyAsync(
            setBusy: b => busyStates.Add(b),
            workAsync: async _ => await gate.Task);

        Assert.Equal(new[] { true }, busyStates);
        gate.SetResult();
        var ok = await run;
        Assert.Equal(VisualFirstState.Succeeded, ok.State);
        Assert.Equal(new[] { true, false }, busyStates);

        busyStates.Clear();
        Exception? captured = null;
        var fail = await cmd.RunBusyAsync(
            setBusy: b => busyStates.Add(b),
            workAsync: _ => Task.FromException(new IOException("Pipe closed")),
            onError: ex => captured = ex);

        Assert.Equal(VisualFirstState.RolledBack, fail.State);
        Assert.Equal(new[] { true, false }, busyStates);
        Assert.IsType<IOException>(captured);
    }

    [Fact]
    public void Icon_only_buttons_in_app_and_editor_xaml_have_tooltips()
    {
        var root = FindRepoRoot();
        var xamlFiles = Directory.EnumerateFiles(Path.Combine(root, "src", "AutomationPortal.App"), "*.xaml", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "src", "AutomationPortal.Editor"), "*.xaml", SearchOption.AllDirectories));

        var missing = new List<string>();
        foreach (var file in xamlFiles)
        {
            var doc = XDocument.Load(file);
            foreach (var el in doc.Descendants())
            {
                var localName = el.Name.LocalName;
                if (localName is not ("Button" or "ToggleButton")) continue;
                // Skip Style/ControlTemplate definitions where Content is templated
                if (el.Ancestors().Any(a => a.Name.LocalName is "ControlTemplate" or "Style")) continue;

                var xName = el.Attributes().FirstOrDefault(a => a.Name.LocalName == "Name")?.Value ?? "";
                // PauseButton sets Content and ToolTip dynamically in RefreshPause()
                if (xName == "PauseButton") continue;

                var content = el.Attribute("Content")?.Value;
                var hasTextContent = !string.IsNullOrWhiteSpace(content);
                if (hasTextContent) continue;

                // Icon-only button: must have a non-empty ToolTip
                var toolTip = el.Attribute("ToolTip")?.Value
                    ?? el.Elements().FirstOrDefault(c => c.Name.LocalName.EndsWith(".ToolTip", StringComparison.Ordinal))?.Value;
                if (string.IsNullOrWhiteSpace(toolTip))
                {
                    var rel = Path.GetRelativePath(root, file);
                    missing.Add($"{rel} ({(string.IsNullOrEmpty(xName) ? localName : xName)})");
                }
            }
        }

        Assert.True(missing.Count == 0, "Icon-only buttons missing ToolTip: " + string.Join(", ", missing));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AutomationPortal.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Could not locate AutomationPortal.sln");
    }
}
