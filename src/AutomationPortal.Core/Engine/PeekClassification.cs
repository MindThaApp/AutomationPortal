namespace AutomationPortal.Core;

/// <summary>How a preview or Peek treats one action.</summary>
public enum PeekClass
{
    /// <summary>Only reads, so it runs for real to see what it finds. Never writes anything.</summary>
    ExecutesReadOnly,
    /// <summary>Changes files, so it is not run: its <see cref="IPlansFileChanges"/> planner says what it would do.</summary>
    PlansOnly,
    /// <summary>Acted out in memory (a wait isn't waited, a saved value isn't saved).</summary>
    Simulated,
    /// <summary>Only shapes the flow of the shortcut (stop, output, nothing); it runs for real and touches nothing.</summary>
    PureFlow,
    /// <summary>Structure the engine walks itself (If, Repeat, Run Shortcut, comments); never run as a plain step.</summary>
    FlowControl,
    /// <summary>Not run in a preview. This is also what every action not listed here gets.</summary>
    NeverRun,
}

/// <summary>
/// The one table that says what a preview or Peek may do with each action. The runner consults it for which steps run for real;
/// an action that isn't listed is <see cref="PeekClass.NeverRun"/>, so a new action can't run in a preview until someone has
/// looked at it and added it here. A test lists every registered action and fails when one has no entry here.
/// </summary>
public static class PeekClassification
{
    private static readonly Dictionary<string, PeekClass> Table = Build();

    private static Dictionary<string, PeekClass> Build()
    {
        var t = new Dictionary<string, PeekClass>(StringComparer.OrdinalIgnoreCase);
        void Add(PeekClass c, params string[] ids) { foreach (var id in ids) t[id] = c; }

        Add(PeekClass.ExecutesReadOnly,
            "file.getFolder", "file.get", "file.contents", "file.filter", "file.find", "file.details", "file.selected", "file.hash",
            "file.compare", "file.readText", "img.details", "pdf.details", "pdf.text", "sheet.read",
            "content.count", "content.dict", "content.list", "content.number", "content.text",
            "date.adjust", "date.between", "date.current", "date.date", "date.format", "date.parse",
            "dict.fromInput", "dict.getValue", "dict.setValue", "dict.toJson",
            "list.filter", "list.getItem", "list.sort", "list.unique",
            "num.calculate", "num.convertUnits", "num.expression", "num.format", "num.round", "num.stats",
            "text.case", "text.cleanup", "text.combine", "text.encode", "text.find", "text.fromInput", "text.getPart", "text.hash",
            "text.replace", "text.split",
            "var.get", "var.set", "var.add",
            "var.loadValue",   // reads the saved value; a dry run first looks at values saved earlier in the same run
            "app.list", "app.isRunning", "win.list");

        Add(PeekClass.PlansOnly,
            "file.rename", "file.renamePattern", "file.move", "file.copy", "file.delete", "file.newFolder",
            "img.resize", "img.convert", "pdf.make", "pdf.merge");

        Add(PeekClass.Simulated, FlowIds.Wait, "var.saveValue");

        Add(PeekClass.PureFlow, FlowIds.Stop, FlowIds.Output, FlowIds.Nothing);

        Add(PeekClass.FlowControl, FlowIds.If, FlowIds.Repeat, FlowIds.RepeatEach, FlowIds.RunShortcut, FlowIds.Comment);

        // Reviewed and left out of previews: they write, send, open, show, ask, control apps or this PC, or reach the internet.
        Add(PeekClass.NeverRun,
            "adv.runCommand",
            "ai.ask", "ai.describeImage", "ai.extract", "ai.fileAsk", "ai.rewrite", "ai.summarize", "ai.translate",
            "app.front", "app.open", "app.openFile", "app.quit", "app.reveal", "app.revealInFilesPortal", "app.switch", "app.waitFor",
            "cal.addEvent", "cal.getEvents",
            "clip.clear", "clip.get", "clip.set",
            "deskpal.break", "deskpal.focusOff", "deskpal.focusOn", "deskpal.pause", "deskpal.resume", "deskpal.status",
            "dev.appVolume", "dev.audioInput", "dev.audioOutput", "dev.battery", "dev.bluetooth", "dev.brightness", "dev.changeVolume", "dev.details", "dev.displayMode", "dev.getVolume", "dev.hdr", "dev.joinWifi", "dev.keepAwake", "dev.lock", "dev.micMute", "dev.monitorInput", "dev.mute", "dev.network", "dev.power", "dev.powerMode", "dev.powerPlan.get", "dev.powerPlan.list", "dev.powerPlan.switch", "dev.recycleBin", "dev.resolution", "dev.screenOff", "dev.settings", "dev.setVolume", "dev.sleep", "dev.theme", "dev.wallpaper", "dev.wifi",
            "file.append", "file.save", "file.unzip", "file.zip",
            "flow.menu", "flow.waitUntil",
            "img.addText", "img.combine", "img.compress", "img.crop", "img.readText", "img.removeBackground", "img.rotate", "img.stripInfo",
            "input.click", "input.keys", "input.moveMouse", "input.scroll", "input.type",
            "loc.current", "loc.distance", "loc.find", "loc.maps",
            "mail.compose", "mail.send",
            "media.dictate", "media.next", "media.nowPlaying", "media.playPause", "media.playSound", "media.previous", "media.record", "media.speak",
            "note.add", "note.get", "note.open",
            "num.currency", "num.random",
            "pdf.split", "pdf.toImages",
            "ppm.calibrate", "ppm.keepawake", "ppm.limit", "ppm.pause", "ppm.plan", "ppm.preset", "ppm.presets", "ppm.resume", "ppm.show", "ppm.status", "ppm.topup",
            "rem.add", "rem.list", "rem.timer",
            "screen.capture", "screen.grabText", "screen.ocr", "screen.pickColor",
            "share.phone", "share.share",
            "sheet.addRow", "sheet.makeCsv",
            "text.getSelected", "text.password", "text.qrMake", "text.qrRead",
            "ui.alert", "ui.ask", "ui.askMany", "ui.chooseList", "ui.notify", "ui.preview", "ui.showResult",
            "uia.click", "uia.pressEnter", "uia.type", "uia.waitWindow",
            "weather.current", "weather.forecast",
            "web.cleanUrl", "web.currentPage", "web.download", "web.expand", "web.fetch", "web.isUp", "web.open", "web.pageImages", "web.pageLinks", "web.pageText", "web.publicIp", "web.rss", "web.search", "web.urlPart",
            "win.arrange", "win.close", "win.onTop", "win.restoreLayout", "win.saveLayout", "win.showDesktop");

        return t;
    }

    /// <summary>How a preview treats the action; <see cref="PeekClass.NeverRun"/> when it isn't listed.</summary>
    public static PeekClass Of(string actionId) => Table.TryGetValue(actionId, out var c) ? c : PeekClass.NeverRun;

    /// <summary>The action has an entry in the table (a reviewed decision, even when that decision is "never run").</summary>
    public static bool IsClassified(string actionId) => Table.ContainsKey(actionId);

    /// <summary>Every listed action id.</summary>
    public static IReadOnlyCollection<string> ClassifiedIds => Table.Keys;

    /// <summary>The action runs for real in a preview: it only reads, or only shapes the flow.</summary>
    public static bool RunsForReal(string actionId) => Of(actionId) is PeekClass.ExecutesReadOnly or PeekClass.PureFlow;

    /// <summary>The ids that run for real in a preview, as a set.</summary>
    public static IReadOnlySet<string> RunsForRealIds { get; } = new HashSet<string>(
        Table.Where(kv => kv.Value is PeekClass.ExecutesReadOnly or PeekClass.PureFlow).Select(kv => kv.Key), StringComparer.OrdinalIgnoreCase);
}
