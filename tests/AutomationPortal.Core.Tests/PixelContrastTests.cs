using AutomationPortal.Core.Shell;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class PixelContrastTests
{
    // 10 x 4 image: background, with a run of ink pixels in the second row
    private static byte[] Image((byte R, byte G, byte B, byte A) back, (byte R, byte G, byte B, byte A) ink, int inkPixels)
    {
        var data = new byte[10 * 4 * 4];
        for (var i = 0; i < 40; i++)
        {
            var c = i >= 10 && i < 10 + inkPixels ? ink : back;
            (data[i * 4], data[i * 4 + 1], data[i * 4 + 2], data[i * 4 + 3]) = (c.B, c.G, c.R, c.A);
        }

        return data;
    }

    [Fact]
    public void Black_text_on_a_dark_page_is_reported_with_its_real_colours()
    {
        var reading = PixelContrast.Read(Image((0x20, 0x20, 0x20, 255), (0, 0, 0, 255), 6), 10, 4, 0, 0, 10, 4, 0xFFFFFF)!.Value;
        Assert.Equal(0x202020u, reading.Background);
        Assert.Equal(0x000000u, reading.Ink);
        Assert.True(reading.Ratio < PixelContrast.LargeMinimum);
    }

    [Fact]
    public void Transparent_areas_take_the_page_colour_below()
    {
        var reading = PixelContrast.Read(Image((0, 0, 0, 0), (255, 255, 255, 255), 6), 10, 4, 0, 0, 10, 4, 0x202020)!.Value;
        Assert.Equal(0x202020u, reading.Background);
        Assert.Equal(0xFFFFFFu, reading.Ink);
        Assert.True(reading.Ratio > 15);
    }

    [Theory]
    [InlineData(0xB45309u, 0xF4E6DCu, 0xFFFFFFFFu, 0xFFFFFFu)] // thin white letters on amber: the full white counts
    [InlineData(0xFDFDFDu, 0x949494u, 0x9E000000u, 0x606060u)] // a half transparent ink
    [InlineData(0x202020u, 0x000000u, 0xFFFFFFFFu, 0x000000u)] // black drawn where white was asked for: the pixels count
    [InlineData(0x202020u, 0x303030u, 0xFFFFFFFFu, 0x303030u)] // hardly drawn: the pixels count
    [InlineData(0xF3F3F3u, 0xFF8080u, 0xFF000000u, 0xFF8080u)] // another colour: the pixels count
    public void The_ink_asked_for_counts_only_when_the_pixels_show_it(uint surface, uint pixels, uint wanted, uint expected)
    {
        var reading = new PixelReading(surface, pixels, PixelContrast.Ratio(pixels, surface));
        Assert.Equal(expected, PixelContrast.WithFullInk(reading, wanted).Ink);
    }

    [Fact]
    public void One_stray_pixel_is_not_ink()
        => Assert.Equal(1.0, PixelContrast.Read(Image((0x20, 0x20, 0x20, 255), (255, 255, 255, 255), 1), 10, 4, 0, 0, 10, 4, 0)!.Value.Ratio, 3);

    [Fact]
    public void A_box_outside_the_image_gives_nothing()
        => Assert.Null(PixelContrast.Read(new byte[160], 10, 4, 20, 0, 5, 4, 0));

    [Theory]
    [InlineData(0xFBFBFBu, true, true)] // light box on a dark page
    [InlineData(0x2B2B2Bu, true, false)]
    [InlineData(0x2B2B2Bu, false, true)] // dark box on a light page
    [InlineData(0xF3F3F3u, false, false)]
    [InlineData(0xB79BFFu, true, false)] // an accent fill is not judged
    [InlineData(0x6B3FD1u, false, false)]
    public void Grey_surfaces_of_the_other_theme_are_found(uint colour, bool dark, bool expected)
        => Assert.Equal(expected, PixelContrast.IsOtherThemeSurface(colour, dark));

    [Theory]
    [InlineData("--contrast-check")]
    [InlineData("--windows-theme=light")]
    public void The_check_switches_need_a_data_root(string arg)
    {
        Assert.False(ContrastCheckArgs.IsAllowed([arg], null));
        Assert.False(ContrastCheckArgs.IsAllowed([arg], "   "));
        Assert.True(ContrastCheckArgs.IsAllowed([arg], @"C:\check"));
        Assert.False(ContrastCheckArgs.IsAllowed(["automationportal://open", arg], @"C:\check"));
        Assert.False(ContrastCheckArgs.HasContrastCheck([arg], null));
        Assert.Null(ContrastCheckArgs.WindowsTheme([arg], null));
    }

    [Fact]
    public void Windows_theme_switch_requires_data_root_and_maps_light_or_dark()
    {
        Assert.Equal("dark", ContrastCheckArgs.WindowsTheme(["--windows-theme=dark"], @"C:\check"));
        Assert.Equal("light", ContrastCheckArgs.WindowsTheme(["--windows-theme=light"], @"C:\check"));
        Assert.True(ContrastCheckArgs.HasContrastCheck(["--contrast-check"], @"C:\check"));
    }
}
