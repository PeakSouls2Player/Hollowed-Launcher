using System.Numerics;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

public class CodexSeatsTests
{
    static readonly string Table = DataFiles.FindUp(Path.Combine("data", "codex", "seats.tsv"))!;

    [Fact]
    public void Every_seated_NPC_has_its_sitting_pose()
    {
        var seats = new CodexSeats(Table);
        Assert.True(seats.Count > 0);
        string poses = DataFiles.FindUp(Path.Combine("data", "ref", "poses", "seats"))!;
        foreach (var seat in seats.All)
            Assert.True(File.Exists(Path.Combine(poses, seat.PoseFile)), $"{seat.Game} {seat.Chr}: no pose table {seat.PoseFile}");
    }

    [Fact]
    public void The_Codex_pages_of_the_seated_NPCs_find_their_seats()
    {
        var seats = new CodexSeats(Table);
        var models = new CodexModels(DataFiles.FindUp(Path.Combine("data", "codex", "models.tsv")));
        foreach (var title in new[] { "Ludleth of Courland", "Emma, High Priestess of Lothric Castle", "Shrine Handmaid", "Company Captain Yorshka" })
            Assert.False(seats.ForChr(Game.Ds3, models.Find(title, Game.Ds3)!.Chr!)!.OnGround, title);
        // The Giant Blacksmith's stool clip reads as a crouch over a boulder: he stands as before (seen on screen).
        Assert.Null(seats.ForChr(Game.Dsr, models.Find("Giant Blacksmith", Game.Dsr)!.Chr!));
        // Siegward's page shows his first look (26200); he sits in a later one (26201), on a block of the map.
        var siegward = seats.ForHuman(Game.Ds3, models.Find("Siegward of Catarina", Game.Ds3)!.CharaInit!.Value);
        Assert.NotNull(siegward);
        Assert.False(siegward.OnGround);
        Assert.NotNull(siegward.Crop);
    }

    [Fact]
    public void Ludleth_sits_on_his_seat_in_Firelink()
    {
        var ludleth = new CodexSeats(Table).ForChr(Game.Ds3, "c1450");
        Assert.NotNull(ludleth);
        Assert.Equal("o007090", ludleth.Model);
        // The seat lies under him (below his root, as the game lifts him onto it), not off to one side.
        var under = Vector3.Transform(Vector3.Zero, ludleth.Placement);
        Assert.InRange(new Vector2(under.X, under.Z).Length(), 0, 0.6f);
        Assert.True(under.Y < 0);
    }

    [Fact]
    public void Placement_mirrors_X_into_Godot_space()
    {
        var seat = new CodexSeat(Game.Ds3, "c0000", null, "m40_00_00_00", "o0", "obj\\o0.objbnd.dcx", new Vector3(1, 2, 3), new Vector3(0, 90, 0), 1, "a");
        var at = Vector3.Transform(Vector3.Zero, seat.Placement);
        Assert.Equal(new Vector3(-1, 2, 3), at);
        // A turn about Y keeps its size and turns the other way once mirrored.
        var x = Vector3.TransformNormal(Vector3.UnitX, seat.Placement);
        Assert.Equal(1f, x.Length(), 3);
        Assert.Equal(0f, x.Y, 3);
    }
}
