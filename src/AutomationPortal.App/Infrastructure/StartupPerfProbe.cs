using System.Diagnostics;
using System.Globalization;
using System.Windows.Threading;

namespace AutomationPortal.App.Infrastructure;

/// <summary>
/// Opt-in startup timing probe (<c>AUTOMATIONPORTAL_PERF_LOG</c> / <c>AUTOMATIONPORTAL_PERF_TRACE=1</c>).
/// Zero overhead when unset.
/// </summary>
internal static class StartupPerfProbe
{
    private static readonly string? LogPath = NonEmpty(Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_PERF_LOG"));
    private static readonly bool TraceEnabled = Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_PERF_TRACE") == "1";
    internal static bool Enabled => LogPath is not null || TraceEnabled;

    private static readonly object Gate = new();
    private static readonly List<(string Key, string Value)> Entries = new();
    private static long _mainStartTicks;
    private static DateTime _processStartUtc;
    private static bool _initialized;
    private static int _firstPaintMarked;
    private static int _readyMarked;

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static void Initialize()
    {
        if (!Enabled) return;
        lock (Gate)
        {
            if (_initialized) return;
            _initialized = true;
            _mainStartTicks = Stopwatch.GetTimestamp();
            try { _processStartUtc = Process.GetCurrentProcess().StartTime.ToUniversalTime(); }
            catch { _processStartUtc = DateTime.UtcNow; }
            Entries.Add(("phase.onstartup_enter", FormatMs(FromProcessStart())));
        }
    }

    public static void Mark(string phase)
    {
        if (!Enabled) return;
        Initialize();
        lock (Gate)
            Entries.Add(("phase." + phase, FormatMs(FromProcessStart())));
    }

    public static void MarkFirstPaint(Dispatcher dispatcher)
    {
        if (!Enabled || Interlocked.Exchange(ref _firstPaintMarked, 1) == 1) return;
        Initialize();
        lock (Gate)
        {
            Entries.Add(("start.firstpaint", FormatMs(FromProcessStart())));
            Entries.Add(("start.firstpaint.main", FormatMs(FromMainStart())));
        }
        dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, MarkReady);
    }

    private static void MarkReady()
    {
        if (!Enabled || Interlocked.Exchange(ref _readyMarked, 1) == 1) return;
        string line;
        lock (Gate)
        {
            Entries.Add(("start.ready", FormatMs(FromProcessStart())));
            Entries.Add(("start.ready.main", FormatMs(FromMainStart())));
            Entries.Add(("status", "ok"));
            line = string.Join(" ", Entries.Select(e => e.Key + "=" + e.Value));
        }
        if (TraceEnabled) Debug.WriteLine("[perf] " + line);
        if (LogPath is not null)
        {
            try
            {
                var dir = Path.GetDirectoryName(LogPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(LogPath, line + Environment.NewLine);
            }
            catch (Exception ex) { AppLog.Write("Perf log write failed: " + ex.Message); }
        }
    }

    private static double FromProcessStart() => Math.Max(0, (DateTime.UtcNow - _processStartUtc).TotalMilliseconds);

    private static double FromMainStart() => Stopwatch.GetElapsedTime(_mainStartTicks).TotalMilliseconds;

    private static string FormatMs(double ms) => ms.ToString("0.0", CultureInfo.InvariantCulture);
}
