using AutomationPortal.Core;
using AutomationPortal.Editor;
using Xunit;

namespace AutomationPortal.Editor.Tests;

/// <summary>Start-up runs Install once; it must never throw, with or without the no-activate switch (1.0.8 crashed here).</summary>
public class WpfWindowActivationTests
{
    [Fact]
    public void Install_without_the_switch_does_nothing_and_does_not_throw()
    {
        WindowActivation.Set(false);
        WpfWindowActivation.Install();
        WpfWindowActivation.Install();
    }

    [Fact]
    public void Install_with_the_switch_does_not_throw_even_when_called_twice()
    {
        try
        {
            WindowActivation.Set(true);
            WpfWindowActivation.Install();
            WpfWindowActivation.Install();
        }
        finally { WindowActivation.Set(false); }
    }
}
