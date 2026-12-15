using AutomationPortal.Actions.Documents;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Actions.Documents.Tests;

public sealed class RetrySafetyTests : IDisposable
{
    private readonly string _root;
    private readonly string _srcDir;
    private readonly string _dstDir;

    public RetrySafetyTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ap-retry-test-" + Guid.NewGuid().ToString("N"));
        _srcDir = Path.Combine(_root, "src");
        _dstDir = Path.Combine(_root, "dst");
        Directory.CreateDirectory(_srcDir);
        Directory.CreateDirectory(_dstDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void RetriedMove_WhenSourceAlreadyMovedToDestination_IsIdempotent()
    {
        var missingSrc = Path.Combine(_srcDir, "report.txt");
        var alreadyAtDst = Path.Combine(_dstDir, "report.txt");
        File.WriteAllText(alreadyAtDst, "final-content");

        var result = Transfer.Run([missingSrc], _dstDir, "", ConflictMode.KeepBoth, move: true, isRetry: true);

        Assert.Single(result.Paths);
        Assert.Equal(alreadyAtDst, result.Paths[0]);
        Assert.Equal("final-content", File.ReadAllText(alreadyAtDst));
    }

    [Fact]
    public void RetriedMove_WhenPartialCopyAtDestinationAndSourceStillExists_UsesUniqueNameWithoutOverwriting()
    {
        var src = Path.Combine(_srcDir, "photo.txt");
        var partialDst = Path.Combine(_dstDir, "photo.txt");
        File.WriteAllText(src, "full-original-content");
        File.WriteAllText(partialDst, "partial-");

        // Even with ConflictMode.Replace, a retry must never overwrite an existing file at destination.
        var result = Transfer.Run([src], _dstDir, "", ConflictMode.Replace, move: true, isRetry: true);

        Assert.Single(result.Paths);
        Assert.NotEqual(partialDst, result.Paths[0]);
        Assert.Equal("partial-", File.ReadAllText(partialDst));
        Assert.Equal("full-original-content", File.ReadAllText(result.Paths[0]));
        Assert.False(File.Exists(src));
    }

    [Fact]
    public void RetriedMove_WhenSourceAlreadyGoneAndNoDestination_SkipsWithoutThrowing()
    {
        var missingSrc = Path.Combine(_srcDir, "gone.txt");

        var result = Transfer.Run([missingSrc], _dstDir, "", ConflictMode.KeepBoth, move: true, isRetry: true);

        Assert.Empty(result.Paths);
        Assert.Equal(1, result.Skipped);
    }

    [Fact]
    public async Task RetriedDelete_WhenFileAlreadyGone_IsIdempotentAndTouchesNothingElse()
    {
        var goneFile = Path.Combine(_srcDir, "already-gone.txt");
        var survivor = Path.Combine(_srcDir, "keep-me.txt");
        File.WriteAllText(survivor, "safe");

        var action = new DeleteFilesAction();
        var step = ActionInstance.Create("file.delete", ("permanently", true));

        var scope = new RunScope(
            shortcutId: Guid.NewGuid(),
            shortcutName: "RetryTest",
            shortcutInput: ContentValue.Empty,
            services: new AutomationPortalServices(),
            options: new RunOptions());
        var ctx = new ActionContext(scope, step, action.Descriptor, ContentValue.Files(new[] { goneFile }), attempt: 2);

        Assert.True(ctx.IsRetry);
        await action.RunAsync(ctx);

        Assert.True(File.Exists(survivor));
        Assert.Equal("safe", File.ReadAllText(survivor));
    }
}
