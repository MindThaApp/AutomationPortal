using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Windows.Interop;
using Wpf.Ui.Controls;
using Xunit;

namespace AutomationPortal.Editor.Tests;

/// <summary>A window that is already open (it has a handle) keeps its backdrop type when high contrast is switched on and off, and closes normally.</summary>
[Collection("HighContrastOverride")]
public class HighContrastOpenWindowTests
{
    [Fact]
    public void Switching_high_contrast_on_an_open_window_never_sets_its_backdrop_type_and_it_still_closes()
    {
        ExceptionDispatchInfo? error = null;
        var changes = 0;
        var closed = false;
        var thread = new Thread(() =>
        {
            try
            {
                var w = new FluentWindow { WindowBackdropType = WindowBackdropType.Mica, ExtendsContentIntoTitleBar = true };
                w.Closed += (_, _) => closed = true;
                Assert.NotEqual(IntPtr.Zero, new WindowInteropHelper(w).EnsureHandle());
                DependencyPropertyDescriptor.FromProperty(FluentWindow.WindowBackdropTypeProperty, typeof(FluentWindow)).AddValueChanged(w, (_, _) => changes++);
                foreach (var on in new[] { true, false, true, false, true })
                {
                    HighContrast.Override = on;
                    HighContrast.ApplyBackdrop(w);
                }
                w.Close();
            }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
            finally { HighContrast.Override = null; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
        Assert.Equal(0, changes);
        Assert.True(closed);
    }
}
