namespace AutomationPortal.Core.Shell;

/// <summary>What a piece of text or an icon really looks like once drawn: its surface, its ink and the contrast between them.</summary>
public readonly record struct PixelReading(uint Background, uint Ink, double Ratio)
{
    public static string Hex(uint rgb) => "#" + rgb.ToString("X6");
}

/// <summary>Reads colours from rendered pixels, so a check sees what the user sees and not what a brush claims to be.</summary>
public static class PixelContrast
{
    public const double TextMinimum = 4.5;
    public const double LargeMinimum = 3.0;

    /// <summary>A colour must cover this many pixels to count as ink, so a stray blended pixel is not taken for it.</summary>
    private const int InkPixels = 3;

    /// <summary>
    /// Reads one box of a premultiplied BGRA image. The background is the most common colour, the ink the colour with the highest contrast to it.
    /// Transparent areas are laid over <paramref name="baseColour"/> (0xRRGGBB). Null when the box is outside the image.
    /// </summary>
    public static PixelReading? Read(ReadOnlySpan<byte> bgra, int imageWidth, int imageHeight, int x, int y, int width, int height, uint baseColour)
    {
        var right = Math.Min(imageWidth, x + width);
        var bottom = Math.Min(imageHeight, y + height);
        x = Math.Max(0, x);
        y = Math.Max(0, y);
        if (right <= x || bottom <= y) return null;

        var counts = new Dictionary<uint, int>();
        for (var row = y; row < bottom; row++)
        {
            for (var column = x; column < right; column++)
            {
                var i = (row * imageWidth + column) * 4;
                var colour = Over(bgra[i + 2], bgra[i + 1], bgra[i], bgra[i + 3], baseColour);
                counts[colour] = counts.GetValueOrDefault(colour) + 1;
            }
        }

        var background = counts.MaxBy(pair => pair.Value).Key;
        var ink = background;
        var best = 1.0;
        foreach (var (colour, count) in counts)
        {
            if (count < InkPixels) continue;
            var ratio = Ratio(colour, background);
            if (ratio <= best) continue;
            best = ratio;
            ink = colour;
        }

        return new PixelReading(background, ink, best);
    }

    /// <summary>
    /// Thin strokes are blended with the surface, so their pixels never reach the full ink. When the pixels lie on the line from the surface to the ink
    /// the element asks for (0xAARRGGBB, laid over the surface) and get at least half way, that ink was really drawn and counts. Otherwise the pixels count.
    /// </summary>
    public static PixelReading WithFullInk(PixelReading reading, uint wanted)
    {
        var alpha = (wanted >> 24) / 255.0;
        double along = 0, length = 0;
        Span<double> way = stackalloc double[3];
        Span<double> seen = stackalloc double[3];
        uint full = 0;
        for (var i = 0; i < 3; i++)
        {
            var shift = 16 - i * 8;
            double surface = reading.Background >> shift & 255, ink = reading.Ink >> shift & 255, target = wanted >> shift & 255;
            var value = Math.Round(surface + (target - surface) * alpha);
            full |= (uint)value << shift;
            way[i] = value - surface;
            seen[i] = ink - surface;
            along += way[i] * seen[i];
            length += way[i] * way[i];
        }

        if (length < 1) return reading;
        var part = along / length;
        if (part is < 0.5 or > 1.1) return reading;
        for (var i = 0; i < 3; i++)
            if (Math.Abs(seen[i] - part * way[i]) > 16) return reading;
        return new PixelReading(reading.Background, full, Ratio(full, reading.Background));
    }

    public static double Ratio(uint a, uint b) => ContrastMath.Ratio(PixelReading.Hex(a), PixelReading.Hex(b));

    /// <summary>
    /// True for a grey surface that belongs to the other theme: a light box on a dark page or the reverse. Its own text can still be readable,
    /// so the contrast alone does not find it. Coloured surfaces (accent, status) are not judged.
    /// </summary>
    public static bool IsOtherThemeSurface(uint colour, bool dark)
    {
        int r = (int)(colour >> 16 & 255), g = (int)(colour >> 8 & 255), b = (int)(colour & 255);
        if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) > 24) return false;
        var luminance = ContrastMath.Luminance(PixelReading.Hex(colour));
        return dark ? luminance > 0.3 : luminance < 0.3;
    }

    private static uint Over(byte r, byte g, byte b, byte alpha, uint baseColour)
    {
        if (alpha == 255) return (uint)(r << 16 | g << 8 | b);
        var rest = 255 - alpha;
        var red = Math.Min(255, r + (int)(baseColour >> 16 & 255) * rest / 255);
        var green = Math.Min(255, g + (int)(baseColour >> 8 & 255) * rest / 255);
        var blue = Math.Min(255, b + (int)(baseColour & 255) * rest / 255);
        return (uint)(red << 16 | green << 8 | blue);
    }
}
