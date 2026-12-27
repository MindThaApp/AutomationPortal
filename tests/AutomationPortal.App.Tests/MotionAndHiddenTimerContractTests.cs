using System.IO;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class MotionAndHiddenTimerContractTests
{
    private static string ReadSource(params string[] relativeParts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var src = Path.Combine(dir.FullName, "src");
            if (Directory.Exists(src))
                return File.ReadAllText(Path.Combine([dir.FullName, .. relativeParts]));
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }

    [Fact]
    public void MotionBegin_SnapsToZeroWhenWindowsAnimationsAreOff()
    {
        var src = ReadSource("src", "AutomationPortal.Editor", "Motion.cs");
        Assert.Contains("var systemOff = _testReduced is bool t ? t : !SystemParameters.ClientAreaAnimation;", src);
        Assert.Contains("MotionMode.FollowWindows => systemOff ? 0 : MaxMs,", src);
        Assert.Contains("MotionMode.Reduced => systemOff || !isFade ? 0 : ReducedFadeMs,", src);
    }

    [Fact]
    public void WelcomeWindow_StopsChipBobOnReducedChangedAndUnsubscribesOnClosed()
    {
        var src = ReadSource("src", "AutomationPortal.App", "Dialogs", "WelcomeWindow.cs");
        Assert.Contains("Motion.ReducedChanged += onMotionChanged;", src);
        Assert.Contains("Motion.ReducedChanged -= onMotionChanged;", src);
        Assert.Contains("bob.BeginAnimation(TranslateTransform.YProperty, null);", src);
        Assert.Contains("_heroMotionChanged?.Invoke();", src);
    }

    [Fact]
    public void RecordingBarWindow_StopsPulseOnReducedChangedAndKeepsTickRunning()
    {
        var src = ReadSource("src", "AutomationPortal.App", "Shell", "RecordingBarWindow.cs");
        Assert.Contains("AutomationPortal.Editor.Motion.ReducedChanged += OnMotionChanged;", src);
        Assert.Contains("AutomationPortal.Editor.Motion.ReducedChanged -= OnMotionChanged;", src);
        Assert.Contains("if (AutomationPortal.Editor.Motion.Effective != AutomationPortal.Editor.MotionMode.FollowWindows)", src);
        Assert.Contains("_tick.Start();", src);
    }

    [Fact]
    public void ShareTargetDialog_RoutesFadeThroughMotionBegin()
    {
        var src = ReadSource("src", "AutomationPortal.App", "Dialogs", "ShareTargetDialog.cs");
        Assert.DoesNotContain("box.BeginAnimation(", src);
        Assert.Contains("Motion.Begin(box, UIElement.OpacityProperty,", src);
    }

    [Fact]
    public void DayStream_PausesMinuteTimerWhileHostWindowHiddenOrMinimized()
    {
        var src = ReadSource("src", "AutomationPortal.App", "Controls", "DayStream.xaml.cs");
        Assert.Contains("_hostWindow.IsVisibleChanged += OnHostIsVisibleChanged;", src);
        Assert.Contains("_hostWindow.StateChanged += OnHostStateChanged;", src);
        Assert.Contains("_hostWindow.IsVisibleChanged -= OnHostIsVisibleChanged;", src);
        Assert.Contains("_hostWindow.StateChanged -= OnHostStateChanged;", src);
        Assert.Contains("_hostWindow.WindowState != WindowState.Minimized", src);
        Assert.Contains("if (!IsHostWindowVisible) return;", src);
        Assert.Contains("if (_nowText is not null) _nowText.Text = NowLabel(DateTime.Now);", src);
    }

    [Fact]
    public void EditorViewModel_PausesRunTimerWhileHiddenAndFlushesOnRestore()
    {
        var vm = ReadSource("src", "AutomationPortal.Editor", "ViewModels", "EditorViewModel.cs");
        Assert.Contains("private bool _hostVisible = true;", vm);
        Assert.Contains("public void SetHostVisible(bool visible)", vm);
        Assert.Contains("if (_hostVisible) _runTimer.Start();", vm);
        Assert.Contains("FlushRunUpdates();", vm);

        var win = ReadSource("src", "AutomationPortal.Editor", "ShortcutEditorWindow.xaml.cs");
        Assert.Contains("IsVisibleChanged += OnHostIsVisibleChanged;", win);
        Assert.Contains("StateChanged += OnHostStateChanged;", win);
        Assert.Contains("_vm.SetHostVisible(IsVisible && WindowState != WindowState.Minimized);", win);
    }
}
