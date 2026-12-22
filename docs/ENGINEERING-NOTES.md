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

Every JSON file the app keeps goes through `StoreGuard` (Core/Storage). Do not read or write one with `File.*` directly.

- Missing means empty. Locked, unreadable or newer means the file is never written and the person gets one message. Damaged means the bytes are copied to `<file>.corrupt-<time>` before anything replaces it, and the damaged file never becomes the `.bak`.
- `secrets.dat` is stricter: a file that can't be unlocked may be whole for another Windows account, so it is never replaced or copied, and no message holds a key.
- `CheckBeforeWrite` looks at the file again right before a save, because a synced folder or a second copy of the app may have changed it since it was loaded.
- A purge that can't read its `purge-state.dat` removes nothing.

To change a format:
- A new optional field needs nothing: older versions keep fields they don't know (`ExtraFields`). Do this whenever an older version can safely ignore the field.
- If an older version must not run or edit the item (a new limit, a new kind of step value), raise `CurrentSchemaVersion` on that type. Older versions then show it read-only. Lists carry the version on their items; `secrets.dat`, `saved-values.json` and the purge states carry a number called `schemaVersion` on the root object.
- Versions released before this guard do not check, so they can still write over a newer file.
