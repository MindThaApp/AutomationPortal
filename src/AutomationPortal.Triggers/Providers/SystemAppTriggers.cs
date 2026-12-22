using AutomationPortal.Core;
using AutomationPortal.Triggers.Native;

namespace AutomationPortal.Triggers;

internal static class IdleTime
{
    public static TimeSpan Current()
    {
        var info = new Win32.LASTINPUTINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32.LASTINPUTINFO>() };
        if (!Win32.GetLastInputInfo(ref info)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime));
    }
}

public sealed class SignInTrigger : TriggerProvider
{
    public override TriggerDescriptor Descriptor => new()
    {
        Id = "system.signIn", Title = Strings.Get("SystemTrigger_SignIn_Title"), Category = TP.CatSystem, Icon = "Person24",
        Summary = Strings.Get("SystemTrigger_SignIn_Summary"),
        Description = Strings.Get("SystemTrigger_SignIn_Description"),
        OutputKind = ContentKind.Date, OutputDescription = Strings.Get("SystemTrigger_SignIn_Output"),
        Parameters = Array.Empty<ParameterDescriptor>(),
    };

    public override IDisposable Start(TriggerConfig config, ITriggerSink sink)
    {
        var cts = new CancellationTokenSource();
        if (TP.Env.IsInitialLoad)
        {
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(TimeSpan.FromSeconds(4), cts.Token); sink.Fire(TP.Now(), Strings.Get("SystemTrigger_SignIn_Fired")); }
                catch (OperationCanceledException) { }
            });
        }
        return new DisposableAction(() => cts.Cancel());
    }
}

public sealed class WakeTrigger : TriggerProvider
{
    public override TriggerDescriptor Descriptor => new()
    {
        Id = "system.wake", Title = Strings.Get("SystemTrigger_Wake_Title"), Category = TP.CatSystem, Icon = "WeatherMoon24",
        Summary = Strings.Get("SystemTrigger_Wake_Summary"),
        Description = Strings.Get("SystemTrigger_Wake_Description"),
        OutputKind = ContentKind.Date, OutputDescription = Strings.Get("SystemTrigger_Wake_Output"),
        Parameters = Array.Empty<ParameterDescriptor>(),
    };

    public override IDisposable Start(TriggerConfig config, ITriggerSink sink)
    {
        var hub = TP.Env.Hub;
        var cts = new CancellationTokenSource();
        void OnResume() => _ = Task.Run(async () =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(5), cts.Token); sink.Fire(TP.Now(), Strings.Get("SystemTrigger_Wake_Fired")); }
            catch (OperationCanceledException) { }
        });
        hub.Resumed += OnResume;
        return new DisposableAction(() => { hub.Resumed -= OnResume; cts.Cancel(); });
    }
}

public abstract class SessionLockTriggerBase : TriggerProvider
{
    protected abstract bool FireOnLock { get; }

    public override IDisposable Start(TriggerConfig config, ITriggerSink sink)
    {
        var hub = TP.Env.Hub;
        void OnChange(bool locked)
        {
            if (locked == FireOnLock) sink.Fire(TP.Now(), Strings.Get(locked ? "SystemTrigger_Lock_Fired" : "SystemTrigger_Unlock_Fired"));
        }
        hub.SessionLockChanged += OnChange;
        return new DisposableAction(() => hub.SessionLockChanged -= OnChange);
    }
}

public sealed class LockTrigger : SessionLockTriggerBase
{
    public override TriggerDescriptor Descriptor => new()
    {
        Id = "system.lock", Title = Strings.Get("SystemTrigger_Lock_Title"), Category = TP.CatSystem, Icon = "LockClosed24",
        Summary = Strings.Get("SystemTrigger_Lock_Summary"),
        Description = Strings.Get("SystemTrigger_Lock_Description"),
        OutputKind = ContentKind.Date, OutputDescription = Strings.Get("SystemTrigger_Lock_Output"),
        Parameters = Array.Empty<ParameterDescriptor>(),
    };
    protected override bool FireOnLock => true;
}

public sealed class UnlockTrigger : SessionLockTriggerBase
{
    public override TriggerDescriptor Descriptor => new()
    {
        Id = "system.unlock", Title = Strings.Get("SystemTrigger_Unlock_Title"), Category = TP.CatSystem, Icon = "LockOpen24",
        Summary = Strings.Get("SystemTrigger_Unlock_Summary"),
        Description = Strings.Get("SystemTrigger_Unlock_Description"),
        OutputKind = ContentKind.Date, OutputDescription = Strings.Get("SystemTrigger_Unlock_Output"),
        Parameters = Array.Empty<ParameterDescriptor>(),
    };
    protected override bool FireOnLock => false;
}

public sealed class IdleTrigger : TriggerProvider
{
    public override TriggerDescriptor Descriptor => new()
    {
        Id = "system.idle", Title = Strings.Get("SystemTrigger_Idle_Title"), Category = TP.CatSystem, Icon = "PersonClock24",
        Summary = Strings.Get("SystemTrigger_Idle_Summary"),
        Description = Strings.Get("SystemTrigger_Idle_Description"),
        OutputKind = ContentKind.Number, OutputDescription = Strings.Get("SystemTrigger_Idle_Output"),
        Parameters = new[] { ParameterDescriptor.Number("minutes", Strings.Get("SystemTrigger_MinutesAway_Label"), 5, 1, 720) },
    };

    public override IDisposable Start(TriggerConfig config, ITriggerSink sink)
    {
        var limit = TimeSpan.FromMinutes(Math.Max(1, config.GetNumber("minutes", 5)));
        var fired = false;
        return new Timer(_ => TriggerLog.Guard(() =>
        {
            var idle = IdleTime.Current();
            if (idle < TimeSpan.FromSeconds(5)) fired = false;
            else if (!fired && idle >= limit)
            {
                fired = true;
                var away = Math.Round(idle.TotalMinutes);
                sink.Fire(ContentValue.Number(away), away == 1 ? Strings.Get("SystemTrigger_Idle_FiredOne") : Strings.Format("SystemTrigger_Idle_FiredMany", away));
            }
        }, "Idle trigger"), null, 5000, 5000);
    }
}

public sealed class BackTrigger : TriggerProvider
{
    public override TriggerDescriptor Descriptor => new()
    {
        Id = "system.back", Title = Strings.Get("SystemTrigger_Back_Title"), Category = TP.CatSystem, Icon = "PersonArrowRight24",
        Summary = Strings.Get("SystemTrigger_Back_Summary"),
        Description = Strings.Get("SystemTrigger_Back_Description"),
        OutputKind = ContentKind.Number, OutputDescription = Strings.Get("SystemTrigger_Back_Output"),
        Parameters = new[] { ParameterDescriptor.Number("minutes", Strings.Get("SystemTrigger_MinutesAway_Label"), 5, 1, 720) },
    };

    public override IDisposable Start(TriggerConfig config, ITriggerSink sink)
    {
        var limit = TimeSpan.FromMinutes(Math.Max(1, config.GetNumber("minutes", 5)));
        var longest = TimeSpan.Zero;
        return new Timer(_ => TriggerLog.Guard(() =>
        {
            var idle = IdleTime.Current();
            if (idle >= limit) longest = idle;
            else if (longest >= limit && idle < TimeSpan.FromSeconds(4))
            {
                var away = Math.Round(longest.TotalMinutes);
                longest = TimeSpan.Zero;
                sink.Fire(ContentValue.Number(away), away == 1 ? Strings.Get("SystemTrigger_Back_FiredOne") : Strings.Format("SystemTrigger_Back_FiredMany", away));
            }
            else if (idle < TimeSpan.FromSeconds(4)) longest = TimeSpan.Zero;
        }, "Welcome-back trigger"), null, 2000, 2000);
    }
}

// ---- apps ------------------------------------------------------------------------------------

public abstract class AppProcessTriggerBase : TriggerProvider
{
    protected abstract bool FireOnOpen { get; }

    protected static AppValue? AppFrom(TriggerConfig config) =>
        config.GetApp("app") ?? (config.GetString("app") is { Length: > 0 } s ? new AppValue(s, s) : null);

    public override IDisposable Start(TriggerConfig config, ITriggerSink sink)
    {
        var env = TP.Env;
        var app = AppFrom(config);
        if (app is null) { sink.ReportProblem(Strings.Get("SystemTrigger_ChooseAppProblem")); return new DisposableAction(() => { }); }
        var label = app.Name ?? app.Id;
        var running = new HashSet<int>();
        var gate = new object();
        bool Matches(ProcInfo p) => AppMatcher.Matches(app.Id, app.Name, p.Name, p.Path);

        void OnStarted(ProcInfo p)
        {
            if (!Matches(p)) return;
            bool first;
            lock (gate) { first = running.Count == 0; running.Add(p.Pid); }
            if (first && FireOnOpen) sink.Fire(ContentValue.From(new AppItem(p.Path ?? app.Id, label, p.Path)), Strings.Format("SystemTrigger_AppOpened_Fired", label));
        }
        void OnExited(ProcInfo p)
        {
            bool last;
            lock (gate) { if (!running.Remove(p.Pid)) return; last = running.Count == 0; }
            if (last && !FireOnOpen) sink.Fire(ContentValue.From(new AppItem(p.Path ?? app.Id, label, p.Path)), Strings.Format("SystemTrigger_AppClosed_Fired", label));
        }

        var sub = env.Processes.Subscribe();
        lock (gate) foreach (var p in env.Processes.Known.Where(Matches)) running.Add(p.Pid);
        env.Processes.Started += OnStarted;
        env.Processes.Exited += OnExited;
        return new DisposableAction(() => { env.Processes.Started -= OnStarted; env.Processes.Exited -= OnExited; sub.Dispose(); });
    }
}

public sealed class AppOpenedTrigger : AppProcessTriggerBase
{
    public override TriggerDescriptor Descriptor => new()
    {
        Id = "app.opened", Title = Strings.Get("SystemTrigger_AppOpened_Title"), Category = TP.CatApps, Icon = "Apps24",
        Summary = Strings.Get("SystemTrigger_AppOpened_Summary"),
        Description = Strings.Get("SystemTrigger_AppOpened_Description"),
        OutputKind = ContentKind.App, OutputDescription = Strings.Get("SystemTrigger_AppOpened_Output"),
        Parameters = new[] { TP.AppParam() },
    };
    protected override bool FireOnOpen => true;
}

public sealed class AppClosedTrigger : AppProcessTriggerBase
{
    public override TriggerDescriptor Descriptor => new()
    {
        Id = "app.closed", Title = Strings.Get("SystemTrigger_AppClosed_Title"), Category = TP.CatApps, Icon = "AppsListDetail24",
        Summary = Strings.Get("SystemTrigger_AppClosed_Summary"),
        Description = Strings.Get("SystemTrigger_AppClosed_Description"),
        OutputKind = ContentKind.App, OutputDescription = Strings.Get("SystemTrigger_AppClosed_Output"),
        Parameters = new[] { TP.AppParam() },
    };
    protected override bool FireOnOpen => false;
}

public sealed class AppFocusedTrigger : TriggerProvider
{
    public override TriggerDescriptor Descriptor => new()
    {
        Id = "app.focused", Title = Strings.Get("SystemTrigger_AppFocused_Title"), Category = TP.CatApps, Icon = "WindowArrowUp24",
        Summary = Strings.Get("SystemTrigger_AppFocused_Summary"),
        Description = Strings.Get("SystemTrigger_AppFocused_Description"),
        OutputKind = ContentKind.App, OutputDescription = Strings.Get("SystemTrigger_AppFocused_Output"),
        Parameters = new[] { TP.AppParam() },
    };

    public override IDisposable Start(TriggerConfig config, ITriggerSink sink)
    {
        var hub = TP.Env.Hub;
        var app = config.GetApp("app") ?? (config.GetString("app") is { Length: > 0 } s ? new AppValue(s, s) : null);
        if (app is null) { sink.ReportProblem(Strings.Get("SystemTrigger_ChooseAppProblem")); return new DisposableAction(() => { }); }
        var wasMatching = false;
        var last = DateTime.MinValue;
        var gate = new object();
        void OnForeground(IntPtr hwnd) => _ = Task.Run(() =>
        {
            var info = AppInfo.FromWindow(hwnd);
            if (info is null || info.ProcessId == Environment.ProcessId) return;
            var matches = AppMatcher.Matches(app, info);
            lock (gate)
            {
                var fire = matches && !wasMatching && DateTime.UtcNow - last > TimeSpan.FromMilliseconds(500);
                wasMatching = matches;
                if (!fire) return;
                last = DateTime.UtcNow;
            }
            sink.Fire(ContentValue.From(info.ToItem()), Strings.Format("SystemTrigger_AppFocused_Fired", app.Name ?? info.DisplayName));
        });
        hub.ForegroundChanged += OnForeground;
        return new DisposableAction(() => hub.ForegroundChanged -= OnForeground);
    }
}
