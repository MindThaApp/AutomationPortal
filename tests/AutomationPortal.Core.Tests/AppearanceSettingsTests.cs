using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class AppearanceSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ap-appearance-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);

    private void WriteSettings(string json)
    {
        Directory.CreateDirectory(Paths.RoamingRoot);
        File.WriteAllText(Paths.SettingsFile, json);
    }

    [Fact]
    public void Defaults_equal_the_look_before_the_settings_existed()
    {
        var s = new AppSettings();
        Assert.Equal(ThemeSetting.System, s.Theme);
        Assert.Equal(AccentMode.Windows, s.AccentMode);
        Assert.Equal(MaterialSetting.Mica, s.Material);
        Assert.Equal(CornerStyle.Rounded, s.CornerStyle);
        Assert.Equal(Density.Compact, s.Density);
        Assert.Equal(100, s.TextScale);
        Assert.Equal(MotionSetting.FollowWindows, s.MotionMode);
        Assert.Equal(TileLook.Cards, s.TileLook);
    }

    [Fact]
    public void Appearance_round_trips_through_the_settings_file()
    {
        var store = new JsonSettingsStore(Paths);
        store.Update(s =>
        {
            s.Theme = ThemeSetting.Dark; s.AccentMode = AccentMode.Preset; s.AccentPreset = "Teal"; s.Material = MaterialSetting.Solid;
            s.CornerStyle = CornerStyle.ExtraRound; s.Density = Density.Comfortable; s.TextScale = 125; s.MotionMode = MotionSetting.Off; s.TileLook = TileLook.Compact;
        });
        var s2 = new JsonSettingsStore(Paths).Current;
        Assert.Equal(ThemeSetting.Dark, s2.Theme);
        Assert.Equal(AccentMode.Preset, s2.AccentMode);
        Assert.Equal("Teal", s2.AccentPreset);
        Assert.Equal(MaterialSetting.Solid, s2.Material);
        Assert.Equal(CornerStyle.ExtraRound, s2.CornerStyle);
        Assert.Equal(Density.Comfortable, s2.Density);
        Assert.Equal(125, s2.TextScale);
        Assert.Equal(MotionSetting.Off, s2.MotionMode);
        Assert.Equal(TileLook.Compact, s2.TileLook);
    }

    [Fact]
    public void An_old_file_without_appearance_keys_loads_with_defaults_and_keeps_its_other_settings()
    {
        WriteSettings("{ \"theme\": \"Light\", \"quickRunHotkey\": \"Ctrl+Alt+Q\", \"ntfyTopic\": \"mine\", \"tileStyle\": \"Neutral\" }");
        var s = new JsonSettingsStore(Paths).Current;
        Assert.Equal(ThemeSetting.Light, s.Theme);
        Assert.Equal("Ctrl+Alt+Q", s.QuickRunHotkey);
        Assert.Equal("mine", s.NtfyTopic);
        Assert.Equal(Density.Compact, s.Density);
        Assert.Equal(100, s.TextScale);
        Assert.Equal(MaterialSetting.Mica, s.Material);
    }

    [Fact]
    public void An_unknown_appearance_value_falls_back_to_the_default_without_losing_the_file()
    {
        WriteSettings("{ \"material\": \"Glass\", \"density\": 7, \"cornerStyle\": \"square\", \"tileLook\": 3.5, \"ntfyTopic\": \"mine\" }");
        var store = new JsonSettingsStore(Paths);
        Assert.Null(store.LoadError);
        Assert.Equal(MaterialSetting.Mica, store.Current.Material);
        Assert.Equal(Density.Compact, store.Current.Density);
        Assert.Equal(CornerStyle.Square, store.Current.CornerStyle);
        Assert.Equal(TileLook.Cards, store.Current.TileLook);
        Assert.Equal("mine", store.Current.NtfyTopic);
    }

    [Fact]
    public void Reset_appearance_restores_the_defaults_and_nothing_else()
    {
        var s = new AppSettings
        {
            Theme = ThemeSetting.Dark, AccentMode = AccentMode.Preset, AccentPreset = "Red", Material = MaterialSetting.Acrylic, CornerStyle = CornerStyle.Square,
            Density = Density.Spacious, TextScale = 150, MotionMode = MotionSetting.Reduced, TileLook = TileLook.Compact, NtfyTopic = "mine", QuickRunHotkey = "Ctrl+Alt+Q",
        };
        s.ResetAppearance();
        var d = new AppSettings();
        Assert.Equal(d.Theme, s.Theme);
        Assert.Equal(d.AccentMode, s.AccentMode);
        Assert.Equal(d.AccentPreset, s.AccentPreset);
        Assert.Equal(d.Material, s.Material);
        Assert.Equal(d.CornerStyle, s.CornerStyle);
        Assert.Equal(d.Density, s.Density);
        Assert.Equal(d.TextScale, s.TextScale);
        Assert.Equal(d.MotionMode, s.MotionMode);
        Assert.Equal(d.TileLook, s.TileLook);
        Assert.Equal("mine", s.NtfyTopic);
        Assert.Equal("Ctrl+Alt+Q", s.QuickRunHotkey);
    }

    [Fact]
    public void Corner_density_and_text_scale_math()
    {
        Assert.Equal((4.0, 8.0), AppearanceMath.Radii(CornerStyle.Rounded));
        Assert.Equal((0.0, 2.0), AppearanceMath.Radii(CornerStyle.Square));
        Assert.Equal((8.0, 16.0), AppearanceMath.Radii(CornerStyle.ExtraRound));
        Assert.Equal(0.72, AppearanceMath.DensityFactor(Density.Dense));
        Assert.Equal(0.85, AppearanceMath.DensityFactor(Density.Compact));
        Assert.Equal(1.00, AppearanceMath.DensityFactor(Density.Comfortable));
        Assert.Equal(1.20, AppearanceMath.DensityFactor(Density.Spacious));
        Assert.Equal(11.5, AppearanceMath.Scaled(16, Density.Dense));
        Assert.Equal(13.6, AppearanceMath.Scaled(16, Density.Compact));
        Assert.Equal(16.0, AppearanceMath.Scaled(16, Density.Comfortable));
        Assert.Equal(19.2, AppearanceMath.Scaled(16, Density.Spacious));
        Assert.Equal(14.0, AppearanceMath.FontSize(14, 100));
        Assert.Equal(21.0, AppearanceMath.FontSize(14, 150));
        Assert.Equal(10.8, AppearanceMath.FontSize(12, 90));   // the 12 px floor scales with the step
        Assert.Equal(AppearanceMath.MaxTextScale, AppearanceMath.ClampTextScale(400));
        Assert.Equal(AppearanceMath.MinTextScale, AppearanceMath.ClampTextScale(10));
    }

    [Fact]
    public void Contrast_ratio_matches_known_values()
    {
        Assert.Equal(21.0, AppearanceMath.ContrastRatio((0, 0, 0), (255, 255, 255)), 1);
        Assert.Equal(1.0, AppearanceMath.ContrastRatio((120, 40, 200), (120, 40, 200)), 3);
    }

    [Fact]
    public void Ensure_contrast_darkens_a_light_accent_on_a_light_card_until_it_reaches_four_point_five()
    {
        var white = ((byte)255, (byte)255, (byte)255);
        var amber = ((byte)0xF0, (byte)0xA0, (byte)0x20);
        Assert.True(AppearanceMath.ContrastRatio(amber, white) < 4.5);
        var fixedColor = AppearanceMath.EnsureContrast(amber, white);
        Assert.True(AppearanceMath.ContrastRatio(fixedColor, white) >= 4.5);
        Assert.True(fixedColor.R < amber.Item1);
    }

    [Fact]
    public void Ensure_contrast_lightens_a_dark_accent_on_a_dark_card_and_leaves_passing_colours_alone()
    {
        var dark = ((byte)0x2B, (byte)0x2B, (byte)0x2B);
        var navy = ((byte)0x10, (byte)0x30, (byte)0x90);
        var lighter = AppearanceMath.EnsureContrast(navy, dark);
        Assert.True(AppearanceMath.ContrastRatio(lighter, dark) >= 4.5);
        var already = ((byte)0xFF, (byte)0xFF, (byte)0xFF);
        Assert.Equal(already, AppearanceMath.EnsureContrast(already, dark));
    }

    [Fact]
    public void Every_preset_accent_reaches_four_point_five_on_a_light_and_a_dark_card()
    {
        var tokens = new Dictionary<string, (byte, byte, byte)>
        {
            ["Blue"] = (0x0F, 0x6C, 0xBD), ["Indigo"] = (0x4F, 0x52, 0xD9), ["Violet"] = (0x7A, 0x3F, 0xD1), ["Magenta"] = (0xB8, 0x2D, 0x74), ["Red"] = (0xC9, 0x34, 0x34),
            ["Orange"] = (0xC2, 0x57, 0x0C), ["Amber"] = (0x8F, 0x62, 0x00), ["Green"] = (0x1A, 0x7F, 0x37), ["Teal"] = (0x0B, 0x7A, 0x75), ["Slate"] = (0x52, 0x60, 0x6D),
        };
        Assert.Equal(AppearanceMath.CategoryColors.OrderBy(x => x), tokens.Keys.OrderBy(x => x));
        foreach (var card in new[] { ((byte)255, (byte)255, (byte)255), ((byte)0x2B, (byte)0x2B, (byte)0x2B) })
            foreach (var (name, c) in tokens)
                Assert.True(AppearanceMath.ContrastRatio(AppearanceMath.EnsureContrast(c, card), card) >= 4.5, name);
    }

    [Fact]
    public void Density_tokens_are_strictly_increasing_and_compact_is_smaller_than_legacy()
    {
        var dense = AppearanceMath.Tokens(Density.Dense);
        var compact = AppearanceMath.Tokens(Density.Compact);
        var comfy = AppearanceMath.Tokens(Density.Comfortable);
        var spacious = AppearanceMath.Tokens(Density.Spacious);

        Assert.True(dense.Factor < compact.Factor && compact.Factor < comfy.Factor && comfy.Factor < spacious.Factor);
        Assert.True(dense.TitleBarHeight < compact.TitleBarHeight && compact.TitleBarHeight < comfy.TitleBarHeight && comfy.TitleBarHeight < spacious.TitleBarHeight);
        Assert.True(dense.ToolbarButtonHeight < compact.ToolbarButtonHeight && compact.ToolbarButtonHeight < comfy.ToolbarButtonHeight && comfy.ToolbarButtonHeight < spacious.ToolbarButtonHeight);
        Assert.True(dense.ToolbarButtonPaddingX < compact.ToolbarButtonPaddingX && compact.ToolbarButtonPaddingX < comfy.ToolbarButtonPaddingX && comfy.ToolbarButtonPaddingX < spacious.ToolbarButtonPaddingX);
        Assert.True(dense.ToolbarButtonPaddingY < compact.ToolbarButtonPaddingY && compact.ToolbarButtonPaddingY < comfy.ToolbarButtonPaddingY && comfy.ToolbarButtonPaddingY < spacious.ToolbarButtonPaddingY);
        Assert.True(dense.SplitChevronWidth < compact.SplitChevronWidth && compact.SplitChevronWidth < comfy.SplitChevronWidth && comfy.SplitChevronWidth < spacious.SplitChevronWidth);
        Assert.True(dense.IconButtonSize < compact.IconButtonSize && compact.IconButtonSize < comfy.IconButtonSize && comfy.IconButtonSize < spacious.IconButtonSize);
        Assert.True(dense.ButtonIconSize < compact.ButtonIconSize && compact.ButtonIconSize < comfy.ButtonIconSize && comfy.ButtonIconSize < spacious.ButtonIconSize);
        Assert.True(dense.ButtonFontSize < compact.ButtonFontSize && compact.ButtonFontSize < comfy.ButtonFontSize && comfy.ButtonFontSize < spacious.ButtonFontSize);
        Assert.True(dense.ButtonSpacing < compact.ButtonSpacing && compact.ButtonSpacing < comfy.ButtonSpacing && comfy.ButtonSpacing < spacious.ButtonSpacing);
        Assert.True(dense.EditorIconChipSize < compact.EditorIconChipSize && compact.EditorIconChipSize < comfy.EditorIconChipSize && comfy.EditorIconChipSize < spacious.EditorIconChipSize);
        Assert.True(dense.EditorHeaderIconSize < compact.EditorHeaderIconSize && compact.EditorHeaderIconSize < comfy.EditorHeaderIconSize && comfy.EditorHeaderIconSize < spacious.EditorHeaderIconSize);
        Assert.True(dense.DrawerHeaderHeight < compact.DrawerHeaderHeight && compact.DrawerHeaderHeight < comfy.DrawerHeaderHeight && comfy.DrawerHeaderHeight < spacious.DrawerHeaderHeight);
        Assert.True(dense.InputControlHeight < compact.InputControlHeight && compact.InputControlHeight < comfy.InputControlHeight && comfy.InputControlHeight < spacious.InputControlHeight);
        Assert.True(dense.PagePaddingX < compact.PagePaddingX && compact.PagePaddingX < comfy.PagePaddingX && comfy.PagePaddingX < spacious.PagePaddingX);

        // Compact (default) is measurably smaller than legacy origin/main sizes (TitleBar 48, Button 32-35, SplitChevron 32, EditorChip 52, Drawer 42, Input 36, Spacing 8, Font 14)
        Assert.True(compact.TitleBarHeight < 48);
        Assert.True(compact.ToolbarButtonHeight < 32);
        Assert.True(compact.SplitChevronWidth < 32);
        Assert.True(compact.IconButtonSize < 30);
        Assert.True(compact.EditorIconChipSize < 52);
        Assert.True(compact.EditorHeaderIconSize < 28);
        Assert.True(compact.DrawerHeaderHeight < 42);
        Assert.True(compact.InputControlHeight < 36);
        Assert.True(compact.ButtonFontSize < 14);
        Assert.True(compact.ButtonSpacing < 8);
        Assert.True(compact.Factor < 1.0);

        foreach (var d in Enum.GetValues<Density>())
            Assert.True(AppearanceMath.Tokens(d).ButtonFontSize >= 12, $"{d} violates 12 px text floor");
    }

    [Theory]
    [InlineData(Density.Dense)]
    [InlineData(Density.Compact)]
    [InlineData(Density.Comfortable)]
    [InlineData(Density.Spacious)]
    public void Every_density_preset_round_trips_through_settings_file(Density preset)
    {
        var store = new JsonSettingsStore(Paths);
        store.Update(s => s.Density = preset);
        var reloaded = new JsonSettingsStore(Paths).Current;
        Assert.Equal(preset, reloaded.Density);
        Assert.Equal(AppSettings.CurrentDensityVersion, reloaded.DensityVersion);
    }

    [Fact]
    public void Legacy_settings_migration_preserves_prior_choices_and_migrates_standard_to_compact()
    {
        WriteSettings("{ \"theme\": \"Dark\", \"density\": \"standard\", \"ntfyTopic\": \"alerts\", \"settingsVersion\": 1 }");
        var fromStandard = new JsonSettingsStore(Paths).Current;
        Assert.Equal(Density.Compact, fromStandard.Density);
        Assert.Equal(AppSettings.CurrentDensityVersion, fromStandard.DensityVersion);
        Assert.Equal(ThemeSetting.Dark, fromStandard.Theme);
        Assert.Equal("alerts", fromStandard.NtfyTopic);

        WriteSettings("{ \"theme\": \"Light\", \"density\": \"comfortable\", \"ntfyTopic\": \"alerts\", \"settingsVersion\": 1 }");
        var fromComfortable = new JsonSettingsStore(Paths).Current;
        Assert.Equal(Density.Comfortable, fromComfortable.Density);
        Assert.Equal(AppSettings.CurrentDensityVersion, fromComfortable.DensityVersion);
        Assert.Equal("alerts", fromComfortable.NtfyTopic);

        WriteSettings("{ \"density\": \"compact\", \"settingsVersion\": 1 }");
        var fromCompact = new JsonSettingsStore(Paths).Current;
        Assert.Equal(Density.Compact, fromCompact.Density);
        Assert.Equal(AppSettings.CurrentDensityVersion, fromCompact.DensityVersion);
    }
}
