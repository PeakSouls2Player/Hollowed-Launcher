namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// Whether an albedo's alpha can be a cut-out mask. Bonfire Collection's DS3 ports of DS2 weapons keep DS2's diffuse
/// (WP_5220_M_d) under DS3's cut-out materials (P_WP[ARSN]); DS2 keeps other data in that alpha (mean ~26 of 255), so
/// cut at a half it left a Smelter Sword or Puzzling Stone Sword as a trail of dark specks from the hand to the floor.
/// </summary>
public static class AlbedoAlpha
{
    /// <summary>
    /// True when a BC3 (DXT5) texture's alpha is below a half over most of it (more than 70% of its 4x4 blocks, read
    /// from each block's two alpha endpoints): no solid part could be cut out of it. Other formats (BC1's punch-through,
    /// BC7) are left as masks.
    /// </summary>
    public static bool MostlyClear(byte[] dds)
    {
        if (dds.Length < 128 || dds[0] != 'D' || dds[1] != 'D' || dds[2] != 'S') return false;
        string four = System.Text.Encoding.ASCII.GetString(dds, 84, 4);
        int start = 128;
        if (four == "DX10")
        {
            if (dds.Length < 148) return false;
            int dxgi = BitConverter.ToInt32(dds, 128);
            if (dxgi is not (77 or 78)) return false;   // BC3_UNORM, BC3_UNORM_SRGB
            start = 148;
        }
        else if (four != "DXT5") return false;
        int width = BitConverter.ToInt32(dds, 16), height = BitConverter.ToInt32(dds, 12);
        int blocks = Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4);
        int seen = 0, clear = 0;
        for (int i = 0; i < blocks; i++)
        {
            int at = start + i * 16;
            if (at + 1 >= dds.Length) break;
            seen++;
            if (Math.Max(dds[at], dds[at + 1]) < 128) clear++;
        }
        return seen > 0 && clear * 10 > seen * 7;
    }

    /// <summary>
    /// A DS3 cut-out material (ARSN, without an explicit alpha, edge or decal tag) over a DS2-named diffuse (*_d) whose
    /// alpha is <see cref="MostlyClear"/>: the alpha is DS2's data, the part is drawn solid.
    /// </summary>
    public static bool IsPortData(string mtd, string albedoName, byte[]? dds) =>
        dds != null && mtd.Contains("ARSN", StringComparison.OrdinalIgnoreCase)
        && !mtd.Contains("Alp", StringComparison.OrdinalIgnoreCase) && !mtd.Contains("Edge", StringComparison.OrdinalIgnoreCase)
        && !mtd.Contains("decal", StringComparison.OrdinalIgnoreCase)
        && albedoName.EndsWith("_d", StringComparison.OrdinalIgnoreCase) && MostlyClear(dds);
}
