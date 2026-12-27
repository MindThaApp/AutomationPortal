using System.Text.Json;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;
using static AutomationPortal.Core.Tests.ExternalRunRequestTests;

namespace AutomationPortal.Core.Tests;

public class ExternalRunHardeningTests
{
    // ---- --run tokens ----------------------------------------------------------------------

    private static readonly string Explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    [Fact]
    public void A_launch_token_is_valid_only_for_its_shortcut_entry_kind_and_this_install()
    {
        var secrets = new InMemorySecretStore();
        var tokens = new LaunchTokens(secrets);
        var id = Guid.NewGuid();
        var token = tokens.For(id, "desktop");

        Assert.Matches("^[0-9a-f]{32}$", token);
        Assert.Equal("desktop", tokens.KindOf(id, token));
        Assert.Equal("desktop", new LaunchTokens(secrets).KindOf(id, token));   // the key is kept in the secret store
        Assert.Equal(LaunchTokens.EntryKinds.Count, LaunchTokens.EntryKinds.Select(k => tokens.For(id, k)).Distinct().Count());
        Assert.All(LaunchTokens.EntryKinds, k => Assert.Equal(k, tokens.KindOf(id, tokens.For(id, k))));
        Assert.Null(tokens.KindOf(Guid.NewGuid(), token));
        Assert.Null(tokens.KindOf(id, null));
        Assert.Null(tokens.KindOf(id, ""));
        Assert.Null(tokens.KindOf(id, token[..31] + (token[31] == '0' ? '1' : '0')));
        Assert.Null(new LaunchTokens(new InMemorySecretStore()).KindOf(id, token));   // another install
        Assert.Throws<ArgumentException>(() => tokens.For(id, "script"));

        // A token in the old format (no entry kind) no longer counts.
        var key = Convert.FromBase64String(secrets.Get(LaunchTokens.SecretName)!);
        var old = Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(key, System.Text.Encoding.UTF8.GetBytes("run:" + id.ToString("D"))))[..32].ToLowerInvariant();
        Assert.Null(tokens.KindOf(id, old));
    }

    [Fact]
    public void Input_and_files_rules_decide_whether_a_token_counts()
    {
        var tokens = new LaunchTokens(new InMemorySecretStore());
        var id = Guid.NewGuid();
        foreach (var kind in LaunchTokens.EntryKinds)
        {
            var t = tokens.For(id, kind);
            Assert.True(tokens.Accepts(id, t, hasInput: false, hasFiles: false, Explorer));
            Assert.False(tokens.Accepts(id, t, hasInput: true, hasFiles: false, Explorer));   // entries never write --input
            Assert.Equal(kind is "sendto" or "verb", tokens.Accepts(id, t, hasInput: false, hasFiles: true, Explorer));
        }
    }

    [Fact]
    public void A_token_counts_only_when_explorer_started_the_launch()
    {
        var tokens = new LaunchTokens(new InMemorySecretStore());
        var id = Guid.NewGuid();
        var t = tokens.For(id, "sendto");
        Assert.True(tokens.Accepts(id, t, false, true, Explorer.ToUpperInvariant()));
        Assert.False(tokens.Accepts(id, t, false, true, null));   // lookup failed: fails closed
        Assert.False(tokens.Accepts(id, t, false, true, ""));
        Assert.False(tokens.Accepts(id, t, false, true, @"C:\Users\me\Downloads\explorer.exe"));
        Assert.False(tokens.Accepts(id, t, false, true, @"C:\Windows\System32\cmd.exe"));
        Assert.False(LaunchTokens.IsExplorer("not a path\0"));

        // The test host is started by the test runner, not Explorer, so its own launch would not count.
        Assert.False(LaunchTokens.IsExplorer(PipeClients.ParentImageOf(Environment.ProcessId)));
        Assert.Null(PipeClients.ParentImageOf(-5));
        Assert.True(PipeClients.ParentProcessIdOf(Environment.ProcessId) > 0);
    }

    [Fact]
    public void Run_arguments_carry_the_token_but_a_link_never_does()
    {
        var launch = LaunchArguments.Parse(new[] { "--run", "abc", "--token", "0123", "--files", @"C:\a.txt" });
        Assert.Equal("0123", launch.Token);
        Assert.Equal(new[] { @"C:\a.txt" }, launch.Files);
        Assert.Null(LaunchArguments.Parse(new[] { "automationportal://run?name=x", "--token", "0123" }).Token);
    }

    [Fact]
    public async Task A_run_without_a_valid_token_goes_through_the_request_sheet()
    {
        var rig = new Rig();
        var tidy = rig.Add("Tidy", "test.change");
        var notes = rig.Add("Notes", "content.text");
        var cmds = rig.Commands();

        Assert.Null(await cmds.GateLaunchAsync(tidy, null, new[] { @"C:\a.txt" }, validToken: true, default));
        Assert.Empty(rig.Asked);

        Assert.Null(await cmds.GateLaunchAsync(tidy, null, new[] { @"C:\a.txt" }, validToken: false, default));
        var p = Assert.Single(rig.Asked);
        Assert.Equal("Another program", p.CallerName);
        Assert.False(p.CanRemember);
        Assert.Equal(new[] { @"C:\a.txt" }, p.Files);

        rig.Answer = (_, _) => Task.FromResult(CallerDecision.DontRun);
        Assert.Equal(CliExit.Declined, (await cmds.GateLaunchAsync(tidy, null, Array.Empty<string>(), validToken: false, default))!.ExitCode);

        // Old entries without a token still work for a shortcut that changes nothing.
        Assert.Null(await cmds.GateLaunchAsync(notes, null, Array.Empty<string>(), validToken: false, default));
        Assert.Equal(2, rig.Asked.Count);

        Assert.Equal(new[] { ("shell entry", "ran"), ("launch", "allowed"), ("launch", "declined"), ("launch", "ran") }, rig.Log.Select(l => (l.Via, l.Outcome)));
        Assert.Contains("(launch)", rig.Log[1].Describe());
    }

    [Fact]
    public void Only_automation_portal_and_ap_from_the_app_folder_may_send_a_launch()
    {
        var folder = @"C:\Program Files\AutomationPortal";
        Assert.True(PipeClients.IsOwnLauncher(@"C:\Program Files\AutomationPortal\AutomationPortal.exe", folder));
        Assert.True(PipeClients.IsOwnLauncher(@"c:\program files\automationportal\AP.EXE", folder + "\\"));
        Assert.False(PipeClients.IsOwnLauncher(@"C:\Users\me\Downloads\ap.exe", folder));
        Assert.False(PipeClients.IsOwnLauncher(@"C:\Program Files\AutomationPortal\other.exe", folder));
        Assert.False(PipeClients.IsOwnLauncher(null, folder));
        Assert.True(PipeClients.ImagePathOf(Environment.ProcessId) is { } self && File.Exists(self));
    }

    // ---- at most two waiting requests in all ------------------------------------------------

    [Fact]
    public async Task At_most_two_requests_wait_at_once_from_all_callers()
    {
        var rig = new Rig();
        var gate = new TaskCompletionSource<CallerDecision>();
        rig.Answer = (_, _) => gate.Task;
        rig.Add("Tidy", "test.change");
        var cmds = rig.Commands();

        var a = cmds.ExecuteAsync(Run("Tidy", new CallerInfo { App = "One", Kind = "ai" }), default);
        var b = cmds.ExecuteAsync(Run("Tidy", new CallerInfo { App = "Two", Kind = "ai" }), default);
        await Task.Delay(100);
        var c = await cmds.ExecuteAsync(Run("Tidy", new CallerInfo { App = "Three", Kind = "ai" }, json: true), default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(CliExit.Declined, c.ExitCode);
        Assert.Contains("2 requests are already waiting", c.Message);
        using (var doc = JsonDocument.Parse(c.Output!)) Assert.Equal("busy", doc.RootElement.GetProperty("status").GetString());
        Assert.Contains(rig.Log, l => l.Outcome == "busy" && l.Caller == "Three");

        gate.SetResult(CallerDecision.AllowOnce);
        Assert.Equal(CliExit.Ok, (await a.WaitAsync(TimeSpan.FromSeconds(5))).ExitCode);
        Assert.Equal(CliExit.Ok, (await b.WaitAsync(TimeSpan.FromSeconds(5))).ExitCode);
        Assert.Equal(CliExit.Ok, (await cmds.ExecuteAsync(Run("Tidy", new CallerInfo { App = "Three", Kind = "ai" }), default)).ExitCode);
    }

    // ---- a name that doesn't match the caller id -------------------------------------------

    [Fact]
    public async Task A_name_that_is_not_the_caller_ids_name_is_shown_as_unverified_and_never_remembered()
    {
        var rig = new Rig();
        rig.Add("Tidy", "test.change");
        var cmds = rig.Commands();

        await cmds.ExecuteAsync(Run("Tidy", new CallerInfo { App = "Files Portal" }, source: "x"), default);
        await cmds.ExecuteAsync(Run("Tidy", new CallerInfo { App = "files portal" }, source: "filesportal"), default);
        await cmds.ExecuteAsync(Run("Tidy", source: "filesportal"), default);

        Assert.Equal("Files Portal (unverified), id x", rig.Asked[0].CallerName);
        Assert.False(rig.Asked[0].CanRemember);
        Assert.Equal("files portal", rig.Asked[1].CallerName);
        Assert.True(rig.Asked[1].CanRemember);
        Assert.Equal("Files Portal", rig.Asked[2].CallerName);
        Assert.True(rig.Asked[2].CanRemember);
    }

    // ---- ap.exe and Always allow ----------------------------------------------------------

    [Fact]
    public async Task Requests_through_ap_ignore_always_allow_and_are_never_remembered()
    {
        var rig = new Rig();
        var tidy = rig.Add("Tidy", "test.change");
        rig.Settings.Current.AllowedCallerShortcuts = new() { CallerConsent.PairKey("filesportal", tidy.Id) };
        rig.Settings.Current.TrustedStepHashes = new() { [CallerConsent.PairKey("filesportal", tidy.Id)] = LinkPolicy.StepsHash(tidy) };
        rig.Settings.Current.AllowedCallerPrograms = new() { [CallerConsent.PairKey("filesportal", tidy.Id)] = "package:Files" };
        var cmds = new ShortcutCommands(rig.Library, (s, _, _, _) => Task.FromResult<RunResult?>(new RunResult { Status = RunStatus.Succeeded }))
        {
            Actions = Registry, ClientProgram = _ => "package:Files", ClientImagePath = pid => pid == 42 ? @"C:\Program Files\AutomationPortal\ap.exe" : @"C:\Program Files\FilesPortal\FilesPortal.exe",
            Consent = new CallerConsent(rig.Settings, (p, _) => { rig.Asked.Add(p); return Task.FromResult(CallerDecision.AlwaysAllow); }),
        };

        // Straight over the pipe from the app itself: the earlier answer counts.
        await cmds.ExecuteAsync(new PipeRequest { Kind = "run", Name = "Tidy", Wait = true, Source = "filesportal", Ask = true, ClientProcessId = 7 }, default);
        Assert.Empty(rig.Asked);

        // Through ap.exe (ap run --from filesportal), or ap's own "cli": asked every time, and "Don't ask again" isn't offered.
        await cmds.ExecuteAsync(new PipeRequest { Kind = "run", Name = "Tidy", Wait = true, Source = "filesportal", Ask = true, ClientProcessId = 42 }, default);
        await cmds.ExecuteAsync(new PipeRequest { Kind = "run", Name = "Tidy", Wait = true, Source = "cli", ClientProcessId = 7 }, default);
        Assert.Equal(2, rig.Asked.Count);
        Assert.All(rig.Asked, p => { Assert.True(p.IgnoreAlwaysAllow); Assert.False(p.CanRemember); });
        Assert.Single(rig.Settings.Current.AllowedCallerShortcuts!);
    }

    [Fact]
    public async Task Dont_ask_again_holds_only_for_the_program_it_was_given_to()
    {
        var rig = new Rig();
        rig.Add("Tidy", "test.change");
        var cmds = new ShortcutCommands(rig.Library, (_, _, _, _) => Task.FromResult<RunResult?>(new RunResult { Status = RunStatus.Succeeded }))
        {
            Actions = Registry, ClientImagePath = _ => null, ClientProgram = pid => pid switch { 7 => "package:Files", 8 => @"C:\Temp\other.exe", _ => null },
            Consent = new CallerConsent(rig.Settings, (p, _) => { rig.Asked.Add(p); return Task.FromResult(p.Program == "package:Files" ? CallerDecision.AlwaysAllow : CallerDecision.DontRun); }),
        };
        async Task<int> Ask(int pid) => (await cmds.ExecuteAsync(new PipeRequest { Kind = "run", Name = "Tidy", Wait = true, Source = "filesportal", Ask = true, ClientProcessId = pid }, default)).ExitCode;

        Assert.Equal(CliExit.Ok, await Ask(7));
        Assert.Equal(CliExit.Ok, await Ask(7));
        Assert.Single(rig.Asked);
        Assert.Equal(CliExit.Declined, await Ask(8));    // another program that gives the same name
        Assert.Equal(CliExit.Declined, await Ask(9));    // one that can't be read
        Assert.Equal(CliExit.Declined, await Ask(0));
        Assert.Equal(4, rig.Asked.Count);
        Assert.False(rig.Asked[3].CanRemember);

        // An answer from an earlier version names no program, so it is asked once more.
        rig.Settings.Current.AllowedCallerPrograms = new();
        await Ask(7);
        Assert.Equal(5, rig.Asked.Count);
    }

    [Fact]
    public void Callers_allowed_for_every_shortcut_become_one_entry_per_shortcut()
    {
        var settings = new InMemorySettingsStore();
        settings.Current.AllowedCallers = new() { "filesportal", "Bad Id" };
        var a = new ShortcutBuilder("A").Build();
        var b = new ShortcutBuilder("B").Build();

        Assert.Equal(1, CallerConsent.MigrateWholeCallers(settings, new[] { a, b }));
        Assert.Empty(settings.Current.AllowedCallers);
        Assert.Equal(new[] { CallerConsent.PairKey("filesportal", a.Id), CallerConsent.PairKey("filesportal", b.Id) }, settings.Current.AllowedCallerShortcuts);
        Assert.Equal(LinkPolicy.StepsHash(a), settings.Current.TrustedStepHashes![CallerConsent.PairKey("filesportal", a.Id)]);

        var consent = new CallerConsent(settings, (_, _) => Task.FromResult(CallerDecision.DontRun));
        Assert.True(consent.IsAlwaysAllowed(new CallerPrompt("filesportal", "A", Array.Empty<string>(), false) { ShortcutId = a.Id, StepsHash = LinkPolicy.StepsHash(a) }));
        Assert.False(consent.IsAlwaysAllowed(new CallerPrompt("filesportal", "New", Array.Empty<string>(), false) { ShortcutId = Guid.NewGuid() }));
        Assert.Equal(0, CallerConsent.MigrateWholeCallers(settings, new[] { a, b }));
    }

    // ---- hosted runs for an AI caller -----------------------------------------------------

    [Fact]
    public async Task A_hosted_ai_run_is_asked_with_its_real_input_also_in_preview()
    {
        using var host = new TestHost();
        host.Registry.Register(new CountingChangeAction());
        var b = new ShortcutBuilder("Tidy");
        b.Add("test.change");
        var s = b.Build();
        var input = ContentValue.Concat(ContentValue.Text("sort by date"), ContentValue.Files(new[] { @"C:\Users\me\a.txt", @"C:\Users\me\b.txt" }));

        host.UI.Enqueue(false);
        var r = await host.Runner.RunAsync(s, input, new RunOptions { Caller = Ai });
        Assert.Equal(RunStatus.Cancelled, r.Status);
        var shown = host.UI.Prompts.Last();
        Assert.Contains(@"C:\Users\me\a.txt", shown);
        Assert.Contains(@"C:\Users\me\b.txt", shown);
        Assert.Contains("sort by date", shown);
        Assert.Contains("on 2 items", shown);

        host.UI.Enqueue(false);
        var calls = host.UI.Calls.Count;
        await host.Runner.RunAsync(s, input, new RunOptions { Caller = Ai, Preview = new FileChangePlan() });
        Assert.Equal(calls + 1, host.UI.Calls.Count);   // a preview for an AI caller is asked about too
    }

    // ---- hidden characters ------------------------------------------------------------------

    [Theory]
    [InlineData("C:\\x\\photo\u202Etxt.exe")]
    [InlineData("C:\\x\\a.txt\nC:\\Windows\\b.txt")]
    [InlineData("C:\\x\\zero\u200Bwidth.txt")]
    public async Task Paths_with_control_or_format_characters_are_refused(string path)
    {
        var rig = new Rig();
        rig.Add("Tidy", "test.change");
        rig.Add("Notes", "content.text");
        var cmds = rig.Commands();
        foreach (var name in new[] { "Tidy", "Notes" })
        {
            var r = await cmds.ExecuteAsync(Run(name, Ai, files: new[] { @"C:\ok.txt", path }), default);
            Assert.Equal(CliExit.Usage, r.ExitCode);
            Assert.Contains("Item 2", r.Message);
        }
        Assert.Equal(CliExit.Usage, (await cmds.ExecuteAsync(new PipeRequest { Kind = "preview", Name = "Tidy", Files = new[] { path } }, default)).ExitCode);
        Assert.Equal(CliExit.Usage, (await cmds.GateLaunchAsync(rig.Library.FindByName("Tidy")!, null, new[] { path }, false, default))!.ExitCode);
        Assert.Empty(rig.Asked);
        Assert.Empty(rig.Runs);
        Assert.All(rig.Log, l => Assert.Equal("blocked", l.Outcome));
    }

    [Fact]
    public async Task Format_characters_are_taken_out_of_the_text_on_the_sheet()
    {
        var rig = new Rig();
        rig.Add("Tidy", "test.change");
        await rig.Commands().ExecuteAsync(new PipeRequest { Kind = "run", Name = "Tidy", Wait = true, Input = "rename to \u202Eexe.txt\nnext line" }, default);
        Assert.Equal("rename to exe.txt\nnext line", Assert.Single(rig.Asked).InputText);
    }

    // ---- log lines ------------------------------------------------------------------------

    [Fact]
    public async Task Names_and_sources_are_cleaned_before_they_are_logged()
    {
        var rig = new Rig();
        var cmds = rig.Commands();
        await cmds.ExecuteAsync(new PipeRequest
        {
            Kind = "run", Name = "Nope\r\n2026-01-01 Run request (pipe) from Files Portal: \"Tidy\": allowed‮", Wait = true,
            Source = "x\nforged", Caller = new CallerInfo { App = "A\u0007pp", Kind = "a\ni" },
        }, default);
        var entry = Assert.Single(rig.Log);
        var line = entry.Describe();
        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain('\r', line);
        Assert.DoesNotContain('‮', line);
        Assert.DoesNotContain('\u0007', line);
        Assert.Equal("x forged", entry.Source);
        Assert.Equal("App", entry.Caller);
        Assert.StartsWith("Nope 2026-01-01", entry.Shortcut);
        Assert.Equal("notFound", entry.Outcome);
    }

    // ---- events ---------------------------------------------------------------------------

    [Fact]
    public async Task Events_allow_a_burst_of_five_per_source_then_one_a_second_and_are_logged()
    {
        var now = new DateTimeOffset(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);
        var published = new List<string>();
        var log = new List<string>();
        var cmds = new ShortcutCommands(new InMemoryShortcutLibrary(), (_, _, _, _) => Task.FromResult<RunResult?>(null))
        {
            PublishEvent = e => published.Add(e.Name), LogEvent = log.Add, Clock = () => now,
        };
        PipeRequest Ev(string source) => new() { Kind = "event", Name = "deskpal.focus.on", Source = source };

        for (var i = 0; i < 5; i++) Assert.Equal(CliExit.Ok, (await cmds.ExecuteAsync(Ev("deskpal"), default)).ExitCode);   // back-to-back events are fine
        var fast = await cmds.ExecuteAsync(Ev("deskpal"), default);
        Assert.Equal(CliExit.Declined, fast.ExitCode);
        Assert.Contains("too many events", fast.Message);
        Assert.Equal(CliExit.Ok, (await cmds.ExecuteAsync(Ev("filesportal"), default)).ExitCode);   // another source isn't held up
        now = now.AddSeconds(1);
        Assert.Equal(CliExit.Ok, (await cmds.ExecuteAsync(Ev("deskpal"), default)).ExitCode);
        Assert.Equal(CliExit.Declined, (await cmds.ExecuteAsync(Ev("deskpal"), default)).ExitCode);
        Assert.Equal(CliExit.Usage, (await cmds.ExecuteAsync(new PipeRequest { Kind = "event", Name = "Bad Name\n", Source = "x" }, default)).ExitCode);

        Assert.Equal(7, published.Count);
        var outcomes = log.Select(l => l[(l.LastIndexOf(": ", StringComparison.Ordinal) + 2)..]).ToList();
        Assert.Equal(Enumerable.Repeat("accepted", 5).Concat(new[] { "rateLimited", "accepted", "accepted", "rateLimited", "invalid" }), outcomes);
        Assert.All(log, l => Assert.DoesNotContain('\n', l));
    }

    [Fact]
    public void Rate_buckets_refill_over_time_and_never_exceed_the_burst()
    {
        var t = new DateTimeOffset(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);
        var b = new RateBuckets(5, 1, 10);
        for (var i = 0; i < 5; i++) Assert.True(b.TryTake("a", t));
        Assert.False(b.TryTake("a", t));
        Assert.False(b.TryTake("a", t.AddMilliseconds(900)));
        Assert.True(b.TryTake("a", t.AddSeconds(1)));
        Assert.False(b.TryTake("a", t.AddSeconds(1)));
        Assert.True(b.TryTake("a", t.AddSeconds(3)));
        Assert.True(b.TryTake("a", t.AddSeconds(3)));
        Assert.False(b.TryTake("a", t.AddSeconds(3)));
        // A long pause refills to the burst, not beyond.
        var later = t.AddHours(1);
        for (var i = 0; i < 5; i++) Assert.True(b.TryTake("a", later));
        Assert.False(b.TryTake("a", later));
    }

    [Fact]
    public void A_flood_of_new_sources_does_not_reset_a_source_that_is_held_back()
    {
        var t = new DateTimeOffset(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);
        var b = new RateBuckets(5, 1, 10);
        for (var i = 0; i < 5; i++) b.TryTake("noisy", t);
        Assert.False(b.TryTake("noisy", t));

        // 100 new names, each used once, while "noisy" is the least recently used: buckets with tokens left go, "noisy" stays.
        for (var i = 0; i < 100; i++) b.TryTake("new" + i, t);
        Assert.True(b.Contains("noisy"));
        Assert.Equal(10, b.Count);
        Assert.False(b.TryTake("noisy", t));

        // When every other bucket is in use too, the least recently used one goes.
        var c = new RateBuckets(1, 1, 2);
        Assert.True(c.TryTake("x", t));
        Assert.True(c.TryTake("y", t));
        Assert.True(c.TryTake("z", t));
        Assert.False(c.Contains("x"));
        Assert.True(c.Contains("y"));
    }

    [Fact]
    public async Task At_most_two_events_are_handed_over_at_once()
    {
        using var inside = new SemaphoreSlim(0);
        using var release = new ManualResetEventSlim();
        var log = new List<string>();
        var cmds = new ShortcutCommands(new InMemoryShortcutLibrary(), (_, _, _, _) => Task.FromResult<RunResult?>(null))
        {
            PublishEvent = _ => { inside.Release(); release.Wait(TimeSpan.FromSeconds(5)); }, LogEvent = l => { lock (log) log.Add(l); },
        };
        PipeRequest Ev(string source) => new() { Kind = "event", Name = "deskpal.focus.on", Source = source };

        var a = Task.Run(() => cmds.ExecuteAsync(Ev("one"), default));
        var b = Task.Run(() => cmds.ExecuteAsync(Ev("two"), default));
        Assert.True(await inside.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(await inside.WaitAsync(TimeSpan.FromSeconds(5)));
        var c = await cmds.ExecuteAsync(Ev("three"), default);
        Assert.Equal(CliExit.Declined, c.ExitCode);
        Assert.Contains("still handling other events", c.Message);
        release.Set();
        Assert.Equal(CliExit.Ok, (await a).ExitCode);
        Assert.Equal(CliExit.Ok, (await b).ExitCode);
        Assert.Contains(log, l => l.EndsWith(": busy", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Hosted_file_paths_on_the_sheet_are_cleaned()
    {
        using var host = new TestHost();
        host.Registry.Register(new CountingChangeAction());
        var b = new ShortcutBuilder("Tidy");
        b.Add("test.change");
        host.UI.Enqueue(false);
        await host.Runner.RunAsync(b.Build(), ContentValue.Files(new[] { "C:\\x\\photo\u202Etxt.exe", "C:\\x\\a.txt\nC:\\Windows\\b.txt", @"C:\x\plain.txt" }),
            new RunOptions { Caller = Ai });
        var shown = host.UI.Prompts.Last();
        Assert.DoesNotContain('\u202E', shown);
        Assert.Contains(@"C:\x\phototxt.exe (has hidden characters)", shown);
        Assert.Contains(@"C:\x\a.txt C:\Windows\b.txt (has hidden characters)", shown);
        Assert.Contains(@"C:\x\plain.txt" + "\n", shown);
    }

    [Fact]
    public void The_client_process_id_can_not_be_set_by_the_request()
    {
        var r = JsonSerializer.Deserialize<PipeRequest>("{\"kind\":\"launch\",\"clientProcessId\":4}", new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(0, r.ClientProcessId);
    }
}
