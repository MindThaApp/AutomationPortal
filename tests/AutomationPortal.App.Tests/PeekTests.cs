using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>"Peek before run": the state model of the card, and that a peek changes nothing at all. Every folder is under %TEMP%.</summary>
public class PeekTests
{
    private static ActionRegistry AllActions()
    {
        var actions = ActionRegistry.CreateWithBuiltIns();
        actions.RegisterAssembly(typeof(AutomationPortal.Actions.Content.Utilities.ExpressionEvaluator).Assembly);
        actions.RegisterAssembly(typeof(AutomationPortal.Actions.Windows.Apps.InstalledApps).Assembly);
        actions.RegisterAssembly(typeof(AutomationPortal.Actions.Documents.Transfer).Assembly);
        return actions;
    }

    // ---- no side effects -----------------------------------------------------------------------

    /// <summary>Every file and folder under <paramref name="root"/>: size, created and written times, attributes and a content hash.</summary>
    private static SortedDictionary<string, string> Snapshot(string root)
    {
        var map = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var top = new DirectoryInfo(root);
        map[root] = $"dir {top.CreationTimeUtc.Ticks} {top.LastWriteTimeUtc.Ticks} {top.Attributes}";
        foreach (var d in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
        {
            var info = new DirectoryInfo(d);
            map[d] = $"dir {info.CreationTimeUtc.Ticks} {info.LastWriteTimeUtc.Ticks} {info.Attributes}";
        }
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var info = new FileInfo(f);
            map[f] = $"{info.Length} {info.CreationTimeUtc.Ticks} {info.LastWriteTimeUtc.Ticks} {info.Attributes} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))}";
        }
        return map;
    }

    private static string Old(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-30));
        File.SetCreationTimeUtc(path, DateTime.UtcNow.AddDays(-40));
        return path;
    }

    [Fact]
    public async Task Peek_over_file_steps_leaves_folder_timestamps_clipboard_and_saved_values_unchanged()
    {
        using var host = new TestHost(AllActions());
        var root = Path.Combine(host.Root, "peek-files");
        var a = Old(Path.Combine(root, "a.txt"), "alpha");
        var b = Old(Path.Combine(root, "b.txt"), "bravo");
        var notes = Old(Path.Combine(root, "notes.txt"), "notes");
        Old(Path.Combine(root, "keep", "inside.txt"), "inside");
        Directory.SetLastWriteTimeUtc(Path.Combine(root, "keep"), DateTime.UtcNow.AddDays(-20));
        Directory.SetLastWriteTimeUtc(root, DateTime.UtcNow.AddDays(-20));
        var before = Snapshot(root);
        var clipboard = ContentValue.Text("on the clipboard before");
        host.Clipboard.Value = clipboard;

        var s = new ShortcutBuilder("Peek test");
        ParamValue input = ParamValue.Var(VarRef.ShortcutInput);
        var rename = s.Add("file.rename", ("files", input), ("pattern", "{name}-renamed"));
        var copy = s.Add("file.copy", ("files", input), ("folder", Path.Combine(root, "copies")), ("subfolder", "deep"));
        var move = s.Add("file.move", ("files", input), ("folder", Path.Combine(root, "moved")));
        var folder = s.Add("file.newFolder", ("name", "made"), ("parent", root));
        var append = s.Add("file.append", ("text", "more"), ("file", notes));
        var save = s.Add("file.save", ("content", "new text"), ("folder", root), ("name", "a"));
        var zip = s.Add("file.zip", ("files", input), ("name", "pack"));
        var clip = s.Add("clip.set", ("content", "changed"));
        var saved = s.Add("var.saveValue", ("key", "peek-test"), ("value", "v"));
        var alert = s.Add("ui.alert", ("message", "hello"));
        var fetch = s.Add("web.fetch", ("url", "https://example.invalid/"));
        var delete = s.Add("file.delete", ("files", input), ("permanently", true));
        var shortcut = s.Build();

        var result = await ShortcutPeek.RunAsync(host.Runner, host.Registry, shortcut, ContentValue.Files(new[] { a, b }));

        Assert.Equal(before, Snapshot(root));                       // no file or folder made, changed, moved, renamed or deleted; no timestamp touched
        Assert.Same(clipboard, host.Clipboard.Value);               // the clipboard was not set or cleared
        Assert.Null(host.KeyValues.Get("peek-test"));               // the saved value lives only in the peek
        Assert.Empty(host.History.Records);                         // no run history
        Assert.Empty(host.UI.Calls);                                // nothing was shown or asked
        // Nothing was written anywhere else under the app's data root either: no undo journal, no run temp folder, no saved value file.
        Assert.All(Directory.EnumerateFileSystemEntries(host.Root, "*", SearchOption.AllDirectories),
            p => Assert.StartsWith(root, p, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(PeekOutcome.Done, result.Outcome);
        PeekStep Step(string uid) => result.Steps.Single(x => x.Uid == uid);
        Assert.Equal(PeekStepKind.WouldChange, Step(rename).Kind);
        Assert.Equal(2, Step(rename).Changes.Count(c => c.Kind == PlannedChangeKind.Rename));
        Assert.Equal(PeekStepKind.WouldChange, Step(copy).Kind);
        Assert.All(Step(copy).Changes, c => Assert.Equal(PlannedChangeKind.Copy, c.Kind));
        Assert.Equal(PeekStepKind.WouldChange, Step(move).Kind);
        Assert.Equal(PeekStepKind.WouldChange, Step(folder).Kind);
        Assert.Contains(Step(folder).Changes, c => c.Kind == PlannedChangeKind.NewFolder);
        Assert.Equal(PeekStepKind.WouldChange, Step(delete).Kind);
        Assert.All(Step(delete).Changes, c => Assert.Equal(PlannedChangeKind.Delete, c.Kind));
        Assert.Equal(PeekStepKind.Simulated, Step(saved).Kind);
        Assert.Equal(PeekStepKind.Skipped, Step(alert).Kind);
        Assert.Equal(PeekReason.ShowsOrAsks, Step(alert).Reason);
        Assert.Equal(PeekStepKind.CantPreview, Step(clip).Kind);
        Assert.Equal(PeekReason.Clipboard, Step(clip).Reason);
        Assert.Equal(PeekStepKind.CantPreview, Step(fetch).Kind);
        Assert.Equal(PeekReason.UsesInternet, Step(fetch).Reason);
        // Steps without a planner that would write are never run: they are said to be not previewable.
        foreach (var uid in new[] { append, zip })
            Assert.True(Step(uid).Kind is PeekStepKind.CantPreview or PeekStepKind.WouldChange, uid);
        Assert.Equal(PeekStepKind.CantPreview, Step(append).Kind);
        Assert.Equal(PeekReason.ChangesFiles, Step(append).Reason);
        _ = save;
        Assert.True(result.CantPreviewCount >= 3);
        Assert.True(result.ChangeCount > 0);
    }

    [Fact]
    public async Task Peek_of_a_shortcut_that_asks_for_files_keeps_the_picks_for_the_real_run_and_changes_nothing()
    {
        using var host = new TestHost(AllActions());
        var root = Path.Combine(host.Root, "peek-pick");
        var a = Old(Path.Combine(root, "a.txt"), "alpha");
        var before = Snapshot(root);
        var s = new ShortcutBuilder("Asks");
        s.Add("file.rename", ("pattern", "{name}-x"));
        var shortcut = s.Build();
        shortcut.WhenNoInput = WhenNoInput.AskForFiles;
        host.UI.Enqueue(ContentValue.Files(new[] { a }));

        var result = await ShortcutPeek.RunAsync(host.Runner, host.Registry, shortcut, ContentValue.Empty);

        Assert.Equal(before, Snapshot(root));
        Assert.Equal(PeekOutcome.Done, result.Outcome);
        Assert.NotNull(result.Picks);
        Assert.False(result.Picks!.IsEmpty);
        Assert.Equal(ShortcutPeek.Stamp(shortcut), result.Stamp);
    }

    [Fact]
    public async Task Closing_the_file_picker_cancels_the_peek()
    {
        using var host = new TestHost(AllActions());
        var s = new ShortcutBuilder("Asks");
        s.Add("file.rename", ("pattern", "{name}-x"));
        var shortcut = s.Build();
        shortcut.WhenNoInput = WhenNoInput.AskForFiles;
        host.UI.EnqueueCancel();
        var result = await ShortcutPeek.RunAsync(host.Runner, host.Registry, shortcut, ContentValue.Empty);
        Assert.Equal(PeekOutcome.Cancelled, result.Outcome);
    }

    [Fact]
    public async Task A_shortcut_that_stops_without_input_needs_input_and_shows_nothing()
    {
        using var host = new TestHost(AllActions());
        var s = new ShortcutBuilder("Needs input");
        s.Add("file.rename", ("pattern", "{name}-x"));
        var shortcut = s.Build();
        shortcut.WhenNoInput = WhenNoInput.StopAndSay;
        var result = await ShortcutPeek.RunAsync(host.Runner, host.Registry, shortcut, ContentValue.Empty);
        Assert.Equal(PeekOutcome.NeedsInput, result.Outcome);
        Assert.Empty(host.UI.Calls);
    }

    [Fact]
    public async Task A_step_that_would_fail_stops_the_peek_with_its_number_title_and_error()
    {
        using var host = new TestHost(AllActions());
        var s = new ShortcutBuilder("Fails");
        s.Add("text.fromInput", ("text", "hello"));
        var bad = s.Add("file.rename", ("files", Path.Combine(host.Root, "missing", "nope.txt")), ("pattern", "{name}-x"));
        var result = await ShortcutPeek.RunAsync(host.Runner, host.Registry, s.Build(), ContentValue.Empty);
        Assert.Equal(PeekOutcome.Failed, result.Outcome);
        Assert.Equal(2, result.FailedStepNumber);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        Assert.Equal(PeekStepKind.Failed, result.Steps.Single(x => x.Uid == bad).Kind);
    }

    [Fact]
    public void Editing_the_steps_or_the_no_input_choice_changes_the_stamp()
    {
        var s = new ShortcutBuilder("Stamp");
        var uid = s.Add("file.rename", ("pattern", "{name}-x"));
        var shortcut = s.Build();
        var stamp = ShortcutPeek.Stamp(shortcut);
        var renamed = shortcut.Clone();
        renamed.Name = "Other name";
        Assert.Equal(stamp, ShortcutPeek.Stamp(renamed));          // a new name doesn't make a peek stale
        var edited = shortcut.Clone();
        edited.FindAction(uid)!.Parameters["pattern"] = ParamValue.Text("{name}-y");
        Assert.NotEqual(stamp, ShortcutPeek.Stamp(edited));
        var noInput = shortcut.Clone();
        noInput.WhenNoInput = noInput.WhenNoInput == WhenNoInput.StopAndSay ? WhenNoInput.AskForFiles : WhenNoInput.StopAndSay;
        Assert.NotEqual(stamp, ShortcutPeek.Stamp(noInput));
    }

    [Fact]
    public void A_shortcut_with_only_comments_or_turned_off_steps_has_nothing_to_peek_at()
    {
        var s = new ShortcutBuilder("Empty");
        Assert.False(ShortcutPeek.HasSteps(s.Build()));
        s.Comment("just a note");
        Assert.False(ShortcutPeek.HasSteps(s.Shortcut));
        var off = ActionInstance.Create("file.rename");
        off.Disabled = true;
        s.Add(off);
        Assert.False(ShortcutPeek.HasSteps(s.Shortcut));
        s.Add("file.rename");
        Assert.True(ShortcutPeek.HasSteps(s.Shortcut));
    }

    // ---- state model ---------------------------------------------------------------------------

    private static PeekInput In(string? name = "Tidy", bool hasSteps = true, bool previewing = false, PeekOutcome? outcome = PeekOutcome.Done,
        int changes = 3, int cant = 0, string? error = null, string? failedTitle = null, int? failedNumber = null, bool changed = false, bool running = false) =>
        new(name, hasSteps, previewing, outcome, changes, cant, error, failedTitle, failedNumber, changed, running);

    public static IEnumerable<object[]> EveryState() => new[]
    {
        new object[] { PeekState.Previewing, In(previewing: true, outcome: null) },
        new object[] { PeekState.Ready, In() },
        new object[] { PeekState.ReadyIncomplete, In(cant: 2) },
        new object[] { PeekState.NothingToPreview, In(hasSteps: false, outcome: null) },
        new object[] { PeekState.NeedsInput, In(outcome: PeekOutcome.NeedsInput) },
        new object[] { PeekState.Failed, In(outcome: PeekOutcome.Failed, error: "Couldn't find the file 'a.txt'", failedTitle: "Rename Files", failedNumber: 2) },
        new object[] { PeekState.Cancelled, In(outcome: PeekOutcome.Cancelled) },
        new object[] { PeekState.ChangedSincePeek, In(changed: true) },
        new object[] { PeekState.ShortcutGone, In(name: null) },
        new object[] { PeekState.RunningNow, In(running: true) },
    };

    [Theory]
    [MemberData(nameof(EveryState))]
    public void Each_state_has_one_status_one_visible_enabled_primary_and_reasons_on_disabled_controls(PeekState expected, PeekInput input)
    {
        var m = PeekStateModel.Evaluate(input);
        Assert.Equal(expected, m.State);
        Assert.False(string.IsNullOrWhiteSpace(m.StatusLine));
        var primary = m.Control(m.Primary);
        Assert.True(primary.Visible && primary.Enabled, $"{expected}: primary {m.Primary} must work");
        Assert.Equal(m.Primary, m.Controls.First().Action);
        foreach (var c in m.Controls.Where(c => c.Visible))
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Label));
            Assert.False(string.IsNullOrWhiteSpace(c.Tip));            // the reason or what it does, in the tooltip
        }
        Assert.True(m.Controls.Count(c => c.Visible) <= 3, $"{expected}: at most three buttons in the row");
    }

    [Fact]
    public void No_two_states_share_a_status_line()
    {
        var lines = EveryState().Select(x => PeekStateModel.Evaluate((PeekInput)x[1]).StatusLine).ToList();
        Assert.Equal(lines.Count, lines.Distinct(StringComparer.Ordinal).Count());
        Assert.NotEqual(PeekStateModel.Evaluate(In(changes: 0)).StatusLine, PeekStateModel.Evaluate(In(changes: 3)).StatusLine);
    }

    [Fact]
    public void Run_for_real_works_only_after_a_peek_of_the_shortcut_as_it_is_now()
    {
        bool Works(PeekInput i) => PeekStateModel.Evaluate(i).Control(PeekAction.RunForReal) is { Visible: true, Enabled: true };
        Assert.True(Works(In()));
        Assert.True(Works(In(cant: 1)));
        Assert.True(Works(In(outcome: PeekOutcome.Failed, error: "x")));
        Assert.False(Works(In(previewing: true, outcome: null)));
        Assert.False(Works(In(changed: true)));
        Assert.False(Works(In(running: true)));
        Assert.False(Works(In(outcome: PeekOutcome.Cancelled)));
        Assert.False(Works(In(outcome: PeekOutcome.NeedsInput)));
        Assert.False(Works(In(hasSteps: false)));
        Assert.False(Works(In(name: null)));

        // Shown but not working: the tooltip says why, and differs by cause.
        var wait = PeekStateModel.Evaluate(In(previewing: true, outcome: null)).Control(PeekAction.RunForReal);
        var changed = PeekStateModel.Evaluate(In(changed: true)).Control(PeekAction.RunForReal);
        var running = PeekStateModel.Evaluate(In(running: true)).Control(PeekAction.RunForReal);
        Assert.True(wait.Visible && changed.Visible && running.Visible);
        Assert.Equal(3, new[] { wait.Tip, changed.Tip, running.Tip }.Distinct().Count());
    }

    [Fact]
    public void Changed_since_peek_asks_for_a_new_peek_first()
    {
        var m = PeekStateModel.Evaluate(In(changed: true));
        Assert.Equal(PeekAction.PeekAgain, m.Primary);
        Assert.True(m.IsCaution);
        Assert.True(m.ShowSteps);
    }

    [Fact]
    public void Failed_shows_the_step_and_the_details_box_with_copy_details()
    {
        var m = PeekStateModel.Evaluate(In(outcome: PeekOutcome.Failed, error: "Couldn't find the file 'a.txt'", failedTitle: "Rename Files", failedNumber: 2));
        Assert.True(m.ShowDetails);
        Assert.Contains("Rename Files", m.StatusLine);
        Assert.Contains("a.txt", m.StatusLine);
        Assert.Equal(PeekAction.Edit, m.Primary);
        var noStep = PeekStateModel.Evaluate(In(outcome: PeekOutcome.Failed, error: "Something broke"));
        Assert.NotEqual(m.StatusLine, noStep.StatusLine);
        Assert.Contains("Something broke", noStep.StatusLine);
    }

    [Fact]
    public void Previewing_shows_progress_and_stop_and_no_steps()
    {
        var m = PeekStateModel.Evaluate(In(previewing: true, outcome: null));
        Assert.True(m.ShowProgress);
        Assert.False(m.ShowSteps);
        Assert.Equal(PeekAction.Stop, m.Primary);
        Assert.False(m.Control(PeekAction.PeekAgain).Visible);
    }

    [Fact]
    public void Empty_and_gone_offer_only_what_works()
    {
        var empty = PeekStateModel.Evaluate(In(hasSteps: false, outcome: null));
        Assert.Equal(PeekAction.Edit, empty.Primary);
        Assert.Single(empty.Controls, c => c.Visible);
        var gone = PeekStateModel.Evaluate(In(name: null));
        Assert.Equal(PeekAction.Close, gone.Primary);
        Assert.Single(gone.Controls, c => c.Visible);
        Assert.False(gone.ShowSteps);
    }

    [Fact]
    public void Details_hold_the_status_and_every_step_line()
    {
        var plan = new FileChangePlan();
        var result = new PeekResult
        {
            ShortcutId = Guid.NewGuid(), ShortcutName = "Tidy", Stamp = "x", Outcome = PeekOutcome.Failed, Plan = plan, Error = "It broke",
            Steps = new[]
            {
                new PeekStep(1, "u1", "file.move", "Move files", PeekStepKind.WouldChange,
                    new[] { new PlannedChange(PlannedChangeKind.Move, "Move", @"C:\t\a.txt", @"C:\t\b\a.txt") }, PeekReason.None, null, null, 1, 0, null),
                new PeekStep(2, "u2", "clip.set", "Copy", PeekStepKind.CantPreview, Array.Empty<PlannedChange>(), PeekReason.Clipboard, null, null, 1, 0, null),
            },
        };
        var model = PeekStateModel.Evaluate(In(outcome: PeekOutcome.Failed, error: "It broke"));
        var text = PeekStateModel.Details(model, result);
        Assert.Contains(model.StatusLine, text);
        Assert.Contains("1. Move files", text);
        Assert.Contains("a.txt", text);
        Assert.Contains(PeekStateModel.Reason(PeekReason.Clipboard), text);
    }

    // ---- Shift+Enter in Quick Run, focus after a peek, staleness through nested shortcuts ----------------

    [Theory]
    [InlineData(true, false, true, false, QuickRunEnterAction.Peek)]
    [InlineData(true, false, false, false, QuickRunEnterAction.Ignore)]   // not a shortcut row
    [InlineData(true, false, true, true, QuickRunEnterAction.Ignore)]     // typing input for a locked row
    [InlineData(true, true, true, false, QuickRunEnterAction.Ignore)]
    [InlineData(false, false, true, false, QuickRunEnterAction.Run)]
    [InlineData(false, true, true, false, QuickRunEnterAction.Edit)]
    public void Enter_decides_by_modifiers_and_state(bool shift, bool ctrl, bool row, bool locked, QuickRunEnterAction expected) =>
        Assert.Equal(expected, QuickRunEnterKey.Decide(shift, ctrl, row, locked));

    [Fact]
    public void Shift_enter_never_runs_in_any_state()
    {
        foreach (var ctrl in new[] { false, true })
            foreach (var row in new[] { false, true })
                foreach (var locked in new[] { false, true })
                    Assert.NotEqual(QuickRunEnterAction.Run, QuickRunEnterKey.Decide(true, ctrl, row, locked));
    }

    public static IEnumerable<object[]> EveryStateForFocus() => EveryState();

    [Theory]
    [MemberData(nameof(EveryStateForFocus))]
    public void After_a_peek_focus_never_lands_on_run_for_real(PeekState expected, PeekInput input)
    {
        var m = PeekStateModel.Evaluate(input);
        var focus = PeekStateModel.InitialFocusAfterPeek(m);
        Assert.NotEqual(PeekAction.RunForReal, focus);
        if (m.Primary == PeekAction.RunForReal) Assert.Null(focus);           // the close button gets it
        else Assert.Equal(m.Primary, focus);
    }

    private static InMemoryShortcutLibrary Lib() => new();

    private static Shortcut Calls(string name, Shortcut target)
    {
        var s = new ShortcutBuilder(name);
        s.Add("flow.runShortcut", ("shortcut", ParamValue.Text(target.Id.ToString("D"))));
        return s.Build();
    }

    [Fact]
    public void Editing_a_nested_shortcut_changes_the_stamp_and_the_peek_is_changed_since_peek()
    {
        var lib = Lib();
        var inner = new ShortcutBuilder("Inner");
        var uid = inner.Add("file.rename", ("pattern", "{name}-x"));
        var innerShortcut = inner.Build();
        var outer = Calls("Outer", innerShortcut);
        lib.Save(innerShortcut); lib.Save(outer);

        var before = ShortcutPeek.Stamp(outer, lib);
        Assert.Equal(before, ShortcutPeek.Stamp(outer, lib));                   // steady while nothing changes
        Assert.NotEqual(ShortcutPeek.Stamp(outer), before);                     // the nested part is in it

        var edited = innerShortcut.Clone();
        edited.FindAction(uid)!.Parameters["pattern"] = ParamValue.Text("{name}-y");
        lib.Save(edited);
        var after = ShortcutPeek.Stamp(outer, lib);
        Assert.NotEqual(before, after);

        var m = PeekStateModel.Evaluate(In(changed: after != before));
        Assert.Equal(PeekState.ChangedSincePeek, m.State);
        Assert.False(m.Control(PeekAction.RunForReal).Enabled);
        Assert.Equal(PeekAction.PeekAgain, m.Primary);
    }

    [Fact]
    public void Shortcuts_that_call_each_other_or_themselves_do_not_hang_the_stamp()
    {
        var lib = Lib();
        var a = new ShortcutBuilder("A").Build();
        var b = new ShortcutBuilder("B").Build();
        a.Actions.Add(new ActionInstance { ActionId = "flow.runShortcut", Parameters = { ["shortcut"] = ParamValue.Text(b.Id.ToString("D")) } });
        b.Actions.Add(new ActionInstance { ActionId = "flow.runShortcut", Parameters = { ["shortcut"] = ParamValue.Text(a.Id.ToString("D")) } });
        var self = new ShortcutBuilder("Self").Build();
        self.Actions.Add(new ActionInstance { ActionId = "flow.runShortcut", Parameters = { ["shortcut"] = ParamValue.Text(self.Id.ToString("D")) } });
        lib.Save(a); lib.Save(b); lib.Save(self);

        var stampA = ShortcutPeek.Stamp(a, lib);
        var stampSelf = ShortcutPeek.Stamp(self, lib);
        Assert.Equal(stampA, ShortcutPeek.Stamp(a, lib));
        Assert.Equal(stampSelf, ShortcutPeek.Stamp(self, lib));
    }}
