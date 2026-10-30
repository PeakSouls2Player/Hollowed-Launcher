using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

public class BossModelTableTests
{
    static readonly string Table = DataFiles.FindUp(Path.Combine("data", "bosses", "models.tsv"))!;
    static readonly BossModels Models = new(new Dictionary<Game, IReadOnlyList<string>>(), Table);

    static IEnumerable<string> BossIds(string file) => File.ReadAllLines(DataFiles.FindUp(Path.Combine("data", "bosses", file))!)
        .Skip(1).Select(l => l.Split('\t')[0]).Where(id => id.Length > 0);

    [Theory]
    [InlineData(Game.Dsr, "dsr.tsv")]
    [InlineData(Game.Ds2, "ds2.tsv")]
    [InlineData(Game.Ds3, "ds3.tsv")]
    public void Every_boss_on_the_page_has_a_row(Game game, string list)
    {
        var missing = BossIds(list).Where(id => Models.Entry(game, id) == null).ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void Fights_with_several_bosses_list_them_all()
    {
        Assert.Equal(["c5270", "c2360"], Models.Entry(Game.Dsr, "ornstein-and-smough")!.Models);
        Assert.Equal(["c3340", "c3320"], Models.Entry(Game.Ds2, "throne-watcher-and-defender")!.Models);
    }

    [Fact]
    public void Only_the_looking_glass_knight_starts_turned()
    {
        // His mirror shield, held out in front, hides him from straight ahead: the stage starts from his sword side.
        Assert.Equal(60f, Models.Entry(Game.Ds2, "looking-glass-knight")!.ViewYaw);
        Assert.Equal(0f, Models.Entry(Game.Ds2, "the-rotten")!.ViewYaw);
        Assert.Equal(0f, Models.Entry(Game.Dsr, "ornstein-and-smough")!.ViewYaw);
    }

    [Fact]
    public void Armoured_humans_have_no_creature_model()
    {
        Assert.Empty(Models.Entry(Game.Ds3, "halflight-spear-of-the-church")!.Models);
        // The Gravetender is human; the Greatwolf beside them is c6030.
        Assert.Equal(["c6030"], Models.Entry(Game.Ds3, "champions-gravetender")!.Models);
    }
}

/// <summary>
/// Runs against real game files when DSC_DSR_CHR (DSR's install chr folder) and/or DSC_DS3_CHR (unpacked DS3 chr
/// folder) are set; returns early otherwise, since game files are never in the repo.
/// </summary>
public class BossModelFileTests
{
    static BossModels? For(Game game, string variable) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } dir && Directory.Exists(dir)
            ? new BossModels(new Dictionary<Game, IReadOnlyList<string>> { [game] = dir.Split(';') }, DataFiles.FindUp(Path.Combine("data", "bosses", "models.tsv")))
            : null;

    [Fact]
    public void Ornstein_and_smough_stand_side_by_side_on_the_floor()
    {
        if (For(Game.Dsr, "DSC_DSR_CHR") is not { } models) return;
        var boss = models.Load(Game.Dsr, "ornstein-and-smough");
        Assert.NotNull(boss);
        Assert.False(boss!.Partial);
        Assert.InRange(boss.Size.Y, 3f, 6f);
        Assert.True(boss.Part.Materials.All(m => m.Albedo != null), "every material finds its albedo");
        var scaled = boss.ScaledTo(2.4f);
        float top = scaled.Part.Meshes.Max(m => Enumerable.Range(0, m.VertexCount).Max(i => m.Positions[i * 3 + 1]));
        float bottom = scaled.Part.Meshes.Min(m => Enumerable.Range(0, m.VertexCount).Min(i => m.Positions[i * 3 + 1]));
        Assert.InRange(bottom, -0.01f, 0.01f);
        Assert.InRange(top, 0.5f, 2.41f);
    }

    [Fact]
    public void Asylum_demon_textures_come_from_the_shared_demon_chr()
    {
        // c2232's materials point at chr\c2239\tex\…, a chr that only holds textures.
        if (For(Game.Dsr, "DSC_DSR_CHR") is not { } models) return;
        var part = models.LoadChr(Game.Dsr, "c2232");
        Assert.NotNull(part);
        Assert.True(part!.Materials.All(m => m.Albedo != null));
    }

    [Fact]
    public void Ancient_wyvern_wears_the_dead_wyverns_map_textures()
    {
        // c3141's materials point at o302595_c3140_*, kept only in map\m33\m33_0003.tpfbhd beside the chr folder.
        if (For(Game.Ds3, "DSC_DS3_CHR") is not { } models) return;
        var boss = models.Load(Game.Ds3, "ancient-wyvern");
        Assert.NotNull(boss);
        Assert.True(boss!.Part.Meshes.All(m => boss.Part.Materials[m.Material].Albedo != null), "every shown mesh has its albedo");
    }

    [Fact]
    public void Soul_of_cinder_shows_one_weapon_form_without_npc_masks()
    {
        if (For(Game.Ds3, "DSC_DS3_CHR") is not { } models) return;
        var boss = models.Load(Game.Ds3, "soul-of-cinder");
        Assert.NotNull(boss);
        Assert.Single(boss!.Part.Meshes.Where(m => m.MaskGroup >= 0).Select(m => m.MaskGroup).Distinct());
    }
}
