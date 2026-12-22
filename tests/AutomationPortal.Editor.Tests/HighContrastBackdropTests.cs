using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;
using Xunit;

namespace AutomationPortal.Editor.Tests;

/// <summary>
/// In high contrast a window goes solid without its backdrop type being changed: changing the type rebuilds the window chrome,
/// which failed there on a loading window ("not a context for this Freezable") and left the main window blank. The background must
/// follow the system window colour, not a fixed light or dark brush.
/// </summary>
[Collection("HighContrastOverride")]
public class HighContrastBackdropTests
{
    private static void OnSta(Action body)
    {
        ExceptionDispatchInfo? error = null;
        var t = new Thread(() => { try { body(); } catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        error?.Throw();
    }

    private static void WithHighContrast(bool on, Action body)
    {
        HighContrast.Override = on;
        try { body(); } finally { HighContrast.Override = null; }
    }

    [Fact]
    public void Going_solid_in_high_contrast_keeps_the_backdrop_type()
    {
        OnSta(() => WithHighContrast(true, () =>
        {
            var w = new FluentWindow { WindowBackdropType = WindowBackdropType.Mica, ExtendsContentIntoTitleBar = true };
            HighContrast.ApplyBackdrop(w);
            Assert.Equal(WindowBackdropType.Mica, w.WindowBackdropType);
            w.Close();
        }));
    }

    [Fact]
    public void In_high_contrast_the_window_background_follows_the_window_colour_resource()
    {
        OnSta(() => WithHighContrast(true, () =>
        {
            var w = new FluentWindow { WindowBackdropType = WindowBackdropType.Mica, ExtendsContentIntoTitleBar = true };
            w.Background = System.Windows.Media.Brushes.WhiteSmoke;   // what the library leaves behind: a fixed light brush
            HighContrast.ApplyBackdrop(w);
            var source = DependencyPropertyHelper.GetValueSource(w, Control.BackgroundProperty);
            Assert.Equal(BaseValueSource.Local, source.BaseValueSource);
            Assert.True(source.IsExpression, "the background must be a resource reference, not a fixed brush");
            var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Navy);
            w.Resources[HighContrast.WindowBackgroundKey] = brush;
            Assert.Same(brush, w.Background);
            w.Close();
        }));
    }

    [Fact]
    public void Outside_high_contrast_an_untouched_window_is_left_alone()
    {
        OnSta(() => WithHighContrast(false, () =>
        {
            var w = new FluentWindow { WindowBackdropType = WindowBackdropType.Acrylic, ExtendsContentIntoTitleBar = true };
            w.Background = System.Windows.Media.Brushes.Transparent;
            HighContrast.ApplyBackdrop(w);
            Assert.Equal(WindowBackdropType.Acrylic, w.WindowBackdropType);
            Assert.Same(System.Windows.Media.Brushes.Transparent, w.Background);
            w.Close();
        }));
    }

    [Fact]
    public void Switching_high_contrast_on_and_off_never_changes_the_backdrop_type()
    {
        OnSta(() =>
        {
            var w = new FluentWindow { WindowBackdropType = WindowBackdropType.Mica, ExtendsContentIntoTitleBar = true };
            for (var i = 0; i < 3; i++)
            {
                WithHighContrast(true, () => HighContrast.ApplyBackdrop(w));
                Assert.Equal(WindowBackdropType.Mica, w.WindowBackdropType);
                WithHighContrast(false, () => HighContrast.ApplyBackdrop(w));
                Assert.Equal(WindowBackdropType.Mica, w.WindowBackdropType);
            }
            w.Close();
        });
    }
}

[CollectionDefinition("HighContrastOverride", DisableParallelization = true)]
public class HighContrastOverrideCollection { }
