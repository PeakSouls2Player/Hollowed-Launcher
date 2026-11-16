using System.Numerics;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>Ported armour's own bare skin (BakedSkin.Trim): dropped over the character's shown skin, kept elsewhere.</summary>
public class BakedSkinTests
{
    // A 10 cm square in the XY plane at depth z, facing +Z, as two triangles.
    static PartMesh Square(float z, int material = 0)
    {
        float[] p = [-0.05f, -0.05f, z, 0.05f, -0.05f, z, 0.05f, 0.05f, z, -0.05f, 0.05f, z];
        float[] n = [0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1];
        return new PartMesh(material, p, n, new float[8], [0, 1, 2, 0, 2, 3], -1, [], [], []);
    }

    static PlacedPart Part(string role, string name, PartMaterial material, params PartMesh[] meshes) =>
        new(role, new PartModel { Name = name, Meshes = meshes, Materials = [material], Textures = new Dictionary<string, byte[]>() },
            Matrix4x4.Identity, Enumerable.Range(0, meshes.Length).ToList(), meshes);

    static readonly PartMaterial OwnSkin = new("#04#", "P[ChrCustom_Skin]_SSS.mtd", "fc_m_0000_a", "fc_m_0000_n");
    static readonly PartMaterial Baked = new("BD_body_M", "P[ARSN].mtd", "bd_1001_m_1_d", "bd_1001_m_1_n");
    static readonly PartMaterial Cloth = new("BD_c1460_1", "P[ARSN].mtd", "bd_2460_m_1_d", "bd_2460_m_1_n");

    [Fact]
    public void Baked_skin_over_shown_skin_is_dropped()
    {
        var parts = new[] { Part("Face", "fc_m_0000", OwnSkin, Square(0)), Part("Chest", "bd_m_1369", Baked, Square(0.015f)) };
        var trimmed = BakedSkin.Trim(parts);
        Assert.Single(trimmed[0].Meshes);
        Assert.Empty(trimmed[1].Meshes);
        Assert.Empty(trimmed[1].VisibleMeshes);
    }

    [Fact]
    public void Baked_skin_in_front_of_other_armour_stays()
    {
        // The chest is under a lining: dropping the baked skin would show the lining through a hole.
        var chest = new PlacedPart("Chest", new PartModel
        {
            Name = "bd_m_1369", Meshes = [Square(0.015f, 0), Square(0.008f, 1)], Materials = [Baked, Cloth],
            Textures = new Dictionary<string, byte[]>(),
        }, Matrix4x4.Identity, [0, 1], [Square(0.015f, 0), Square(0.008f, 1)]);
        var trimmed = BakedSkin.Trim([Part("Face", "fc_m_0000", OwnSkin, Square(0)), chest]);
        Assert.Equal(6, trimmed[1].Meshes[0].Indices.Length);
    }

    [Fact]
    public void Baked_skin_away_from_shown_skin_stays()
    {
        var parts = new[] { Part("Face", "fc_m_0000", OwnSkin, Square(0)), Part("Chest", "bd_m_1369", Baked, Square(0.2f)) };
        Assert.Equal(6, BakedSkin.Trim(parts)[1].Meshes[0].Indices.Length);
    }

    static readonly PartMaterial Ds2Skin = new("LG_body", "FRPG2_Skin.mtd", "lg_1001_m_d", "lg_1001_m_n");

    [Fact]
    public void A_bare_part_under_a_piece_keeps_only_what_the_piece_leaves_open()
    {
        var bare = Part("Legs", "lg_1001_m", Ds2Skin, Square(0));
        // A piece just outside the skin, or a tight one drawn just inside it, covers it.
        Assert.Null(BakedSkin.HideUnder(bare, [Part("Legs", "lg_3475_m", Cloth, Square(0.03f))]));
        Assert.Null(BakedSkin.HideUnder(bare, [Part("Legs", "lg_3475_m", Cloth, Square(-0.02f))]));
        // A piece well clear of the skin (a loincloth above the thighs) leaves it shown.
        var open = BakedSkin.HideUnder(bare, [Part("Legs", "lg_3475_m", Cloth, Square(0.3f))]);
        Assert.NotNull(open);
        Assert.Equal(6, open!.Meshes[0].Indices.Length);
    }

    // A 10 cm square in the XY plane at depth z, facing +Z, moved along X.
    static PartMesh Shifted(float x, float z)
    {
        float[] p = [x - 0.05f, -0.05f, z, x + 0.05f, -0.05f, z, x + 0.05f, 0.05f, z, x - 0.05f, 0.05f, z];
        float[] n = [0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1];
        return new PartMesh(0, p, n, new float[8], [0, 1, 2, 0, 2, 3], -1, [], [], []);
    }

    [Fact]
    public void Skin_standing_out_beside_a_piece_goes_but_skin_beside_a_piece_in_front_stays()
    {
        var bare = Part("Chest", "bd_1001_m", Ds2Skin, Square(0));
        // A sleeve 1 cm behind the skin and 3 cm to one side (a fuller arm standing out of it): every corner is near it.
        Assert.Null(BakedSkin.HideUnder(bare, [Part("Chest", "bd_m_5200", Cloth, Shifted(0.03f, -0.01f))]));
        // A cloth 1 cm in front and to the side (the thigh beside a loincloth's edge): the skin past its edge stays.
        var kept = BakedSkin.HideUnder(bare, [Part("Legs", "lg_m_2850", Cloth, Shifted(0.03f, 0.01f))]);
        Assert.NotNull(kept);
        Assert.NotEmpty(kept!.Meshes[0].Indices);
    }

    // A 10 cm square in the XY plane at depth z, facing +Z, moved along Y.
    static PartMesh Raised(float y, float z)
    {
        float[] p = [-0.05f, y - 0.05f, z, 0.05f, y - 0.05f, z, 0.05f, y + 0.05f, z, -0.05f, y + 0.05f, z];
        float[] n = [0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1];
        return new PartMesh(0, p, n, new float[8], [0, 1, 2, 0, 2, 3], -1, [], [], []);
    }

    [Fact]
    public void Skin_between_a_sleeve_and_a_gauntlet_goes_but_skin_near_one_piece_stays()
    {
        var elbow = Part("Chest", "bd_1001_m", Ds2Skin, Square(0));
        var sleeve = new[] { Part("Chest", "bd_m_5200", Cloth, Raised(0.05f, 0.01f)) };
        // A cuff just below: the elbow between the two is covered.
        Assert.Null(BakedSkin.HideBetween(elbow, sleeve, [Part("Hands", "am_m_5200", Cloth, Raised(-0.05f, 0.01f))]));
        // A short glove far down the arm: the forearm above it stays.
        Assert.Same(elbow.Meshes[0], BakedSkin.HideBetween(elbow, sleeve, [Part("Hands", "am_m_7950", Cloth, Raised(-0.3f, 0.01f))])!.Meshes[0]);
        // No gauntlet (or no sleeve): nothing to be between.
        Assert.Same(elbow, BakedSkin.HideBetween(elbow, sleeve, []));
    }

    [Fact]
    public void Only_the_old_games_skin_textures_count_as_baked_skin()
    {
        Assert.True(BakedSkin.IsAlbedo("bd_1001_m_1_d"));
        Assert.True(BakedSkin.IsAlbedo("hd_1080_bd_m_body_a"));
        Assert.False(BakedSkin.IsAlbedo("bd_2460_m_1_d"));
        Assert.False(BakedSkin.IsAlbedo("fc_m_0000_a"));
    }
}
