# Automation Portal — User-Guide Facts (Code-Verified)

This reference lists every user-facing feature, setting, keyboard shortcut, protocol, CLI command, trigger, condition, action, safety guard, and numerical limit verified directly in `src/` at base commit `6ad1b4b`.

---

## 1. Identity, Builds, Capabilities & Data Storage

### App Identity & Runtime Environment
- **Product & Executable**: Product name `"Automation Portal"`, executable `AutomationPortal.exe`, targeting `net10.0-windows10.0.22621.0` with minimum supported Windows `10.0.19041.0` (`src/AutomationPortal.App/AutomationPortal.App.csproj:3-13`).
- **Process Manifest**: Per-Monitor V2 DPI awareness, `longPathAware` enabled, and `asInvoker` execution level (`src/AutomationPortal.App/app.manifest:11-19`).
- **Build Channels**: Store build (`Channel = "store"`, Store Product ID `9PB9C8FHG105`) vs. Personal build (`PERSONAL_BUILD` / `-p:PersonalBuild=true`, `Channel = "personal"`) (`src/AutomationPortal.Core/BuildFlavor.cs:6-12`, `src/AutomationPortal.App/AppHost.cs:621`).
- **Packaged vs. Unpackaged Capabilities**: Unpackaged builds and packages declaring `unvirtualizedResources` allow unvirtualized writes (Start menu, Send To, unvirtualized AppData); the Microsoft Store package omits `unvirtualizedResources`, hiding "Show in Send to and the right-click menu" and "Add to Start menu" in shortcut Details (`src/AutomationPortal.Core/Integration/PackageCapabilities.cs:16-45`, `src/AutomationPortal.Editor/DetailsSheet.cs:90-91`, `src/AutomationPortal.Editor/DetailsSheet.cs:175-182`).
- **UI Languages & RTL**: Ships with 20 `.resx` locales (`Strings.resx` English neutral plus `ar`, `de`, `es`, `fr`, `hi`, `id`, `it`, `ja`, `ko`, `nl`, `pl`, `pt-BR`, `ru`, `sv`, `th`, `tr`, `vi`, `zh-Hans`, `zh-Hant`) (`src/AutomationPortal.App/AutomationPortal.App.csproj:11`). Automatic right-to-left layout, glyph mirroring (`MirrorInRtl`), and LTR islands apply when the UI culture is RTL or overridden via `--lang <tag>` / `AUTOMATIONPORTAL_LANG` (`src/AutomationPortal.Editor/RtlLayout.cs:16-100`).

### Single Instance, Data Roots & Portable Mode
- **Single-Instance Coordination**: Per-user mutex and named pipe keyed `AutomationPortal-<UserSID>`, with an 8-character SHA-256 suffix for a custom data root or portable install (`src/AutomationPortal.Core/Integration/InstanceNames.cs:18-31`, `src/AutomationPortal.Core/Integration/InstanceNames.cs:38-40`). Secondary launches forward arguments over the pipe and exit; the primary instance waits up to `60` seconds for startup readiness (`src/AutomationPortal.App/App.xaml.cs:55-72`).
- **Pipe Limits**: `PipeServer` accepts up to `4` MB (`DefaultMaxRequestBytes`) per request line with a `10`-second read timeout (`src/AutomationPortal.Core/Integration/Pipe.cs:216-217`).
- **Portable Mode**: An empty `AutomationPortal.portable` marker file beside the executable stores everything in `<exe folder>\Data\Roaming` and `<exe folder>\Data\Local`, skips legacy migration, and registers no shell integration (ignored when packaged) (`src/AutomationPortal.Core/Storage/PortableMode.cs:22-36`, `src/AutomationPortal.Core/Storage/AutomationPortalPaths.cs:73-78`, `src/AutomationPortal.App/AppHost.cs:184`).
- **Custom Data Root Sandbox (`--data-root` / `AUTOMATIONPORTAL_DATA_ROOT`)**: Isolates app data and maps known user folders (`Desktop`, `Documents`, `Downloads`, `Pictures`, `Pictures\Screenshots`, `Music`, `Videos`, `Home`, `OneDrive`, `AppData`, `LocalAppData`) under `<root>\user\<Name>` and temp under `<root>\temp` (`src/AutomationPortal.Core/UserFolders.cs:35-75`). `TestRootGuard` blocks writes/moves/deletes outside `<root>`, blocks system-wide changes (e.g., wallpaper), and disables crash reports (`src/AutomationPortal.Core/UserFolders.cs:116-135`, `src/AutomationPortal.App/Startup/CrashReporting.cs:34-35`).
- **Legacy Folder Migration**: When `%APPDATA%\Automation Portal` / `%LOCALAPPDATA%\Automation Portal` is absent and `%APPDATA%\Flowmate` / `%LOCALAPPDATA%\Flowmate` exists, files are safely copied into the new folder without deleting the legacy tree (`src/AutomationPortal.Core/Storage/DataRootMigration.cs:3-27`).

### Data Files & Retention Limits
- **Roaming Root**: `settings.json`, `app-ui.json`, `secrets.dat` (DPAPI `CurrentUser` encrypted secrets), `reminders.json`, `saved-values.json`, `ai-providers.json`, `Deleted\`, and relocatable `Library\` (`shortcuts\<guid>.json`, `folders.json`, `automations.json`, `snippets.json`) (`src/AutomationPortal.Core/Storage/AutomationPortalPaths.cs:86-97`, `src/AutomationPortal.Core/Storage/AutomationPortalPaths.cs:104`, `src/AutomationPortal.Actions.Documents/Ai/AiProviders.cs:141-142`, `src/AutomationPortal.App/AppHost.cs:123-125`).
- **Local Root**: `Versions\`, `history\runs-yyyy-MM.jsonl`, `logs\app.log`, `logs\triggers.log`, `temp\`, `file-changes\`, `icons\`, and `trial.json` (`src/AutomationPortal.Core/Storage/AutomationPortalPaths.cs:92-106`, `src/AutomationPortal.Triggers/TriggerHost.cs:79`, `src/AutomationPortal.App/AppHost.Plan.cs:22-26`).
- **Recently Deleted**: Retained locally for `30` days (`KeepFor`); expired items are only purged on a second pass at least `24` hours (`PurgeConfirmAfter`) after first expiry detection (`src/AutomationPortal.Core/Storage/RecentlyDeleted.cs:59-61`).
- **Version History**: Stores up to `30` versions per shortcut (`MaxPerShortcut`) for `90` days (`KeepFor`), merging saves within `10` minutes (`MergeWithin`), capped at `100` MB total (`DefaultMaxTotalBytes`) with `24`-hour two-step purge confirmation (`src/AutomationPortal.Core/Storage/ShortcutVersions.cs:46-52`).
- **Run History**: Stored in monthly JSONL files keeping the newest `1,000` records (`MaxRecords`, trimming after exceeding `1,100`) (`src/AutomationPortal.Core/Storage/Stores.cs:229-268`).
- **File Change Journal & Undo**: Keeps journals and backups for the newest `20` runs (`KeepRuns`) up to `7` days (`KeepFor`), skipping backup copies for files larger than `256` MB (`MaxBackupBytes`), with `24`-hour purge confirmation (`src/AutomationPortal.Core/Storage/FileJournal.cs:154-159`). Notification toast one-click Undo acts immediately within `10` minutes (`AskAfter`) and asks for confirmation afterward (`src/AutomationPortal.App/Services/RunUndo.cs:57-64`).
- **Temp Sweeper**: Cleans temp entries older than `1` day at startup (`src/AutomationPortal.Core/Storage/TempSweeper.cs:8`, `src/AutomationPortal.App/AppHost.Launch.cs:147`).
- **Settings Forward-Version Guard**: If `settings.json` has `SettingsVersion > CurrentVersion` (`1`), the file is copied aside as a backup and left untouched while defaults are used in memory (`src/AutomationPortal.Core/Storage/Stores.cs:54-65`, `src/AutomationPortal.Core/Services/AppSettings.cs:83`).
- **Protected Path Guard**: File actions reject blank paths, bare drive roots, network share roots, Windows, Program Files, user profile/known folders (`Desktop`, `Documents`, `Downloads`, etc.), unmapped device paths, and reparse-point links to them (`src/AutomationPortal.Core/Storage/PathSafety.cs:25-70`).

---

## 2. Launch Arguments, URI Links, Share Target & Windows Integration

### Launch Switches
- `--background`: Start hidden in the system tray without opening the main window (`src/AutomationPortal.Core/Integration/LaunchArguments.cs:91`, `src/AutomationPortal.App/AppHost.cs:97`).
- `--run <name|id>` with optional `--input <text>`, `--files`/`--file <path...>`, and `--token <tok>`: Run a shortcut (`src/AutomationPortal.Core/Integration/LaunchArguments.cs:93-101`, `src/AutomationPortal.Core/Integration/LaunchArguments.cs:116-118`).
- `--import <file>` or bare `.autoportal`/`.flowmate` path: Review and import a shortcut package (`src/AutomationPortal.Core/Integration/LaunchArguments.cs:102-104`, `src/AutomationPortal.Core/Integration/LaunchArguments.cs:132-133`, `src/AutomationPortal.Core/Storage/ShortcutLibraryBase.cs:11-18`).
- `--share-file <path>` (up to `100` unique paths), `--share-text <text>`, `--share-link <url>` (text truncated at `100,000` chars `MaxShareText`): Opens Windows Share target picker (`src/AutomationPortal.Core/Integration/LaunchArguments.cs:108-115`, `src/AutomationPortal.Core/Integration/LaunchArguments.cs:147`, `src/AutomationPortal.App/AppHost.Launch.cs:235`).
- `--unregister`: Remove shell integration entries (`src/AutomationPortal.Core/Integration/LaunchArguments.cs:92`).
- `--data-root <dir>`, `--shell-sandbox <dir>`, `--lang <tag>`, `--show <view>`, `--log <path>`: Isolation/diagnostic/locale options (`src/AutomationPortal.Core/Integration/LaunchArguments.cs:105-107`, `src/AutomationPortal.App/AppHost.Launch.cs:135-140`, `src/AutomationPortal.Editor/RtlLayout.cs:75-79`).
- `--no-global-input`, `--no-activate`, `--fake-recorder`, `--simulate-plan <free|plus|pro|...>`: Automation/test switches (`src/AutomationPortal.App/AppHost.cs:108-112`, `src/AutomationPortal.App/AppHost.Plan.cs:17`).

### `automationportal://` URI Protocol & Security Rules
- **`automationportal://open?page=<page>`**: Opens the main window to one of `library`, `pinned`, `automations`, `snippets`, `gallery`, `history`, or `settings` (`src/AutomationPortal.Core/Integration/LaunchArguments.cs:124`, `src/AutomationPortal.Core/Integration/LaunchArguments.cs:156`).
- **`automationportal://run?name=<name>&id=<guid>&input=<text>`**: Runs a shortcut subject to **Links** policy (`Never`, `Ask`, or `PerShortcut`, default `PerShortcut`) and in-memory `LinkRunLimiter` throttle (`10`-second minimum gap `MinGap` and `20` runs/hour `PerHour`, above which it always prompts) (`src/AutomationPortal.Core/Integration/LaunchArguments.cs:130`, `src/AutomationPortal.Core/Services/AppSettings.cs:115`, `src/AutomationPortal.Core/Integration/LinkPolicy.cs:114-115`).
- **`automationportal://import?file=<localPath>`**: Opens the import review dialog; only local drive paths are accepted (`src/AutomationPortal.Core/Integration/LaunchArguments.cs:130`).
- **`automationportal://pick?path=...`**: Opens the shortcut picker for up to `100` paths (`MaxPickPaths`) and always asks (`src/AutomationPortal.Core/Integration/LaunchArguments.cs:215-225`, `src/AutomationPortal.App/AppHost.Launch.cs:251-259`).
- **`automationportal://new?path=...`**: Opens an unsaved editor window preloaded with up to `100` paths (`MaxNewShortcutLinkPaths`) to test on (`src/AutomationPortal.Core/Integration/LaunchArguments.cs:249-266`, `src/AutomationPortal.App/AppHost.Launch.cs:236-241`).
- **Link Launch Isolation**: When launched via `--link` or an `automationportal:` URI, all non-URI CLI flags on the same command line are stripped by `LaunchArguments.Trusted` (`src/AutomationPortal.Core/Integration/LaunchArguments.cs:55-68`).
- **Copilot Key Launch**: When Windows assigns the Copilot key to Automation Portal and Settings › General › Copilot key is on (default `true`, packaged builds only), pressing it opens Quick Run (`src/AutomationPortal.Core/Services/AppSettings.cs:18`, `src/AutomationPortal.App/AppHost.Launch.cs:242`, `src/AutomationPortal.App/Pages/SettingsPage.xaml.cs:300-301`).

---

## 3. Main Window, Launchpad, Quick Run, Quick Panel & Keyboard Shortcuts

### Main Window & Navigation
- **Window Sizing & State**: Initial size `1180×760`, minimum `460×520`, clamped to monitor work area; remembers bounds and last page/folder (`src/AutomationPortal.App/MainWindow.xaml:7`, `src/AutomationPortal.App/MainWindow.xaml.cs:140-209`). Closing hides to the system tray by default (`KeepRunningInTray = true`) (`src/AutomationPortal.Core/Services/AppSettings.cs:27`).
- **Responsive Title Bar**: Includes Search/Ask bar (`Ctrl+F`, hidden below `520` px width `SearchHiddenBelow`), Actions/Command Palette button (`Ctrl+K`), Pro trial chip (when `<= 7` days left), and navigation buttons (`Automations` `Ctrl+5`, `Run History` `Ctrl+6`, `Settings` `Ctrl+,`) which drop labels below `1100` px (`LabelsBelow`) and collapse Automations/History into a `"More"` flyout below `600` px (`OverflowBelow`) (`src/AutomationPortal.App/Logic/NavigationStateModel.cs:64-68`, `src/AutomationPortal.App/MainWindow.xaml.cs:429-464`).
- **Launchpad Shelves & Folders**: Unified Launchpad displays shelves `Pinned` (`Ctrl+1`), `All Shortcuts` (`Ctrl+2`), `Snippets` (`Ctrl+3`), `Gallery` (`Ctrl+4`), plus folder chips (`src/AutomationPortal.App/MainWindow.xaml.cs:464`).
- **Day Stream Timeline**: Sits beside the Launchpad (collapses to a `48`-px dot rail on narrow layouts), displaying today's past runs, a live `"Now"` marker line, scheduled upcoming runs, event-based automations with inline toggles, undo links, and day navigation up to `7` days back (`MaxDaysBack`) and `7` days ahead (`MaxDaysAhead`) or `Alt+Left`/`Alt+Right` (`src/AutomationPortal.App/Logic/DayStreamStateModel.cs:22`, `src/AutomationPortal.App/Logic/DayStreamStateModel.cs:74`, `src/AutomationPortal.App/Controls/DayStream.xaml.cs:847-864`).

### Quick Run (`Win+Alt+Space`)
- **Global Hotkey**: Defaults to `Win+Alt+Space` (migrated from older `Ctrl+Alt+Space`) (`src/AutomationPortal.Core/Services/AppSettings.cs:84-87`). Also supports **Run on Selected Text** (`Ctrl+Alt+R`, `RunOnSelectionHotkey`) which grabs selected text in the front app and opens Quick Run (`src/AutomationPortal.Core/Services/AppSettings.cs:88-89`).
- **Search & Built-in Providers**: Returns up to `8` shortcut matches (`MaxResults`, matching name, Quick Run alias, and recent runs up to `20` saved IDs in `QuickRunRecents`) (`src/AutomationPortal.App/Services/ShortcutQuickRunProvider.cs:10-60`, `src/AutomationPortal.App/Services/LocalUiSettings.cs:89`). Also includes inline **Calculator** (`= ...`), **Unit Converter**, **Currency Converter** (fetched over HTTP after `350` ms debounce with `6` s timeout), **Date Parser**, **Web Search**, and **Semantic Search** via Portal AI Host embeddings (up to `400` library/gallery items `MaxItems` when query length `>= 3`) (`src/AutomationPortal.App/AppHost.cs:193-199`, `src/AutomationPortal.App/Services/QuickRunExtras.cs:21-120`, `src/AutomationPortal.App/Services/SemanticSearchService.cs:16-46`).
- **Fallbacks**: When typed text is `>= 2` characters (`MinLength`) and matches no library shortcut, Quick Run appends **Ask AI** (or **Set up AI**) and **Make a shortcut** (`Describe it`) rows (`src/AutomationPortal.App/Logic/QuickRunFallbacks.cs:9-40`).
- **Quick Run Keys**: `Enter` runs/copies, `Tab` attaches input text for a selected shortcut, `Esc` closes (`src/AutomationPortal.Editor/UI/KeySheet.cs:48-53`).

### Quick Panel (`Ctrl+Alt+P`) & System Tray
- **Quick Panel**: Global hotkey defaults to `Ctrl+Alt+P` (`QuickPanelHotkey`), opening a cursor-anchored flyout showing up to `24` pinned shortcut tiles (`MaxPinnedTiles`), live running count, Quick Run launcher, and Automation Pause/Resume (`src/AutomationPortal.Core/Services/AppSettings.cs:91`, `src/AutomationPortal.App/Logic/QuickPanelStateModel.cs:49-55`).
- **System Tray Menu**: Lists up to `10` pinned shortcuts (`MaxPinned`), Stop running shortcuts, last failed run shortcut link, and Pause Automations presets (`30` minutes, `1` hour, `Until tomorrow` 06:00 local time, or `Until resumed`) (`src/AutomationPortal.App/Logic/TrayMenuModel.cs:3-20`, `src/AutomationPortal.App/Logic/TrayMenuModel.cs:26-34`). Tooltip is truncated to `127` Windows tray characters (`MaxLength`) (`src/AutomationPortal.App/Logic/TrayTooltip.cs:6-25`).

### Keyboard Shortcuts Summary
- **Anywhere in Main Window**: `Ctrl+K` Command Palette, `Ctrl+/` or `F1` Keyboard Shortcuts sheet (`KeySheet`), `Ctrl+F` Search, `Ctrl+N` New shortcut, `Ctrl+,` Settings, `Ctrl+1`–`Ctrl+4` Launchpad shelves (Pinned, All, Snippets, Gallery), `Ctrl+5` Automations, `Ctrl+6` Run History (`src/AutomationPortal.Editor/UI/KeySheet.cs:16-24`, `src/AutomationPortal.App/MainWindow.xaml.cs:429-464`).
- **Library Grid**: `Enter` Run selected, `Ctrl+E` Edit, `Ctrl+D` Duplicate, `F2` Rename, `Delete` Move to Recently Deleted (with `10`-second Undo bar, `DeleteUndo.BarTime`), `Ctrl+Z` Undo last delete, `Esc` Clear selection (`src/AutomationPortal.Editor/UI/KeySheet.cs:25-33`, `src/AutomationPortal.App/Logic/DeleteUndo.cs:9`, `src/AutomationPortal.App/Pages/LibraryPage.xaml.cs:928-950`).
- **Shortcut Editor Window**: `F5` Run, `Shift+F5` Stop, `Ctrl+F` Search actions, `Ctrl+C`/`X`/`V` Copy/cut/paste steps, `Ctrl+D` Duplicate steps, `Ctrl+A` Select all steps, `Ctrl+Z` Undo, `Ctrl+Y` or `Ctrl+Shift+Z` Redo, `Delete` Delete steps, `Alt+Up`/`Alt+Down` Move steps, `Shift+F10` or `Apps` Step context menu, `Esc` Clear selection, `Alt+D` Details sheet, `Alt+A` Add step, `Alt+C` Record what you do, `F10` More menu, `F1`/`Ctrl+/` KeySheet (`src/AutomationPortal.Editor/UI/KeySheet.cs:34-47`, `src/AutomationPortal.Editor/ShortcutEditorWindow.xaml.cs:484-518`, `src/AutomationPortal.Editor/ShortcutEditorWindow.xaml:116-121`, `src/AutomationPortal.Editor/ShortcutEditorWindow.xaml:205-210`).

---

## 4. Onboarding, Gallery, Templates, Import, Export & Backups

### First-Run Welcome, What's New & Feature Tour
- **Welcome Window**: 3-step onboarding (`WelcomeFlow`: Hello, Starter shortcuts, Try it + Crash reports toggle defaulting on), with Skip / Start with recommended settings / Open Tour options (`src/AutomationPortal.App/Logic/WelcomeFlow.cs:8-41`, `src/AutomationPortal.App/Dialogs/WelcomeWindow.cs:126-149`).
- **What's New**: Shown once on app version upgrades when `Assets/WhatsNew/<version>.json` exists (not on fresh installs, `--background`, or `--data-root`) (`src/AutomationPortal.App/Logic/WhatsNew.cs:25-44`).
- **Feature Tour**: Embedded `Assets/Tour/tour.json` (`Tour.MinStops = 10`, `MaxStops = 14`; `12` stops in `src/AutomationPortal.App/Assets/Tour/tour.json:2-15`) with screenshots, descriptions, Back/Next/Skip navigation, and "Show me" page deep-links (`src/AutomationPortal.App/Logic/Tour.cs:12-79`, `src/AutomationPortal.App/Dialogs/TourWindow.cs:17-39`).
- **Store Update Notice**: Store-packaged builds check once per session after a `10`-second delay for pending Microsoft Store updates (`9PB9C8FHG105`) and allow dismissing per version (`src/AutomationPortal.App/Logic/UpdateNudge.cs:18-67`, `src/AutomationPortal.App/AppHost.cs:610-629`).

### Gallery & Sentence Templates
- **Gallery Organization**: Reads `gallery\index.json` sections (`Start here`: 4, `Get Started`: 8, `Files & Photos`: 8, `Productivity`: 9, `Device`: 4, `AI`: 4, `Automation Ideas`: 5, `Office`: 5 — `47` `.autoportal` packages total in `gallery/`), hiding `"Text Expansion: ..."` items because `SnippetsPage` offers `;date` and `;addr` directly (`src/AutomationPortal.App/Logic/GalleryIndex.cs:8-79`, `src/AutomationPortal.App/Logic/StarterSnippets.cs:9-18`).
- **Start-Here Templates**: 4 interactive sentence templates (`Tidy downloads`, `Convert pictures`, `Set up my workspace`, `Back up a folder`) with live read-only change previews and optional schedule creation (`time.daily`), plus 1 `"Coming Soon"` spreadsheet form-fill card (`src/AutomationPortal.App/Logic/Templates.cs:77-106`, `src/AutomationPortal.App/Dialogs/TemplateSheet.cs:15-105`).
- **Safety Review on Import / Gallery Add**: `.autoportal` and legacy `.flowmate` imports review destructive flags and `ImportRisk` (`RunsPrograms`, `DownloadsFiles`, `SendsData`, `ControlsApps`) before adding, and always create a new GUID and non-colliding `"Name (2)"` (`src/AutomationPortal.Core/Sdk/Descriptors.cs:167-178`, `src/AutomationPortal.App/Pages/GalleryPage.xaml.cs:154-163`, `src/AutomationPortal.App/Dialogs/ImportRestore.cs:11-16`).

### Library Backups & Recently Deleted
- **Backup Zip (`LibraryBackup`)**: Saves to `Documents\Automation Portal backups\Automation Portal backup yyyy-MM-dd HHmmss.zip` (unique `" (n)"` suffix, never overwriting, refuses target inside Library folder), containing `Library\*.json` and `Shortcuts to import\*.autoportal` (`src/AutomationPortal.Core/Storage/LibraryBackup.cs:10-81`).
- **Restore from Backup**: Reads `Shortcuts to import\`, lets the user check which shortcuts to add, and imports them as new copies (`Name (2)`) without overwriting existing shortcuts (`src/AutomationPortal.App/Dialogs/ImportRestore.cs:25-114`).
- **Recently Deleted Dialog**: Lists deleted shortcuts kept locally for `30` days (damaged entries are never auto-purged), with single Restore, single Delete Permanently, and Empty All actions (`src/AutomationPortal.App/Dialogs/RecentlyDeletedDialog.cs:13-190`).

---

## 5. Shortcut Editor, Runner, AI Drafting & Macro Recording

### Editor Capabilities & Metadata (`DetailsSheet`)
- **Shortcut Properties**: Name (up to `80` chars in editor title box), Description, Quick Run Alias, Icon (`WPF-UI SymbolRegular`), Color (`10` picker keys mapped onto `15` palette keys), Folder, Pin to Launchpad/Quick Panel/Tray, Show in Quick Run, Show in Send To & right-click menu (hidden in Store build), Minutes by hand (`1`–`1440` time-saved estimate), Accepted input types (`File`, `Image`, `Text`, `Url`, `Folder`), When no input (`ContinueWithNothing`, `AskForFiles`, `UseClipboard`, `StopAndSay`), Import questions, Run command/URI copy rows, per-shortcut Link policy (`Never`, `Ask`, `Run without asking`), Add to Desktop, Add to Start menu (hidden in Store build), and Export (`.autoportal`) (`src/AutomationPortal.Editor/ShortcutEditorWindow.xaml:92`, `src/AutomationPortal.App/Infrastructure/Palette.cs:10-34`, `src/AutomationPortal.Core/Model/Shortcut.cs:13-40`, `src/AutomationPortal.Editor/DetailsSheet.cs:80-182`).
- **Per-Step Error Policy (`ErrorPolicy`)**: `Stop` (default), `Continue`, or `Retry` (`1`–`10` retries `MinRetries`–`MaxRetries`, default `2`; `0`–`60` s delay `MinRetryDelaySeconds`–`MaxRetryDelaySeconds`, default `1` s) (`src/AutomationPortal.Core/Model/Shortcut.cs:78-105`).
- **Dry Run & Step-Through**: Preview / Dry Run simulates `flow.wait` and `var.saveValue`, runs read-only actions and `IPlansFileChanges` planners safely without mutating files on disk, and skips mutating/external/UI side effects; `ShortcutStepThroughSession` allows stepping one action at a time (`Next step`, `Run to end`, `Stop`) (`src/AutomationPortal.Core/Engine/ShortcutRunner.cs:296-379`, `src/AutomationPortal.Core/Engine/ShortcutStepThroughSession.cs:12-51`, `src/AutomationPortal.Editor/ShortcutEditorWindow.xaml:107-148`).
- **Version History Window**: Lists earlier local versions (merged within `10` min, up to `30` per shortcut / `90` days) with **Open as copy** and **Restore this version** (`src/AutomationPortal.Editor/VersionHistoryWindow.cs:19-60`).
- **When It Runs Card**: Manage the shortcut's global hotkey with live conflict check and view/add/edit linked automations right in the editor (`src/AutomationPortal.Editor/ShortcutEditorWindow.When.cs:19-124`).

### AI Features in the Editor
- **Describe It / Describe a Change**: Generates a new shortcut draft (asking up to `3` clarifying questions in `DescribeItWindow`) or rewrites an existing shortcut from natural language, highlights destructive steps and warnings, suggests automations, and allows one-click Undo or Keep (`src/AutomationPortal.Editor/DescribeItWindow.cs:12-47`, `src/AutomationPortal.Editor/ShortcutEditorWindow.Ai.cs:22-94`, `src/AutomationPortal.Editor/ShortcutEditorWindow.Ai.cs:104-305`).
- **Explain This Shortcut**: Sends the shortcut structure to the configured AI provider (showing the provider's privacy notice line first) and displays a plain-language explanation (`src/AutomationPortal.Editor/ShortcutEditorWindow.Ai.cs:309-394`).

### Macro Recording (`AppRecorder` & `MacroRecorder`)
- **Per-App UI Automation Recording (`AppRecorder`)**: Selected via **Record what you do** (`Alt+C`, enumerating up to `24` open titled windows). Runs a 3-2-1 countdown, captures clicks and typing strictly inside the chosen process using low-level hooks and Windows UI Automation element trees (never storing screen coordinates, ignoring password fields or turning them into `Ask each time` secret prompts), stops on **Ctrl+Alt+S** (`DefaultStopHotkey`) or the floating always-on-top **RecordingBarWindow** Stop/Pause controls, and opens **RecordingReviewDialog** to reorder, edit, set control timeouts (`1`–`300` s, default `10` s), or discard (`src/AutomationPortal.Actions.Windows/Apps/AppControlActions.cs:82-90`, `src/AutomationPortal.Triggers/Recorder/AppRecorder.cs:14-62`, `src/AutomationPortal.Core/AppControl/UiSteps.cs:12-30`, `src/AutomationPortal.App/Dialogs/RecordDialogs.cs:15-160`, `src/AutomationPortal.App/Shell/RecordingBarWindow.cs:19-93`).
- **General Coordinate Recorder (`MacroRecorder`)**: Uses default stop hotkey **Ctrl+Alt+Esc** (`DefaultStopHotkey`), supports `DropWaits` ("Ignore waits"), and pauses hooks cleanly without recording pauses as waits; Settings › Keyboard documents both stop shortcuts (`Ctrl+Alt+S   Ctrl+Alt+Esc`) (`src/AutomationPortal.Triggers/Recorder/MacroRecorder.cs:14-55`, `src/AutomationPortal.App/Pages/SettingsPage.xaml:326`). Both recorders refuse to start when `--no-global-input` is active (`src/AutomationPortal.Triggers/Recorder/AppRecorder.cs:74`, `src/AutomationPortal.Triggers/Recorder/MacroRecorder.cs:67`).

### Runner Limits & Variables
- **Execution Caps (`ShortcutRunner`)**: Maximum nested shortcut depth `MaxDepth = 16`, concurrent top-level runs `MaxConcurrentRuns = 8` (waiting up to `SlotWaitTimeout = 60s`), loop iterations/items `MaxLoopIterations = 100_000`, and logged steps per run `MaxLoggedSteps = 500` (`src/AutomationPortal.Core/Engine/ShortcutRunner.cs:8-14`, `src/AutomationPortal.Core/Engine/ShortcutRunner.cs:444-465`, `src/AutomationPortal.Core/Engine/ShortcutRunner.cs:552`).
- **Sensitive Output Masking**: Actions with `SensitiveOutput = true` (`text.password`, `clip.get`, `ui.ask`, `ui.askMany`) have their output replaced with `"(hidden)"` in Run History step logs (`src/AutomationPortal.Core/Engine/ShortcutRunner.cs:508`, `src/AutomationPortal.Core/Engine/ShortcutRunner.cs:556`), and cannot be expanded into `adv.runCommand` scripts (`src/AutomationPortal.Actions.Windows/Advanced/RunCommandAction.cs:63-64`).
- **Magic & Built-in Variables**: Output variables per step plus `Shortcut Input`, `Repeat Item`, `Repeat Index`, and `Menu Result` (`src/AutomationPortal.Actions.Windows/Advanced/RunCommandAction.cs:88-96`). `If` supports `22` condition operators across Text (`9`), Number (`7`), Date (`4`), and Boolean (`2`) (`src/AutomationPortal.Core/Values/ConditionOperators.cs:36-48`).

---

## 6. Plans, Trial & Store Licensing

- **Tiers & Limits (`TierRules`, `AddOnIds`)**:
  - **Free**: Up to `5` shortcuts (`FreeShortcuts`); cannot create new automations (`src/AutomationPortal.App/Logic/Entitlements.cs:104-116`).
  - **Plus** (Store ID `9NVRQ54GH9MG`): Up to `25` shortcuts (`PlusShortcuts`); cannot create new automations (`src/AutomationPortal.App/Logic/Entitlements.cs:12`, `src/AutomationPortal.App/Logic/Entitlements.cs:105-116`).
  - **Pro** (Store ID `9P2SZ6TN4TZ1`, or Plus-to-Pro Upgrade `9NSFZH0G10B8`): Unlimited shortcuts + creating new automations (`src/AutomationPortal.App/Logic/Entitlements.cs:13-15`, `src/AutomationPortal.App/Logic/Entitlements.cs:86`, `src/AutomationPortal.App/Logic/Entitlements.cs:108-116`).
  - **Unpackaged Builds**: Always Pro (`SellsAddOns = false`) (`src/AutomationPortal.App/AppHost.Plan.cs:16-20`).
  - **Non-Destructive Expiry**: Existing shortcuts and automations beyond the plan limit stay intact and keep running after trial expiry (`src/AutomationPortal.App/Dialogs/TrialEndedDialog.cs:9-21`).
- **14-Day Pro Trial (`ProTrial`)**: `TrialDays = 14`; title-bar chip appears at `<= 7` days remaining (`ChipFromDaysLeft = 7`); expiry notification at `<= 1` day left (`ToastFromDaysLeft = 1`). Stored redundantly in `trial.json` and `HKCU` with monotonic `LastSeenUtc` (`LastSeenGranularity = 1` hour) (`src/AutomationPortal.App/Logic/ProTrial.cs:37-42`, `src/AutomationPortal.App/AppHost.Plan.cs:22-26`).

---

## 7. Automations, Triggers (42), Conditions (11) & Runaway Safety

### Automation Engine Rules & Limits (`AutomationEngine`)
- **4-Step Wizard**: Trigger selection -> Trigger options + "Only if..." conditions -> Existing or new shortcut -> Settings (`Immediately` or `AskFirst`, `NotifyWhenRun`, `CooldownMinutes`, `AllowFrequentRuns`, `RunIfMissed`) (`src/AutomationPortal.App/Logic/AutomationWizardState.cs:5-36`, `src/AutomationPortal.App/Logic/AutomationWizardState.cs:138-149`).
- **Runaway Loop Breaker**: If an automation runs `60` times (`RunawayRuns`) within `10` minutes (`RunawayWindow`), it is paused automatically with reason `"ran too often"` unless `AllowFrequentRuns` is on, `AskFirst` is enabled, or the trigger is user-initiated (`key.shortcut`, `key.typed`) (`src/AutomationPortal.Triggers/Automations/AutomationEngine.cs:144-148`, `src/AutomationPortal.Triggers/Automations/AutomationEngine.cs:436-440`, `src/AutomationPortal.Triggers/Automations/AutomationEngine.cs:553-587`).
- **File-Watch Loop Prevention**: File-watching triggers enforce at least a `5`-second cooldown (`MinimumFileWatchCooldownSeconds`) counted from the end of a run, track files created/moved/removed by the run for `30` minutes (`TouchedKeepFor`) by size/timestamps, and ignore `.autoportal-tmp`, `.autoportal-copying-`, `.autoportal-old-`, and `.autoportal-new-` files (`src/AutomationPortal.Triggers/Automations/AutomationEngine.cs:100`, `src/AutomationPortal.Triggers/Automations/AutomationEngine.cs:136`, `src/AutomationPortal.Triggers/Automations/AutomationEngine.cs:530-546`, `src/AutomationPortal.Core/Storage/PathSafety.cs:34-41`).
- **Missed Schedule Catch-Up**: `15` seconds (`CatchUpDelay`) after startup or PC wake, automations with `RunIfMissed` enabled (`time.daily`, `time.monthly`, `time.interval`, `time.once`) run once for missed times within the last `24` hours (`MissedSchedule.MaxAge`) (`src/AutomationPortal.Triggers/Automations/AutomationEngine.cs:133`, `src/AutomationPortal.Triggers/Automations/AutomationEngine.cs:190-247`, `src/AutomationPortal.Triggers/Automations/MissedSchedule.cs:9-16`).
- **Condition Evaluation Timeout**: Each "Only if..." condition has a `10`-second timeout (`src/AutomationPortal.Triggers/Automations/AutomationEngine.cs:697`).
- **In-Memory Activity Log**: Keeps up to `200` events per automation (`PerAutomationLimit`) and `2,000` total (`TotalLimit`) since app startup (`src/AutomationPortal.Triggers/Automations/AutomationActivityLog.cs:15-16`).

### Triggers (42 total across 11 categories)
- **Apps (4)**:
  - `app.opened` — *When an app opens* (`src/AutomationPortal.Triggers/Providers/SystemAppTriggers.cs:218`)
  - `app.closed` — *When an app closes* (`src/AutomationPortal.Triggers/Providers/SystemAppTriggers.cs:232`)
  - `app.focused` — *When an app comes to the front* (`500` ms debounce) (`src/AutomationPortal.Triggers/Providers/SystemAppTriggers.cs:246-269`)
  - `app.event` — *When another app sends an event* (e.g., Desk Pal break/focus/pause events over local pipe; filterable by `breakKind`) (`src/AutomationPortal.Triggers/Providers/AppEventTriggers.cs:148-163`)
- **Calls & Screen (3)**:
  - `call.started` — *When I'm in a call* (`any` mic/camera, `mic`, or `camera`) (`src/AutomationPortal.Triggers/Providers/CallAndScreenTriggers.cs:41`)
  - `call.ended` — *When a call ends* (`src/AutomationPortal.Triggers/Providers/CallAndScreenTriggers.cs:55`)
  - `screen.screenshotTaken` — *When I take a screenshot* (Screenshots folder + optional Snipping Tool clipboard snips) (`src/AutomationPortal.Triggers/Providers/CallAndScreenTriggers.cs:70-77`)
- **Clipboard (1)**:
  - `clip.changed` — *When I copy something* (`any`, `text`, `link`, `image`, `files`, or `contains`; ignores own copies and password managers) (`src/AutomationPortal.Triggers/Providers/DeviceKeyboardClipboardTriggers.cs:211-220`)
- **Devices (4)**:
  - `device.bluetooth` — *When a Bluetooth device connects* (paired device, connect/disconnect) (`src/AutomationPortal.Triggers/Providers/DeviceKeyboardClipboardTriggers.cs:9-18`)
  - `device.usb` — *When a USB device connects* (plugged in/unplugged) (`src/AutomationPortal.Triggers/Providers/DeviceKeyboardClipboardTriggers.cs:42-51`)
  - `device.display` — *When a monitor is connected* (connected/disconnected) (`src/AutomationPortal.Triggers/Providers/DeviceKeyboardClipboardTriggers.cs:75-80`)
  - `device.audio` — *When the sound output changes* (any or specific device) (`src/AutomationPortal.Triggers/Providers/DeviceKeyboardClipboardTriggers.cs:100-108`)
- **Files & Drives (3)**:
  - `file.changed` — *When files change in a folder* (`added`/`changed`/`removed`, kind/extension filter, subfolders, `1`–`60` s grouping window, default `3` s) (`src/AutomationPortal.Triggers/Providers/FileNetworkPowerTriggers.cs:9-22`)
  - `file.arrived` — *When a file arrives in a folder* (`3`–`60` s file settle wait default `10` s, `1`–`120` min run gap default `2` min, max `5` files per fire `MaxFilesPerFire`) (`src/AutomationPortal.Triggers/Providers/FileNetworkPowerTriggers.cs:262-281`)
  - `drive.connected` — *When a USB drive is plugged in or removed* (`src/AutomationPortal.Triggers/Providers/FileNetworkPowerTriggers.cs:295-302`)
- **Keyboard (2)**:
  - `key.shortcut` — *A keyboard shortcut* (global or scoped to one front app) (`src/AutomationPortal.Triggers/Providers/DeviceKeyboardClipboardTriggers.cs:134-142`)
  - `key.typed` — *When I type a phrase* (`>= 2` chars, optional `replace` with text result & `matchCase`; ignores password fields) (`src/AutomationPortal.Triggers/Providers/DeviceKeyboardClipboardTriggers.cs:170-189`)
- **Network (4)**:
  - `net.wifiJoined` — *When I join Wi-Fi* (`src/AutomationPortal.Triggers/Providers/FileNetworkPowerTriggers.cs:354`)
  - `net.wifiLeft` — *When I leave Wi-Fi* (`src/AutomationPortal.Triggers/Providers/FileNetworkPowerTriggers.cs:368`)
  - `net.online` — *When the internet comes back* (`src/AutomationPortal.Triggers/Providers/FileNetworkPowerTriggers.cs:398`)
  - `net.offline` — *When the internet drops* (`src/AutomationPortal.Triggers/Providers/FileNetworkPowerTriggers.cs:412`)
- **Power (5)**:
  - `power.pluggedIn` — *When the charger is plugged in* (`src/AutomationPortal.Triggers/Providers/FileNetworkPowerTriggers.cs:445`)
  - `power.unplugged` — *When the charger is unplugged* (`src/AutomationPortal.Triggers/Providers/FileNetworkPowerTriggers.cs:459`)
  - `power.plan` — *When the power plan changes* (`src/AutomationPortal.Triggers/Providers/FileNetworkPowerTriggers.cs:479`)
  - `power.battery` — *When the battery level changes* (`below`/`above` `1`–`99`%, default `20`%) (`src/AutomationPortal.Triggers/Providers/FileNetworkPowerTriggers.cs:511-519`)
  - `power.saver` — *When Battery saver changes* (`on`/`off`) (`src/AutomationPortal.Triggers/Providers/FileNetworkPowerTriggers.cs:542-547`)
- **System (7)**:
  - `notif.arrived` — *When a notification arrives* (Store package + Windows notification access required; filters by app/title/text, `0`–`3600` s cooldown default `10` s, optional `includeOwn`, polls every `2` s when permitted / `15` s when denied) (`src/AutomationPortal.Triggers/Providers/NotificationTriggers.cs:131-167`)
  - `system.signIn` — *When I sign in* (`4` s startup delay on initial load) (`src/AutomationPortal.Triggers/Providers/SystemAppTriggers.cs:20-35`)
  - `system.wake` — *When the PC wakes up* (`5` s delay) (`src/AutomationPortal.Triggers/Providers/SystemAppTriggers.cs:47-61`)
  - `system.lock` — *When the PC is locked* (`src/AutomationPortal.Triggers/Providers/SystemAppTriggers.cs:89`)
  - `system.unlock` — *When the PC is unlocked* (`src/AutomationPortal.Triggers/Providers/SystemAppTriggers.cs:103`)
  - `system.idle` — *When I've been away* (`1`–`720` min, default `5` min, polled every `5` s) (`src/AutomationPortal.Triggers/Providers/SystemAppTriggers.cs:117-138`)
  - `system.back` — *When I come back* (`1`–`720` min away, default `5` min, polled every `2` s) (`src/AutomationPortal.Triggers/Providers/SystemAppTriggers.cs:146-169`)
- **Time (6)**:
  - `time.daily` — *At a time of day* (`time` default `08:00`, selected days of week) (`src/AutomationPortal.Triggers/Providers/TimeTriggers.cs:10-14`)
  - `time.monthly` — *Once a month* (`day` `1`–`31`, `nth` `First`–`Last` weekday, or `last` day; default `09:00`) (`src/AutomationPortal.Triggers/Providers/TimeTriggers.cs:34-46`)
  - `time.interval` — *Every few minutes or hours* (`1`–`1440` `minutes`/`hours`, default `30` min; optional active hours window, `10` min sleep grace) (`src/AutomationPortal.Triggers/Providers/TimeTriggers.cs:76-98`)
  - `time.once` — *On a date and time* (one-shot, disables after running, `10` min late grace) (`src/AutomationPortal.Triggers/Providers/TimeTriggers.cs:113-132`)
  - `time.sun` — *At sunrise or sunset* (`at`/`before`/`after` `0`–`360` min) (`src/AutomationPortal.Triggers/Providers/TimeTriggers.cs:144-153`)
  - `cal.eventSoon` — *Before a calendar event* (`0`–`1440` min before default `10` min, `.ics` / `webcal://` URL refreshed every `15` min) (`src/AutomationPortal.Triggers/Providers/TimeTriggers.cs:200-233`)
- **Web & Weather (3)**:
  - `web.rssNew` — *New item in an RSS feed* (`5`–`1440` min poll default `30` min; remembers up to `500` seen item IDs) (`src/AutomationPortal.Triggers/Providers/WebTriggers.cs:10-55`)
  - `web.pageChanged` — *A web page changes* (`5`–`1440` min poll default `60` min, `MaxBytes = 3` MB, optional `contains` text) (`src/AutomationPortal.Triggers/Providers/WebTriggers.cs:67-95`)
  - `weather.alert` — *Weather alert* (`rain`, `snow`, `above`, `below`; `1`–`48` h lookahead default `6` h; °C/°F; polls Open-Meteo every `30` min) (`src/AutomationPortal.Triggers/Providers/WebTriggers.cs:141-199`)

### Conditions ("Only if...", 11 total)
- `cond.timeBetween` — *Time of day* (`from`–`to`, supports overnight ranges) (`src/AutomationPortal.Triggers/Providers/Conditions.cs:51-58`)
- `cond.days` — *Day of the week* (`src/AutomationPortal.Triggers/Providers/Conditions.cs:65-68`)
- `cond.power` — *Power source* (`battery` / `plugged`) (`src/AutomationPortal.Triggers/Providers/Conditions.cs:79-82`)
- `cond.powerPlan` — *Power plan* (`src/AutomationPortal.Triggers/Providers/Conditions.cs:93-99`)
- `cond.battery` — *Battery level* (`below`/`above` `1`–`99`%) (`src/AutomationPortal.Triggers/Providers/Conditions.cs:112-119`)
- `cond.wifi` — *Wi-Fi network* (connected / not connected to any or named network) (`src/AutomationPortal.Triggers/Providers/Conditions.cs:130-138`)
- `cond.appRunning` — *App is running* (`running` / `notRunning`) (`src/AutomationPortal.Triggers/Providers/Conditions.cs:152-159`)
- `cond.appFront` — *App is in front* (`front` / `notFront`) (`src/AutomationPortal.Triggers/Providers/Conditions.cs:175-182`)
- `cond.notFullscreen` — *Not in a full-screen app* (`src/AutomationPortal.Triggers/Providers/Conditions.cs:198-200`)
- `cond.online` — *Internet connection* (`working` / `not working`) (`src/AutomationPortal.Triggers/Providers/Conditions.cs:211-214`)
- `cond.inCall` — *In a call* (`inCall` / `notInCall`) (`src/AutomationPortal.Triggers/Providers/Conditions.cs:225-228`)

---

## 8. Text Expansion Snippets

- **Trigger & Case**: Global keyboard hook watches enabled snippets' abbreviations and replaces typed text in any non-password window (`src/AutomationPortal.Triggers/Typing/SnippetExpansionService.cs:13-59`). When `MatchCase = false` (default), typed casing adapts the output (`;Hi` capitalizes first letter; `;HI` upper-cases all) (`src/AutomationPortal.Core/Model/Snippet.cs:16`, `src/AutomationPortal.Core/Model/Snippet.cs:71-79`).
- **Supported Placeholders (`SnippetExpander`)**: `{date}`, `{date:<.NET format>}`, `{time}`, `{time:<.NET format>}`, `{clipboard}`, `{cursor}` (moves caret back to placeholder position), and `{input:<Label>}` (prompts a single form for distinct fill-in labels before pasting) (`src/AutomationPortal.Core/Model/Snippet.cs:12-62`, `src/AutomationPortal.Triggers/Typing/SnippetExpansionService.cs:75-103`).
- **Backspace Undo**: Pressing `Backspace` within `5` seconds (`UndoWindow`) of an expansion restores the typed abbreviation (`src/AutomationPortal.Triggers/Typing/TypingEngine.cs:18-63`).
- **Starter Snippets**: Empty Snippets page offers `;date` (`{date:yyyy-MM-dd}`) and `;addr` (`{input:My address}`) (`src/AutomationPortal.App/Logic/StarterSnippets.cs:12-18`).

---

## 9. Actions Catalog (232 actions across 23 categories)

> **Flags**: **Adv** = hidden unless Settings › Show advanced actions (`src/AutomationPortal.Core/Sdk/Descriptors.cs:136`); **Destr** = `IsDestructive` / **CondDestr** = `DestructiveWhenChoice` or `DestructiveWhenOn` (`src/AutomationPortal.Core/Sdk/Descriptors.cs:138-160`); **Sens** = `SensitiveOutput` hidden from history logs (`src/AutomationPortal.Core/Sdk/Descriptors.cs:144`, `src/AutomationPortal.Core/Engine/ShortcutRunner.cs:556`); **Net** = `NeedsInternet` (`src/AutomationPortal.Core/Sdk/Descriptors.cs:145`); **Risk** = `ImportRisk` prompt on import (`src/AutomationPortal.Core/Sdk/Descriptors.cs:147-178`).

### Advanced (1)
- `adv.runCommand` — *Run Command* (`PowerShell` Base64-encoded UTF-8 or `cmd`; timeout default `60` s; rejects sensitive variables, empty variables unless `allowEmpty`, and relative/wildcard paths unless `allowPatterns`; **Adv, Risk**) (`src/AutomationPortal.Actions.Windows/Advanced/RunCommandAction.cs:5-82`).

### AI (7)
- `ai.ask` — *Ask AI* (**Net**) (`src/AutomationPortal.Actions.Documents/Ai/AiActions.cs:59`)
- `ai.summarize` — *Summarize* (**Net**) (`src/AutomationPortal.Actions.Documents/Ai/AiActions.cs:110`)
- `ai.rewrite` — *Rewrite Text* (**Net**) (`src/AutomationPortal.Actions.Documents/Ai/AiActions.cs:137`)
- `ai.translate` — *Translate Text* (**Net**) (`src/AutomationPortal.Actions.Documents/Ai/AiActions.cs:165`)
- `ai.extract` — *Extract Information* (**Net**) (`src/AutomationPortal.Actions.Documents/Ai/AiActions.cs:192`)
- `ai.describeImage` — *Describe Image* (**Net**) (`src/AutomationPortal.Actions.Documents/Ai/AiActions.cs:219`)
- `ai.fileAsk` — *Ask AI about a new file* (**CondDestr**) (`src/AutomationPortal.Actions.Documents/Ai/AiFileWatch.cs:189`)

### Apps & Windows (28)
- `app.open` — *Open App* (`src/AutomationPortal.Actions.Windows/Apps/AppActions.cs:6`)
- `app.quit` — *Quit App* (**CondDestr** when `force`) (`src/AutomationPortal.Actions.Windows/Apps/AppActions.cs:52`)
- `app.isRunning` — *Is App Running* (`src/AutomationPortal.Actions.Windows/Apps/AppActions.cs:114`)
- `app.list` — *Get Running Apps* (`src/AutomationPortal.Actions.Windows/Apps/AppActions.cs:134`)
- `app.front` — *Get Front App* (`src/AutomationPortal.Actions.Windows/Apps/AppActions.cs:153`)
- `app.switch` — *Switch to App* (`src/AutomationPortal.Actions.Windows/Apps/AppActions.cs:173`)
- `app.waitFor` — *Wait for App to Open/Close* (`src/AutomationPortal.Actions.Windows/Apps/AppActions.cs:215`)
- `app.openFile` — *Open Files* (**Risk**) (`src/AutomationPortal.Actions.Windows/Apps/AppActions.cs:251`)
- `app.reveal` — *Show in File Explorer* (`src/AutomationPortal.Actions.Windows/Apps/AppActions.cs:296`)
- `app.revealInFilesPortal` — *Show in Files Portal* (uses `filesportal:reveal?path=...` or Explorer fallback) (`src/AutomationPortal.Actions.Windows/Apps/FilesPortalActions.cs:16-56`)
- `text.getSelected` — *Get Selected Text* (`src/AutomationPortal.Actions.Windows/Apps/ContextActions.cs:38`)
- `web.currentPage` — *Get Current Web Page* (`src/AutomationPortal.Actions.Windows/Apps/ContextActions.cs:119`)
- `win.arrange` — *Arrange Window* (`src/AutomationPortal.Actions.Windows/Apps/WindowActions.cs:38`)
- `win.onTop` — *Keep Window on Top* (`src/AutomationPortal.Actions.Windows/Apps/WindowActions.cs:146`)
- `win.showDesktop` — *Show Desktop* (`src/AutomationPortal.Actions.Windows/Apps/WindowActions.cs:176`)
- `win.close` — *Close Window* (`src/AutomationPortal.Actions.Windows/Apps/WindowActions.cs:206`)
- `win.list` — *Get Windows* (`src/AutomationPortal.Actions.Windows/Apps/WindowActions.cs:228`)
- `win.saveLayout` — *Save Window Layout* (`src/AutomationPortal.Actions.Windows/Apps/WindowActions.cs:260`)
- `win.restoreLayout` — *Restore Window Layout* (`src/AutomationPortal.Actions.Windows/Apps/WindowActions.cs:289`)
- `uia.click` — *Click a Button in an App* (**Risk**) (`src/AutomationPortal.Actions.Windows/Apps/AppControlActions.cs:101`)
- `uia.type` — *Type into a Field in an App* (**Risk**) (`src/AutomationPortal.Actions.Windows/Apps/AppControlActions.cs:125`)
- `uia.pressEnter` — *Press Enter in a Field in an App (can't replay yet)* (raises explanatory failure if reached; **Risk**) (`src/AutomationPortal.Actions.Windows/Apps/AppControlActions.cs:168`, `src/AutomationPortal.Core/AppControl/UiSteps.cs:109-113`)
- `uia.waitWindow` — *Wait for a Window* (**Risk**) (`src/AutomationPortal.Actions.Windows/Apps/AppControlActions.cs:186`)
- `deskpal.break` — *Desk Pal: Start a Break* (`stretch`/`water`/`eyes`/`walk`) (`src/AutomationPortal.Actions.Windows/Apps/DeskPalActions.cs:16-21`)
- `deskpal.focusOn` — *Desk Pal: Focus On* (`5`–`120` min, default `25`) (`src/AutomationPortal.Actions.Windows/Apps/DeskPalActions.cs:31-36`)
- `deskpal.focusOff` — *Desk Pal: Focus Off* (`src/AutomationPortal.Actions.Windows/Apps/DeskPalActions.cs:46`)
- `deskpal.pause` — *Desk Pal: Pause* (`5`–`480` min, default `30`) (`src/AutomationPortal.Actions.Windows/Apps/DeskPalActions.cs:59-64`)
- `deskpal.resume` — *Desk Pal: Resume* (`src/AutomationPortal.Actions.Windows/Apps/DeskPalActions.cs:74`)
- `deskpal.status` — *Get Desk Pal Status* (`src/AutomationPortal.Actions.Windows/Apps/DeskPalActions.cs:87`)

### Clipboard (3)
- `clip.get` — *Get Clipboard* (**Sens**) (`src/AutomationPortal.Actions.Windows/Clipboard/ClipboardActions.cs:5`)
- `clip.set` — *Copy to Clipboard* (`src/AutomationPortal.Actions.Windows/Clipboard/ClipboardActions.cs:29`)
- `clip.clear` — *Clear Clipboard* (`src/AutomationPortal.Actions.Windows/Clipboard/ClipboardActions.cs:75`)

### Dates (6)
- `date.date` — *Date* (`src/AutomationPortal.Actions.Content/Actions/DateActions.cs:7`)
- `date.current` — *Current Date* (`src/AutomationPortal.Actions.Content/Actions/DateActions.cs:34`)
- `date.format` — *Format Date* (`src/AutomationPortal.Actions.Content/Actions/DateActions.cs:49`)
- `date.adjust` — *Adjust Date* (`src/AutomationPortal.Actions.Content/Actions/DateActions.cs:109`)
- `date.between` — *Get Time Between Dates* (`src/AutomationPortal.Actions.Content/Actions/DateActions.cs:203`)
- `date.parse` — *Get Dates from Input* (`src/AutomationPortal.Actions.Content/Actions/DateActions.cs:275`)

### Device & Settings (42)
- `dev.setVolume` — *Set Volume* (`src/AutomationPortal.Actions.Windows/Devices/AudioActions.cs:6`)
- `dev.changeVolume` — *Turn Volume Up/Down* (`src/AutomationPortal.Actions.Windows/Devices/AudioActions.cs:29`)
- `dev.getVolume` — *Get Volume* (`src/AutomationPortal.Actions.Windows/Devices/AudioActions.cs:63`)
- `dev.mute` — *Mute Sound* (`src/AutomationPortal.Actions.Windows/Devices/AudioActions.cs:104`)
- `dev.micMute` — *Mute Microphone* (`src/AutomationPortal.Actions.Windows/Devices/AudioActions.cs:119`)
- `dev.audioOutput` — *Set Sound Output Device* (`src/AutomationPortal.Actions.Windows/Devices/AudioActions.cs:157`)
- `dev.audioInput` — *Set Microphone* (`src/AutomationPortal.Actions.Windows/Devices/AudioActions.cs:172`)
- `dev.appVolume` — *Set App Volume* (`src/AutomationPortal.Actions.Windows/Devices/AudioActions.cs:187`)
- `dev.displayMode` — *Set Display Mode* (`src/AutomationPortal.Actions.Windows/Devices/DisplayActions.cs:19`)
- `dev.resolution` — *Set Screen Resolution & Refresh Rate* (`src/AutomationPortal.Actions.Windows/Devices/DisplayActions.cs:52`)
- `dev.hdr` — *Turn HDR On/Off* (`src/AutomationPortal.Actions.Windows/Devices/DisplayActions.cs:104`)
- `dev.monitorInput` — *Switch Monitor Input* (`src/AutomationPortal.Actions.Windows/Devices/DisplayActions.cs:154`)
- `dev.brightness` — *Set Brightness* (`src/AutomationPortal.Actions.Windows/Devices/DisplayActions.cs:201`)
- `dev.keepAwake` — *Keep PC Awake* (`src/AutomationPortal.Actions.Windows/Devices/PowerActions.cs:20`)
- `dev.battery` — *Get Battery Level* (`src/AutomationPortal.Actions.Windows/Devices/PowerActions.cs:51`)
- `dev.powerMode` — *Set Power Mode* (`src/AutomationPortal.Actions.Windows/Devices/PowerActions.cs:94`)
- `dev.lock` — *Lock PC* (`src/AutomationPortal.Actions.Windows/Devices/PowerActions.cs:118`)
- `dev.sleep` — *Sleep* (`src/AutomationPortal.Actions.Windows/Devices/PowerActions.cs:137`)
- `dev.power` — *Shut Down / Restart / Sign Out / Hibernate* (**Destr**) (`src/AutomationPortal.Actions.Windows/Devices/PowerActions.cs:162`)
- `dev.screenOff` — *Turn Off Screen* (`src/AutomationPortal.Actions.Windows/Devices/PowerActions.cs:205`)
- `dev.settings` — *Open Settings Page* (`src/AutomationPortal.Actions.Windows/Devices/PowerActions.cs:226`)
- `dev.recycleBin` — *Empty Recycle Bin* (**Destr**) (`src/AutomationPortal.Actions.Windows/Devices/PowerActions.cs:255`)
- `dev.powerPlan.switch` — *Switch Power Plan* (**Destr**) (`src/AutomationPortal.Actions.Windows/Devices/PowerPlanActions.cs:13`)
- `dev.powerPlan.get` — *Get Current Power Plan* (`src/AutomationPortal.Actions.Windows/Devices/PowerPlanActions.cs:45`)
- `dev.powerPlan.list` — *List Power Plans* (`src/AutomationPortal.Actions.Windows/Devices/PowerPlanActions.cs:74`)
- `ppm.plan` — *Power Plan Manager: Switch Plan* (**Destr**) (`src/AutomationPortal.Actions.Windows/Devices/PowerPlanActions.cs:196`)
- `ppm.preset` — *Power Plan Manager: Apply Preset* (Pro; **Destr**) (`src/AutomationPortal.Actions.Windows/Devices/PowerPlanActions.cs:208`)
- `ppm.limit` — *Power Plan Manager: Set Charge Limit* (`50`–`100`%, default `80`%, Pro; **Destr**) (`src/AutomationPortal.Actions.Windows/Devices/PowerPlanActions.cs:220-224`)
- `ppm.topup` — *Power Plan Manager: Top Up Battery* (Pro; **Destr**) (`src/AutomationPortal.Actions.Windows/Devices/PowerPlanActions.cs:242`)
- `ppm.pause` — *Power Plan Manager: Pause Charging* (Pro; **Destr**) (`src/AutomationPortal.Actions.Windows/Devices/PowerPlanActions.cs:250`)
- `ppm.resume` — *Power Plan Manager: Resume Charging* (Pro; **Destr**) (`src/AutomationPortal.Actions.Windows/Devices/PowerPlanActions.cs:258`)
- `ppm.calibrate` — *Power Plan Manager: Calibrate Battery* (Pro; **Destr**) (`src/AutomationPortal.Actions.Windows/Devices/PowerPlanActions.cs:266`)
- `ppm.keepawake` — *Power Plan Manager: Keep Awake* (**Destr**) (`src/AutomationPortal.Actions.Windows/Devices/PowerPlanActions.cs:274`)
- `ppm.show` — *Open Power Plan Manager* (`15` page targets; **Destr**) (`src/AutomationPortal.Actions.Windows/Devices/PowerPlanActions.cs:124-128`, `src/AutomationPortal.Actions.Windows/Devices/PowerPlanActions.cs:287`)
- `ppm.status` — *Get Power Plan Manager Status* (`src/AutomationPortal.Actions.Windows/Devices/PowerPlanManagerStatus.cs:169`)
- `ppm.presets` — *Get Power Plan Manager Presets* (`src/AutomationPortal.Actions.Windows/Devices/PowerPlanManagerStatus.cs:197`)
- `dev.theme` — *Set Light/Dark Mode* (`src/AutomationPortal.Actions.Windows/Devices/SystemActions.cs:8`)
- `dev.wallpaper` — *Set Wallpaper* (`src/AutomationPortal.Actions.Windows/Devices/SystemActions.cs:55`)
- `dev.wifi` — *Turn Wi-Fi On/Off* (`src/AutomationPortal.Actions.Windows/Devices/SystemActions.cs:116`)
- `dev.bluetooth` — *Turn Bluetooth On/Off* (`src/AutomationPortal.Actions.Windows/Devices/SystemActions.cs:133`)
- `dev.joinWifi` — *Connect to Wi-Fi* (`src/AutomationPortal.Actions.Windows/Devices/SystemActions.cs:150`)
- `dev.network` — *Get Network Details* (`src/AutomationPortal.Actions.Windows/Devices/SystemActions.cs:178`)
- `dev.details` — *Get Device Details* (`src/AutomationPortal.Actions.Windows/Devices/SystemActions.cs:228`)

### Email & Sharing (4)
- `mail.compose` — *Compose Email* (`src/AutomationPortal.Actions.Documents/Mail/MailActions.cs:84`)
- `mail.send` — *Send Email via Outlook* (**Destr, Risk**) (`src/AutomationPortal.Actions.Documents/Mail/MailActions.cs:121`)
- `share.phone` — *Send to My Phone* (posts to `https://ntfy.sh/<topic>`, topic `[A-Za-z0-9_-]{1,64}`, message truncated at `4,000` UTF-8 bytes; uses `NtfyTopic` setting when blank; **Net, Risk**) (`src/AutomationPortal.Actions.Documents/Mail/ShareActions.cs:13-36`, `src/AutomationPortal.Actions.Documents/Mail/ShareActions.cs:74-100`)
- `share.share` — *Share…* (Windows Share sheet) (`src/AutomationPortal.Actions.Documents/Mail/ShareActions.cs:123`)

### Files & Folders (20)
- `file.renamePattern` — *Rename Files by Pattern* (**Adv**) (`src/AutomationPortal.Actions.Documents/Files/BulkRename.cs:201`)
- `file.rename` — *Rename Files* (`src/AutomationPortal.Actions.Documents/Files/ChangeActions.cs:7`)
- `file.move` — *Move Files* (**CondDestr**) (`src/AutomationPortal.Actions.Documents/Files/ChangeActions.cs:206`)
- `file.copy` — *Copy Files* (**Destr/CondDestr**) (`src/AutomationPortal.Actions.Documents/Files/ChangeActions.cs:223`)
- `file.delete` — *Delete Files* (**Destr**) (`src/AutomationPortal.Actions.Documents/Files/ChangeActions.cs:240`)
- `file.newFolder` — *Create Folder* (`src/AutomationPortal.Actions.Documents/Files/ChangeActions.cs:315`)
- `file.save` — *Save File* (**CondDestr**) (`src/AutomationPortal.Actions.Documents/Files/ChangeActions.cs:369`)
- `file.append` — *Append to Text File* (`src/AutomationPortal.Actions.Documents/Files/ChangeActions.cs:465`)
- `file.readText` — *Get Text from Document* (`src/AutomationPortal.Actions.Documents/Files/ChangeActions.cs:531`)
- `file.zip` — *Make Zip* (`src/AutomationPortal.Actions.Documents/Files/ChangeActions.cs:557`)
- `file.unzip` — *Extract Zip* (`src/AutomationPortal.Actions.Documents/Files/ChangeActions.cs:591`)
- `file.selected` — *Get Selected Files in File Explorer* (`src/AutomationPortal.Actions.Documents/Files/ChangeActions.cs:635`)
- `file.compare` — *Compare Files* (`src/AutomationPortal.Actions.Documents/Files/CompareHash.cs:122`)
- `file.hash` — *Get File Hash* (`src/AutomationPortal.Actions.Documents/Files/CompareHash.cs:167`)
- `file.get` — *Get File* (`src/AutomationPortal.Actions.Documents/Files/FindActions.cs:78`)
- `file.getFolder` — *Get Folder* (`src/AutomationPortal.Actions.Documents/Files/FindActions.cs:98`)
- `file.contents` — *Get Contents of Folder* (`src/AutomationPortal.Actions.Documents/Files/FindActions.cs:137`)
- `file.find` — *Find Files* (`src/AutomationPortal.Actions.Documents/Files/FindActions.cs:174`)
- `file.filter` — *Filter Files* (`src/AutomationPortal.Actions.Documents/Files/FindActions.cs:212`)
- `file.details` — *Get Details of Files* (`src/AutomationPortal.Actions.Documents/Files/FindActions.cs:240`)

### Images (11)
- `img.compress` — *Compress Media* (`src/AutomationPortal.Actions.Documents/Images/CompressImagesAction.cs:3`)
- `img.resize` — *Resize Images* (`src/AutomationPortal.Actions.Documents/Images/ImageActions.cs:77`)
- `img.convert` — *Convert Images* (`src/AutomationPortal.Actions.Documents/Images/ImageActions.cs:119`)
- `img.crop` — *Crop Images* (`src/AutomationPortal.Actions.Documents/Images/ImageActions.cs:154`)
- `img.rotate` — *Rotate / Flip Images* (`src/AutomationPortal.Actions.Documents/Images/ImageActions.cs:198`)
- `img.combine` — *Combine Images* (`src/AutomationPortal.Actions.Documents/Images/ImageActions.cs:228`)
- `img.details` — *Get Details of Images* (`src/AutomationPortal.Actions.Documents/Images/ImageActions.cs:273`)
- `img.stripInfo` — *Remove Photo Info* (`src/AutomationPortal.Actions.Documents/Images/ImageActions.cs:354`)
- `img.addText` — *Add Text to Image* (`src/AutomationPortal.Actions.Documents/Images/ImageActions.cs:380`)
- `img.removeBackground` — *Remove Background* (on-device Windows Copilot+ PC feature; packaged app) (`src/AutomationPortal.Actions.Documents/Images/OnDeviceImagingActions.cs:3`, `src/AutomationPortal.Actions.Documents/Images/OnDeviceImaging.cs:9-12`)
- `img.readText` — *Read Text in Image* (on-device Windows Copilot+ PC feature; packaged app) (`src/AutomationPortal.Actions.Documents/Images/OnDeviceImagingActions.cs:42`, `src/AutomationPortal.Actions.Documents/Images/OnDeviceImaging.cs:9-12`)

### Keyboard & Mouse (5)
- `input.type` — *Type Text* (`src/AutomationPortal.Actions.Windows/Input/InputActions.cs:6`)
- `input.keys` — *Press Keys* (`src/AutomationPortal.Actions.Windows/Input/InputActions.cs:34`)
- `input.click` — *Click* (`src/AutomationPortal.Actions.Windows/Input/InputActions.cs:111`)
- `input.moveMouse` — *Move Mouse* (`src/AutomationPortal.Actions.Windows/Input/InputActions.cs:139`)
- `input.scroll` — *Scroll* (`src/AutomationPortal.Actions.Windows/Input/InputActions.cs:160`)

### Lists & Lookups (10)
- `content.list` — *List* (`src/AutomationPortal.Core/Actions/VariableAndUiActions.cs:154`)
- `content.dict` — *Dictionary* (`src/AutomationPortal.Core/Actions/VariableAndUiActions.cs:170`)
- `list.getItem` — *Get Item from List* (`src/AutomationPortal.Actions.Content/Actions/ListActions.cs:8`)
- `list.sort` — *Sort List* (`src/AutomationPortal.Actions.Content/Actions/ListActions.cs:62`)
- `list.unique` — *Remove Duplicates* (`src/AutomationPortal.Actions.Content/Actions/ListActions.cs:159`)
- `list.filter` — *Filter List* (`src/AutomationPortal.Actions.Content/Actions/ListActions.cs:185`)
- `dict.getValue` — *Get Dictionary Value* (`src/AutomationPortal.Actions.Content/Actions/ListActions.cs:226`)
- `dict.setValue` — *Set Dictionary Value* (`src/AutomationPortal.Actions.Content/Actions/ListActions.cs:276`)
- `dict.fromInput` — *Get Dictionary from Input* (`src/AutomationPortal.Actions.Content/Actions/ListActions.cs:321`)
- `dict.toJson` — *Make JSON Text* (`src/AutomationPortal.Actions.Content/Actions/ListActions.cs:398`)

### Notes & Reminders (8)
- `cal.addEvent` — *Add Calendar Event* (`src/AutomationPortal.Actions.Documents/Mail/CalendarActions.cs:5`)
- `cal.getEvents` — *Get Calendar Events* (`src/AutomationPortal.Actions.Documents/Mail/CalendarActions.cs:85`)
- `note.add` — *Add to Note* (writes `Documents\Automation Portal Notes\<name>.md` atomically via temp file, keeping previous version as `<name>.md.autoportal-bak`) (`src/AutomationPortal.Actions.Documents/Notes/NoteActions.cs:86`, `src/AutomationPortal.Actions.Documents/Notes/NoteActions.cs:6-60`)
- `note.get` — *Get Note* (`src/AutomationPortal.Actions.Documents/Notes/NoteActions.cs:116`)
- `note.open` — *Open Note* (`src/AutomationPortal.Actions.Documents/Notes/NoteActions.cs:141`)
- `rem.add` — *Remind Me* (`src/AutomationPortal.Actions.Documents/Notes/ReminderActions.cs:15`)
- `rem.timer` — *Start Timer* (`src/AutomationPortal.Actions.Documents/Notes/ReminderActions.cs:69`)
- `rem.list` — *Get Upcoming Reminders* (`src/AutomationPortal.Actions.Documents/Notes/ReminderActions.cs:106`)

### Numbers (9)
- `content.number` — *Number* (`src/AutomationPortal.Core/Actions/VariableAndUiActions.cs:139`)
- `num.calculate` — *Calculate* (`src/AutomationPortal.Actions.Content/Actions/NumberActions.cs:7`)
- `num.expression` — *Calculate Expression* (`src/AutomationPortal.Actions.Content/Actions/NumberActions.cs:58`)
- `num.round` — *Round Number* (`src/AutomationPortal.Actions.Content/Actions/NumberActions.cs:83`)
- `num.random` — *Random Number* (`src/AutomationPortal.Actions.Content/Actions/NumberActions.cs:126`)
- `num.format` — *Format Number* (`src/AutomationPortal.Actions.Content/Actions/NumberActions.cs:168`)
- `num.convertUnits` — *Convert Measurement* (`src/AutomationPortal.Actions.Content/Actions/NumberActions.cs:253`)
- `num.stats` — *Calculate Statistics* (`src/AutomationPortal.Actions.Content/Actions/NumberActions.cs:283`)
- `num.currency` — *Convert Currency* (**Net**) (`src/AutomationPortal.Actions.Content/Actions/NumberActions.cs:332`)

### PDF (6)
- `pdf.make` — *Make PDF* (`src/AutomationPortal.Actions.Documents/Pdf/PdfActions.cs:29`)
- `pdf.merge` — *Combine PDFs* (`src/AutomationPortal.Actions.Documents/Pdf/PdfActions.cs:96`)
- `pdf.split` — *Split PDF* (`src/AutomationPortal.Actions.Documents/Pdf/PdfActions.cs:135`)
- `pdf.text` — *Get Text from PDF* (`src/AutomationPortal.Actions.Documents/Pdf/PdfActions.cs:207`)
- `pdf.details` — *Get Details of PDF* (`src/AutomationPortal.Actions.Documents/Pdf/PdfActions.cs:239`)
- `pdf.toImages` — *Make Images from PDF* (`src/AutomationPortal.Actions.Documents/Pdf/PdfActions.cs:301`)

### Screen (4)
- `screen.capture` — *Take Screenshot* (`src/AutomationPortal.Actions.Windows/Screen/ScreenActions.cs:7`)
- `screen.ocr` — *Get Text from Image* (`src/AutomationPortal.Actions.Windows/Screen/ScreenActions.cs:68`)
- `screen.grabText` — *Grab Text from Screen* (`src/AutomationPortal.Actions.Windows/Screen/ScreenActions.cs:101`)
- `screen.pickColor` — *Pick Color from Screen* (`src/AutomationPortal.Actions.Windows/Screen/ScreenActions.cs:132`)

### Scripting (11)
- `flow.comment` — *Comment* (`src/AutomationPortal.Core/Actions/FlowActions.cs:3`)
- `flow.if` — *If* (`src/AutomationPortal.Core/Actions/FlowActions.cs:18`)
- `flow.menu` — *Choose from Menu* (`src/AutomationPortal.Core/Actions/FlowActions.cs:32`)
- `flow.repeat` — *Repeat* (`0`–`100,000` times) (`src/AutomationPortal.Core/Actions/FlowActions.cs:50-59`)
- `flow.repeatEach` — *Repeat with Each* (`src/AutomationPortal.Core/Actions/FlowActions.cs:64`)
- `flow.wait` — *Wait* (`src/AutomationPortal.Core/Actions/FlowActions.cs:78`)
- `flow.stop` — *Stop This Shortcut* (`src/AutomationPortal.Core/Actions/FlowActions.cs:99`)
- `flow.output` — *Stop and Output* (`src/AutomationPortal.Core/Actions/FlowActions.cs:113`)
- `flow.runShortcut` — *Run Shortcut* (`src/AutomationPortal.Core/Actions/FlowActions.cs:129`)
- `flow.nothing` — *Nothing* (`src/AutomationPortal.Core/Actions/FlowActions.cs:178`)
- `flow.waitUntil` — *Wait Until* (`src/AutomationPortal.Actions.Windows/Apps/WaitUntilAction.cs:66`)

### Show & Ask (7)
- `ui.showResult` — *Show Result* (`src/AutomationPortal.Core/Actions/VariableAndUiActions.cs:188`)
- `ui.alert` — *Show Alert* (`src/AutomationPortal.Core/Actions/VariableAndUiActions.cs:209`)
- `ui.ask` — *Ask for Input* (**Sens**) (`src/AutomationPortal.Core/Actions/VariableAndUiActions.cs:237`)
- `ui.askMany` — *Ask for Several Things* (**Sens**) (`src/AutomationPortal.Core/Actions/VariableAndUiActions.cs:270`)
- `ui.chooseList` — *Choose from List* (`src/AutomationPortal.Core/Actions/VariableAndUiActions.cs:321`)
- `ui.notify` — *Show Notification* (supports buttons, reply box, `timeout >= 5` s default `60` s) (`src/AutomationPortal.Core/Actions/VariableAndUiActions.cs:348-364`)
- `ui.preview` — *Preview* (`src/AutomationPortal.Core/Actions/VariableAndUiActions.cs:388`)

### Sound & Media (8)
- `media.playPause` — *Play/Pause* (`src/AutomationPortal.Actions.Windows/Media/MediaActions.cs:92`)
- `media.next` — *Skip Forward* (`src/AutomationPortal.Actions.Windows/Media/MediaActions.cs:127`)
- `media.previous` — *Skip Back* (`src/AutomationPortal.Actions.Windows/Media/MediaActions.cs:146`)
- `media.nowPlaying` — *Get What's Playing* (`src/AutomationPortal.Actions.Windows/Media/MediaActions.cs:165`)
- `media.playSound` — *Play Sound* (`src/AutomationPortal.Actions.Windows/Media/MediaActions.cs:258`)
- `media.speak` — *Speak Text* (`src/AutomationPortal.Actions.Windows/Media/SpeechActions.cs:11`)
- `media.dictate` — *Dictate Text* (**Risk**) (`src/AutomationPortal.Actions.Windows/Media/SpeechActions.cs:80`)
- `media.record` — *Record Audio* (`src/AutomationPortal.Actions.Windows/Media/SpeechActions.cs:185`)

### Spreadsheets (3)
- `sheet.read` — *Read Spreadsheet* (`src/AutomationPortal.Actions.Content/Actions/SpreadsheetActions.cs:6`)
- `sheet.addRow` — *Add Row to Spreadsheet* (**Destr**) (`src/AutomationPortal.Actions.Content/Actions/SpreadsheetActions.cs:57`)
- `sheet.makeCsv` — *Make CSV from List* (`src/AutomationPortal.Actions.Content/Actions/SpreadsheetActions.cs:91`)

### Text (15)
- `content.text` — *Text* (`src/AutomationPortal.Core/Actions/VariableAndUiActions.cs:124`)
- `text.combine` — *Combine Text* (`src/AutomationPortal.Actions.Content/Actions/TextActions.cs:9`)
- `text.split` — *Split Text* (`src/AutomationPortal.Actions.Content/Actions/TextActions.cs:35`)
- `text.replace` — *Replace Text* (`src/AutomationPortal.Actions.Content/Actions/TextActions.cs:87`)
- `text.case` — *Change Case* (`src/AutomationPortal.Actions.Content/Actions/TextActions.cs:126`)
- `text.cleanup` — *Clean Up Text* (`src/AutomationPortal.Actions.Content/Actions/TextActions.cs:196`)
- `text.getPart` — *Get Part of Text* (`src/AutomationPortal.Actions.Content/Actions/TextActions.cs:241`)
- `text.find` — *Find in Text* (`src/AutomationPortal.Actions.Content/Actions/TextActions.cs:337`)
- `content.count` — *Count* (`src/AutomationPortal.Actions.Content/Actions/TextActions.cs:433`)
- `text.fromInput` — *Get Text from Input* (`src/AutomationPortal.Actions.Content/Actions/TextActions.cs:475`)
- `text.encode` — *Encode / Decode* (`src/AutomationPortal.Actions.Content/Actions/TextActions.cs:501`)
- `text.hash` — *Make Hash* (**Adv**) (`src/AutomationPortal.Actions.Content/Actions/TextActions.cs:549`)
- `text.password` — *Generate Password* (CSPRNG; `4`–`128` characters default `16`, or `3`–`12` words passphrase default `4`; **Sens**) (`src/AutomationPortal.Actions.Content/Actions/PasswordAndQrActions.cs:70-92`)
- `text.qrMake` — *Make QR Code* (`src/AutomationPortal.Actions.Content/Actions/PasswordAndQrActions.cs:112`)
- `text.qrRead` — *Read QR Code / Barcode* (`src/AutomationPortal.Actions.Content/Actions/PasswordAndQrActions.cs:172`)

### Variables (5)
- `var.set` — *Set Variable* (`src/AutomationPortal.Core/Actions/VariableAndUiActions.cs:3`)
- `var.add` — *Add to Variable* (`src/AutomationPortal.Core/Actions/VariableAndUiActions.cs:30`)
- `var.get` — *Get Variable* (`src/AutomationPortal.Core/Actions/VariableAndUiActions.cs:57`)
- `var.saveValue` — *Save Value* (persists across runs in `saved-values.json`) (`src/AutomationPortal.Core/Actions/VariableAndUiActions.cs:74`)
- `var.loadValue` — *Get Saved Value* (`src/AutomationPortal.Core/Actions/VariableAndUiActions.cs:100`)

### Weather & Location (6)
- `weather.current` — *Get Current Weather* (**Net**) (`src/AutomationPortal.Actions.Content/Actions/WeatherActions.cs:37`)
- `weather.forecast` — *Get Weather Forecast* (**Net**) (`src/AutomationPortal.Actions.Content/Actions/WeatherActions.cs:64`)
- `loc.find` — *Find Location by Name* (**Net**) (`src/AutomationPortal.Actions.Content/Actions/WeatherActions.cs:102`)
- `loc.current` — *Get Current Location* (`src/AutomationPortal.Actions.Windows/Location/LocationActions.cs:5`)
- `loc.distance` — *Get Distance* (`src/AutomationPortal.Actions.Windows/Location/LocationActions.cs:33`)
- `loc.maps` — *Show in Maps* (`src/AutomationPortal.Actions.Windows/Location/LocationActions.cs:64`)

### Web (13)
- `web.fetch` — *Get Contents of URL* (**Net**) (`src/AutomationPortal.Actions.Content/Actions/WebActions.cs:10`)
- `web.download` — *Download File* (**Net, Risk**) (`src/AutomationPortal.Actions.Content/Actions/WebActions.cs:164`)
- `web.pageText` — *Get Web Page Text* (**Net**) (`src/AutomationPortal.Actions.Content/Actions/WebActions.cs:203`)
- `web.pageLinks` — *Get Links from Web Page* (**Net**) (`src/AutomationPortal.Actions.Content/Actions/WebActions.cs:247`)
- `web.pageImages` — *Get Images from Web Page* (**Net**) (`src/AutomationPortal.Actions.Content/Actions/WebActions.cs:294`)
- `web.open` — *Open URLs* (`src/AutomationPortal.Actions.Content/Actions/WebActions.cs:341`)
- `web.search` — *Search the Web* (`src/AutomationPortal.Actions.Content/Actions/WebActions.cs:394`)
- `web.urlPart` — *Get Part of URL* (`src/AutomationPortal.Actions.Content/Actions/WebActions.cs:442`)
- `web.expand` — *Expand Short Link* (**Net**) (`src/AutomationPortal.Actions.Content/Actions/WebActions.cs:499`)
- `web.cleanUrl` — *Remove Tracking from Link* (**Net**) (`src/AutomationPortal.Actions.Content/Actions/WebActions.cs:523`)
- `web.rss` — *Get Items from RSS Feed* (**Net**) (`src/AutomationPortal.Actions.Content/Actions/WebActions.cs:544`)
- `web.publicIp` — *Get Public IP Address* (**Net**) (`src/AutomationPortal.Actions.Content/Actions/WebActions.cs:581`)
- `web.isUp` — *Check if Website Is Up* (**Net**) (`src/AutomationPortal.Actions.Content/Actions/WebActions.cs:609`)

---

## 10. Settings, AI Providers, Portal Tools & Privacy

### Settings Sections (`SettingsLayout`)
1. **Appearance**: Theme (`System`, `Light`, `Dark`), Accent (`Preset` with `11` colors defaulting to `Jade`, or `Windows`), Window background (`Mica`, `Acrylic`, `Solid`), Corners (`Rounded` 4/8px, `Square` 0/2px, `ExtraRound` 8/16px), Density (`Standard` 1.0, `Compact` 0.85, `Comfortable` 1.15), Text size (`90%`–`150%` steps `[90, 100, 110, 125, 150]`), Motion (`FollowWindows`, `Reduced`, `Off`), Tile look (`Cards`, `Compact`), Tile size (`Medium`, `Small`, `Large`), Tile colour (`Family`, `MyColours`), Revert, and Reset Appearance (`src/AutomationPortal.Core/Services/AppSettings.cs:39-77`, `src/AutomationPortal.Core/Services/AppearanceSettings.cs:7-68`, `src/AutomationPortal.App/Logic/SettingsLayout.cs:33-44`).
2. **General**: Start with Windows, Copilot key opens Quick Run (packaged builds only), Keep running in tray, Where I am (city or coordinates for sunrise/sunset & weather alerts), Plan (`Free`/`Plus`/`Pro`/Trial, shown when `SellsAddOns`), and Ask before file-changing runs (`AskBeforeFileChangingRuns`, default `true`) (`src/AutomationPortal.App/Pages/SettingsPage.xaml.cs:159-160`, `src/AutomationPortal.App/Pages/SettingsPage.xaml.cs:299-303`, `src/AutomationPortal.Core/Services/AppSettings.cs:92-108`).
3. **Keyboard**: Hotkey recorders for Quick Run (`Win+Alt+Space`), Run on Selected Text (`Ctrl+Alt+R`), Quick Panel (`Ctrl+Alt+P`), and display of Stop Recording keys (`Ctrl+Alt+S` / `Ctrl+Alt+Esc`) (`src/AutomationPortal.Core/Services/AppSettings.cs:85-91`, `src/AutomationPortal.App/Pages/SettingsPage.xaml:286-326`).
4. **Library & Backup**: Relocatable library path (`LibraryFolder`), Backup now, Restore from backup (`src/AutomationPortal.Core/Services/AppSettings.cs:97`, `src/AutomationPortal.App/Logic/SettingsLayout.cs:21`).
5. **Notifications**: Notify on hotkey runs (`NotifyOnHotkeyRuns`, default `true`), Play run sounds (`PlayRunSounds` in `app-ui.json`), and `ntfy` topic (`NtfyTopic`) (`src/AutomationPortal.Core/Services/AppSettings.cs:106-134`, `src/AutomationPortal.App/Pages/SettingsPage.xaml.cs:314-317`).
6. **Other Apps & Links**: `LinksMode` (`Never`, `Ask`, `PerShortcut`), Connected Apps status, and Allowed Callers list (`src/AutomationPortal.Core/Services/AppSettings.cs:115-123`).
7. **Models (AI)**: `AiModelTier` (`Fast`, `Smart`, `Best` default `Best`) and AI providers configured in `ai-providers.json` with keys encrypted in `secrets.dat`:
   - Cloud: `Claude (Anthropic)`, `ChatGPT (OpenAI)`, `Google Gemini`, `DeepSeek`, `Kimi (Moonshot AI)`, `Microsoft Azure OpenAI / Copilot`, `Custom (OpenAI-compatible)` (`src/AutomationPortal.Actions.Documents/Ai/AiProviders.cs:50-68`).
   - On-device / Local: `Ollama` (`http://localhost:11434/v1`), `LM Studio` (`http://localhost:1234/v1`), `Portal AI Host` (Store ID `9MW5MTZ8LWP8`, localhost port `41870`), and `Windows AI` (Phi Silica on packaged Copilot+ PCs) (`src/AutomationPortal.Actions.Documents/Ai/AiProviders.cs:63-69`, `src/AutomationPortal.Actions.Documents/Ai/PortalAiHost/PortalAiHostConstants.cs:14-35`, `src/AutomationPortal.Ai.Windows/WindowsAiProvider.cs:20-37`).
8. **Advanced**: Show advanced actions (`ShowAdvancedActions`) and CLI info (`src/AutomationPortal.Core/Services/AppSettings.cs:99`, `src/AutomationPortal.App/Pages/SettingsPage.xaml.cs:311`).
9. **Privacy & Portal Tools**:
   - **Crash Reports**: On unless turned off (`CrashReportsChoice`), using Sentry EU region with `CrashReportRedactor` scrubbing URLs, emails, drive/UNC paths, filenames, quoted text, SIDs, `DOMAIN\user`, tokens/API keys, Windows user name, and machine name (`src/AutomationPortal.Core/Services/AppSettings.cs:33-36`, `src/AutomationPortal.App/Startup/CrashReporting.cs:9-17`, `src/AutomationPortal.App/Startup/CrashReportRedactor.cs:47-65`).
   - **Share with AI Portal (`ShareWithPortalApps`)**: Off by default (`false`). When enabled (and not running under `--data-root`), opens named pipe `PortalTools.2.automation.<UserSID>` exclusively for **AI Portal** (`34458MindtheApp.AIPortal_24e29cj9741rt` or portable `AIPortal.exe` with `portable.flag`), exposing `automation.list` (max `200`), `automation.run` (text max `20,000` chars, output max `20,000` chars, always prompts user before running; files cannot be passed), and `automation.status` (max `50` records, output preview max `200` chars) (`src/AutomationPortal.Core/Services/AppSettings.cs:38`, `src/AutomationPortal.App/Integration/PortalToolsHost.cs:8-37`, `src/AutomationPortal.PortalTools/AutomationTools.cs:16-54`).
   - **Remove Links / Remove Links & Data**: Unregisters shell links or removes app data (`src/AutomationPortal.App/AppHost.RemoveData.cs:13-44`, `src/AutomationPortal.Core/Services/AppSettings.cs:16`).
10. **About**: App version/channel line and **Send feedback** (`mailto:mindthaapp@gmail.com`) (`src/AutomationPortal.App/Pages/SettingsPage.xaml.cs:323-334`, `src/AutomationPortal.App/Logic/FeedbackLink.cs:6-12`).

---

## 11. Command-Line Interface (`ap.exe`)

- **Commands**: `list [--json]`, `run "Name" [--input <text|->] [--file <path>]... [--files-from <list.txt|->] [--from <caller>] [--from-name <app>] [--ai] [--json] [--no-wait]`, `preview "Name" [--input <text|->] [--file <path>]... [--files-from <list.txt|->] [--json]`, `tools` (JSON tool schemas up to `64`-char normalized names), `new --file <path>...`, `import <file.autoportal>...`, `export "Name" <file.autoportal> [--force]` (uses `"Name (2).autoportal"` unless `--force`), `capabilities [--json]`, `--help`/`-h`, `--version`/`-v` (`src/AutomationPortal.Cli/Program.cs:13-39`, `src/AutomationPortal.Core/Integration/ShortcutTools.cs:13`).
- **Consent & Offline Fallback**: If the main app is running, `ap` sends requests over the per-instance pipe; if not, `ap` executes non-interactive/non-mutating commands in-process via `CliHost`, while commands requiring consent (`--ai`, `--from`, file-changing steps, or `ap new`) launch the background app to prompt the user (`src/AutomationPortal.Cli/Program.cs:324-343`, `src/AutomationPortal.Cli/CliHost.cs:20-53`, `src/AutomationPortal.Core/Engine/ShortcutRunner.cs:43-65`).
- **Exit Codes**: `0` done, `1` failed, `2` wrong arguments, `3` shortcut not found, `4` cancelled or stopped, `5` file or import problem, `6` not run / denied (`src/AutomationPortal.Cli/Program.cs:36-37`).
