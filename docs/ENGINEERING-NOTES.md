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
