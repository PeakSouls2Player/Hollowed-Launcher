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
}
