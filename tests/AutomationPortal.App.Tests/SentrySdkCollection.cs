using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>The crash report SDK is one per process, so tests that start it never run next to others.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SentrySdkCollection
{
    public const string Name = "crash-sdk";
}
