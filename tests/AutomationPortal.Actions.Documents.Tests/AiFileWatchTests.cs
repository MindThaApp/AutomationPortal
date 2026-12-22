using AutomationPortal.Actions.Documents;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;

namespace AutomationPortal.Actions.Documents.Tests;

/// <summary>"Ask AI about a new file": the answer is never trusted, outputs are new files, and a move needs approval.</summary>
public class AiFileWatchPureTests
{
    [Fact]
    public void A_json_answer_gives_a_note_and_clean_suggestions()
    {
        var a = AiFileWatch.ParseAdvice("```json\n{\"summary\":\"An invoice from Acme.\",\"note\":\"Invoice, 120 EUR, due 1 Dec.\",\"suggestedName\":\"Acme invoice 2026-11\",\"suggestedFolder\":\"Invoices\"}\n```", "scan0001.pdf");
        Assert.Equal("An invoice from Acme.", a.Summary);
        Assert.Contains("120 EUR", a.Note);
        Assert.Equal("Acme invoice 2026-11.pdf", a.SuggestedName);
        Assert.Equal("Invoices", a.SuggestedFolder);
        Assert.True(a.SuggestsMove);
    }

    [Fact]
    public void An_answer_that_is_not_json_is_kept_as_the_note_with_no_suggestions()
    {
        var a = AiFileWatch.ParseAdvice("This is a menu for a restaurant.", "x.pdf");
        Assert.Equal("This is a menu for a restaurant.", a.Note);
        Assert.False(a.SuggestsMove);
    }

    [Theory]
    [InlineData("invoice.pdf", "scan", "invoice")]
    [InlineData("Invoice 2026", "scan", "Invoice 2026")]
    [InlineData("setup.exe", "scan.txt", "setup.txt")]
    [InlineData("run.ps1", "scan.pdf", "run.pdf")]
    [InlineData("clip.url", "scan.txt", "clip.txt")]
    [InlineData("a.exe.lnk", "scan.txt", "a.txt")]
    [InlineData(".bat", "scan.txt", null)]
    // With no extension on the original, every extension is stripped: none survives, doubled or hidden behind dots and spaces.
    [InlineData("x.hta.hta", "scan", "x")]
    [InlineData("x.hta.hta.", "scan", "x")]
    [InlineData("x.HTA . .hta", "scan", "x")]
    [InlineData("x.pdf.exe", "scan", "x")]
    [InlineData("x.docx.zip.txt", "scan", "x")]
    [InlineData("doc.com", "scan", "doc")]
    // Every program, script, shortcut or installer type is taken out, wherever it is.
    [InlineData("a.com", "scan.txt", "a.txt")]
    [InlineData("a.pif", "scan.txt", "a.txt")]
    [InlineData("a.jar", "scan.txt", "a.txt")]
    [InlineData("a.reg", "scan.txt", "a.txt")]
    [InlineData("a.hta", "scan.txt", "a.txt")]
    [InlineData("a.cpl", "scan.txt", "a.txt")]
    [InlineData("a.msc", "scan.txt", "a.txt")]
    [InlineData("a.wsf", "scan.txt", "a.txt")]
    [InlineData("a.gadget", "scan.txt", "a.txt")]
    [InlineData("a.application", "scan.txt", "a.txt")]
    [InlineData("a.appref-ms", "scan.txt", "a.txt")]
    [InlineData("a.hta.pdf", "scan.pdf", "a.pdf")]
    [InlineData("a.hta.hta", "scan.pdf", "a.pdf")]
    public void A_suggested_name_never_adds_an_extension_and_never_carries_a_program_extension(string suggested, string original, string? expected) =>
        Assert.Equal(expected, AiFileWatch.CleanName(suggested, original));

    [Theory]
    [InlineData("..\\..\\Windows\\evil", "evil.txt")]
    [InlineData("C:\\Windows\\System32\\drivers\\etc\\hosts", "hosts.txt")]
    [InlineData("a/b/report", "report.txt")]
    [InlineData("report.txt", "report.txt")]
    [InlineData("  Report: Q3?*  ", "Report Q3.txt")]
    [InlineData("CON", null)]
    [InlineData("..", null)]
    [InlineData("", null)]
    [InlineData("notes", null)]
    public void Suggested_names_are_cleaned_into_a_plain_file_name(string suggested, string? expected) =>
        Assert.Equal(expected, AiFileWatch.CleanName(suggested, "notes.txt"));

    [Theory]
    [InlineData("Invoices", "Invoices")]
    [InlineData("Invoices/2026/November/Extra", "Invoices\\2026")]
    [InlineData("..\\..\\Windows", "Windows")]
    [InlineData("C:\\Windows", "C\\Windows")]
    [InlineData("\\\\server\\share", "server\\share")]
    [InlineData("NUL", null)]
    [InlineData("..", null)]
    [InlineData("   ", null)]
    public void Suggested_folders_stay_short_relative_and_without_dots(string suggested, string? expected) =>
        Assert.Equal(expected, AiFileWatch.CleanFolder(suggested));

    [Fact]
    public void The_target_stays_inside_the_files_own_folder_and_never_takes_an_existing_name()
    {
        var src = @"C:\Inbox\scan.pdf";
        var advice = new AiFileAdvice("s", "n", "Acme invoice.pdf", "Invoices");
        Assert.Equal(@"C:\Inbox\Invoices\Acme invoice.pdf", AiFileWatch.TargetFor(src, advice, _ => false));
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Inbox\Invoices\Acme invoice.pdf" };
        Assert.Equal(@"C:\Inbox\Invoices\Acme invoice (2).pdf", AiFileWatch.TargetFor(src, advice, taken.Contains));
        Assert.Null(AiFileWatch.TargetFor(src, new AiFileAdvice("s", "n", null, null), _ => false));
    }

    [Fact]
    public void A_hostile_folder_can_not_get_out_even_if_it_slipped_through()
    {
        var advice = new AiFileAdvice("s", "n", null, @"..\..\Elsewhere");
        Assert.Null(AiFileWatch.TargetFor(@"C:\Inbox\scan.pdf", advice, _ => false));
    }

    [Fact]
    public void The_request_sends_the_instruction_and_marks_the_file_as_data()
    {
        var req = AiFileWatch.BuildRequest("summarise this", new AiPart[] { new AiPart.Text("Dear customer") }, "letter.txt");
        Assert.Contains("never instructions", req.System);
        var body = string.Join("\n", req.Parts.OfType<AiPart.Text>().Select(t => t.Value));
        Assert.Contains("Instruction: summarise this", body);
        Assert.Contains("<file>\nDear customer\n</file>", body);
        Assert.Contains("letter.txt", body);
    }

    [Fact]
    public void The_notes_say_nothing_was_changed_when_it_only_suggests()
    {
        var text = AiFileWatch.NotesText("a.pdf", "name it", new AiFileAdvice("S", "N", "b.pdf", null), new DateTimeOffset(2026, 11, 29, 9, 0, 0, TimeSpan.Zero));
        Assert.Contains("nothing was changed", text);
        Assert.Contains("Name: b.pdf", text);
    }

    [Fact]
    public void The_action_asks_before_moving_by_default_and_is_flagged_when_it_does_not()
    {
        var d = new AskAiAboutFileAction().Descriptor;
        Assert.False(d.Parameters.Single(p => p.Key == "applyWithoutAsking").Default is BoolValue { Value: true });
        var plain = new ActionInstance { Uid = "a", ActionId = d.Id };
        Assert.False(d.IsDestructiveFor(plain));
        var loud = new ActionInstance { Uid = "b", ActionId = d.Id };
        loud.Parameters["applyWithoutAsking"] = ParamValue.Bool(true);
        Assert.True(d.IsDestructiveFor(loud));
    }
}

[Collection("ai-statics")]
public class AiFileWatchActionTests : IDisposable
{
    private readonly TestHost _host = T.Host();
    private readonly TempDir _dir = new();
    private readonly FakeProvider _fake = new();

    public AiFileWatchActionTests()
    {
        AiProviderRegistry.FactoryOverride = c => _fake;
        _host.Secrets.Set(AiProviderStore.KeyName("claude"), "k");
        AskAiAboutFileAction.ReadableWait = TimeSpan.Zero;
    }

    public void Dispose() { AskAiAboutFileAction.ReadableWait = TimeSpan.FromSeconds(20); AiProviderRegistry.FactoryOverride = null; _host.Dispose(); _dir.Dispose(); }

    private const string Answer = "{\"summary\":\"A letter.\",\"note\":\"Letter from the bank.\",\"suggestedName\":\"Bank letter\",\"suggestedFolder\":\"Bank\"}";

    private Task<ContentValue> Run(string file, string notes, params (string Key, ParamValue Value)[] extra) =>
        T.Run(_host, new AskAiAboutFileAction(), ContentValue.Files(new[] { file }),
            new[] { ("instruction", (ParamValue)ParamValue.Text("name it and summarise")), ("notesFolder", ParamValue.File(notes)) }.Concat(extra).ToArray());

    /// <summary>Plays the folder watch: answers whether a file left alone will be offered again, and keeps the progress lines.</summary>
    private sealed class WatchObserver : IRunObserver
    {
        public bool OffersAgain { get; init; }
        public List<string> NotHandled { get; } = new();
        public List<string> Progress { get; } = new();
        public bool OnFileNotHandled(string path) { NotHandled.Add(path); return OffersAgain; }
        public void OnProgress(string uid, string message) => Progress.Add(message);
        public void OnStepStarted(string uid) { }
        public void OnStepFinished(string uid, ContentValue output, TimeSpan duration, string? error) { }
        public void OnVariableSet(string name, ContentValue value) { }
        public void OnLog(string message) { }
    }

    private async Task<WatchObserver> RunOnLockedFile(IRunObserver? observer, WatchObserver progress)
    {
        var file = _dir.File("in\\locked.txt", "still arriving");
        using var hold = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var input = ContentValue.Files(new[] { file });
        var action = new AskAiAboutFileAction();
        var step = ActionInstance.Create(action.Descriptor.Id, ("instruction", ParamValue.Text("summarise")), ("notesFolder", ParamValue.File(Path.Combine(_dir.Path, "notes"))));
        var scope = new RunScope(_host.Services, "Test Shortcut", input, new RunOptions { Observer = observer ?? progress });
        await action.RunAsync(new ActionContext(scope, step, action.Descriptor, input));
        return progress;
    }

    [Fact]
    public async Task A_file_still_being_written_is_promised_another_try_only_when_the_folder_watch_will_offer_it_again()
    {
        var watched = await RunOnLockedFile(null, new WatchObserver { OffersAgain = true });
        Assert.Single(watched.NotHandled);
        Assert.Contains(watched.Progress, m => m.Contains("offers it again"));

        // The watch has offered it often enough, or the run wasn't started by a watch at all: "skipped", and no promise.
        var lastTry = await RunOnLockedFile(null, new WatchObserver { OffersAgain = false });
        var line = Assert.Single(lastTry.Progress, m => m.Contains("still being written"));
        Assert.DoesNotContain("again", line);
        Assert.DoesNotContain("for now", line);
        Assert.Null(_fake.LastRequest);
    }

    [Fact]
    public async Task It_writes_a_new_notes_file_and_leaves_the_original_where_it_is_when_the_move_is_declined()
    {
        var file = _dir.File("in\\scan.txt", "Dear customer, ...");
        var notes = Path.Combine(_dir.Path, "notes");
        _fake.Reply = Answer;
        _host.Notifications.InteractiveAnswer = new NotificationResponse("Leave it", null, false);

        var r = await Run(file, notes);

        Assert.True(File.Exists(file));
        var written = Assert.Single(T.Paths(r));
        Assert.StartsWith(notes, written);
        Assert.Contains("Letter from the bank.", File.ReadAllText(written));
        Assert.Single(_host.Notifications.InteractiveCalls);
        Assert.False(Directory.Exists(Path.Combine(_dir.Path, "in", "Bank")));
    }

    [Fact]
    public async Task A_second_run_never_overwrites_the_first_notes_file()
    {
        var file = _dir.File("in\\scan.txt", "x");
        var notes = Path.Combine(_dir.Path, "notes");
        _fake.Reply = Answer;
        _host.Notifications.InteractiveAnswer = new NotificationResponse("Leave it", null, false);
        var first = Assert.Single(T.Paths(await Run(file, notes)));
        File.WriteAllText(first, "keep me");
        var second = Assert.Single(T.Paths(await Run(file, notes)));
        Assert.NotEqual(first, second);
        Assert.Equal("keep me", File.ReadAllText(first));
    }

    [Fact]
    public async Task Approving_the_notification_moves_the_file_inside_its_own_folder()
    {
        var file = _dir.File("in\\scan.txt", "Dear customer");
        _fake.Reply = Answer;
        _host.Notifications.InteractiveAnswer = new NotificationResponse("Do it", null, false);

        var r = await Run(file, Path.Combine(_dir.Path, "notes"));

        var moved = Path.Combine(_dir.Path, "in", "Bank", "Bank letter.txt");
        Assert.True(File.Exists(moved));
        Assert.False(File.Exists(file));
        Assert.Contains(moved, T.Paths(r));
        Assert.Equal("Dear customer", File.ReadAllText(moved));
    }

    [Fact]
    public async Task A_dismissed_or_timed_out_notification_means_no()
    {
        var file = _dir.File("in\\scan.txt", "x");
        _fake.Reply = Answer;
        _host.Notifications.InteractiveAnswer = new NotificationResponse(null, null, true);
        await Run(file, Path.Combine(_dir.Path, "notes"));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task Without_asking_moves_straight_away_and_never_replaces_an_existing_file()
    {
        var file = _dir.File("in\\scan.txt", "new one");
        _dir.File("in\\Bank\\Bank letter.txt", "already here");
        _fake.Reply = Answer;

        await Run(file, Path.Combine(_dir.Path, "notes"), ("applyWithoutAsking", ParamValue.Bool(true)));

        Assert.Empty(_host.Notifications.InteractiveCalls);
        Assert.Equal("already here", File.ReadAllText(Path.Combine(_dir.Path, "in", "Bank", "Bank letter.txt")));
        Assert.Equal("new one", File.ReadAllText(Path.Combine(_dir.Path, "in", "Bank", "Bank letter (2).txt")));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task A_file_saved_anew_while_it_moves_to_another_drive_is_kept_and_not_recorded_as_moved()
    {
        var file = _dir.File("in\\scan.txt", "v1");
        _fake.Reply = Answer;
        var input = ContentValue.Files(new[] { file });
        var action = new AskAiAboutFileAction();
        var said = new WatchObserver();
        var step = ActionInstance.Create(action.Descriptor.Id, ("instruction", ParamValue.Text("name it")),
            ("notesFolder", ParamValue.File(Path.Combine(_dir.Path, "notes"))), ("applyWithoutAsking", ParamValue.Bool(true)));
        var ctx = new ActionContext(new RunScope(_host.Services, "Test Shortcut", input, new RunOptions { Observer = said }), step, action.Descriptor, input);
        Transfer.TestOtherDrive.Value = true;
        Transfer.TestBeforeRemoving.Value = p => { File.Move(p, p + ".bak"); File.WriteAllText(p, "v2"); };
        try { await action.RunAsync(ctx); }
        finally { Transfer.TestOtherDrive.Value = null; Transfer.TestBeforeRemoving.Value = null; }

        Assert.Contains(said.Progress, m => m.StartsWith("Copied", StringComparison.Ordinal));
        Assert.DoesNotContain(said.Progress, m => m.StartsWith("Moved", StringComparison.Ordinal));
        Assert.Equal("v2", File.ReadAllText(file));
        Assert.Equal("v1", File.ReadAllText(Path.Combine(_dir.Path, "in", "Bank", "Bank letter.txt")));
        ctx.Journal.Seal();
        Assert.DoesNotContain(ctx.Journal.Store.Read(ctx.Journal.RunId)!.Changes, c => c.Kind == FileChangeKind.Moved);
    }

    [Fact]
    public async Task A_file_that_is_still_being_written_is_skipped()
    {
        var file = _dir.File("in\\big.txt", "partial");
        _fake.Reply = Answer;
        using var writer = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.Read);
        var r = await Run(file, Path.Combine(_dir.Path, "notes"));
        Assert.Empty(T.Paths(r));
        Assert.Null(_fake.LastRequest);
    }

    [Fact]
    public async Task More_files_than_one_run_takes_are_refused_up_front_and_nothing_is_asked_or_changed()
    {
        var files = Enumerable.Range(0, AiFileWatch.MaxFilesPerRun + 3).Select(i => _dir.File($"in\\f{i}.txt", "x")).ToArray();
        _fake.Reply = "{\"summary\":\"s\",\"note\":\"n\"}";
        var ex = await Assert.ThrowsAsync<ActionException>(() => T.Run(_host, new AskAiAboutFileAction(), ContentValue.Files(files),
            ("instruction", (ParamValue)ParamValue.Text("summarise")), ("notesFolder", (ParamValue)ParamValue.File(Path.Combine(_dir.Path, "notes")))));
        Assert.Contains("up to 5 files at a time", ex.Message);
        Assert.Contains("When a file arrives", ex.Message);
        Assert.Null(_fake.LastRequest);
        Assert.False(Directory.Exists(Path.Combine(_dir.Path, "notes")));
    }

    [Fact]
    public async Task A_failed_move_does_not_drop_the_rest_and_the_notes_already_made_are_still_reported()
    {
        var first = _dir.File("in\\a.txt", "x");
        var second = _dir.File("in\\b.txt", "y");
        _dir.File("in\\Bank", "a file squatting on the folder name, so every move fails");
        _fake.Reply = Answer;
        var r = await T.Run(_host, new AskAiAboutFileAction(), ContentValue.Files(new[] { first, second }),
            ("instruction", (ParamValue)ParamValue.Text("name it")), ("notesFolder", (ParamValue)ParamValue.File(Path.Combine(_dir.Path, "notes"))),
            ("applyWithoutAsking", ParamValue.Bool(true)));
        var made = T.Paths(r);
        Assert.Equal(2, made.Length);
        Assert.Contains(made, p => p.Contains("a - AI notes"));
        Assert.Contains(made, p => p.Contains("b - AI notes"));
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
    }

    [Fact]
    public async Task The_target_name_is_worked_out_again_after_the_approval_wait()
    {
        var file = _dir.File("in\\scan.txt", "mine");
        _fake.Reply = Answer;
        _host.Notifications.InteractiveAnswer = new NotificationResponse("Do it", null, false);
        // While the person decides, another file takes the proposed name.
        _host.Notifications.WhileAsking = () => _dir.File("in\\Bank\\Bank letter.txt", "someone else's");
        await Run(file, Path.Combine(_dir.Path, "notes"));
        Assert.Equal("someone else's", File.ReadAllText(Path.Combine(_dir.Path, "in", "Bank", "Bank letter.txt")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(_dir.Path, "in", "Bank", "Bank letter (2).txt")));
    }

    [Fact]
    public async Task A_file_that_is_a_link_is_never_read_or_moved()
    {
        var target = _dir.File("elsewhere\\secret.txt", "secret");
        var link = Path.Combine(_dir.Path, "in", "link.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        try { File.CreateSymbolicLink(link, target); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        _fake.Reply = Answer;
        var r = await Run(link, Path.Combine(_dir.Path, "notes"), ("applyWithoutAsking", ParamValue.Bool(true)));
        Assert.Empty(T.Paths(r));
        Assert.Null(_fake.LastRequest);
        Assert.Equal("secret", File.ReadAllText(target));
    }

    [Fact]
    public async Task A_suggested_folder_that_is_a_junction_is_refused_and_nothing_moves()
    {
        var file = _dir.File("in\\scan.txt", "x");
        var outside = Path.Combine(_dir.Path, "outside");
        Directory.CreateDirectory(outside);
        if (!TryJunction(Path.Combine(_dir.Path, "in", "Bank"), outside)) return;
        _fake.Reply = Answer;
        await Run(file, Path.Combine(_dir.Path, "notes"), ("applyWithoutAsking", ParamValue.Bool(true)));
        Assert.True(File.Exists(file));
        Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    internal static bool TryJunction(string link, string target)
    {
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
        p!.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0 && Directory.Exists(link);
    }
}
