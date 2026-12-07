using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class FlowTreeTests
{
    private static ActionInstance Act(string uid) => ActionInstance.Create("content.text", ("text", uid)).WithUid(uid);
    private static ActionInstance Part(string id, string uid, string group, FlowRole role, string? label = null) =>
        ActionInstance.Create(id).WithUid(uid).WithFlow(group, role, label);

    private static ActionInstance IfStart(string g = "g1") => Part(FlowIds.If, g + "s", g, FlowRole.Start);
    private static ActionInstance IfMid(string g = "g1") => Part(FlowIds.If, g + "m", g, FlowRole.Middle);
    private static ActionInstance IfEnd(string g = "g1") => Part(FlowIds.If, g + "e", g, FlowRole.End);

    [Fact]
    public void Empty_list_parses_to_empty_tree() => Assert.Empty(FlowTree.Parse(Array.Empty<ActionInstance>()));

    [Fact]
    public void Plain_actions_become_action_nodes_in_order()
    {
        var tree = FlowTree.Parse(new[] { Act("a"), Act("b"), Act("c") });
        Assert.Equal(new[] { "a", "b", "c" }, tree.Cast<ActionNode>().Select(n => n.Action.Uid));
    }

    [Theory]
    [InlineData(FlowIds.If, FlowKind.If)]
    [InlineData(FlowIds.Menu, FlowKind.Menu)]
    [InlineData(FlowIds.Repeat, FlowKind.Repeat)]
    [InlineData(FlowIds.RepeatEach, FlowKind.RepeatEach)]
    [InlineData(FlowIds.Comment, FlowKind.None)]
    [InlineData(FlowIds.Wait, FlowKind.None)]
    [InlineData(FlowIds.Stop, FlowKind.None)]
    [InlineData("content.text", FlowKind.None)]
    [InlineData("", FlowKind.None)]
    public void KindOf_maps_action_ids(string id, FlowKind expected) => Assert.Equal(expected, FlowIds.KindOf(id));

    [Fact]
    public void If_without_otherwise_has_empty_else_and_flag_false()
    {
        var tree = FlowTree.Parse(new[] { IfStart(), Act("t"), IfEnd() });
        var n = Assert.IsType<IfNode>(Assert.Single(tree));
        Assert.False(n.HasOtherwise);
        Assert.Single(n.Then);
        Assert.Empty(n.Else);
    }

    [Fact]
    public void If_with_otherwise_splits_branches()
    {
        var tree = FlowTree.Parse(new[] { IfStart(), Act("t1"), Act("t2"), IfMid(), Act("e1"), IfEnd() });
        var n = Assert.IsType<IfNode>(Assert.Single(tree));
        Assert.True(n.HasOtherwise);
        Assert.Equal(2, n.Then.Count);
        Assert.Equal("e1", Assert.IsType<ActionNode>(Assert.Single(n.Else)).Action.Uid);
    }

    [Fact]
    public void Empty_otherwise_still_counts_as_otherwise()
    {
        var n = Assert.IsType<IfNode>(Assert.Single(FlowTree.Parse(new[] { IfStart(), IfMid(), IfEnd() })));
        Assert.True(n.HasOtherwise);
        Assert.Empty(n.Then);
        Assert.Empty(n.Else);
    }

    [Fact]
    public void Two_otherwise_in_one_if_is_rejected()
    {
        var ex = Assert.Throws<FlowStructureException>(() => FlowTree.Parse(new[] { IfStart(), IfMid(), IfMid(), IfEnd() }));
        Assert.Equal("g1m", ex.Uid);
    }

    [Fact]
    public void Nested_if_inside_else_lands_in_else()
    {
        var tree = FlowTree.Parse(new[]
        {
            IfStart("o"), IfMid("o"), IfStart("i"), Act("x"), IfEnd("i"), IfEnd("o"),
        });
        var outer = Assert.IsType<IfNode>(Assert.Single(tree));
        Assert.Empty(outer.Then);
        var inner = Assert.IsType<IfNode>(Assert.Single(outer.Else));
        Assert.Single(inner.Then);
    }

    [Fact]
    public void Nodes_after_a_closed_block_return_to_parent_level()
    {
        var tree = FlowTree.Parse(new[] { Act("a"), IfStart(), IfEnd(), Act("b") });
        Assert.Equal(3, tree.Count);
        Assert.IsType<ActionNode>(tree[0]);
        Assert.IsType<IfNode>(tree[1]);
        Assert.Equal("b", Assert.IsType<ActionNode>(tree[2]).Action.Uid);
    }

    [Theory]
    [InlineData(FlowIds.Repeat, false)]
    [InlineData(FlowIds.RepeatEach, true)]
    public void Repeat_blocks_carry_each_flag_and_body(string id, bool each)
    {
        var tree = FlowTree.Parse(new[]
        {
            Part(id, "s", "r", FlowRole.Start), Act("a"), Act("b"), Part(id, "e", "r", FlowRole.End),
        });
        var n = Assert.IsType<RepeatNode>(Assert.Single(tree));
        Assert.Equal(each, n.Each);
        Assert.Equal(2, n.Body.Count);
    }

    [Fact]
    public void Repeat_with_middle_part_is_rejected()
    {
        var ex = Assert.Throws<FlowStructureException>(() => FlowTree.Parse(new[]
        {
            Part(FlowIds.Repeat, "s", "r", FlowRole.Start), Part(FlowIds.Repeat, "m", "r", FlowRole.Middle),
        }));
        Assert.Equal("m", ex.Uid);
    }

    [Fact]
    public void Menu_collects_branches_with_labels()
    {
        var tree = FlowTree.Parse(new[]
        {
            Part(FlowIds.Menu, "s", "m", FlowRole.Start),
            Part(FlowIds.Menu, "o1", "m", FlowRole.Middle, "One"), Act("a"),
            Part(FlowIds.Menu, "o2", "m", FlowRole.Middle, "Two"), Act("b"), Act("c"),
            Part(FlowIds.Menu, "e", "m", FlowRole.End),
        });
        var n = Assert.IsType<MenuNode>(Assert.Single(tree));
        Assert.Equal(new[] { "One", "Two" }, n.Branches.Select(b => b.Label));
        Assert.Equal(new[] { 1, 2 }, n.Branches.Select(b => b.Body.Count));
        Assert.Equal("o2", n.Branches[1].Marker.Uid);
    }

    [Fact]
    public void Menu_option_without_label_gets_empty_label()
    {
        var tree = FlowTree.Parse(new[]
        {
            Part(FlowIds.Menu, "s", "m", FlowRole.Start), Part(FlowIds.Menu, "o", "m", FlowRole.Middle),
            Part(FlowIds.Menu, "e", "m", FlowRole.End),
        });
        var n = Assert.IsType<MenuNode>(Assert.Single(tree));
        Assert.Equal("", Assert.Single(n.Branches).Label);
    }

    [Fact]
    public void Menu_with_no_options_has_no_branches()
    {
        var tree = FlowTree.Parse(new[] { Part(FlowIds.Menu, "s", "m", FlowRole.Start), Part(FlowIds.Menu, "e", "m", FlowRole.End) });
        Assert.Empty(Assert.IsType<MenuNode>(Assert.Single(tree)).Branches);
    }

    [Fact]
    public void Action_before_first_menu_option_is_rejected()
    {
        var ex = Assert.Throws<FlowStructureException>(() => FlowTree.Parse(new[]
        {
            Part(FlowIds.Menu, "s", "m", FlowRole.Start), Act("stray"),
        }));
        Assert.Equal("s", ex.Uid);
    }

    [Fact]
    public void Missing_end_reports_innermost_open_block()
    {
        var ex = Assert.Throws<FlowStructureException>(() => FlowTree.Parse(new[] { IfStart("o"), IfStart("i"), IfEnd("i") }));
        Assert.Equal("os", ex.Uid);
        Assert.Contains("If", ex.Message);
        Assert.Contains("missing its end", ex.Message);
    }

    [Fact]
    public void End_without_start_is_rejected()
    {
        var ex = Assert.Throws<FlowStructureException>(() => FlowTree.Parse(new[] { IfEnd() }));
        Assert.Equal("g1e", ex.Uid);
    }

    [Fact]
    public void Middle_without_start_is_rejected()
    {
        Assert.Throws<FlowStructureException>(() => FlowTree.Parse(new[] { IfMid() }));
    }

    [Fact]
    public void Mismatched_group_id_is_rejected()
    {
        var ex = Assert.Throws<FlowStructureException>(() => FlowTree.Parse(new[] { IfStart("a"), IfEnd("b") }));
        Assert.Equal("be", ex.Uid);
        Assert.Contains("doesn't line up", ex.Message);
    }

    [Fact]
    public void Mismatched_action_kind_with_same_group_is_rejected()
    {
        var ex = Assert.Throws<FlowStructureException>(() => FlowTree.Parse(new[]
        {
            IfStart("g"), Part(FlowIds.Repeat, "re", "g", FlowRole.End),
        }));
        Assert.Equal("re", ex.Uid);
    }

    [Fact]
    public void Interleaved_blocks_are_rejected()
    {
        Assert.Throws<FlowStructureException>(() => FlowTree.Parse(new[]
        {
            IfStart("a"), Part(FlowIds.Repeat, "rs", "b", FlowRole.Start), IfEnd("a"), Part(FlowIds.Repeat, "re", "b", FlowRole.End),
        }));
    }

    [Fact]
    public void Flow_action_without_marker_is_rejected()
    {
        var ex = Assert.Throws<FlowStructureException>(() => FlowTree.Parse(new[] { ActionInstance.Create(FlowIds.If).WithUid("bare") }));
        Assert.Equal("bare", ex.Uid);
    }

    [Fact]
    public void Non_flow_action_with_marker_is_rejected()
    {
        var bad = ActionInstance.Create("content.text").WithUid("odd").WithFlow("g", FlowRole.Start);
        var ex = Assert.Throws<FlowStructureException>(() => FlowTree.Parse(new[] { bad }));
        Assert.Equal("odd", ex.Uid);
    }

    [Fact]
    public void Standalone_flow_actions_like_wait_and_comment_are_plain_nodes()
    {
        var tree = FlowTree.Parse(new[] { ActionInstance.Create(FlowIds.Wait).WithUid("w"), ActionInstance.Create(FlowIds.Comment).WithUid("c") });
        Assert.All(tree, n => Assert.IsType<ActionNode>(n));
        Assert.Equal(2, tree.Count);
    }

    [Fact]
    public void Deeply_nested_blocks_parse()
    {
        var list = new List<ActionInstance>();
        const int depth = 50;
        for (var i = 0; i < depth; i++) list.Add(IfStart("d" + i));
        list.Add(Act("core"));
        for (var i = depth - 1; i >= 0; i--) list.Add(IfEnd("d" + i));
        FlowNode node = Assert.Single(FlowTree.Parse(list));
        var levels = 0;
        while (node is IfNode n) { levels++; node = n.Then[0]; }
        Assert.Equal(depth, levels);
        Assert.Equal("core", Assert.IsType<ActionNode>(node).Action.Uid);
    }
}
