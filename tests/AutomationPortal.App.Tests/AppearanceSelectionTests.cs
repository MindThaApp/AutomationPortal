using System.Windows.Controls;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

public class AppearanceSelectionTests
{
    [Fact]
    public void Late_event_with_default_selected_keeps_saved_value_and_does_not_write()
    {
        var saved = new AppSettings();
        var beforeCalls = 0;

        Assert.False(AppearanceSelection.TryApply(AppearanceControl.Accent, "Jade", saved, beforeChange: () => beforeCalls++));
        Assert.False(AppearanceSelection.TryApply(AppearanceControl.Material, "Mica", saved, beforeChange: () => beforeCalls++));
        Assert.False(AppearanceSelection.TryApply(AppearanceControl.Corners, "Rounded", saved, beforeChange: () => beforeCalls++));
        Assert.False(AppearanceSelection.TryApply(AppearanceControl.Density, "Standard", saved, beforeChange: () => beforeCalls++));
        Assert.False(AppearanceSelection.TryApply(AppearanceControl.TextSize, "100", saved, beforeChange: () => beforeCalls++));
        Assert.False(AppearanceSelection.TryApply(AppearanceControl.Motion, "FollowWindows", saved, beforeChange: () => beforeCalls++));
        Assert.False(AppearanceSelection.TryApply(AppearanceControl.TileLook, "Cards", saved, beforeChange: () => beforeCalls++));
        Assert.False(AppearanceSelection.TryApply(AppearanceControl.TileSize, "Medium", saved, beforeChange: () => beforeCalls++));
        Assert.False(AppearanceSelection.TryApply(AppearanceControl.TileColouring, "Family", saved, beforeChange: () => beforeCalls++));

        Assert.Equal(0, beforeCalls);
        Assert.Equal(AccentMode.Preset, saved.AccentMode);
        Assert.Equal("Jade", saved.AccentPreset);
        Assert.Equal(MaterialSetting.Mica, saved.Material);
        Assert.Equal(100, saved.TextScale);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("nonsense")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("999")]
    public void Nothing_selected_or_invalid_tag_writes_nothing_and_keeps_custom_values(string? tag)
    {
        var saved = new AppSettings
        {
            AccentMode = AccentMode.Preset,
            AccentPreset = "chartreuse",
            Material = MaterialSetting.Acrylic,
            CornerStyle = CornerStyle.ExtraRound,
            Density = Density.Compact,
            TextScale = 120,
            MotionMode = MotionSetting.Off,
            TileLook = TileLook.Compact,
            TileSize = TileSize.Large,
            TileColouring = TileColouring.MyColours,
        };
        var beforeCalls = 0;

        foreach (var control in Enum.GetValues<AppearanceControl>())
        {
            Assert.False(AppearanceSelection.TryApply(control, tag, saved, beforeChange: () => beforeCalls++));
        }

        Assert.Equal(0, beforeCalls);
        Assert.Equal(AccentMode.Preset, saved.AccentMode);
        Assert.Equal("chartreuse", saved.AccentPreset);
        Assert.Equal(MaterialSetting.Acrylic, saved.Material);
        Assert.Equal(CornerStyle.ExtraRound, saved.CornerStyle);
        Assert.Equal(Density.Compact, saved.Density);
        Assert.Equal(120, saved.TextScale);
        Assert.Equal(MotionSetting.Off, saved.MotionMode);
        Assert.Equal(TileLook.Compact, saved.TileLook);
        Assert.Equal(TileSize.Large, saved.TileSize);
        Assert.Equal(TileColouring.MyColours, saved.TileColouring);
    }

    [Fact]
    public void Custom_text_scale_and_legacy_or_custom_accent_are_kept_on_late_or_other_control_events()
    {
        var saved = new AppSettings
        {
            AccentMode = AccentMode.Preset,
            AccentPreset = "yellow",
            TextScale = 120,
            Material = MaterialSetting.Mica,
        };
        var beforeCalls = 0;

        // Displayed tags do not snap 120 to 125 and map legacy "yellow" to "Amber".
        Assert.Equal("120", AppearanceSelection.DisplayedTextSizeTag(saved));
        Assert.Equal("120", Pages.SettingsPage.AppearanceTags(saved).TextSize);
        Assert.Equal("Amber", AppearanceSelection.DisplayedAccentTag(saved));

        // Late events matching the displayed tags do not overwrite saved custom/legacy values.
        Assert.False(AppearanceSelection.TryApply(AppearanceControl.TextSize, "120", saved, beforeChange: () => beforeCalls++));
        Assert.False(AppearanceSelection.TryApply(AppearanceControl.Accent, "Amber", saved, beforeChange: () => beforeCalls++));
        Assert.Equal(0, beforeCalls);
        Assert.Equal(120, saved.TextScale);
        Assert.Equal("yellow", saved.AccentPreset);

        // Changing Material only touches Material and preserves custom TextScale and AccentPreset.
        Assert.True(AppearanceSelection.TryApply(AppearanceControl.Material, "Solid", saved, beforeChange: () => beforeCalls++));
        Assert.Equal(1, beforeCalls);
        Assert.Equal(MaterialSetting.Solid, saved.Material);
        Assert.Equal(120, saved.TextScale);
        Assert.Equal("yellow", saved.AccentPreset);
        Assert.Equal(AccentMode.Preset, saved.AccentMode);

        // Custom unknown accent preset ("chartreuse") is also kept when "Windows" late-fires.
        var customAccent = new AppSettings { AccentMode = AccentMode.Preset, AccentPreset = "chartreuse", TextScale = 115 };
        Assert.Equal("Windows", AppearanceSelection.DisplayedAccentTag(customAccent));
        Assert.False(AppearanceSelection.TryApply(AppearanceControl.Accent, "Windows", customAccent, beforeChange: () => beforeCalls++));
        Assert.Equal(1, beforeCalls);
        Assert.Equal(AccentMode.Preset, customAccent.AccentMode);
        Assert.Equal("chartreuse", customAccent.AccentPreset);
    }

    [Fact]
    public void Real_change_and_returning_to_default_are_saved_immediately_for_single_setting_only()
    {
        var saved = new AppSettings
        {
            AccentMode = AccentMode.Preset,
            AccentPreset = "Blue",
            Material = MaterialSetting.Acrylic,
            CornerStyle = CornerStyle.Square,
            Density = Density.Comfortable,
            TextScale = 120,
            MotionMode = MotionSetting.Off,
            TileLook = TileLook.Compact,
            TileSize = TileSize.Large,
            TileColouring = TileColouring.MyColours,
        };
        var beforeCalls = 0;

        // Dry-run check reports true without mutating.
        Assert.True(AppearanceSelection.TryApply(AppearanceControl.Material, "Mica", saved, apply: false, beforeChange: () => beforeCalls++));
        Assert.Equal(0, beforeCalls);
        Assert.Equal(MaterialSetting.Acrylic, saved.Material);

        // Returning Material back to default ("Mica") saves immediately and leaves all other fields intact.
        Assert.True(AppearanceSelection.TryApply(AppearanceControl.Material, "Mica", saved, beforeChange: () => beforeCalls++));
        Assert.Equal(1, beforeCalls);
        Assert.Equal(MaterialSetting.Mica, saved.Material);
        Assert.Equal(120, saved.TextScale);
        Assert.Equal("Blue", saved.AccentPreset);

        // Switching Accent from Blue to Windows, then back to default Jade.
        Assert.True(AppearanceSelection.TryApply(AppearanceControl.Accent, "Windows", saved, beforeChange: () => beforeCalls++));
        Assert.Equal(AccentMode.Windows, saved.AccentMode);
        Assert.True(AppearanceSelection.TryApply(AppearanceControl.Accent, "Jade", saved, beforeChange: () => beforeCalls++));
        Assert.Equal(AccentMode.Preset, saved.AccentMode);
        Assert.Equal("Jade", saved.AccentPreset);

        // Returning TextScale from custom 120 back to default 100.
        Assert.True(AppearanceSelection.TryApply(AppearanceControl.TextSize, "100", saved, beforeChange: () => beforeCalls++));
        Assert.Equal(100, saved.TextScale);

        // Each remaining single control updates only its own setting.
        Assert.True(AppearanceSelection.TryApply(AppearanceControl.Corners, "Rounded", saved));
        Assert.Equal(CornerStyle.Rounded, saved.CornerStyle);
        Assert.True(AppearanceSelection.TryApply(AppearanceControl.Density, "Standard", saved));
        Assert.Equal(Density.Standard, saved.Density);
        Assert.True(AppearanceSelection.TryApply(AppearanceControl.Motion, "FollowWindows", saved));
        Assert.Equal(MotionSetting.FollowWindows, saved.MotionMode);
        Assert.True(AppearanceSelection.TryApply(AppearanceControl.TileLook, "Cards", saved));
        Assert.Equal(TileLook.Cards, saved.TileLook);
        Assert.True(AppearanceSelection.TryApply(AppearanceControl.TileSize, "Medium", saved));
        Assert.Equal(TileSize.Medium, saved.TileSize);
        Assert.True(AppearanceSelection.TryApply(AppearanceControl.TileColouring, "Family", saved));
        Assert.Equal(TileColouring.Family, saved.TileColouring);
    }

    [Fact]
    public void Custom_text_scale_is_shown_as_custom_item_and_unknown_tag_stays_unselected()
    {
        SharedSta.Run(() =>
        {
            var textBox = new ComboBox();
            foreach (var step in AppearanceMath.TextScaleSteps)
                textBox.Items.Add(new ComboBoxItem { Content = step + "%", Tag = step.ToString(System.Globalization.CultureInfo.InvariantCulture) });

            Pages.SettingsPage.SelectTextSize(textBox, "120");
            Assert.Equal("120%", (textBox.SelectedItem as ComboBoxItem)?.Content);
            Assert.Equal("120", (textBox.SelectedItem as ComboBoxItem)?.Tag);

            // Returning to a standard step removes the temporary custom item and selects the standard one.
            Pages.SettingsPage.SelectTextSize(textBox, "100");
            Assert.Equal("100%", (textBox.SelectedItem as ComboBoxItem)?.Content);
            Assert.Equal(AppearanceMath.TextScaleSteps.Count, textBox.Items.Count);

            // Unknown tag on a standard box leaves nothing selected (-1), never index 0.
            Pages.SettingsPage.Select(textBox, "nonsense");
            Assert.Equal(-1, textBox.SelectedIndex);
        });
    }
}
