using System.Numerics;
using DSCollection.Launcher.Model.Hubs;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

public class HubGroundTests
{
    // A 4 m square of ground at height y, one quad (two triangles), light UVs 0..1 across it.
    static PartMesh Quad(float y, int material = 0) => new(material,
        [-2, y, -2, 2, y, -2, 2, y, 2, -2, y, 2], new float[12], new float[8], [0, 1, 2, 0, 2, 3], 0, [], [], new float[16],
        LightUvs: [0, 0, 1, 0, 1, 1, 0, 1]);

    static PartModel Model(string name, PartMaterial mat, params PartMesh[] meshes) =>
        new() { Name = name, Meshes = meshes, Materials = [mat], Textures = new Dictionary<string, byte[]>() };

    static readonly PartMaterial Baked = new("g", "M[DB].mtd", "ground", null, Lightmap: "ground_gi");

    [Fact]
    public void Finds_the_baked_ground_under_a_point_with_its_light_uv()
    {
        var ground = Model("m0650", Baked, Quad(0f));
        var map = new HubMap { Name = "t", Pieces = [new HubPiece(ground, Matrix4x4.Identity)] };
        var spot = HubGround.Under(map, 1f, 0f, top: 0.6f);
        Assert.NotNull(spot);
        Assert.Equal(0.75f, spot.Value.U, 3);
        Assert.Equal(0.5f, spot.Value.V, 3);
    }

    [Fact]
    public void Takes_the_highest_surface_under_the_top_and_applies_the_atlas_rect()
    {
        var floor = Model("floor", Baked, Quad(-1f));
        var roof = Model("roof", Baked, Quad(3f));
        var atlas = Model("step", Baked with { LightmapRect = [0.5f, 0.5f, 0.25f, 0f] }, Quad(0.1f));
        var map = new HubMap
        {
            Name = "t",
            Pieces = [new HubPiece(floor, Matrix4x4.Identity), new HubPiece(roof, Matrix4x4.Identity), new HubPiece(atlas, Matrix4x4.Identity)],
        };
        var spot = HubGround.Under(map, 0f, 0f, top: 0.6f)!.Value;
        Assert.Same(atlas, spot.Model);
        Assert.Equal(0.5f, spot.U, 3);   // 0.5 * 0.5 + 0.25
        Assert.Equal(0.25f, spot.V, 3);
    }

    [Fact]
    public void Ignores_unbaked_far_and_placed_away_pieces()
    {
        var plain = Model("o1", new PartMaterial("o", "M[DSB].mtd", "rock", null), Quad(0f));
        var sky = Model("sky", Baked, Quad(0f));
        var away = Model("away", Baked, Quad(0f));
        var map = new HubMap
        {
            Name = "t",
            Pieces = [new HubPiece(plain, Matrix4x4.Identity), new HubPiece(sky, Matrix4x4.Identity, Far: true),
                      new HubPiece(away, Matrix4x4.CreateTranslation(10, 0, 0))],
        };
        Assert.Null(HubGround.Under(map, 0f, 0f, top: 0.6f));
        Assert.NotNull(HubGround.Under(map, 10.5f, 0f, top: 0.6f));
    }

    [Fact]
    public void Ash_is_the_low_flat_meshes_not_the_sword()
    {
        Assert.True(HubGround.IsAsh(Quad(0f)));
        var sword = new PartMesh(0, [0, 0.07f, 0, 0, 1.02f, 0, 0.1f, 0.5f, 0], new float[9], new float[6], [0, 1, 2], 0, [], [], new float[12]);
        Assert.False(HubGround.IsAsh(sword));
    }
}
