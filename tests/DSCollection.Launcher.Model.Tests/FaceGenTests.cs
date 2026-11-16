using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// DS3's FaceGen faces against the real files (DSC_DS3_DATA with facegen\ and parts\, DSC_DS3_REGULATION); returns early
/// without them, since game files are never in the repo.
/// </summary>
public class FaceGenTests
{
    static (string Data, string Regulation)? Files()
    {
        string? data = Environment.GetEnvironmentVariable("DSC_DS3_DATA");
        string? reg = Environment.GetEnvironmentVariable("DSC_DS3_REGULATION");
        return data != null && reg != null && File.Exists(Path.Combine(data, "facegen", "facegen.fgbnd.dcx")) && File.Exists(reg) ? (data, reg) : null;
    }

    /// <summary>The Commoner origin (FaceParam 1000) as the save keeps it: FaceParam bytes 47..173.</summary>
    static byte[] Commoner() =>
    [
        110, 128, 0, 48, 127, 102, 163, 165, 89, 137, 97, 138, 107, 98, 155, 167, 147, 178, 110, 155, 137, 185, 88, 85, 161, 0, 131, 108, 128, 128, 0, 153,
        128, 0, 127, 100, 0, 107, 200, 150, 155, 88, 120, 97, 128, 62, 139, 128, 121, 146, 165, 87, 107, 200, 97, 97, 78, 90, 70, 97, 127, 87, 44, 157,
        127, 0, 0, 0, 0, 128, 128, 128, 128, 128, 0, 0, 0, 0, 0, 0, 0, 0, 0, 127, 128, 129, 128, 0, 0, 0, 0, 127, 128, 128, 0, 127,
        128, 128, 128, 113, 128, 127, 127, 127, 127, 127, 127, 127, 127, 127, 127, 127, 127, 127, 127, 127, 127, 127, 127, 127, 127, 127, 127, 127, 127, 127, 127,
    ];

    [Fact]
    public void Origins_reshape_the_face_parts()
    {
        if (Files() is not var (data, reg)) return;
        var assembler = new Ds3CharacterAssembler([data], new Ds3ModelTable(reg));
        var controls = assembler.FaceGen;
        Assert.NotNull(controls);
        Assert.Equal(61, controls.ShapeSliders);
        Assert.Equal(26, controls.AsymSliders);
        var (sym, _) = controls.Solve(Commoner());
        double norm = Math.Sqrt(sym.Sum(c => (double)c * c));
        // A natural face: a few standard deviations from the mean, not zero and not a caricature (checked offline: 13.8).
        Assert.InRange(norm, 8, 25);

        var plain = assembler.Assemble(null, null, null, null, null, null, look: Appearance.Default);
        var shaped = assembler.Assemble(null, null, null, null, null, null, look: Appearance.Default with { Sliders = Commoner() });
        float Moved(string role)
        {
            var a = plain.Parts.Single(p => p.Role == role).Meshes;
            var b = shaped.Parts.Single(p => p.Role == role).Meshes;
            float most = 0;
            for (int m = 0; m < a.Count; m++)
                for (int i = 0; i < a[m].Positions.Length; i++) most = Math.Max(most, Math.Abs(a[m].Positions[i] - b[m].Positions[i]));
            return most;
        }
        // The face moves by millimetres to a few centimetres; the body under it does not.
        Assert.InRange(Moved("FG_A_0100"), 0.002f, 0.05f);
        Assert.Equal(0, Moved("Face"));
    }

    [Fact]
    public void Dsr_and_Ds2_bytes_are_FaceGen_coefficients()
    {
        // DSR: byte · 20 / 255 − 10 (0 → −10, 255 → 10, the creator's middle 127/128 → about 0).
        var dsr = FaceGenCoefficients.FromDsr([0, 255, 128]);
        Assert.Equal(-10f, dsr[0], 3);
        Assert.Equal(10f, dsr[1], 3);
        Assert.InRange(dsr[2], -0.1f, 0.1f);
        // DS2: signed tenths (0xDE = −34 → −3.4).
        var ds2 = FaceGenCoefficients.FromDs2([0xDE, 23, 0]);
        Assert.Equal(-3.4f, ds2[0], 3);
        Assert.Equal(2.3f, ds2[1], 3);
        Assert.Equal(0f, ds2[2]);
    }

    [Fact]
    public void Dsr_faces_shape_and_colour_with_DS3s_FaceGen()
    {
        if (Files() is not var (data, reg)) return;
        var assembler = new Ds3CharacterAssembler([data], new Ds3ModelTable(reg));
        var skin = assembler.FaceSkin;
        Assert.NotNull(skin);
        Assert.Equal(50, skin.Modes);
        // The looktest save's male face (FaceGenParam 1000's bytes): close to FaceGen's mean, so close to DS3's neutral
        // skin (checked offline: 1.03, 1.0, 0.95 of it).
        byte[] tex = Convert.FromHexString("7f6f8d8e8487977a6d885e4bac6c818a9d7286427cb56b5ba5938061858d5567768c836a857a7c8d4a82a69ca86f7b709b7e");
        var tone = skin.Skin(FaceGenCoefficients.FromDsr(tex), new Rgb(145, 130, 120));
        Assert.InRange(tone.R, 135, 160);
        Assert.InRange(tone.G, 120, 140);
        Assert.InRange(tone.B, 105, 125);
        byte[] geo = Convert.FromHexString("84908a6d79737d8a819574777a61788a988b95828d88a89c8189858e9070638a76793f7e6c8a808e88819462858395938c6f");
        var plain = assembler.Assemble(null, null, null, null, null, null, look: Appearance.Default);
        var shaped = assembler.Assemble(null, null, null, null, null, null, look: Appearance.Default with { Coefficients = FaceGenCoefficients.FromDsr(geo) });
        var a = plain.Parts.Single(p => p.Role == "FG_A_0100").Meshes;
        var b = shaped.Parts.Single(p => p.Role == "FG_A_0100").Meshes;
        float most = 0;
        for (int m = 0; m < a.Count; m++)
            for (int i = 0; i < a[m].Positions.Length; i++) most = Math.Max(most, Math.Abs(a[m].Positions[i] - b[m].Positions[i]));
        Assert.InRange(most, 0.002f, 0.05f);
    }

    /// <summary>Northern Warrior (FaceParam 1001) and Catarina Merrymaker (1005): their texture sliders, bytes 112..147.</summary>
    static byte[] WithTexture(params byte[] texture)
    {
        var s = Commoner();
        texture.CopyTo(s, FaceGenControls.TextureAt);
        return s;
    }

    [Fact]
    public void Origins_have_their_own_face_colour()
    {
        if (Files() is not var (data, reg)) return;
        var assembler = new Ds3CharacterAssembler([data], new Ds3ModelTable(reg));
        var controls = assembler.FaceGen!;
        var skin = assembler.FaceSkin!;
        Assert.Equal(36, controls.TextureControls);
        Assert.Equal(256, skin.MapSize);
        byte[] warrior = WithTexture(0, 0, 0, 0, 127, 127, 130, 123, 113, 0, 0, 0, 0, 0, 0, 0, 0, 0, 126, 126, 130, 83, 0, 0, 0, 0, 110, 156, 129, 0, 134, 96, 127, 121, 99, 112);
        byte[] catarina = WithTexture(0, 0, 0, 0, 128, 128, 108, 118, 128, 0, 0, 0, 0, 0, 0, 0, 0, 0, 127, 128, 108, 128, 0, 0, 0, 0, 128, 128, 108, 0, 128, 128, 128, 128, 128, 128);
        // Commoner is FaceGen's mean face (its sliders at the middle); the others a few standard deviations off it (checked
        // offline: 0.16, 4.9, about 4).
        float Norm(float[] c) => MathF.Sqrt(c.Sum(v => v * v));
        Assert.InRange(Norm(controls.SolveTexture(Commoner())), 0, 0.5f);
        var tw = controls.SolveTexture(warrior);
        var tc = controls.SolveTexture(catarina);
        Assert.InRange(Norm(tw), 2, 12);
        Assert.InRange(Norm(tc), 1, 12);

        var mw = skin.Map(tw, relative: false)!;
        var mc = skin.Map(tc, relative: false)!;
        var mean = skin.Map(controls.SolveTexture(Commoner()), relative: false)!;
        // Mid-face (rows 40..70%, the middle 60% across): a skin multiplier near 1 on average, every texel in 0.25..2.
        (double R, double G, double B) Cheeks(byte[] m)
        {
            double r = 0, g = 0, b = 0; int n = 0;
            for (int y = 256 * 40 / 100; y < 256 * 70 / 100; y++)
                for (int x = 256 * 20 / 100; x < 256 * 80 / 100; x++, n++)
                {
                    int i = 3 * (y * 256 + x);
                    r += m[i] / 127.5; g += m[i + 1] / 127.5; b += m[i + 2] / 127.5;
                }
            return (r / n, g / n, b / n);
        }
        foreach (var m in new[] { mw, mc, mean })
        {
            var (r, g, b) = Cheeks(m);
            Assert.InRange(r, 0.8, 1.25); Assert.InRange(g, 0.8, 1.25); Assert.InRange(b, 0.8, 1.25);
            Assert.All(m, v => Assert.InRange(v, 31, 255));
        }
        // The mean face keeps the mean's own features (darker lips, eyelid and brow lines, nostrils: DS3's face.bmp detail) around
        // a cheek average of 1; divided out per texel, every DS3 face drew as one smooth surface. The two origins differ from it
        // and from each other (the warrior paler and cooler, Catarina warmer).
        var (mr, mg, mb) = Cheeks(mean);
        Assert.InRange(mr, 0.9, 1.15); Assert.InRange(mg, 0.9, 1.15); Assert.InRange(mb, 0.9, 1.15);
        Assert.True(mean.Count(v => v < 100) > 500, "the mean face's features (lips, eyelids, nostrils) are in the map");
        double Diff(byte[] a, byte[] b2) => a.Zip(b2, (x, y) => Math.Abs(x - y)).Average();
        Assert.True(Diff(mw, mc) > 3, $"warrior vs Catarina {Diff(mw, mc):F2}");
        Assert.True(Diff(mw, mean) > 3 && Diff(mc, mean) > 2);
        var (wr, _, wb) = Cheeks(mw);
        var (cr, _, cb) = Cheeks(mc);
        Assert.True(wb - wr > cb - cr + 0.05, "the warrior's cheeks are cooler than Catarina's");
    }

    [Fact]
    public void Dsr_face_colour_keeps_lips_and_nose_warm()
    {
        if (Files() is not var (data, reg)) return;
        var skin = new Ds3CharacterAssembler([data], new Ds3ModelTable(reg)).FaceSkin!;
        // The looktest save's male face (FaceGenParam 1000): its tone and its map, as the launcher draws the face.
        var tex = FaceGenCoefficients.FromDsr(Convert.FromHexString("7f6f8d8e8487977a6d885e4bac6c818a9d7286427cb56b5ba5938061858d5567768c836a857a7c8d4a82a69ca86f7b709b7e"));
        var tone = skin.Skin(tex, new Rgb(145, 130, 120));
        var map = skin.Map(tex, relative: true)!;
        // Lips and nose in FaceGen's texture (256 x 256, top-down): mouth rows 140..152, nose 105..125, the middle columns.
        foreach (var (y0, y1, x0, x1) in new[] { (140, 153, 108, 148), (105, 126, 116, 140) })
        {
            double r = 0, g = 0, b = 0; int n = 0;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++, n++)
                {
                    int i = 3 * (y * 256 + x);
                    r += tone.R * map[i] / 127.5; g += tone.G * map[i + 1] / 127.5; b += tone.B * map[i + 2] / 127.5;
                }
            r /= n; g /= n; b /= n;
            // Warm skin, not olive: red over green, and the hue within DS3's own range (no channel off its share by much).
            Assert.True(r > g * 1.05, $"rows {y0}..{y1}: {r:F0} {g:F0} {b:F0}");
            Assert.True(b > g * 0.7, $"rows {y0}..{y1}: blue {b:F0} against green {g:F0}");
        }
    }
}
