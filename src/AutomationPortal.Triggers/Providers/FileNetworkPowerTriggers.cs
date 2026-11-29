using AutomationPortal.Core;

namespace AutomationPortal.Triggers;

public sealed class FileChangedTrigger : TriggerProvider, IFileWatchTrigger
{
    private static readonly TriggerDescriptor D = new()
    {
        Id = "file.changed", Title = "When files change in a folder", Category = TP.CatFiles, Icon = "FolderArrowRight24",
        Summary = "When files are {events} in {folder}",
        Description = "Runs when files are added, changed or removed in a folder. Files that are still downloading are ignored, Automation Portal waits until each file has finished arriving, and a burst of files becomes one run with all of them.",
        OutputKind = ContentKind.File, OutputDescription = "The files that were added, changed or removed",
        Parameters = new[]
        {
            new ParameterDescriptor { Key = "events", Label = "Files that are", Type = ParamType.List, AllowVariables = false, AllowAskEachTime = false,
                Choices = new Choice[] { new("added", "added"), new("changed", "changed"), new("removed", "removed") }, Default = ParamValue.List("added") },
            new ParameterDescriptor { Key = "folder", Label = "Folder", Type = ParamType.Folder, Required = true, AllowVariables = false, AllowAskEachTime = false },
            ParameterDescriptor.ChoiceOf("kind", "Only", "any", FileMatchFilter.KindChoices.ToArray()),
            ParameterDescriptor.Text("extensions", "Only these file types", null, "pdf, docx, jpg") with { AllowVariables = false, AllowAskEachTime = false },
            ParameterDescriptor.Bool("subfolders", "Include subfolders"),
            ParameterDescriptor.Number("wait", "Group files that arrive within (seconds)", 3, 1, 60),
        },
    };
    public override TriggerDescriptor Descriptor => D;

    public override IDisposable Start(TriggerConfig config, ITriggerSink sink)
    {
        var events = config.GetStrings("events").Select(e => e.ToLowerInvariant()).ToHashSet();
        if (events.Count == 0) events.Add("added");
        return StartWatching(config, sink, events, TimeSpan.Zero);
    }

    /// <summary>The folder watcher the folder triggers share. <paramref name="minGap"/> is the least time between two runs (zero: no extra throttle).</summary>
    internal static IDisposable StartWatching(TriggerConfig config, ITriggerSink sink, HashSet<string> events, TimeSpan minGap, int maxFilesPerFire = FolderChangeBatcher.MaxBatch)
    {
        var folder = config.GetFolder("folder");
        if (folder is null) { sink.ReportProblem("Choose a folder to watch."); return new DisposableAction(() => { }); }
        var kind = config.GetChoice("kind", "any");
        var extensions = FileMatchFilter.ParseExtensions(config.GetString("extensions"));
        var wait = TimeSpan.FromSeconds(Math.Clamp(config.GetNumber("wait", 3), 1, 60));
        var subfolders = config.GetBool("subfolders");
        var folderName = Path.GetFileName(folder.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : folder;

        var batcher = new FolderChangeBatcher(wait, new DiskFileProbe(), p => FileMatchFilter.Accepts(p, kind, extensions), maxPerBatch: maxFilesPerFire);
        var handler = new FolderTriggerEvents(batcher, sink, events, folderName, wait, minGap);
        var gate = new object();
        FileSystemWatcher? watcher = null;

        void Attach()
        {
            lock (gate)
            {
                if (watcher is not null) return;
                if (!Directory.Exists(folder)) { sink.ReportProblem($"Couldn't find the folder \"{folder}\". Automation Portal will start watching as soon as it exists."); return; }
                try
                {
                    var w = new FileSystemWatcher(folder)
                    {
                        IncludeSubdirectories = subfolders, InternalBufferSize = 64 * 1024,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    };
                    w.Created += (_, e) => handler.OnCreated(e.FullPath);
                    w.Changed += (_, e) => handler.OnChanged(e.FullPath);
                    w.Deleted += (_, e) => handler.OnDeleted(e.FullPath);
                    w.Renamed += (_, e) => handler.OnRenamed(e.OldFullPath, e.FullPath);
                    w.Error += (_, e) => { TriggerLog.Write("Folder watcher error: " + e.GetException().Message); lock (gate) { watcher?.Dispose(); watcher = null; } };
                    w.EnableRaisingEvents = true;
                    watcher = w;
                    sink.ReportProblem(null);
                }
                catch (Exception ex)
                {
                    sink.ReportProblem($"Automation Portal can't watch \"{folder}\": {ex.Message}");
                }
            }
        }

        Attach();
        var timer = new Timer(_ =>
        {
            try
            {
                if (watcher is null) Attach();
                handler.Tick();
            }
            catch (Exception ex) { TriggerLog.Write("Folder trigger: " + ex.Message); }
        }, null, 500, 500);

        return new DisposableAction(() =>
        {
            timer.Dispose();
            lock (gate) { watcher?.Dispose(); watcher = null; }
        });
    }
}

/// <summary>
/// The folder trigger without the FileSystemWatcher: feeds file events to the batcher and fires finished batches.
/// While the automation is busy (including an Ask-first prompt), while its shortcut runs and shortly after, nothing fires:
/// events keep collecting in the batcher. When that window is over, the files the run itself made or moved into place (a renamed
/// file, a resized copy, a zip, a notes file), checked by their size and time so a new file with a reused name never counts, are
/// left out, so the automation can't trigger itself over and over; anything else that arrived meanwhile (more downloads, files
/// the user saved) still fires, once. A batch that is ready during the cooldown waits for it to end. Files a run makes without
/// recording them (a command's output) do fire again: the engine's runaway breaker pauses an automation that keeps running too often.
/// </summary>
internal sealed class FolderTriggerEvents
{
    private readonly FolderChangeBatcher _batcher;
    private readonly ITriggerSink _sink;
    private readonly HashSet<string> _events;
    private readonly string _folderName;
    private readonly TimeSpan _ownRunGrace;
    // Paths whose events arrived during the run window: only these are checked against what the run touched.
    private readonly HashSet<string> _duringRun = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    private readonly TimeSpan _minGap;
    private readonly Func<DateTime> _now;
    private DateTime? _lastFired;
    /// <summary>How many times a file the action left alone (still being written) is offered again.</summary>
    internal const int MaxRetries = FolderChangeBatcher.MaxRetries;

    public FolderTriggerEvents(FolderChangeBatcher batcher, ITriggerSink sink, HashSet<string> events, string folderName, TimeSpan wait,
        TimeSpan minGap = default, Func<DateTime>? now = null)
    {
        _minGap = minGap;
        _now = now ?? (() => DateTime.UtcNow);
        _batcher = batcher;
        _sink = sink;
        _events = events;
        _folderName = folderName;
        _ownRunGrace = wait + TimeSpan.FromSeconds(2);
        if (Window is { } window)
        {
            // The engine reports back what became of each file it was handed: left alone (offered again), never run (put back) or done.
            batcher.TrackDelivered = true;
            window.UseQueue(batcher);
        }
    }

    private ITriggerSinkRunWindow? Window => _sink as ITriggerSinkRunWindow;
    private bool FromOwnRun => Window?.IsOwnRunRecent(_ownRunGrace) == true;

    private void Note(string path)
    {
        var during = FromOwnRun;
        lock (_gate)
        {
            if (during) _duringRun.Add(path);
            else _duringRun.Remove(path); // the user touched it again after the run: that's their change
        }
    }

    // Noting and queueing happen under one lock, so Tick can't clear a path's note before its event is queued.
    public void OnCreated(string path) { lock (_gate) { Note(path); _batcher.OnCreated(path); } }
    public void OnChanged(string path) { lock (_gate) { Note(path); _batcher.OnChanged(path); } }
    public void OnDeleted(string path) { lock (_gate) { Note(path); _batcher.OnDeleted(path); } }
    public void OnRenamed(string oldPath, string newPath) { lock (_gate) { Note(oldPath); Note(newPath); _batcher.OnRenamed(oldPath, newPath); } }

    /// <summary>
    /// Once the run is over, what it made itself (notes written inside the watched tree, a renamed file) is taken out of the queue,
    /// so it can't start the automation again, however late its file events came.
    /// </summary>
    private void ForgetOwnOutput()
    {
        string[] seen;
        lock (_gate) seen = _duringRun.ToArray();
        foreach (var path in seen)
        {
            if (Window?.WasTouchedByOwnRun(path) != true) continue;
            lock (_gate) { _duringRun.Remove(path); _batcher.Forget(path); }
        }
    }

    /// <summary>Called a few times per second: fires the next finished batch, if any.</summary>
    public void Tick()
    {
        // Hold everything while the automation is busy (checking its conditions, asking first, running), during the run's grace
        // period and until the cooldown has passed: the batcher keeps collecting, one entry per path, and drops none.
        if (Window?.IsBusy() == true || FromOwnRun) return;
        ForgetOwnOutput();
        if (Window?.CooldownRemaining() > TimeSpan.Zero) return;
        // The trigger's own throttle: files that arrive meanwhile keep collecting in the batcher and go out together afterwards.
        if (_minGap > TimeSpan.Zero && _lastFired is { } last && _now() - last < _minGap) return;
        var batch = _batcher.Poll();
        TellNotices();
        if (batch is null)
        {
            // Nothing waits in the batcher, so no remembered path can come up again.
            lock (_gate) if (!_batcher.HasPending) _duringRun.Clear();
            return;
        }

        bool Keep(string path)
        {
            lock (_gate)
            {
                if (!_duringRun.Remove(path)) return true;
            }
            return Window?.WasTouchedByOwnRun(path) != true;
        }
        var added = batch.Added.Where(Keep).ToList();
        var changed = batch.Changed.Where(Keep).ToList();
        var removed = batch.Removed.Where(Keep).ToList();

        var paths = new List<string>();
        if (_events.Contains("added")) paths.AddRange(added);
        if (_events.Contains("changed")) paths.AddRange(changed);
        if (_events.Contains("removed")) paths.AddRange(removed);
        // What isn't handed over (the run's own output, kinds of change this trigger doesn't watch) leaves the queue now.
        var fired = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        var notFired = batch.All.Where(p => !fired.Contains(p)).ToList();
        if (notFired.Count > 0) _batcher.RunEnded(notFired, putBack: false);
        if (paths.Count == 0) return;
        _lastFired = _now();
        var verb = removed.Count > 0 && paths.Count == removed.Count ? "removed from" : added.Count > 0 && _events.Contains("added") ? "added to" : "changed in";
        _sink.Fire(ContentValue.Files(paths), paths.Count == 1 ? $"{Path.GetFileName(paths[0])} was {verb} {_folderName}" : $"{paths.Count} files were {verb} {_folderName}");
    }

    /// <summary>Files the queue left out, and files stuck for a long while, are named in the automation's activity.</summary>
    private void TellNotices()
    {
        if (Window is not { } window) { _batcher.TakeNotices(); return; }
        var t = _batcher.Times;
        foreach (var group in _batcher.TakeNotices().GroupBy(n => n.Kind))
        {
            var items = group.ToList();
            var count = items.Sum(n => n.Count);
            var one = count == 1 && items[0].Path is { } p ? Path.GetFileName(p) : null;
            var who = one ?? $"{count} files in {_folderName}";
            var (it, its) = one is null ? ("they", "them") : ("it", "it");
            var text = group.Key switch
            {
                QueueNoticeKind.LeftOut =>
                    $"{who} {(one is null ? "were" : "was")} left out: still being written after {Minutes(t.GiveUpAfter)} of checks. Save or copy {its} again to have {its} picked up.",
                QueueNoticeKind.LeftOutChanging =>
                    $"{who} {(one is null ? "were" : "was")} left out: {it} kept changing for {Minutes(t.ChangingGiveUpAfter)}. {(one is null ? "They are" : "It is")} picked up again after the next change, once settled.",
                QueueNoticeKind.OpenElsewhere =>
                    $"{who} {(one is null ? "are" : "is")} open in another app; {it}'ll be handled when {(one is null ? "they're" : "it's")} closed. Other files carry on meanwhile.",
                QueueNoticeKind.KeepsChanging =>
                    $"{who} {(one is null ? "keep" : "keeps")} changing; {it}'ll be handled once {it} {(one is null ? "settle" : "settles")}. Other files carry on meanwhile.",
                _ => $"{count} new file{(count == 1 ? " was" : "s were")} left out of {_folderName}: {_batcher.MaxQueued:N0} files were already waiting. Add {(count == 1 ? "it" : "them")} again once those are handled.",
            };
            window.NoteLeftOut(text);
        }

        static string Minutes(TimeSpan span)
        {
            var m = Math.Max(1, (int)Math.Round(span.TotalMinutes));
            return $"{m} minute{(m == 1 ? "" : "s")}";
        }
    }
}

/// <summary>
/// "When a file arrives in a folder": the calm version of the folder trigger, meant for steps that cost something (like asking an AI).
/// Only new files count, a file is passed on once it has stopped growing and nothing holds it open for writing, and runs are spaced out:
/// files that arrive in between wait and go out together in the next run.
/// </summary>
public sealed class FileArrivedTrigger : TriggerProvider, IFileWatchTrigger
{
    public const int DefaultGapMinutes = 2;
    public const int MaxGapMinutes = 120;
    /// <summary>The most files one run is handed. The rest wait and go out in later runs, so none is forgotten.</summary>
    public const int MaxFilesPerFire = 5;

    private static readonly TriggerDescriptor D = new()
    {
        Id = "file.arrived", Title = "When a file arrives in a folder", Category = TP.CatFiles, Icon = "FolderArrowRight24",
        Summary = "When a new file arrives in {folder}",
        Description = "Runs when a new file shows up in a folder. Files that are still being written or downloaded wait until they are finished (one still unfinished after 10 minutes of checks is left out, and its activity says so), and runs are spaced out so a flood of files never starts a flood of runs. Made for \"Ask AI about a new file\".",
        OutputKind = ContentKind.File, OutputDescription = "The new files",
        Parameters = new[]
        {
            new ParameterDescriptor { Key = "folder", Label = "Folder", Type = ParamType.Folder, Required = true, AllowVariables = false, AllowAskEachTime = false },
            ParameterDescriptor.ChoiceOf("kind", "Only", "any", FileMatchFilter.KindChoices.ToArray()),
            ParameterDescriptor.Text("extensions", "Only these file types", null, "pdf, docx, jpg") with { AllowVariables = false, AllowAskEachTime = false },
            ParameterDescriptor.Bool("subfolders", "Include subfolders"),
            ParameterDescriptor.Number("wait", "Wait until a file has stopped changing for (seconds)", 10, 3, 60),
            ParameterDescriptor.Number("gap", "At most one run every (minutes)", DefaultGapMinutes, 1, MaxGapMinutes),
        },
    };
    public override TriggerDescriptor Descriptor => D;

    public static TimeSpan GapFrom(double minutes) => TimeSpan.FromMinutes(Math.Clamp(double.IsNaN(minutes) ? DefaultGapMinutes : minutes, 1, MaxGapMinutes));

    public override IDisposable Start(TriggerConfig config, ITriggerSink sink) =>
        FileChangedTrigger.StartWatching(config, sink, new HashSet<string> { "added" }, GapFrom(config.GetNumber("gap", DefaultGapMinutes)), MaxFilesPerFire);
}

public sealed class DriveConnectedTrigger : TriggerProvider
{
    private static readonly TriggerDescriptor D = new()
    {
        Id = "drive.connected", Title = "When a USB drive is plugged in or removed", Category = TP.CatFiles, Icon = "UsbStick24",
        Summary = "When a drive is {event}",
        Description = "Runs when a USB stick, memory card or external drive appears or disappears in File Explorer.",
        OutputKind = ContentKind.Folder, OutputDescription = "The drive (for example E:\\)",
        Parameters = new[]
        {
            ParameterDescriptor.ChoiceOf("event", "When a drive is", "connected", new Choice("connected", "plugged in"), new Choice("removed", "removed")),
        },
    };
    public override TriggerDescriptor Descriptor => D;

    public override IDisposable Start(TriggerConfig config, ITriggerSink sink)
    {
        var env = TP.Env;
        var wantAdded = config.GetChoice("event", "connected") != "removed";
        void OnDrive(DriveEvent e)
        {
            if (e.Added != wantAdded) return;
            var name = string.IsNullOrWhiteSpace(e.Label) ? e.Root : $"{e.Label} ({e.Root.TrimEnd('\\')})";
            sink.Fire(ContentValue.Folder(e.Root), wantAdded ? $"{name} was plugged in" : $"{e.Root.TrimEnd('\\')} was removed");
        }
        return TP.Watch(env.Drives, () => env.Drives.Changed += OnDrive, () => env.Drives.Changed -= OnDrive);
    }
}

// ---- network ---------------------------------------------------------------------------------

public abstract class WifiTriggerBase : TriggerProvider
{
    protected static ParameterDescriptor NetworkParam() => ParameterDescriptor.DynamicChoice("network", "Network", async (services, ct) =>
    {
        var list = new List<Choice> { new("", "any network") };
        list.AddRange((await NetworkMonitor.KnownWifiNamesAsync(ct)).Select(n => new Choice(n, n)));
        return list;
    }, "");

    protected abstract bool Joined { get; }

    public override IDisposable Start(TriggerConfig config, ITriggerSink sink)
    {
        var env = TP.Env;
        var wanted = config.GetChoice("network", "").Trim();
        bool Matches(string name) => wanted.Length == 0 || string.Equals(wanted, name, StringComparison.OrdinalIgnoreCase);
        void OnChange((NetState Old, NetState New) c)
        {
            if (c.Old.WifiName == c.New.WifiName) return;
            if (Joined && c.New.WifiName is { } joined && Matches(joined))
                sink.Fire(ContentValue.Text(joined), $"You joined {joined}");
            else if (!Joined && c.Old.WifiName is { } left && Matches(left))
                sink.Fire(ContentValue.Text(left), $"You left {left}");
        }
        return TP.Watch(env.Network, () => env.Network.Changed += OnChange, () => env.Network.Changed -= OnChange);
    }
}

public sealed class WifiJoinedTrigger : WifiTriggerBase
{
    private static readonly TriggerDescriptor D = new()
    {
        Id = "net.wifiJoined", Title = "When I join Wi-Fi", Category = TP.CatNetwork, Icon = "Wifi124",
        Summary = "When I join {network}",
        Description = "Runs when the PC connects to a Wi-Fi network (any network, or one you pick). Windows 11 may hide Wi-Fi names from apps unless Location is on (Settings > Privacy & security > Location); Automation Portal then falls back to the saved network name.",
        OutputKind = ContentKind.Text, OutputDescription = "The Wi-Fi network name",
        Parameters = new[] { NetworkParam() },
    };
    public override TriggerDescriptor Descriptor => D;
    protected override bool Joined => true;
}

public sealed class WifiLeftTrigger : WifiTriggerBase
{
    private static readonly TriggerDescriptor D = new()
    {
        Id = "net.wifiLeft", Title = "When I leave Wi-Fi", Category = TP.CatNetwork, Icon = "WifiOff24",
        Summary = "When I leave {network}",
        Description = "Runs when the PC disconnects from a Wi-Fi network (any network, or one you pick).",
        OutputKind = ContentKind.Text, OutputDescription = "The Wi-Fi network name",
        Parameters = new[] { NetworkParam() },
    };
    public override TriggerDescriptor Descriptor => D;
    protected override bool Joined => false;
}

public abstract class OnlineTriggerBase : TriggerProvider
{
    protected abstract bool FireWhenOnline { get; }

    public override IDisposable Start(TriggerConfig config, ITriggerSink sink)
    {
        var env = TP.Env;
        void OnChange((NetState Old, NetState New) c)
        {
            if (c.Old.Online == c.New.Online || c.New.Online != FireWhenOnline) return;
            sink.Fire(TP.Now(), FireWhenOnline ? "The internet is back" : "The internet dropped");
        }
        return TP.Watch(env.Network, () => env.Network.Changed += OnChange, () => env.Network.Changed -= OnChange);
    }
}

public sealed class OnlineTrigger : OnlineTriggerBase
{
    private static readonly TriggerDescriptor D = new()
    {
        Id = "net.online", Title = "When the internet comes back", Category = TP.CatNetwork, Icon = "GlobeArrowUp24",
        Summary = "When the internet comes back",
        Description = "Runs when the PC gets an internet connection again after being offline for a few seconds or more.",
        OutputKind = ContentKind.Date, OutputDescription = "The date and time it came back",
        Parameters = Array.Empty<ParameterDescriptor>(),
    };
    public override TriggerDescriptor Descriptor => D;
    protected override bool FireWhenOnline => true;
}

public sealed class OfflineTrigger : OnlineTriggerBase
{
    private static readonly TriggerDescriptor D = new()
    {
        Id = "net.offline", Title = "When the internet drops", Category = TP.CatNetwork, Icon = "GlobeProhibited24",
        Summary = "When the internet drops",
        Description = "Runs when the PC loses its internet connection for a few seconds or more.",
        OutputKind = ContentKind.Date, OutputDescription = "The date and time it dropped",
        Parameters = Array.Empty<ParameterDescriptor>(),
    };
    public override TriggerDescriptor Descriptor => D;
    protected override bool FireWhenOnline => false;
}

// ---- power -----------------------------------------------------------------------------------

public abstract class PowerSourceTriggerBase : TriggerProvider
{
    protected abstract bool FireWhenPlugged { get; }

    public override IDisposable Start(TriggerConfig config, ITriggerSink sink)
    {
        var env = TP.Env;
        void OnChange((PowerState Old, PowerState New) c)
        {
            if (c.Old.OnAc == c.New.OnAc || c.New.OnAc != FireWhenPlugged) return;
            var output = c.New.BatteryPercent is { } p ? ContentValue.Number(p) : ContentValue.Text(FireWhenPlugged ? "Plugged in" : "On battery");
            sink.Fire(output, FireWhenPlugged ? "The charger was plugged in" : "The charger was unplugged");
        }
        return TP.Watch(env.Power, () => env.Power.Changed += OnChange, () => env.Power.Changed -= OnChange);
    }
}

public sealed class PluggedInTrigger : PowerSourceTriggerBase
{
    private static readonly TriggerDescriptor D = new()
    {
        Id = "power.pluggedIn", Title = "When the charger is plugged in", Category = TP.CatPower, Icon = "PlugConnected24",
        Summary = "When the charger is plugged in",
        Description = "Runs when the laptop starts charging.",
        OutputKind = ContentKind.Number, OutputDescription = "The battery level in percent",
        Parameters = Array.Empty<ParameterDescriptor>(),
    };
    public override TriggerDescriptor Descriptor => D;
    protected override bool FireWhenPlugged => true;
}

public sealed class UnpluggedTrigger : PowerSourceTriggerBase
{
    private static readonly TriggerDescriptor D = new()
    {
        Id = "power.unplugged", Title = "When the charger is unplugged", Category = TP.CatPower, Icon = "PlugDisconnected24",
        Summary = "When the charger is unplugged",
        Description = "Runs when the laptop switches to battery power.",
        OutputKind = ContentKind.Number, OutputDescription = "The battery level in percent",
        Parameters = Array.Empty<ParameterDescriptor>(),
    };
    public override TriggerDescriptor Descriptor => D;
    protected override bool FireWhenPlugged => false;
}

internal static class PowerPlanApis
{
    /// <summary>Swapped for a fake in tests.</summary>
    public static AutomationPortal.Core.Platform.IPowerPlanApi Current { get; set; } = new AutomationPortal.Core.Platform.WindowsPowerPlanApi();
}

public sealed class PowerPlanChangedTrigger : TriggerProvider
{
    private static readonly TriggerDescriptor D = new()
    {
        Id = "power.plan", Title = "When the power plan changes", Category = TP.CatPower, Icon = "Flash24",
        Summary = "When the power plan changes to {plan}",
        Description = "Runs when Windows switches to another power plan, from Settings, a shortcut or another app. Leave the plan on 'any plan' to run for every change.",
        OutputKind = ContentKind.Text, OutputDescription = "The name of the new power plan",
        Parameters = new[]
        {
            ParameterDescriptor.DynamicChoice("plan", "Plan", (_, _) =>
                Task.FromResult<IReadOnlyList<Choice>>(new[] { new Choice("", "any plan") }
                    .Concat(PowerPlanApis.Current.List().Select(p => new Choice(p.Name, p.Name))).ToList()), ""),
        },
    };
    public override TriggerDescriptor Descriptor => D;

    public override IDisposable Start(TriggerConfig config, ITriggerSink sink)
    {
        var api = PowerPlanApis.Current;
        var wanted = config.GetChoice("plan", "").Trim();
        var filter = new AutomationPortal.Core.Platform.PowerPlanChangeFilter(api.GetActive()?.Id ?? Guid.Empty);
        return api.Subscribe(id =>
        {
            if (!filter.Accept(id)) return;
            var name = api.List().FirstOrDefault(p => p.Id == id)?.Name ?? id.ToString();
            if (!ConditionLogic.PlanMatches(name, wanted)) return;
            sink.Fire(ContentValue.Text(name), $"The power plan changed to {name}");
        });
    }
}

public sealed class BatteryLevelTrigger : TriggerProvider
{
    private static readonly TriggerDescriptor D = new()
    {
        Id = "power.battery", Title = "When the battery level changes", Category = TP.CatPower, Icon = "Battery224",
        Summary = "When the battery goes {direction} {percent}%",
        Description = "Runs once when the battery drops below, or rises above, the level you choose.",
        OutputKind = ContentKind.Number, OutputDescription = "The battery level in percent",
        Parameters = new[]
        {
            ParameterDescriptor.ChoiceOf("direction", "Goes", "below", new Choice("below", "below"), new Choice("above", "above")),
            ParameterDescriptor.Number("percent", "Battery level", 20, 1, 99, "%"),
        },
    };
    public override TriggerDescriptor Descriptor => D;

    public override IDisposable Start(TriggerConfig config, ITriggerSink sink)
    {
        var env = TP.Env;
        var below = config.GetChoice("direction", "below") != "above";
        var level = Math.Clamp(config.GetInt("percent", 20), 1, 99);
        void OnChange((PowerState Old, PowerState New) c)
        {
            if (c.Old.BatteryPercent is not { } was || c.New.BatteryPercent is not { } now) return;
            var crossed = below ? was >= level && now < level : was <= level && now > level;
            if (crossed) sink.Fire(ContentValue.Number(now), $"The battery is {now}%");
        }
        return TP.Watch(env.Power, () => env.Power.Changed += OnChange, () => env.Power.Changed -= OnChange);
    }
}

public sealed class BatterySaverTrigger : TriggerProvider
{
    private static readonly TriggerDescriptor D = new()
    {
        Id = "power.saver", Title = "When Battery saver changes", Category = TP.CatPower, Icon = "BatterySaver24",
        Summary = "When Battery saver turns {state}",
        Description = "Runs when Windows turns Battery saver on or off.",
        OutputKind = ContentKind.Number, OutputDescription = "The battery level in percent",
        Parameters = new[] { ParameterDescriptor.ChoiceOf("state", "Turns", "on", new Choice("on", "on"), new Choice("off", "off")) },
    };
    public override TriggerDescriptor Descriptor => D;

    public override IDisposable Start(TriggerConfig config, ITriggerSink sink)
    {
        var env = TP.Env;
        var wantOn = config.GetChoice("state", "on") != "off";
        void OnChange((PowerState Old, PowerState New) c)
        {
            if (c.Old.SaverOn == c.New.SaverOn || c.New.SaverOn != wantOn) return;
            sink.Fire(c.New.BatteryPercent is { } p ? ContentValue.Number(p) : ContentValue.Text(wantOn ? "On" : "Off"), $"Battery saver turned {(wantOn ? "on" : "off")}");
        }
        return TP.Watch(env.Power, () => env.Power.Changed += OnChange, () => env.Power.Changed -= OnChange);
    }
}
