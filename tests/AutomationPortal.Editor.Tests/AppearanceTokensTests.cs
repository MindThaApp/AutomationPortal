using System.Windows;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Editor.Tests;

public class AppearanceTokensTests
{
    [Fact]
    public void Default_settings_give_the_standard_token_values()
    {
        var t = AppearanceTokens.Tokens(new AppSettings());
        Assert.Equal(new CornerRadius(4), t["DsRadiusControl"]);
        Assert.Equal(new CornerRadius(8), t["DsRadiusCard"]);
        Assert.Equal(new Thickness(13.6, 10.2, 13.6, 10.2), t["DsCardPadding"]);
        Assert.Equal(new Thickness(0, 0, 0, 5.1), t["DsCardGap"]);
        Assert.Equal(27.0, t["DsToolbarButtonHeight"]);
        Assert.Equal(40.0, t["DsTitleBarHeight"]);
        Assert.Equal(14.0, t["DsFontSizeBody"]);
        Assert.Equal(12.0, t["DsFontSizeCaption"]);
        Assert.Equal(182.0, t["DsTileWidth"]);
        Assert.Equal(176.0, t["DsTileHeight"]);
    }

    [Fact]
    public void Square_and_extra_round_rewrite_the_radius_tokens()
    {
        var sq = AppearanceTokens.Tokens(new AppSettings { CornerStyle = CornerStyle.Square });
        Assert.Equal(new CornerRadius(0), sq["DsRadiusControl"]);
        Assert.Equal(new CornerRadius(2), sq["DsRadiusCard"]);
        Assert.Equal(2.0, sq["DsRadiusCardValue"]);
        var xr = AppearanceTokens.Tokens(new AppSettings { CornerStyle = CornerStyle.ExtraRound });
        Assert.Equal(new CornerRadius(8), xr["DsRadiusControl"]);
        Assert.Equal(new CornerRadius(16), xr["DsRadiusCard"]);
    }

    [Fact]
    public void Density_scales_paddings_buttons_and_gaps_only()
    {
        var dense = AppearanceTokens.Tokens(new AppSettings { Density = Density.Dense });
        Assert.Equal(24.0, dense["DsToolbarButtonHeight"]);
        Assert.Equal(36.0, dense["DsTitleBarHeight"]);
        var compact = AppearanceTokens.Tokens(new AppSettings { Density = Density.Compact });
        Assert.Equal(new Thickness(13.6, 10.2, 13.6, 10.2), compact["DsCardPadding"]);
        Assert.Equal(new Thickness(0, 0, 0, 5.1), compact["DsCardGap"]);
        Assert.Equal(27.0, compact["DsToolbarButtonHeight"]);
        Assert.Equal(40.0, compact["DsTitleBarHeight"]);
        Assert.Equal(14.0, compact["DsFontSizeBody"]);
        Assert.Equal(182.0, compact["DsTileWidth"]);
        var comfy = AppearanceTokens.Tokens(new AppSettings { Density = Density.Comfortable });
        Assert.Equal(new Thickness(16.0, 12.0, 16.0, 12.0), comfy["DsCardPadding"]);
        Assert.Equal(8.0, comfy["DsSpace8"]);
        Assert.Equal(32.0, comfy["DsToolbarButtonHeight"]);
        var spacious = AppearanceTokens.Tokens(new AppSettings { Density = Density.Spacious });
        Assert.Equal(38.0, spacious["DsToolbarButtonHeight"]);
        Assert.Equal(52.0, spacious["DsTitleBarHeight"]);
        Assert.Equal(9.6, spacious["DsSpace8"]);
    }

    [Fact]
    public void Density_preference_defaults_to_compact_and_notifies_listeners()
    {
        var previous = DensityPreference.Current;
        var changedCount = 0;
        Density? requested = null;
        EventHandler onChanged = (_, _) => changedCount++;
        EventHandler<Density> onRequested = (_, d) => requested = d;
        DensityPreference.Changed += onChanged;
        DensityPreference.ChangeRequested += onRequested;
        try
        {
            DensityPreference.Set(Density.Compact);
            changedCount = 0;
            DensityPreference.Set(Density.Spacious);
            Assert.Equal(Density.Spacious, DensityPreference.Current);
            Assert.Equal(1, changedCount);
            DensityPreference.RequestChange(Density.Dense);
            Assert.Equal(Density.Dense, requested);
        }
        finally
        {
            DensityPreference.Changed -= onChanged;
            DensityPreference.ChangeRequested -= onRequested;
            DensityPreference.Set(previous);
        }
    }

    [Fact]
    public void Density_menu_builds_four_checkable_items_with_accessible_names_and_requests_change()
    {
        var prev = DensityPreference.Current;
        Density? requested = null;
        EventHandler<Density> onRequested = (_, d) => requested = d;
        DensityPreference.ChangeRequested += onRequested;
        try
        {
            DensityPreference.Set(Density.Compact);
            Exception? staErr = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var menu = AutomationPortal.Editor.UI.DensityMenu.Create();
                    var items = menu.Items.OfType<System.Windows.Controls.MenuItem>().Where(m => m.IsCheckable).ToList();
                    Assert.Equal(4, items.Count);
                    Assert.All(items, item =>
                    {
                        Assert.False(string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(item)));
                        Assert.False(string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetHelpText(item)));
                    });
                    Assert.True(items[1].IsChecked);
                    Assert.False(items[0].IsChecked);

                    items[3].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                    Assert.Equal(Density.Spacious, requested);

                    var sub = AutomationPortal.Editor.UI.DensityMenu.CreateSubmenu();
                    Assert.Equal(4, sub.Items.OfType<System.Windows.Controls.MenuItem>().Count(m => m.IsCheckable));
                }
                catch (Exception ex) { staErr = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (staErr is not null) throw staErr;
        }
        finally
        {
            DensityPreference.ChangeRequested -= onRequested;
            DensityPreference.Set(prev);
        }
    }

    [Fact]
    public void Text_scale_multiplies_the_type_ramp_and_never_goes_below_the_scaled_floor()
    {
        var big = AppearanceTokens.Tokens(new AppSettings { TextScale = 150 });
        Assert.Equal(18.0, big["DsFontSizeCaption"]);
        Assert.Equal(42.0, big["DsFontSizeTitle"]);
        var small = AppearanceTokens.Tokens(new AppSettings { TextScale = 90 });
        foreach (var k in small.Keys.Where(k => k.StartsWith("DsFontSize")))
            Assert.True((double)small[k] >= 12 * 0.9 - 0.001, k);
        var clamped = AppearanceTokens.Tokens(new AppSettings { TextScale = 999 });
        Assert.Equal(18.0, clamped["DsFontSizeCaption"]);
    }

    [Fact]
    public void Compact_tile_look_is_shorter_and_puts_the_title_beside_the_icon()
    {
        var t = AppearanceTokens.Tokens(new AppSettings { TileLook = TileLook.Compact });
        Assert.True((double)t["DsTileHeight"] < 176);
        Assert.Equal(0, t["DsTileNameRow"]);
        Assert.Equal(1, t["DsTileNameColumn"]);
        var cards = AppearanceTokens.Tokens(new AppSettings());
        Assert.Equal(1, cards["DsTileNameRow"]);
        Assert.Equal(0, cards["DsTileNameColumn"]);
    }

    [Fact]
    public void Tile_size_and_title_height_grow_with_the_text_scale()
    {
        foreach (var look in new[] { TileLook.Cards, TileLook.Compact })
        {
            var one = AppearanceTokens.Tokens(new AppSettings { TileLook = look });
            var big = AppearanceTokens.Tokens(new AppSettings { TileLook = look, TextScale = 150 });
            Assert.Equal((double)one["DsTileWidth"] * 1.5, (double)big["DsTileWidth"], 0);
            Assert.Equal((double)one["DsTileHeight"] * 1.5, (double)big["DsTileHeight"], 0);
            Assert.True((double)big["DsTileTitleMaxHeight"] > (double)one["DsTileTitleMaxHeight"]);
            Assert.Equal((double)big["DsTileTitleLineHeight"] * 2, (double)big["DsTileTitleMaxHeight"], 3);   // two lines, then an ellipsis
        }
    }

    [Fact]
    public void Square_corners_also_reach_the_WPF_UI_radius_keys()
    {
        var t = AppearanceTokens.Tokens(new AppSettings { CornerStyle = CornerStyle.Square });
        Assert.Equal(new CornerRadius(0), t["ControlCornerRadius"]);
        Assert.Equal(new CornerRadius(2), t["OverlayCornerRadius"]);
    }

    [Fact]
    public void Old_palette_keys_and_category_names_map_to_a_category_and_anything_else_to_none()
    {
        Assert.Equal("Amber", Palette.CategoryNameOrNull("yellow"));
        Assert.Equal("Violet", Palette.CategoryNameOrNull("purple"));
        Assert.Equal("Magenta", Palette.CategoryNameOrNull("pink"));
        Assert.Equal("Teal", Palette.CategoryNameOrNull("mint"));
        Assert.Equal("Violet", Palette.CategoryNameOrNull("Violet"));
        Assert.Equal("Amber", Palette.CategoryNameOrNull("amber"));
        Assert.Null(Palette.CategoryNameOrNull("chartreuse"));
        Assert.Null(Palette.CategoryNameOrNull(null));
    }

    [Fact]
    public void Motion_setting_maps_onto_the_motion_mode()
    {
        Assert.Equal(MotionMode.FollowWindows, AppearanceTokens.ToMotion(MotionSetting.FollowWindows));
        Assert.Equal(MotionMode.Reduced, AppearanceTokens.ToMotion(MotionSetting.Reduced));
        Assert.Equal(MotionMode.Off, AppearanceTokens.ToMotion(MotionSetting.Off));
    }

    [Fact]
    public void The_picker_offers_ten_distinct_category_colours_and_old_keys_map_onto_them()
    {
        Assert.Equal(10, Palette.PickerKeys.Count);
        Assert.Equal(10, Palette.PickerKeys.Select(Palette.CategoryResourceKey).Distinct().Count());
        Assert.All(Palette.PickerKeys, k => Assert.True(Palette.IsValid(k)));
        foreach (var old in Palette.Keys) Assert.Contains(Palette.PickerKey(old), Palette.PickerKeys);
        Assert.Equal("teal", Palette.PickerKey("mint"));
        Assert.Equal("slate", Palette.PickerKey("graphite"));
        Assert.Equal("blue", Palette.PickerKey(null));
    }
}
