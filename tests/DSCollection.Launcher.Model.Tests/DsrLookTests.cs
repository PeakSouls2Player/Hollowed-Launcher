using System.Numerics;
using DSCollection.Core.Games.Looks;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// A DSR character as DSR draws it (dsr-look-fix, Plato's Classic Equipment view): its look read from the save, DSR's
/// FaceGen head with eyes instead of the eyeless stock head, its hairstyle row, and a helmet filled in from another build
/// hiding the hair it covers. The install-gated facts read this PC's DSR install (read only) and skip without it.
/// </summary>
public class DsrLookTests
{
    // Plato (Michael's DSR slot 1, 2026-11-08): a man, shaved (row 1000), hair and eyes 60, 60, 50.
    static readonly byte[] PlatoFace = Convert.FromHexString("84908A6D79737D8A819574777A61788A988B95828D88A89C8189858E9070638A76793F7E6C8A808E88819462858395938C6F");
    static readonly byte[] PlatoSkin = Convert.FromHexString("7F6F8D8E8487977A6D885E4BAC6C818A9D7286427CB56B5BA5938061858D5567768C836A857A7C8D4A82A69CA86F7B709B7E");

    static DsrLook Plato() => new(DsrLook.Male, 0, 1000, new LookColor(60, 60, 50), new LookColor(60, 60, 50), PlatoFace, PlatoSkin);

    static readonly string Install = new LauncherSettings().InstallDirOf(Game.Dsr);
    static string FgBnd => Path.Combine(Install, "facegen", "FaceGen.fgbnd");

    public sealed class DsrInstallFact : FactAttribute
    {
        public DsrInstallFact()
        {
            if (!File.Exists(FgBnd) || !File.Exists(Path.Combine(Install, "param", "GameParam", "GameParam.parambnd.dcx"))) Skip = "no DSR install found";
        }
    }

    [Fact]
    public void FromDsr_keeps_the_saves_colours_sex_hair_and_FaceGen_coefficients()
    {
        var look = Appearance.FromDsr(Plato(), faceSkin: null);
        Assert.False(look.Female);
        Assert.Equal(0, look.Hair);   // shaved
        Assert.Equal(new Rgb(60, 60, 50), look.HairColor);
        Assert.Equal(new Rgb(60, 60, 50), look.EyeLColor);
        Assert.Equal(new Rgb(60, 60, 50), look.EyeRColor);
        Assert.Equal(50, look.Coefficients!.Length);
        Assert.Equal(50, look.TextureCoefficients!.Length);
        Assert.Equal(Appearance.Default.Skin, look.Skin);   // no texture model at hand: the default tone
    }

    static PartMesh Quad(int material, Vector3 center, Vector3 normal, float size)
    {
        var u = Vector3.Normalize(Vector3.Cross(normal, MathF.Abs(normal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX)) * size;
        var v = Vector3.Normalize(Vector3.Cross(normal, u)) * size;
        Vector3[] p = [center - u - v, center + u - v, center + u + v, center - u + v];
        return new PartMesh(material, p.SelectMany(x => new[] { x.X, x.Y, x.Z }).ToArray(),
            Enumerable.Repeat(new[] { normal.X, normal.Y, normal.Z }, 4).SelectMany(x => x).ToArray(),
            new float[8], [0, 1, 2, 0, 2, 3], -1, Enumerable.Repeat(-1, 16).ToArray(), new float[16], new float[16]);
    }

    static PlacedPart Part(string role, string name, params (string Mtd, PartMesh Mesh)[] meshes)
    {
        var model = new PartModel
        {
            Name = name, Meshes = meshes.Select(m => m.Mesh).ToList(), Textures = new Dictionary<string, byte[]>(),
            Materials = meshes.Select((m, i) => new PartMaterial($"#{i:D2}#", m.Mtd, null, null)).ToList(),
        };
        return new PlacedPart(role, model, Matrix4x4.Identity, Enumerable.Range(0, meshes.Length).ToList(), model.Meshes);
    }

    [Fact]
    public void A_helmet_taken_from_another_build_hides_the_hair_and_the_head_skin_it_covers()
    {
        // The own head: a face looking out (+Z, nothing in front), a crown looking up under the helmet, and hair.
        var head = Part("Face", "FG_A_0000",
            ("Ps_FaceGen[DST][M].mtd", Quad(0, new Vector3(0, 1.6f, 0.1f), Vector3.UnitZ, 0.05f)),
            ("Ps_FaceGen[DST][M].mtd", Quad(1, new Vector3(0, 1.7f, 0), Vector3.UnitY, 0.05f)),
            ("Ps_Hair[D].mtd", Quad(2, new Vector3(0, 1.65f, -0.1f), -Vector3.UnitZ, 0.05f)));
        var ownChest = Part("Chest", "BD_M_0000", ("Ps_Body[DSBT].mtd", Quad(0, new Vector3(0, 1.2f, 0), Vector3.UnitZ, 0.2f)));
        var own = new AssembledCharacter([head, ownChest], ["Head: no parts file for model HD_*_9999"]);
        // The filled-in hood: a wide plane just above the crown.
        var hood = Part("Head", "HD_M_1309", ("P[ARSN].mtd", Quad(0, new Vector3(0, 1.75f, 0), -Vector3.UnitY, 0.3f)));
        var fill = new AssembledCharacter([hood, Part("Chest", "BD_X", ("P[ARSN].mtd", Quad(0, Vector3.Zero, Vector3.UnitZ, 0.1f)))], []);

        var built = PartFill.Replace(own, fill, new HashSet<string> { "Head" }, ["note"], Appearance.Default);

        var face = Assert.Single(built.Parts, p => p.Role == "Face");
        Assert.Equal([0], face.VisibleMeshes);   // the face stays; the covered crown and the hair go
        Assert.Contains(built.Parts, p => p.Role == "Head" && p.Model.Name == "HD_M_1309");
        Assert.Contains(built.Parts, p => p.Role == "Chest" && p.Model.Name == "BD_M_0000");   // not asked for: the own chest
        Assert.Equal(["note"], built.Notes);
    }

    [Fact]
    public void Without_a_helmet_from_the_fill_the_own_head_is_kept_whole()
    {
        var head = Part("Face", "FG_A_0000", ("Ps_Hair[D].mtd", Quad(0, new Vector3(0, 1.65f, -0.1f), -Vector3.UnitZ, 0.05f)));
        var own = new AssembledCharacter([head], []);
        var fill = new AssembledCharacter([Part("Hands", "AM_M_1304", ("P[ARSN].mtd", Quad(0, Vector3.Zero, Vector3.UnitZ, 0.1f)))], []);
        var built = PartFill.Replace(own, fill, new HashSet<string> { "Hands" }, [], null);
        Assert.Equal([0], Assert.Single(built.Parts, p => p.Role == "Face").VisibleMeshes);
        Assert.Contains(built.Parts, p => p.Role == "Hands");
    }

    [DsrInstallFact]
    public void Hairstyles_are_protector_rows_with_their_own_model_and_hiding_flags()
    {
        var table = new DsrOwnTable(Path.Combine(Install, "param", "GameParam", "GameParam.parambnd.dcx"),
            Path.Combine(Install, "paramdef", "paramdef.paramdefbnd.dcx"));
        Assert.Equal(0, table.Hair(1000)!.ModelId);    // Shaved: HR_M_0000
        Assert.Equal(11, table.Hair(1200)!.ModelId);   // the third man's style: HR_M_0011
        Assert.Equal(6, table.Hair(3100)!.ModelId);    // a woman's: HR_F_0006
        Assert.NotEmpty(table.Hair(1100)!.HiddenGroups);
        Assert.Null(table.Hair(10000));                // armour is not hair
    }

    [DsrInstallFact]
    public void DSRs_FaceGen_head_has_a_face_a_scalp_and_eyes_with_their_own_textures()
    {
        var fg = DsrFaceGen.Read(FgBnd);
        Assert.NotNull(fg);
        Assert.True(fg!.CanMorph);
        var mean = fg.For(null, female: false);
        // The face (mask group 12), the scalp and ears (13) and the eyes: read with their vertices (the reader took the
        // buffers' 0x60000000 bits for PS3 Edge compression and dropped them, so the head had no meshes at all).
        Assert.Equal(3, mean.Meshes.Count);
        Assert.All(mean.Meshes, m => Assert.True(m.VertexCount > 0));
        Assert.Equal([12, 13, 12], mean.Meshes.Select(m => m.MaskGroup));
        var materials = mean.Meshes.Select(m => mean.Materials[m.Material]).ToList();
        // The face and scalp: the head atlas on the second UV set, FaceGen's own normal map on the first, the atlas's on the second.
        foreach (var (m, mat) in mean.Meshes.Zip(materials).Take(2))
        {
            Assert.NotNull(m.LayerUvs);
            Assert.Equal("fg_m_face_org_d", mat.Albedo);
            Assert.Equal("fg_m_face_n", mat.Normal);
            Assert.Equal("fg_face_org_n", mat.Normal2);
            Assert.Contains(mat.Albedo!, (IDictionary<string, byte[]>)mean.Textures);
        }
        // The eyes: their iris texture (its alpha is the iris mask), drawn on the first UV set.
        Assert.Contains("Eye", materials[2].Mtd);
        Assert.Equal("fg_eye", materials[2].Albedo);
        Assert.Null(mean.Meshes[2].LayerUvs);
        Assert.Equal("fg_f_face_org_d", fg.For(null, female: true).Materials[mean.Meshes[0].Material].Albedo);
        // Sits where DSR's head is: about 1.5-1.7 m up.
        var ys = Enumerable.Range(0, mean.Meshes[0].VertexCount).Select(i => mean.Meshes[0].Positions[3 * i + 1]).ToList();
        Assert.InRange(ys.Average(), 1.5, 1.7);
    }

    [DsrInstallFact]
    public void The_saves_face_coefficients_reshape_the_head_and_the_eyes()
    {
        var fg = DsrFaceGen.Read(FgBnd)!;
        var mean = fg.For(null, female: false);
        var plato = fg.For(FaceGenCoefficients.FromDsr(PlatoFace), female: false);
        for (int i = 0; i < 3; i++)
        {
            float moved = 0;
            for (int k = 0; k < mean.Meshes[i].Positions.Length; k++) moved = Math.Max(moved, MathF.Abs(plato.Meshes[i].Positions[k] - mean.Meshes[i].Positions[k]));
            Assert.InRange(moved, 0.001f, 0.05f);   // millimetres to centimetres: a face, not an explosion
        }
    }

    [DsrInstallFact]
    public void Platos_skin_map_over_DSRs_own_mean_face_stays_a_plausible_skin()
    {
        var skin = DsrFaceGen.Read(FgBnd)!.Skin!;
        Assert.True(skin.MeanIsSkin);
        var map = skin.Map(FaceGenCoefficients.FromDsr(PlatoSkin), relative: false)!;
        int n = skin.MapSize;
        Assert.Equal(128, n);
        // Over the cheeks, nose and brow: the face's colour against DSR's mean face, as a ratio (128 = as the mean).
        var sum = Vector3.Zero; int used = 0;
        for (int y = n * 30 / 100; y < n * 60 / 100; y++)
            for (int x = n * 20 / 100; x < n * 80 / 100; x++, used++)
                sum += new Vector3(map[3 * (y * n + x)], map[3 * (y * n + x) + 1], map[3 * (y * n + x) + 2]) / 127.5f;
        var r = sum / used;
        Assert.InRange(r.X, 0.6f, 1.6f);
        Assert.InRange(r.Y, 0.6f, 1.6f);
        Assert.InRange(r.Z, 0.6f, 1.6f);
        // Not pushed toward orange: red no more than a third above blue, relative to the mean face.
        Assert.InRange(r.X / r.Z, 0.75f, 1.33f);
    }
}
