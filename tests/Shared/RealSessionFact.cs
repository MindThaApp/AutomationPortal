using System;
using Xunit;

namespace AutomationPortal.TestSupport;

/// <summary>
/// A test that touches the session of whoever is at the PC: keyboard shortcuts and hooks, windows on the screen, or what is open, installed
/// or saved there. It is skipped unless AP_REAL_SCREEN_TESTS=1, the same switch as the tests that use the real screen.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RealSessionFactAttribute : FactAttribute
{
    public const string OptIn = "AP_REAL_SCREEN_TESTS";

    /// <param name="does">What it does, as the start of the skip reason.</param>
    public RealSessionFactAttribute(string does)
    {
        if (Environment.GetEnvironmentVariable(OptIn) != "1") Skip = $"{does}. Set {OptIn}=1 to run it.";
    }
}
