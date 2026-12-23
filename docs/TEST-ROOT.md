# Test data root

`--data-root <folder>` (or `AUTOMATIONPORTAL_DATA_ROOT`) runs the app or `ap` on a throwaway copy of its data. The root also keeps the run away from the user's real folders. Normal launches are unchanged.

## Known folders

Desktop, Documents, Downloads, Pictures, Screenshots, Music, Videos, Home, OneDrive and the app-data folders map to `<root>\user\<Name>` (made on first use, only inside the root). `Get Folder`, notes, backups, screenshots, window layouts, AI provider files, and the "Tidy Downloads" template all use these. Portal AI Host discovery reads only the env override and a copy of the discovery file under `<root>\user\LocalAppData\Packages\...`; it never probes the real LocalAppData or the default port.

## No dialogs

No file, folder or save dialog is shown. Every picker goes through one `IPicker`. Answers come from `<root>\picker-answers.json`, a JSON queue:

```json
["input\\report.csv", "C:\\Temp\\ap-test\\out", ["a.txt", "b.txt"]]
```

- An item is a path (relative paths start at the root) or, for multi-file pickers, an array of paths.
- Each request takes the next item. An answer outside the root, or an empty queue, is a cancel.
- Every request and its outcome is logged to `<root>\picker-requests.log`.

## Write guard

Under a root, `TestRootGuard.Check(path)` runs before actions write, create, move, rename, replace or delete (file actions, zip, downloads, new result files, spreadsheet/CSV writes, safe-write helper). A target outside the root stops the action with a clear error. "Move to OneDrive" and "Change library folder" may only target paths inside the root.

## Blocked actions

Actions that change the real PC or start things outside the root are refused under a root, with a clear message: Set Wallpaper, Open App, Open Files, Run Command, Open Note, Open URLs.

Junctions and symbolic links: a path is treated as outside the root when any existing folder or file below the root on the way to it is a junction or link. The safe-write helper re-checks after resolving a link.

## Tests

Tests use `UserFolders.Scope(root)` to apply a root to the current test only.

Every test project runs with `AUTOMATIONPORTAL_NO_REAL_DATA=1` and its own folder under `%TEMP%\automationportal-tests`. Any use of the real data folders, user folders, shell registration, colour settings, wallpaper or Recycle Bin then throws, and so does locking the PC, turning off its screen, sleep, hibernate, shut down, restart and sign out. A refusal that no test expected fails the run at its end; a test that expects one uses `Refusals.Throws`.

Items a test recycles go to a folder inside the run's own folder instead; that stand-in refuses anything outside the temp folder.

Some tests are skipped unless switched on by hand:

- `AUTOMATIONPORTAL_TEST_REAL_BIN=1`: tests that use the real Recycle Bin, or make a drive letter for a moment.
- `AP_REAL_SCREEN_TESTS=1`: tests that use the real screen, keyboard shortcuts and hooks, or read what is open, playing, installed or saved on the PC, or the network it is on.
