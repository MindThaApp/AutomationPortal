using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class ShortcutValidatorEdgeTests
{
    private static ActionRegistry Registry() => ActionRegistry.CreateWithBuiltIns();

    private static Shortcut MakeShortcut(params ActionInstance[] actions) =>
        new() { Id = Guid.NewGuid(), Name = "Test", Actions = actions.ToList() };

    [Fact]
    public void Validate_EmptyShortcutHasNoIssues()
    {
        Assert.Empty(ShortcutValidator.Validate(MakeShortcut(), Registry()));
    }

    [Fact]
    public void Validate_DetectsUnknownAction()
    {
        var s = MakeShortcut(new ActionInstance { Uid = "u1", ActionId = "does.not.exist" });
        var issues = ShortcutValidator.Validate(s, Registry());
        Assert.Contains(issues, i => i.Code == "unknownAction" && i.Severity == IssueSeverity.Error && i.ActionUid == "u1");
    }

    [Fact]
    public void Validate_DetectsDuplicateUid()
    {
        var s = MakeShortcut(
            new ActionInstance { Uid = "dup", ActionId = "var.set", Parameters = { ["text"] = ParamValue.Text("a") } },
            new ActionInstance { Uid = "dup", ActionId = "var.set", Parameters = { ["text"] = ParamValue.Text("b") } });
        var issues = ShortcutValidator.Validate(s, Registry());
        Assert.Contains(issues, i => i.Code == "duplicateUid" && i.Severity == IssueSeverity.Error && i.ActionUid == "dup");
    }

    [Fact]
    public void Validate_DetectsRemovedVariableReference()
    {
        var s = MakeShortcut(new ActionInstance
        {
            Uid = "u1",
            ActionId = "var.set",
            Parameters = { ["text"] = ParamValue.Var(new VarRef(VarKind.Output, "deleted-uid")) }
        });
        var issues = ShortcutValidator.Validate(s, Registry());
        Assert.Contains(issues, i => i.Code == "removedVariable" && i.Severity == IssueSeverity.Error && i.ActionUid == "u1");
    }

    [Fact]
    public void Validate_DetectsLaterVariableReferenceAndSelfReference()
    {
        var s = MakeShortcut(
            new ActionInstance { Uid = "u1", ActionId = "var.set", Parameters = { ["text"] = ParamValue.Var(new VarRef(VarKind.Output, "u2")) } },
            new ActionInstance { Uid = "u2", ActionId = "var.set", Parameters = { ["text"] = ParamValue.Var(new VarRef(VarKind.Output, "u2")) } });
        var issues = ShortcutValidator.Validate(s, Registry());

        Assert.Contains(issues, i => i.Code == "laterVariable" && i.ActionUid == "u1");
        Assert.Contains(issues, i => i.Code == "laterVariable" && i.ActionUid == "u2");
    }

    [Fact]
    public void Validate_AllowsEarlierVariableReference()
    {
        var s = MakeShortcut(
            new ActionInstance { Uid = "u1", ActionId = "var.set", Parameters = { ["text"] = ParamValue.Text("hi") } },
            new ActionInstance { Uid = "u2", ActionId = "var.set", Parameters = { ["text"] = ParamValue.Var(new VarRef(VarKind.Output, "u1")) } });
        var issues = ShortcutValidator.Validate(s, Registry());

        Assert.DoesNotContain(issues, i => i.Code is "laterVariable" or "removedVariable");
    }

    [Theory]
    [InlineData(VarKind.RepeatItem)]
    [InlineData(VarKind.RepeatIndex)]
    public void Validate_WarnsOnRepeatVariableOutsideRepeatBlock(VarKind kind)
    {
        var s = MakeShortcut(new ActionInstance
        {
            Uid = "u1",
            ActionId = "var.set",
            Parameters = { ["text"] = ParamValue.Var(new VarRef(kind)) }
        });
        var issues = ShortcutValidator.Validate(s, Registry());
        Assert.Contains(issues, i => i.Code == "outsideRepeat" && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void Validate_WarnsOnMenuResultOutsideMenuBlock()
    {
        var s = MakeShortcut(new ActionInstance
        {
            Uid = "u1",
            ActionId = "var.set",
            Parameters = { ["text"] = ParamValue.Var(new VarRef(VarKind.MenuResult)) }
        });
        var issues = ShortcutValidator.Validate(s, Registry());
        Assert.Contains(issues, i => i.Code == "outsideMenu" && i.Severity == IssueSeverity.Warning);
    }

    [Theory]
    [InlineData("bad.one")]
    [InlineData("bad.two")]
    [InlineData("bad.three")]
    [InlineData("bad.four")]
    [InlineData("bad.five")]
    [InlineData("bad.six")]
    [InlineData("bad.seven")]
    [InlineData("bad.eight")]
    [InlineData("bad.nine")]
    [InlineData("bad.ten")]
    [InlineData("bad.eleven")]
    public void Validate_FlagsEveryUnknownActionId(string actionId)
    {
        var s = MakeShortcut(new ActionInstance { Uid = "u1", ActionId = actionId });
        var issues = ShortcutValidator.Validate(s, Registry());
        Assert.Contains(issues, i => i.Code == "unknownAction" && i.Message.Contains(actionId));
    }
}
