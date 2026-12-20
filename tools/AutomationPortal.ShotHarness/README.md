# Screenshot harness

Takes screenshots of the real app for the Store listing and the tour, without anything appearing on the screen and without taking focus.

The app runs on a private Windows desktop that is never shown, with a throwaway data folder holding demo content (ten gallery shortcuts, three pinned, three automations, three snippets). Each window is captured with PrintWindow. No input is sent.

```powershell
dotnet build tools\AutomationPortal.ShotHarness -p:Platform=x64
dotnet build src\AutomationPortal.App -p:Platform=x64
tools\AutomationPortal.ShotHarness\bin\...\AutomationPortal.ShotHarness.exe --app src\AutomationPortal.App\bin\x64\Debug\net10.0-windows10.0.22621.0 --out <folder> [--theme light|dark] [--size 1360x768] [--scenes library,automations]
```

Scenes: library, schedule-drop (drops a shortcut on the day stream through its UI Automation route, no mouse), automations, snippets, gallery, history, settings-ai, settings, quickrun, panel (see `Scenes.cs`). The app folder is copied to a temp folder first, and the temp data folder is removed at the end.

Not covered yet: Run History with runs in it, the editor open on a shortcut, and anything that needs a click or typed text.
