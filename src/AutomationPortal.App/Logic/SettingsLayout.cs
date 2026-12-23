namespace AutomationPortal.App.Logic;

public enum SettingsSection { Appearance, General, Keyboard, LibraryAndBackup, Notifications, AppsAndLinks, Models, Advanced, Privacy, About }

/// <summary>One thing on the Settings page: its card title (or, for lists the page fills in, the name of its host panel) and the section it sits in.</summary>
public sealed record SettingsItem(string Name, SettingsSection Section);

/// <summary>A section of the Settings page: the heading and the name of the heading element the jump list scrolls to.</summary>
public sealed record SettingsSectionInfo(SettingsSection Section, string Title, string Anchor);

/// <summary>One searchable Settings destination for Command Palette and Settings search.</summary>
public sealed record SettingsSearchEntry(string Title, SettingsSection Section, params string[] Keywords);

/// <summary>How Settings is grouped. The jump list at the top of the page and the order of the sections come from here.</summary>
public static class SettingsLayout
{
    public static IReadOnlyList<SettingsSectionInfo> Sections { get; } = new[]
    {
        new SettingsSectionInfo(SettingsSection.Appearance, Strings.Get("SettingsPage_Appearance"), "SecAppearance"),
        new SettingsSectionInfo(SettingsSection.General, Strings.Get("SettingsPage_General"), "SecGeneral"),
        new SettingsSectionInfo(SettingsSection.Keyboard, Strings.Get("SettingsPage_Keyboard"), "SecKeyboard"),
        new SettingsSectionInfo(SettingsSection.LibraryAndBackup, Strings.Get("SettingsLayout_LibraryAndBackup"), "SecLibrary"),
        new SettingsSectionInfo(SettingsSection.Notifications, Strings.Get("SettingsPage_Notifications"), "SecNotifications"),
        new SettingsSectionInfo(SettingsSection.AppsAndLinks, Strings.Get("SettingsLayout_OtherAppsAndLinks"), "SecApps"),
        new SettingsSectionInfo(SettingsSection.Models, Strings.Get("SettingsPage_Models"), "AiSection"),
        new SettingsSectionInfo(SettingsSection.Advanced, Strings.Get("SettingsPage_Advanced"), "SecAdvanced"),
        new SettingsSectionInfo(SettingsSection.Privacy, Strings.Get("SettingsPage_Privacy"), "SecPrivacy"),
        new SettingsSectionInfo(SettingsSection.About, Strings.Get("SettingsPage_About"), "SecAbout"),
    };

    public static IReadOnlyList<SettingsItem> Items { get; } = new[]
    {
        new SettingsItem(Strings.Get("SettingsPage_Revert"), SettingsSection.Appearance),
        new SettingsItem("Theme", SettingsSection.Appearance),
        new SettingsItem(Strings.Get("SettingsPage_AccentColour"), SettingsSection.Appearance),
        new SettingsItem(Strings.Get("SettingsPage_WindowBackground"), SettingsSection.Appearance),
        new SettingsItem(Strings.Get("SettingsPage_Corners"), SettingsSection.Appearance),
        new SettingsItem(Strings.Get("SettingsPage_Density"), SettingsSection.Appearance),
        new SettingsItem(Strings.Get("SettingsPage_TextSize"), SettingsSection.Appearance),
        new SettingsItem(Strings.Get("SettingsPage_Motion"), SettingsSection.Appearance),
        new SettingsItem(Strings.Get("SettingsPage_TileLook"), SettingsSection.Appearance),
        new SettingsItem(Strings.Get("SettingsPage_TileSize"), SettingsSection.Appearance),
        new SettingsItem(Strings.Get("SettingsPage_TileColour"), SettingsSection.Appearance),
        new SettingsItem(Strings.Get("SettingsPage_ResetAppearance"), SettingsSection.Appearance),
        new SettingsItem(Strings.Get("WelcomeDialog_StartWithWindows"), SettingsSection.General),
        new SettingsItem(Strings.Get("SettingsPage_CopilotKey"), SettingsSection.General),
        new SettingsItem(Strings.Get("SettingsLayout_KeepRunningInThe"), SettingsSection.General),
        new SettingsItem(Strings.Get("SettingsLayout_WhereIAm"), SettingsSection.General),
        new SettingsItem("PlanHost", SettingsSection.General),
        new SettingsItem(Strings.Get("SettingsPage_AskBeforeFileChanges"), SettingsSection.General),
        new SettingsItem(Strings.Get("AppHost_QuickRun"), SettingsSection.Keyboard),
        new SettingsItem(Strings.Get("AppHost_RunOnSelectedText"), SettingsSection.Keyboard),
        new SettingsItem(Strings.Get("SettingsLayout_QuickPanelAtThe"), SettingsSection.Keyboard),
        new SettingsItem(Strings.Get("MainWindow_KeyboardShortcuts"), SettingsSection.Keyboard),
        new SettingsItem(Strings.Get("SettingsPage_RecordingKeysTitle"), SettingsSection.Keyboard),
        new SettingsItem(Strings.Get("SettingsLayout_WhereYourShortcutsAre"), SettingsSection.LibraryAndBackup),
        new SettingsItem(Strings.Get("SettingsLayout_KeepYourShortcutsIn"), SettingsSection.LibraryAndBackup),
        new SettingsItem(Strings.Get("SettingsLayout_BackUpYourLibrary"), SettingsSection.LibraryAndBackup),
        new SettingsItem(Strings.Get("SettingsLayout_TellMeWhenA"), SettingsSection.Notifications),
        new SettingsItem(Strings.Get("SettingsLayout_PlayASoundWhen"), SettingsSection.Notifications),
        new SettingsItem(Strings.Get("SettingsLayout_PhoneNotificationsTopic"), SettingsSection.Notifications),
        new SettingsItem("automationportal:// links", SettingsSection.AppsAndLinks),
        new SettingsItem("ConnectedHost", SettingsSection.AppsAndLinks),
        new SettingsItem("AllowedCallersHost", SettingsSection.AppsAndLinks),
        new SettingsItem("AiHost", SettingsSection.Models),
        new SettingsItem("Model level: Fast, Smart or Best", SettingsSection.Models),
        new SettingsItem(Strings.Get("SettingsLayout_ShowAdvancedActions"), SettingsSection.Advanced),
        new SettingsItem(Strings.Get("SettingsPage_CommandLineTitle"), SettingsSection.Advanced),
        new SettingsItem(Strings.Get("SettingsPage_HardwareDrawingTitle"), SettingsSection.Advanced),
        new SettingsItem(Strings.Get("SettingsPage_CrashReportsTitle"), SettingsSection.Privacy),
        new SettingsItem(Strings.Get("SettingsPage_PortalToolsTitle"), SettingsSection.Privacy),
        new SettingsItem(Strings.Get("SettingsPage_RemoveTitle"), SettingsSection.Privacy),
        new SettingsItem("VersionText", SettingsSection.About),
    };

    /// <summary>Every individual Settings option with localized title and search keywords for Command Palette.</summary>
    public static IReadOnlyList<SettingsSearchEntry> SearchEntries() => new[]
    {
        new SettingsSearchEntry(Strings.Get("SettingsPage_Theme"), SettingsSection.Appearance, "light", "dark", "system", "appearance"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_AccentColour"), SettingsSection.Appearance, "color", "colour", "accent", "windows", "blue", "teal"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_WindowBackground"), SettingsSection.Appearance, "mica", "acrylic", "solid", "material", "backdrop"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_Corners"), SettingsSection.Appearance, "rounded", "square", "radius"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_Density"), SettingsSection.Appearance, "compact", "standard", "comfortable", "spacing"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_TextSize"), SettingsSection.Appearance, "font", "scale", "zoom", "bigger", "smaller"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_Motion"), SettingsSection.Appearance, "animation", "reduced", "off", "reduce motion"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_TileLook"), SettingsSection.Appearance, "cards", "compact", "tiles"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_TileSize"), SettingsSection.Appearance, "small", "medium", "large", "bigger tiles", "smaller tiles"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_TileColour"), SettingsSection.Appearance, "family", "colours", "colors", "my colours"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_ResetAppearance"), SettingsSection.Appearance, "default", "reset"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_Revert"), SettingsSection.Appearance, "undo", "revert", "restore", "previous", "back"),
        new SettingsSearchEntry(Strings.Get("WelcomeDialog_StartWithWindows"), SettingsSection.General, "startup", "boot", "autostart"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_CopilotKey"), SettingsSection.General, "hardware", "key", "quick run"),
        new SettingsSearchEntry(Strings.Get("SettingsLayout_KeepRunningInThe"), SettingsSection.General, "tray", "background", "close"),
        new SettingsSearchEntry(Strings.Get("SettingsLayout_WhereIAm"), SettingsSection.General, "location", "city", "latitude", "longitude", "sunrise", "sunset", "weather"),
        new SettingsSearchEntry(Strings.Get("Plan_CardTitle"), SettingsSection.General, "plan", "free", "plus", "pro", "trial", "upgrade", "restore purchases"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_AskBeforeFileChanges"), SettingsSection.General, "safety", "confirm", "files"),
        new SettingsSearchEntry(Strings.Get("AppHost_QuickRun"), SettingsSection.Keyboard, "hotkey", "shortcut", "win+alt+space"),
        new SettingsSearchEntry(Strings.Get("AppHost_RunOnSelectedText"), SettingsSection.Keyboard, "hotkey", "selection", "ctrl+alt+r"),
        new SettingsSearchEntry(Strings.Get("SettingsLayout_QuickPanelAtThe"), SettingsSection.Keyboard, "hotkey", "panel", "ctrl+alt+p"),
        new SettingsSearchEntry(Strings.Get("MainWindow_KeyboardShortcuts"), SettingsSection.Keyboard, "cheat sheet", "keys", "f1", "ctrl+/"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_RecordingKeysTitle"), SettingsSection.Keyboard, "stop", "record", "ctrl+alt+s", "ctrl+alt+esc"),
        new SettingsSearchEntry(Strings.Get("SettingsLayout_WhereYourShortcutsAre"), SettingsSection.LibraryAndBackup, "folder", "location", "path", "move"),
        new SettingsSearchEntry(Strings.Get("SettingsLayout_KeepYourShortcutsIn"), SettingsSection.LibraryAndBackup, "onedrive", "sync", "cloud"),
        new SettingsSearchEntry(Strings.Get("SettingsLayout_BackUpYourLibrary"), SettingsSection.LibraryAndBackup, "backup", "restore", "zip", "export"),
        new SettingsSearchEntry(Strings.Get("SettingsLayout_TellMeWhenA"), SettingsSection.Notifications, "toast", "notification", "hotkey"),
        new SettingsSearchEntry(Strings.Get("SettingsLayout_PlayASoundWhen"), SettingsSection.Notifications, "sound", "audio", "chime"),
        new SettingsSearchEntry(Strings.Get("SettingsLayout_PhoneNotificationsTopic"), SettingsSection.Notifications, "phone", "ntfy", "mobile"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_AutomationportalLinks"), SettingsSection.AppsAndLinks, "uri", "protocol", "links", "never", "ask"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_ConnectedApps"), SettingsSection.AppsAndLinks, "files portal", "power plan manager", "desk pal"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_AppsAllowedToRun"), SettingsSection.AppsAndLinks, "callers", "consent", "permissions"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_Models"), SettingsSection.Models, "ai", "portal ai host", "windows ai", "ollama", "api key", "provider"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_ModelLevelFastSmart"), SettingsSection.Models, "ai", "fast", "smart", "best", "model"),
        new SettingsSearchEntry(Strings.Get("SettingsLayout_ShowAdvancedActions"), SettingsSection.Advanced, "expert", "power", "command", "script"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_CommandLineTitle"), SettingsSection.Advanced, "cli", "ap", "terminal", "command line"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_HardwareDrawingTitle"), SettingsSection.Advanced, "hardware", "software", "drawing", "rendering", "gpu", "graphics", "blank"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_CrashReportsTitle"), SettingsSection.Privacy, "sentry", "telemetry", "errors", "privacy"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_PortalToolsTitle"), SettingsSection.Privacy, "pipe", "tools", "portal apps"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_RemoveTitle"), SettingsSection.Privacy, "uninstall", "remove", "links", "data", "restore"),
        new SettingsSearchEntry(Strings.Get("SettingsPage_About"), SettingsSection.About, "version", "privacy policy", "logs", "data folder", "welcome", "tour", "what's new"),
    };

    public static SettingsSectionInfo Info(SettingsSection section) => Sections.Single(s => s.Section == section);

    /// <summary>The section a setting lives in, or null when it isn't one.</summary>
    public static SettingsSection? SectionOf(string name) => Items.FirstOrDefault(i => i.Name == name)?.Section;

    public static IEnumerable<SettingsItem> In(SettingsSection section) => Items.Where(i => i.Section == section);
}

