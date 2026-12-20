using AutomationPortal.Core;
using AutomationPortal.ShotHarness;

// Takes Store and tour screenshots of the real app, without a window ever appearing on the person's screen.
// The app runs on a private Windows desktop that is never shown, with its own seeded data folder, and each
// window is captured with PrintWindow. Nothing here sends input or takes focus.
//
//   ShotHarness --app <folder with AutomationPortal.exe> --out <folder> [--theme light|dark] [--size 1360x768] [--scenes library,gallery,...]
//
// The app folder is copied to a temp folder first, so a build output is never locked, and the data is always a throwaway folder.

var opts = Options.Parse(args);
if (opts is null) return 2;

// --set store|tour takes the scenes of that set at its size and file names; otherwise --scenes (or all) with the scene names.
var set = opts.Set is null ? null : Scenes.Sets.FirstOrDefault(x => x.Name.Equals(opts.Set, StringComparison.OrdinalIgnoreCase));
if (opts.Set is not null && set is null) { Console.Error.WriteLine("Unknown set. Known: " + string.Join(", ", Scenes.Sets.Select(x => x.Name))); return 2; }
if (set is not null) opts = opts with { Width = set.Width, Height = set.Height };
var fileFor = set?.Items.ToDictionary(i => i.Scene, i => i.File, StringComparer.OrdinalIgnoreCase);
var scenes = Scenes.All.Where(s => fileFor is not null ? fileFor.ContainsKey(s.Name) : opts.Scenes.Count == 0 || opts.Scenes.Contains(s.Name)).ToList();
if (scenes.Count == 0) { Console.Error.WriteLine("No scene matches. Known: " + string.Join(", ", Scenes.All.Select(s => s.Name))); return 2; }

var work = Path.Combine(Path.GetTempPath(), "ap-shots-" + Guid.NewGuid().ToString("N")[..8]);
var appCopy = Path.Combine(work, "app");
var failures = 0;
try
{
    CopyFolder(opts.AppFolder, appCopy);
    var exe = Path.Combine(appCopy, "AutomationPortal.exe");
    foreach (var scene in scenes)
    {
        // A fresh data folder per scene, so one scene's state never leaks into the next.
        var dataRoot = Path.Combine(work, "data-" + scene.Name);
        Seed.Create(dataRoot, opts.Dark, scene.Fresh);
        Environment.SetEnvironmentVariable("AUTOMATIONPORTAL_DATA_ROOT", dataRoot);
        Environment.SetEnvironmentVariable("AUTOMATIONPORTAL_NO_CRASH_REPORTS", "1");

        using var desk = new Native.PrivateDesktop();
        desk.Start(exe, $"--data-root \"{dataRoot}\" --no-global-input --no-activate {scene.Args}".Trim());
        var window = WaitFor(desk, scene, TimeSpan.FromSeconds(30));
        if (window is null) { Console.WriteLine($"FAIL {scene.Name}: no window appeared ({string.Join("; ", desk.Windows().Select(w => w.Class + "/" + w.Title))})"); failures++; continue; }
        // Overlays (Quick Run, Quick Panel) keep their own size; pages get the same window size every time.
        if (!scene.Overlay) Native.Place(window.Hwnd, 0, 0, opts.Width, opts.Height);
        else if (set is not null && MainWindow(desk) is { } bg) Native.Place(bg.Hwnd, 0, 0, opts.Width, opts.Height);
        Thread.Sleep(scene.SettleMs);
        var path = Path.Combine(opts.Out, (opts.Dark ? "dark-" : "") + (fileFor is not null ? fileFor[scene.Name] : scene.Name + ".png"));
        // An overlay is saved on its own with --scenes, and over the dimmed main window in a set (so the picture has the set's shape).
        var main = scene.Overlay ? MainWindow(desk) : null;
        var done = scene.Overlay && set is not null && main is not null
            ? Native.Composite(main.Hwnd, window.Hwnd, path, out var why)
            : Native.Capture(window.Hwnd, path, out why);
        if (done) Console.WriteLine($"OK   {scene.Name} -> {path}");
        else { Console.WriteLine($"FAIL {scene.Name}: {why}"); failures++; }
    }
}
finally
{
    // Only this tool's own temp folder.
    try { if (Path.GetFileName(work).StartsWith("ap-shots-", StringComparison.Ordinal)) Directory.Delete(work, true); } catch { }
}
return failures == 0 ? 0 : 1;

static Native.WindowInfo? MainWindow(Native.PrivateDesktop desk) =>
    desk.Windows().Where(w => w.Class.StartsWith("HwndWrapper[AutomationPortal", StringComparison.Ordinal)).OrderByDescending(w => w.Width * w.Height).FirstOrDefault();

static Native.WindowInfo? WaitFor(Native.PrivateDesktop desk, Scene scene, TimeSpan timeout)
{
    var until = DateTime.UtcNow + timeout;
    while (DateTime.UtcNow < until)
    {
        if (desk.HasExited) return null;
        var candidates = desk.Windows().Where(w => w.Class.StartsWith("HwndWrapper[AutomationPortal", StringComparison.Ordinal) && w.Width > 150 && w.Height > 60)
            .Where(w => scene.TitleContains is null || w.Title.Contains(scene.TitleContains, StringComparison.OrdinalIgnoreCase)).ToList();
        // An overlay opens next to the main window, which is the biggest; the overlay is the smallest of them.
        var hit = scene.Overlay
            ? (candidates.Count >= 2 ? candidates.OrderBy(w => w.Width * w.Height).First() : null)
            : candidates.OrderByDescending(w => w.Width * w.Height).FirstOrDefault();
        if (hit is not null) return hit;
        Thread.Sleep(250);
    }
    return null;
}

static void CopyFolder(string from, string to)
{
    foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(dir.Replace(from, to));
    Directory.CreateDirectory(to);
    foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories)) File.Copy(f, f.Replace(from, to), overwrite: false);
}

internal sealed record Options(string AppFolder, string Out, bool Dark, int Width, int Height, HashSet<string> Scenes, string? Set)
{
    public static Options? Parse(string[] a)
    {
        string? app = null, outDir = null, set = null; var dark = false; int w = 1360, h = 768; var scenes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < a.Length; i++)
        {
            switch (a[i])
            {
                case "--app": app = a[++i]; break;
                case "--out": outDir = a[++i]; break;
                case "--theme": dark = a[++i].Equals("dark", StringComparison.OrdinalIgnoreCase); break;
                case "--size": var p = a[++i].Split('x'); w = int.Parse(p[0]); h = int.Parse(p[1]); break;
                case "--set": set = a[++i]; break;
                case "--scenes": foreach (var s in a[++i].Split(',')) scenes.Add(s.Trim()); break;
            }
        }
        if (app is null || outDir is null || !File.Exists(Path.Combine(app, "AutomationPortal.exe")))
        {
            Console.Error.WriteLine("Usage: ShotHarness --app <folder containing AutomationPortal.exe> --out <folder> [--theme light|dark] [--size 1360x768] [--scenes a,b]");
            return null;
        }
        return new Options(app, outDir, dark, w, h, scenes, set);
    }
}
