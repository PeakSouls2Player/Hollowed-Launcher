using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

public class NormalMapTests
{
    /// <summary>A 64x64 RGBA8 map: each texel from (x, y).</summary>
    static byte[] Map(Func<int, int, (byte R, byte G, byte B, byte A)> texel)
    {
        var data = new byte[64 * 64 * 4];
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                var (r, g, b, a) = texel(x, y);
                int i = (y * 64 + x) * 4;
                data[i] = r; data[i + 1] = g; data[i + 2] = b; data[i + 3] = a;
            }
        return data;
    }

    [Fact]
    public void Ds2_maps_with_x_in_alpha_and_full_blue_are_swizzled()
    {
        Assert.True(NormalMaps.IsXInAlpha(Map((x, y) => (255, (byte)(100 + y), 255, (byte)(100 + x)))));
    }

    [Fact]
    public void Ds2_maps_that_keep_other_data_in_blue_are_swizzled_too()
    {
        // Varg's greatshield (SD_1590_M_n) and the Graverobber's body (BD_1490_M_1_n): blue averages 226, not full.
        // Read as RGB, red at 255 tilted every normal sideways: grey-white patches on the armour.
        Assert.True(NormalMaps.IsXInAlpha(Map((x, y) => (255, (byte)(100 + y), (byte)(190 + (x * 7 + y * 3) % 65), (byte)(100 + x)))));
    }

    [Fact]
    public void Plain_xy_maps_are_not()
    {
        Assert.False(NormalMaps.IsXInAlpha(Map((x, y) => ((byte)(96 + x), (byte)(96 + y), 255, 255))));
        // A DS3 map with an opaque alpha but bright red stays as it is: alpha carries no X.
        Assert.False(NormalMaps.IsXInAlpha(Map((x, y) => (255, (byte)(96 + y), 255, 255))));
    }
}
