namespace AutomationPortal.App.Logic;

/// <summary>How the family chip shows on a tile's bottom row.</summary>
public enum ChipFit
{
    /// <summary>The family name ("PC &amp; apps").</summary>
    Name,
    /// <summary>The family's glyph alone: the name would not fit beside the hotkey.</summary>
    Glyph,
    /// <summary>The glyph without its padding and border: even the padded glyph would cut the hotkey short. The family name stays in the tile's tooltip.</summary>
    Compact,
}

/// <summary>
/// Lays out a tile's bottom row (family chip on the left, hotkey keycap on the right) so nothing is cut off: the chip shows its whole
/// name when the name and the keycap fit side by side, otherwise its glyph, and when even that would cut the hotkey short it shrinks to the
/// bare glyph (never dropped, so the family is still there). The keycap keeps the rest of the row.
/// </summary>
public static class TileInfoFit
{
    /// <param name="available">Width of the row.</param>
    /// <param name="chipName">Width the chip needs with its name.</param>
    /// <param name="chipGlyph">Width the chip needs with only its glyph.</param>
    /// <param name="chipCompact">Width the chip needs as the bare glyph, without padding and border.</param>
    /// <param name="keycap">Width the keycap needs, or 0 when the shortcut has no hotkey.</param>
    /// <param name="gap">Space between chip and keycap.</param>
    /// <returns>How the chip shows, and the most the keycap may take (it trims only past that, with the full key in the tooltip).</returns>
    public static (ChipFit Chip, double KeycapMax) Fit(double available, double chipName, double chipGlyph, double chipCompact, double keycap, double gap)
    {
        if (available <= 0) return (ChipFit.Name, double.PositiveInfinity);   // not laid out yet
        var hasKey = keycap > 0;
        var nameFits = hasKey ? chipName + gap + keycap <= available : chipName <= available;
        var glyphFits = !hasKey || chipGlyph + gap + keycap <= available;
        var chip = nameFits ? ChipFit.Name : glyphFits ? ChipFit.Glyph : ChipFit.Compact;
        var chipWidth = chip switch { ChipFit.Name => chipName + gap, ChipFit.Glyph => chipGlyph + gap, _ => chipCompact + gap };
        return (chip, Math.Max(0, available - chipWidth));
    }
}
