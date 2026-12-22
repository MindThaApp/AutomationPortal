# AutomationPortal Flyout, Overlay & Teardown Rules

This document defines the shared `Portal.Shell.Flyouts` light-dismiss and ghost-free teardown contract for every tray flyout, popup, overlay, palette, and toast in AutomationPortal.

## 1. Shared `Portal.Shell.Flyouts` Components

- **Core state & registry (`src/AutomationPortal.Core/Shell/Flyouts/LightDismissFlyoutState.cs`):**
  - `LightDismissFlyoutState` — deterministic lifecycle state machine (`Hidden -> Showing -> Open -> Hiding -> Hidden` and terminal `Closed`), generation counter for rapid open/close safety, tray-click toggle grace (`TrayToggleGraceMs = 400`), companion settle window (`DefaultCompanionSettleMs = 300`), and system-event dismissal rules.
  - `FlyoutInstanceRegistry` — process-wide single-instance guard (`FlyoutInstanceRegistry.Shared`) that dismisses any active light-dismiss flyout before opening another, and supports fleet-wide `DismissAll(reason)`.
- **WPF / Win32 controller (`src/AutomationPortal.App/Shell/Flyouts/`):**
  - `LightDismissWindow` — base `FluentWindow` subclass exposing `LightDismissFlyoutController`.
  - `LightDismissFlyoutController` — handles `TryForceForeground` (`SetForegroundWindow`) activation, `WM_ACTIVATE` (`WA_INACTIVE`) + `Window.Deactivated`, `Esc` handling, owned-popup exclusion (`ContextMenu`, `ComboBox`, `ToolTip`), `Window.Closing` / `WM_CLOSE` cancel-to-hide guard for reusable flyouts (or clean close for one-shot palettes), and `WindowLifecycleSubclass`.
  - `FlyoutWindowTeardown` — `PrepareShow` / `SafeHide` / `TryForceForeground` / `IsOwnedPopup` / `ApplyNoActivateStyle` / `SetBackdropSuspended`.
  - `WindowLifecycleSubclass` — HWND subclass handling `WM_ACTIVATE`, `WM_KEYDOWN` (`VK_ESCAPE`), `WM_CLOSE`, `WM_WTSSESSION_CHANGE` (`WTS_SESSION_LOCK` / `WTS_SESSION_UNLOCK`), `WM_POWERBROADCAST` (`PBT_APMSUSPEND` / `PBT_APMRESUMESUSPEND` / `PBT_APMRESUMEAUTOMATIC`), `WM_DISPLAYCHANGE`, `WM_DPICHANGED`, and `TaskbarCreated`.

## 2. Inventory of Flyouts, Overlays, Palettes, Popups & Toasts in AutomationPortal

| Surface | Type | Activation / Dismiss Rule | Teardown & Lifecycle Guard |
|---|---|---|---|
| `QuickPanelWindow` (`LightDismissWindow`) | Tray flyout / pointer panel (`WindowBackdropType.Acrylic`) | Light-dismiss: `TryForceForeground` on open; closes on outside click, `Esc`, deactivation, or second tray click (`HandleTrayClick` 400 ms grace). Stays open on inside control clicks (e.g., `PauseButton` toggle) and owned tooltips. | `LightDismissFlyoutController` + `FlyoutWindowTeardown.SafeHide`: cancels `Opacity` & `Slide` animations, suspends & removes `WindowBackdrop`, disables DWM non-client shadow (`DWMNCRP_DISABLED`), cloaks, calls `Window.Hide()` + `ShowWindow(SW_HIDE)`. Cancels `Closing` unless `QuitFlyout()` on exit. |
| `QuickRunWindow` (`LightDismissWindow`) | Top-center Spotlight-style search & inline AI palette (`WindowBackdropType.Acrylic`) | Light-dismiss: `TryForceForeground` on open; closes on outside click, `Esc`, deactivation, or running a non-persistent action. Stays open on clicks/typing in `Box`, `AnswerPanel`, `CopyAnswer`, and `Tab` locked input. | `LightDismissFlyoutController` + `FlyoutWindowTeardown.SafeHide`: cancels `Opacity` & `Slide` animations, cancels pending AI ask requests & hides `AnswerPanel`, removes `WindowBackdrop` & DWM shadow, cloaks, hides via `Window.Hide()` + `ShowWindow(SW_HIDE)`. |
| `CommandPaletteWindow` (`LightDismissWindow`) | In-app `Ctrl+K` command palette (`WindowBackdropType.Acrylic`, `closeOnHide: true`) | Light-dismiss: `TryForceForeground` on open; closes on outside click, `Esc`, deactivation, or selecting an entry. Stays open on clicks/typing inside search box. | `LightDismissFlyoutController` + `FlyoutWindowTeardown.SafeHide` + `FlyoutInstanceRegistry.Shared` single-instance guard before `Close()`. Dismisses on session lock/unlock, sleep/resume, display/DPI change, and `TaskbarCreated`. |
| `TrayService` (`H.NotifyIcon.Wpf` `TaskbarIcon` + `ContextMenu`) | System tray icon & right-click context menu | Left-click routes through `QuickPanelWindow.Flyout.HandleTrayClick()`. Right-click dismisses any active `FlyoutInstanceRegistry.Shared` flyout before opening the WPF `ContextMenu`. | `ContextMenu` light-dismisses via WPF `StaysOpen = false`; `MenuMotion` resets scale/opacity animations on `Closed`; `TrayService.Dispose()` closes open menu before disposing `TaskbarIcon`. |
| `RecordingBarWindow` (`Window`) | Non-activating always-on-top macro recording bar (`AllowsTransparency = true`, `WS_EX_NOACTIVATE`) | Non-activating (`ShowActivated = false`, `Focusable = false` on buttons) so recorded app retains input focus. Closes on Stop button, stop hotkey, session lock, or power suspend; re-places on display/DPI change or `TaskbarCreated`. | `WindowLifecycleSubclass` + `TearDownVisuals()`: stops `_tick` timer and `_dot` infinite pulse animation, clears `DropShadowEffect`, calls `FlyoutWindowTeardown.SafeHide` (cloak + `SW_HIDE`) on `Closing`/`Closed`. |
| `ScreenSelection.OverlayWindow` (`Window`) | Full-screen per-monitor transparent region/point picker (`AllowsTransparency = true`) | Completes on click/drag selection; cancels on `Esc`, right-click, cancellation token, session lock, power suspend, display change, or `TaskbarCreated`. | `WindowLifecycleSubclass` + `ScreenSelection.Finish()`: releases mouse capture and calls `FlyoutWindowTeardown.SafeHide` before `Close()` on every monitor overlay. |
| `NewShortcutMenu` (`Popup`) | Library "New shortcut" dropdown card (`StaysOpen = false`, `AllowsTransparency = true`) | Single-instance guard (toggles closed if same anchor clicked again; replaces any prior open menu); closes on outside click, `Esc`, owner `Deactivated` / `LocationChanged` / `SizeChanged` / `Closed`, or action selection. | `MenuMotion.Attach` cancels `ScaleTransform`/`Opacity` animations on `Closed`; clears `DropShadowEffect` and unsubscribes owner window events. |
| `FloatingPanel` (`Popup` in `AutomationPortal.Editor`) | Editor variable/token/help popup (`StaysOpen = false`, `AllowsTransparency = true`) | Single-instance guard across `OpenPanels`; closes on outside click, `Esc` (or pops subpage stack), or owner `Deactivated` / `LocationChanged` / `SizeChanged` / `Closed`. | `MenuMotion.Attach` resets animations on `Closed`; clears `DropShadowEffect` and unsubscribes owner window events. |
| `ContextMenu`s + `MenuMotion` | WPF context menus across Library, Automations, History, Wizard, and Editor | WPF built-in light-dismiss (`StaysOpen = false`, `Esc`, outside click, item click). | `MenuMotion.Register()` hooks `ContextMenu.ClosedEvent` and calls `MenuMotion.Reset()` so mid-animation closes never leave residual scale/opacity state. |
| `UserInteraction.CreateOwner()` | Transient 1x1 transparent owner for native file dialogs | Disposed immediately after modal file picker returns. | `FlyoutWindowTeardown.SafeHide` before `Close()` in `finally`. |
| `FlowDialog` & modal sheets (`AutomationWizardWindow`, `TourWindow`, `WelcomeWindow`, `WhatsNewWindow`, `KeySheet`, `DescribeItWindow`, etc.) | Standard `FluentWindow`/`Window` dialogs | Explicit decision buttons or `Esc` to cancel/close. | Managed by WPF window lifecycle and `DialogMotion`. |
| `ToastNotificationService` (`ToastNotificationManagerCompat`) | OS Action Center toasts (with `TrayService.ShowBalloon` fallback) | Managed by Windows Action Center; interactive prompts expire and call `ToastNotifier.Hide(toast)`. | No app-owned HWND. |

## 3. Light-Dismiss Contract

1. **Reliable foreground activation on open:** Every light-dismiss flyout calls `Window.Show()`, `SetWindowPos(HWND_TOPMOST/normal, ..., SWP_SHOWWINDOW)`, `Window.Activate()`, and `FlyoutWindowTeardown.TryForceForeground(hwnd)` (`SetForegroundWindow` with `AllowSetForegroundWindow` / `AttachThreadInput` fallback, honoring `WindowActivation.Suppressed` in `--no-activate` test mode) so `WM_ACTIVATE(WA_INACTIVE)` and `Window.Deactivated` fire reliably on outside clicks.
2. **Stay open for valid internal interactions:**
   - Clicks inside interactive controls on the flyout window itself (`PauseButton`, `Box`, `AnswerText`, `CopyAnswer`, etc.).
   - Owned WPF popups (`FlyoutWindowTeardown.IsOwnedPopup` via `IsChild` / `GA_ROOTOWNER` / `GW_OWNER` for `ContextMenu`, `ComboBox`, `ToolTip`).
3. **Dismiss immediately on:**
   - Outside click / window deactivation (`WM_ACTIVATE(WA_INACTIVE)` or `Window.Deactivated`).
   - `Esc` key (unless `EscapeIntercept` or an open `ComboBox` dropdown consumes it).
   - Second tray icon click (`HandleTrayClick()` toggles open -> hidden, and suppresses immediate reopen within the 400 ms deactivation grace window).
   - Opening another light-dismiss flyout (`FlyoutInstanceRegistry.Shared.RegisterOpen`) or opening the tray right-click menu (`TrayService`).

## 4. No-Ghost-Window Teardown Contract

When hiding any flyout or transient overlay:

1. **Cancel animations and timers first:** Stop every WPF `Opacity` / `TranslateTransform` / `ScaleTransform` animation (`BeginAnimation(..., null)`), reset `Opacity = 1` and transform offsets to `0`, stop timers, and clear `DropShadowEffect` on layered windows.
2. **Clear WPF-UI `WindowBackdrop` while hidden:** Call `FlyoutWindowTeardown.SetBackdropSuspended(window, true)`, `WindowBackdrop.RemoveBackdrop(...)`, `WindowBackdrop.RemoveBackground(...)`, and set `WindowBackdropType = WindowBackdropType.None` so background `ThemeService.Apply()` calls never re-attach Acrylic/Mica to a hidden HWND.
3. **Clear DWM non-client shadow & cloak:** Set `DWMWA_NCRENDERING_POLICY = DWMNCRP_DISABLED` and `DWMWA_CLOAK = 1` before hiding.
4. **Hide both WPF and Win32 state:** Call `Window.Hide()`, `ShowWindow(hwnd, SW_HIDE)`, and `SetWindowPos(..., SWP_HIDEWINDOW | SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER)`.
5. **Eliminate `Hide` vs `Close` races:** Never let `Alt+F4` / `WM_CLOSE` / `Window.Closing` destroy a reusable singleton flyout (`QuickPanelWindow`, `QuickRunWindow`); cancel close and run `SafeHide` unless `QuitFlyout()` is called on app shutdown.

## 5. Lifecycle Resilience Contract

All flyouts and transient overlays subscribe via `WindowLifecycleSubclass` to:

- **Rapid open/close:** Generation tokens (`LightDismissFlyoutState.Generation`) abort stale shows and make `Hide` / `QuitFlyout` idempotent.
- **Session lock / unlock:** `WTSRegisterSessionNotification` -> `WM_WTSSESSION_CHANGE` (`WTS_SESSION_LOCK`, `WTS_SESSION_UNLOCK`).
- **Sleep / resume:** `WM_POWERBROADCAST` (`PBT_APMSUSPEND`, `PBT_APMRESUMESUSPEND`, `PBT_APMRESUMEAUTOMATIC`).
- **Display / DPI changes:** `WM_DISPLAYCHANGE` and `WM_DPICHANGED` (suppressed during `Layout` / `PlaceAtTray` / `PlaceTopCenter` calls on light-dismiss flyouts; re-places `RecordingBarWindow`; dismisses `ScreenSelection` overlays on `WM_DISPLAYCHANGE`).
- **Explorer restart:** `RegisterWindowMessage("TaskbarCreated")`.

## 6. Fleet Flyout Test Template

1. **Unit tests (`tests/AutomationPortal.Core.Tests/LightDismissFlyoutStateTests.cs`):**
   - Outside click / deactivation dismisses after activation.
   - `Esc` dismisses (and `EscapeIntercept` preserves open when needed).
   - Inside clicks / owned popups / companion interactions stay open.
   - Second tray click hides when open and suppresses accidental immediate reopen within `TrayToggleGraceMs`, while allowing reopen after `Esc` or `ProgrammaticHide` or after the grace window expires.
   - `FlyoutInstanceRegistry` enforces a single active flyout at a time.
   - Rapid open/close, `MarkClosed` idempotency, and all system lifecycle events (`SessionLock`, `SessionUnlock`, `PowerSuspend`, `PowerResume`, `DisplayChanged`, `DpiChanged` with layout suppression, `ExplorerRestarted`) dismiss cleanly.
2. **Automated UIA / Win32 top-level window audit test (`tests/AutomationPortal.Flyout.Tests/FlyoutAuditTests.cs`, every test is `[RealScreenFact]`: skipped via `WindowTestSessionGuard` unless running in the isolated test session as `SpTest` or when `owner-away.flag` is present—never bypassed by an environment variable—and serialized with `Global\PortalMarathonUiSmokeLock`):**
   - Launch `AutomationPortal.exe` against an isolated temp `--data-root` with `--background --no-global-input --show panel` (and `--show quickrun` / `--show palette`).
   - Wait for the flyout HWND to appear via Win32 `EnumWindows` + UIA.
   - Verify interacting with an inside control keeps the flyout open.
   - Verify activating an outside window (or sending `Esc`) dismisses the flyout.
   - Run Win32 `EnumWindows` and UIA top-level child inspection and assert **zero** visible top-level HWNDs remain for the closed flyout / app process (`LEFTOVER_PROCS=0`).
