using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class EditBaselineTests
{
    /// <summary>A box over one stored value, driven the way the panel drives its boxes.</summary>
    private sealed class Box(string stored)
    {
        private readonly EditBaseline _baseline = new(stored);
        public string Stored = stored;
        public string Text = stored;
        public bool Focused;

        public void Refresh()
        {
            if (!_baseline.MayFollowStore(Text, Focused)) return;
            Text = Stored;
            _baseline.Set(Stored);
        }

        public void Leave()
        {
            Focused = false;
            if (_baseline.IsEdited(Text)) { Stored = Text.Trim(); _baseline.Set(Text); }
            else Refresh();
        }
    }

    [Fact]
    public void Leaving_an_unchanged_box_keeps_a_value_stored_elsewhere()
    {
        var box = new Box("old") { Focused = true };
        box.Stored = "new";
        box.Leave();
        Assert.Equal("new", box.Stored);
        Assert.Equal("new", box.Text);
    }

    [Fact]
    public void An_unchanged_box_follows_the_store_even_while_it_has_the_focus()
    {
        var box = new Box("old") { Focused = true };
        box.Stored = "new";
        box.Refresh();
        Assert.Equal("new", box.Text);
    }

    [Fact]
    public void Typed_text_survives_a_refresh_and_is_saved_when_the_box_is_left()
    {
        var box = new Box("old") { Focused = true, Text = "typed" };
        box.Refresh();
        Assert.Equal("typed", box.Text);
        box.Leave();
        Assert.Equal("typed", box.Stored);
        // Saved once: a later value from elsewhere is not overwritten by going through the box again.
        box.Stored = "newer";
        box.Focused = true;
        box.Leave();
        Assert.Equal("newer", box.Stored);
    }

    [Fact]
    public void Clearing_a_box_is_an_edit()
    {
        var box = new Box("old") { Focused = true, Text = "" };
        box.Leave();
        Assert.Equal("", box.Stored);
    }

    [Fact]
    public void Nothing_stored_and_nothing_typed_is_not_an_edit()
    {
        Assert.False(new EditBaseline(null).IsEdited(""));
        Assert.False(new EditBaseline("").IsEdited(null));
    }
}
