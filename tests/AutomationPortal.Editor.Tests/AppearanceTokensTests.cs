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
        Assert.Equal(new Thickness(16, 12, 16, 12), t["DsCardPadding"]);
        Assert.Equal(new Thickness(0, 0, 0, 6), t["DsCardGap"]);
        Assert.Equal(14.0, t["DsFontSizeBody"]);
        Assert.Equal(12.0, t["DsFontSizeCaption"]);
        // Medium tiles by default: a 132 x 130 card inside its 6 px margin.
        Assert.Equal(132.0 + 2 * AppearanceTokens.TileMargin, t["DsTileWidth"]);
        Assert.Equal(130.0 + 2 * AppearanceTokens.TileMargin, t["DsTileHeight"]);
        Assert.Equal(true, t["DsTileColourByFamily"]);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(125)]
    [InlineData(150)]
    public void The_quick_panel_tile_is_tall_enough_for_the_icon_and_a_two_line_name_at_every_text_size(int scale)
    {
        foreach (var size in Enum.GetValues<TileSize>())
        {
            var t = AppearanceTokens.Tokens(new AppSettings { TextScale = scale, TileSize = size });
            // 12 + 22 padding and margins, the 34 px icon, a 6 px gap, 8 px above the name, then two title lines plus a pixel for layout rounding.
            Assert.True((double)t["DsQuickTileHeight"] >= 82 + (double)t["DsTileTitleLineHeight"] * 2 + 1, $"{size} {scale}%");
            Assert.Equal(Math.Round(144 * scale / 100.0, 1), (double)t["DsQuickTileWidth"], 1);
        }
        Assert.True((double)AppearanceTokens.Tokens(new AppSettings())["DsQuickTileHeight"] >= 108);
    }

    [Fact]
    public void Large_tiles_are_still_selectable_and_keep_the_earlier_182_by_176_slot()
    {
        var large = AppearanceTokens.Tokens(new AppSettings { TileSize = TileSize.Large });
        Assert.Equal(182.0, large["DsTileWidth"]);
        Assert.Equal(176.0, large["DsTileHeight"]);
        Assert.Equal(1, large["DsTileNameRow"]);   // icon on top, name below
        var largeCompact = AppearanceTokens.Tokens(new AppSettings { TileSize = TileSize.Large, TileLook = TileLook.Compact });
        Assert.Equal(182.0, largeCompact["DsTileWidth"]);
        Assert.Equal(128.0, largeCompact["DsTileHeight"]);
        Assert.Contains(TileSize.Large, Enum.GetValues<TileSize>());
    }

    [Fact]
    public void Small_tiles_put_the_name_beside_the_icon_and_medium_cards_have_two_title_lines()
    {
        var small = AppearanceTokens.Tokens(new AppSettings { TileSize = TileSize.Small });
        Assert.Equal(0, small["DsTileNameRow"]);
        Assert.Equal(1, small["DsTileNameColumn"]);
        Assert.True((double)small["DsTileHeight"] < (double)AppearanceTokens.Tokens(new AppSettings())["DsTileHeight"]);
        var medium = AppearanceTokens.Tokens(new AppSettings());
        Assert.Equal((double)medium["DsTileTitleLineHeight"] * 2 + 1, (double)medium["DsTileTitleMaxHeight"], 3);   // two lines plus a pixel for layout rounding
        Assert.Equal((double)small["DsTileTitleLineHeight"] * 2 + 1, (double)small["DsTileTitleMaxHeight"], 3);
    }

    [Fact]
    public void My_colours_turns_the_family_colouring_off()
    {
        Assert.Equal(false, AppearanceTokens.Tokens(new AppSettings { TileColouring = TileColouring.MyColours })["DsTileColourByFamily"]);
        Assert.Equal(TileColouring.Family, new AppSettings().TileColouring);
        Assert.Equal(TileSize.Medium, new AppSettings().TileSize);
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
    public void Density_scales_paddings_and_gaps_only()
    {
        var compact = AppearanceTokens.Tokens(new AppSettings { Density = Density.Compact });
        Assert.Equal(new Thickness(13.6, 10.2, 13.6, 10.2), compact["DsCardPadding"]);
        Assert.Equal(new Thickness(0, 0, 0, 5.1), compact["DsCardGap"]);
        Assert.Equal(14.0, compact["DsFontSizeBody"]);
        Assert.Equal(132.0 + 2 * AppearanceTokens.TileMargin, compact["DsTileWidth"]);
        var comfy = AppearanceTokens.Tokens(new AppSettings { Density = Density.Comfortable });
        Assert.Equal(new Thickness(18.4, 13.8, 18.4, 13.8), comfy["DsCardPadding"]);
        Assert.Equal(9.2, comfy["DsSpace8"]);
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
            Assert.Equal((double)big["DsTileTitleLineHeight"] * 2 + 1, (double)big["DsTileTitleMaxHeight"], 3);   // two title lines (plus a pixel for layout rounding) in every look and size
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
