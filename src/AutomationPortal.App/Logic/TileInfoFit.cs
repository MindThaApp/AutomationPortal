namespace AutomationPortal.App.Logic;

/// <summary>How the family chip shows on a tile's bottom row.</summary>
public enum ChipFit
{
    /// <summary>The family name ("PC &amp; apps").</summary>
    Name,
    /// <summary>The family's glyph alone: the name would not fit beside the hotkey.</summary>
    Glyph,
    /// <summary>No chip: even the glyph would cut the hotkey short. The family still shows in the tile's colour and tooltip.</summary>
    Hidden,
}

/// <summary>
/// Lays out a tile's bottom row (family chip on the left, hotkey keycap on the right) so nothing is cut off: the chip shows its whole
/// name when the name and the keycap fit side by side, otherwise its glyph, and makes way altogether when even the glyph would cut the
/// hotkey short ("Ctrl+Al…" hides the key that matters). The keycap keeps the rest of the row.
/// </summary>
public static class TileInfoFit
{
    /// <param name="available">Width of the row.</param>
    /// <param name="chipName">Width the chip needs with its name.</param>
    /// <param name="chipGlyph">Width the chip needs with only its glyph.</param>
    /// <param name="keycap">Width the keycap needs, or 0 when the shortcut has no hotkey.</param>
    /// <param name="gap">Space between chip and keycap.</param>
    /// <returns>How the chip shows, and the most the keycap may take (it trims only past that, with the full key in the tooltip).</returns>
    public static (ChipFit Chip, double KeycapMax) Fit(double available, double chipName, double chipGlyph, double keycap, double gap)
    {
        if (available <= 0) return (ChipFit.Name, double.PositiveInfinity);   // not laid out yet
        var hasKey = keycap > 0;
        var nameFits = hasKey ? chipName + gap + keycap <= available : chipName <= available;
        var glyphFits = !hasKey || chipGlyph + gap + keycap <= available;
        var chip = nameFits ? ChipFit.Name : glyphFits ? ChipFit.Glyph : ChipFit.Hidden;
        var chipWidth = chip switch { ChipFit.Name => chipName + gap, ChipFit.Glyph => chipGlyph + gap, _ => 0 };
        return (chip, Math.Max(0, available - chipWidth));
    }
}
