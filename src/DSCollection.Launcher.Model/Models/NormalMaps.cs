namespace DSCollection.Launcher.Model.Models;

/// <summary>How a decoded normal map stores its X and Y.</summary>
public static class NormalMaps
{
    /// <summary>
    /// Whether an RGBA8 normal map is packed the DXT5nm way (DS2): X in alpha, Y in green, red left at full. Blue is
    /// not part of the test: most DS2 maps leave it full too, but some keep other data there (Varg's greatshield
    /// SD_1590_M_n and the Graverobber's BD_1490_M_1_n average 226), and read as RGB those tilted every normal hard
    /// sideways, in grey-white patches. A real XY map never has red near full all over.
    /// </summary>
    public static bool IsXInAlpha(ReadOnlySpan<byte> rgba)
    {
        int count = rgba.Length / 4 * 4;
        int step = Math.Max(4, count / 4096 / 4 * 4), samples = 0, fullRed = 0, alphaLow = 0;
        for (int i = 0; i + 3 < count; i += step)
        {
            samples++;
            if (rgba[i] >= 250) fullRed++;
            if (rgba[i + 3] < 250) alphaLow++;
        }
        return samples > 0 && fullRed > samples * 0.95 && alphaLow > samples * 0.5;
    }
}
