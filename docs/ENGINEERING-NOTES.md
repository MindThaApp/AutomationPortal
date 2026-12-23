# Engineering notes

## Off-screen UI tests and screenshots: run the app on a hidden desktop

Problem: a UI test or screenshot run that starts a real window puts it on the person's screen and can take focus.

What works (WPF, verified in `tools/AutomationPortal.ShotHarness`): create a desktop that is never switched to (`CreateDesktop`), start the app on it (`CreateProcess` with `STARTUPINFO.lpDesktop = "WinSta0\<name>"`), find its windows with `EnumDesktopWindows` and capture each with `PrintWindow(hwnd, dc, PW_RENDERFULLCONTENT = 2)`. Nothing appears on the real desktop, nothing takes focus, and no input is sent.

Things to know:
- WPF works there. Use software rendering (the app's own `software-render` marker file in the local data folder), because a hidden desktop has no GPU surface; Mica then draws flat.
- Run the app with its own throwaway data root (`--data-root`, the data-root environment variable and the no-crash-reports variable), never the default folders. The single-instance name includes the data root, so a copy running on the real desktop is never woken or disturbed.
- Window order and sizes: move windows with `SetWindowPos(... SWP_NOACTIVATE | SWP_NOZORDER)`; resize before capturing.
- Popups that are separate windows (Quick Run, the command palette, the Quick Panel) are separate top-level windows: capture the smallest one and composite it over the main window if you want a picture of "in use".
- UI Automation and `AutomationElement.FromHandle` are tied to the calling desktop, so the UIA-based checks in `AutomationPortal.Flyout.Tests` do not work on a hidden desktop. Use window handles, `PrintWindow` and posted messages instead.
- Kill the app by process handle at the end (`TerminateProcess`) and close the desktop; remove only your own temp folder.
- WinUI 3: reported by others not to render on a `CreateDesktop` desktop. Not tested here. Check a WinUI app with a one-scene spike before relying on this.

## Store files: one guard, and how to change a format

The library, settings, saved keys, saved values, reminders and purge states go through `StoreGuard` (Core/Storage); smaller settings files (`ai-providers.json`, `app-ui.json`) through `GuardedJsonFile<T>`, which uses it. Do not read or write one with `File.*` directly. Run history, `appearance-before.json` and the trial and add-on markers are not covered.

- Missing means empty. Locked, unreadable or newer means the file is never written and the person gets one message. Damaged means the bytes are copied to `<file>.corrupt-<time>` before anything replaces it, and the `.bak` from before is kept as `<file>.before-damage-<time>`, because the second save after the damage would write over it.
- `secrets.dat` is stricter: a file that can't be unlocked may be whole for another Windows account, so it is never replaced or copied, and no message holds a key. The ways on are `UseLastGoodKeys` (the `.bak`, when it still opens) and `StartAgain`, which renames both after the person agreed. Only a wrong key or bad data counts as final; every other Windows error may pass. If the file's format ever changes to something else than JSON inside the same Windows protection, older versions will call it damaged and offer these, so use another file name then.
- Each store remembers a hash of the bytes it last read or wrote. When the file is different at the next save, something else wrote it: the store reads it again and makes the change to that. If the very item being changed was changed elsewhere too, the save is refused once and the new version is shown.
- A file that was there and is now missing keeps what is in memory (a sync client may be replacing it). When the whole library folder is gone, nothing is saved until it is back, and the watcher is made again.
- "Couldn't read it" is an error, never "nothing there": `ISecretStore.Get` and `IKeyValueStore.Get` throw. A caller that used a default instead would reset a counter or replace a key.
- An editor that stays open says what its edit began from: `SaveSnippet(item, basedOn, keepOther)` and the same for automations, folders and shortcuts. When the library has another version by then, it is refused, or kept under its own name (`<file>.replaced-<time>`, or the version history for a shortcut) before it is replaced. Code that changes the latest copy and saves at once can use the plain methods. Never fall back to an old object when the item is no longer in the library: that brings a deleted item back.
- An automation is looked up again after anything that waits (a question, a condition) and once more by the save that notes the run. Gone or off means it doesn't run, and "Pause all" is checked right before that save. A runaway pause that can't be saved holds in memory until the person changes the automation.
- An edit never carries the on/off switch: when it replaces another version, the switch stays as it is in the library.
- A library folder that was chosen, or was there before, is never made again without asking (`AutomationPortalPaths.LibraryMustExist`). While it is missing (`IsLibraryMissing`), an empty list means "couldn't look": don't clean up links, permissions or history because of it. A folder without `shortcuts` in it is not a library (`HoldsLibrary`), at start and while running.
- Settings that can't be read don't say where the library is (`AppSettings.LibraryUnknown`): nothing is opened or run until they can be read or, when the file was damaged, until the person chose the library. That mark is saved with the new settings, so a restart doesn't quietly open the default folder. Only "damaged" may come from the file: "can't read" and "newer" describe a moment. A missing settings.json with a .bak counts as damaged, not as a first run. The app restarts itself at most once per start chain (`LibraryStart.RestartedSwitch`).
- A folder that comes back is used once two looks in a row are the same. It may still fill bit by bit, so what is in memory is kept when each part is first read (`before-return`, version history). Shortcuts that aren't there yet stay in the library, and go to Recently deleted five minutes after the last arrival (ten when a list is missing too). When an automation last ran doesn't count as a difference.
- A reminder whose shortcut can't be looked up because the library is away is saved again for later (`Reminder.FirstDue`), not used up. No reminder runs its shortcut more than an hour after it was first due (`ReminderService.RunWithin`), also when the app was closed: it is shown, says why, and leaves a line in Run History.
- Sync apps' conflict copies (`ConflictCopy`) are only told to the person, never merged or removed.
- Every suffix the app puts on a copy must be in `DataRemoval.CopySuffix`, or "Remove my data" leaves it behind.
- `IShortcutLibrary.WhyReadOnly` and `ISecretStore.LoadError` give the sentence for turning off a control that couldn't save.
- A purge that can't read its `purge-state.dat` removes nothing.

To change a format:
- A new optional field needs nothing: older versions keep fields they don't know (`ExtraFields`). Do this whenever an older version can safely ignore the field.
- If an older version must not run or edit the item (a new limit, a new kind of step value), raise `CurrentSchemaVersion` on that type. Older versions then show it read-only. Lists carry the version on their items; `secrets.dat`, `saved-values.json` and the purge states carry a number called `schemaVersion` on the root object.
- Versions released before this guard do not check, so they can still write over a newer file.

## High contrast: never change WindowBackdropType on a window that has a handle

- In Windows high contrast, setting `FluentWindow.WindowBackdropType` after the window has a handle rebuilds the window
  chrome (Wpf.Ui `SetWindowChrome`) and throws "The provided DependencyObject is not a context for this Freezable". From a
  Loaded handler that aborts the Loaded pass and leaves the main window blank. `HighContrast.ApplyBackdrop` removes the
  material with `WindowBackdrop.RemoveBackdrop` and binds `Background` to `ApplicationBackgroundBrush` instead; the type
  only changes outside high contrast.
- `WindowBackgroundManager.UpdateBackground` leaves a fixed light or dark brush as a local value. In high contrast call
  `HighContrast.ApplyBackdrop` after it, or the window stays light under black cards.
- `HighContrast.Override` lets tests treat high contrast as on or off; it does not change Windows' system colours, so the
  real look (and the chrome failure itself) can only be checked in a real high contrast session.

## High contrast: library controls have colour keys of their own

- WPF-UI controls read per-control brushes (`ButtonForeground`, `ComboBoxDropDownBackground`, `CardForeground` ...). Each one
  copies a light or dark colour when the library's theme dictionary loads, so overriding `TextFillColorPrimaryBrush` does not
  reach them. `HighContrastTheme` gives every key of the library theme a system colour in the high contrast token set;
  a new library version is covered by name rules, and `HighContrastLibraryContrastTests` fails when a key or a state is not.
- The library writes its accent keys straight into `Application.Resources`, which beats every merged dictionary. `DesignTokens`
  takes them out while high contrast is on and puts them back afterwards.
- The library changes a control's fill under the pointer but not its text. Buttons, menu items, drop-down rows and list rows
  have their own high contrast looks in `HighContrastControls.xaml`. Use `DynamicResource` for a style that has a high contrast version (`ChoiceBox`).
- Build colours in code from resource keys (`SetResourceReference`), never from `SystemColors` picked once: they stay behind
  when high contrast is switched while the window is open.
- `WindowBackdrop.RemoveBackground` sets the see-through background as a current value only; a late Windows theme message drops
  it and the fixed light colour covers the material. `HighContrast.KeepMaterialVisible` makes it a real value.

