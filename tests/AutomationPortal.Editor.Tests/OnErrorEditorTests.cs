using AutomationPortal.Core;
using AutomationPortal.Editor.Logic;
using Xunit;

namespace AutomationPortal.Editor.Tests;

public class OnErrorEditorTests
{
    private static readonly ActionRegistry Registry = ActionRegistry.CreateWithBuiltIns();

    private static EditorDocument NewDoc() => new(new Shortcut { Name = "RetryTest" }, Registry);

    [Fact]
    public void SetOnError_ClampsRetriesAndDelayAndRoundsDelay()
    {
        var doc = NewDoc();
        var a = doc.InsertAction(Registry.Describe("content.text")!, 0)[0];

        doc.SetOnError(a, ErrorMode.Retry, retries: 25, delaySeconds: 99.9);
        Assert.Equal(ErrorMode.Retry, a.OnError.Mode);
        Assert.Equal(ErrorPolicy.MaxRetries, a.OnError.Retries);
        Assert.Equal(ErrorPolicy.MaxRetryDelaySeconds, a.OnError.RetryDelaySeconds);

        doc.SetOnError(a, ErrorMode.Retry, retries: 0, delaySeconds: -4);
        Assert.Equal(ErrorPolicy.MinRetries, a.OnError.Retries);
        Assert.Equal(ErrorPolicy.MinRetryDelaySeconds, a.OnError.RetryDelaySeconds);

        doc.SetOnError(a, ErrorMode.Retry, retries: 4, delaySeconds: 1.26);
        Assert.Equal(4, a.OnError.Retries);
        Assert.Equal(1.3, a.OnError.RetryDelaySeconds);
    }

    [Fact]
    public void SetOnError_CoalescesSequentialEditsIntoSingleUndoStep()
    {
        var doc = NewDoc();
        var a = doc.InsertAction(Registry.Describe("content.text")!, 0)[0];
        doc.SetOnError(a, ErrorMode.Retry, retries: 2, delaySeconds: 1);

        doc.SetOnError(a, ErrorMode.Retry, retries: 3, delaySeconds: 1, coalesce: true);
        doc.SetOnError(a, ErrorMode.Retry, retries: 5, delaySeconds: 2.5, coalesce: true);
        Assert.Equal(5, doc.Actions[0].OnError.Retries);
        Assert.Equal(2.5, doc.Actions[0].OnError.RetryDelaySeconds);

        Assert.True(doc.Undo());
        Assert.Equal(2, doc.Actions[0].OnError.Retries);
        Assert.Equal(1, doc.Actions[0].OnError.RetryDelaySeconds);

        Assert.True(doc.Redo());
        Assert.Equal(5, doc.Actions[0].OnError.Retries);
        Assert.Equal(2.5, doc.Actions[0].OnError.RetryDelaySeconds);
    }

    [Fact]
    public void SetOnError_RaisesItemChangeWithExpectedKey()
    {
        var doc = NewDoc();
        var a = doc.InsertAction(Registry.Describe("content.text")!, 0)[0];
        DocChange? last = null;
        doc.Changed += c => last = c;

        doc.SetOnError(a, ErrorMode.Retry, retries: 3, delaySeconds: 2, coalesce: true);
        Assert.NotNull(last);
        Assert.Equal(DocChangeKind.Item, last!.Kind);
        Assert.Equal(a.Uid, last.Uid);
        Assert.Equal("onError", last.Key);
    }
}
