using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

public class PreviewMapTests
{
    static readonly PreviewItemMap Map = new();

    [Fact]
    public void Ds3_ids_pass_through() => Assert.Equal(2000000, Map.ToDs3(Game.Ds3, ItemCategory.Weapon, 2000000, "Longsword"));

    [Fact]
    public void Ds2_weapons_use_bonfire_collection_rows() => Assert.Equal(40000000, Map.ToDs3(Game.Ds2, ItemCategory.Weapon, 1000000, "Dagger"));

    [Fact]
    public void Ds2_armor_item_ids_are_armor_rows_plus_ten_million()
    {
        // Seen in Michael's DS2 save: Tseldora Cap is item 22460100; ds2-armor-rows.tsv lists ArmorParam 12460100.
        Assert.Equal(80208000, Map.ToDs3(Game.Ds2, ItemCategory.Armor, 22460100, "Tseldora Cap"));
        Assert.Equal(80406000, Map.ToDs3(Game.Ds2, ItemCategory.Armor, 27440103, "Hard Leather Boots"));
    }

    [Fact]
    public void Dsr_items_go_through_ds2()
    {
        // DSR Dagger 100000 -> DS2 1000000 (Echoes item map) -> DS3 40000000 (Bonfire Collection rows).
        Assert.Equal(40000000, Map.ToDs3(Game.Dsr, ItemCategory.Weapon, 100000, "Dagger"));
    }

    [Fact]
    public void Rings_and_goods_have_no_model() => Assert.Null(Map.ToDs3(Game.Ds2, ItemCategory.Ring, 40010000, "Ring"));
}

/// <summary>
/// Runs against real DS3 files when DSC_DS3_DATA (an unpacked DS3 folder with parts\ and chr\) and DSC_DS3_REGULATION
/// (Data0.bdt) are set; returns early otherwise, since game files are never in the repo.
/// </summary>
public class Ds3AssemblyTests
{
    static (string Data, string Regulation)? Files()
    {
        string? data = Environment.GetEnvironmentVariable("DSC_DS3_DATA");
        string? reg = Environment.GetEnvironmentVariable("DSC_DS3_REGULATION");
        return data != null && reg != null && Directory.Exists(data) && File.Exists(reg) ? (data, reg) : null;
    }

    [Fact]
    public void Knight_set_assembles_with_masks_and_hand_bones()
    {
        if (Files() is not var (data, reg)) return;
        var assembler = new Ds3CharacterAssembler([data], new Ds3ModelTable(reg));
        var c = assembler.Assemble(21000000, 21001000, 21002000, 21003000, 2000000, null);
        Assert.Empty(c.Notes);
        Assert.Equal(["Face", "Head", "Chest", "Hands", "Legs", "RightWeapon"], c.Parts.Select(p => p.Role));

        // The chest's Mask54/55 hide the leggings' #54#/#55# meshes (the parts under the skirt).
        var legs = c.Parts.Single(p => p.Role == "Legs");
        Assert.DoesNotContain(legs.VisibleMeshes, i => legs.Model.Meshes[i].MaskGroup is 54 or 55);
        // A helmet hides the face's head groups.
        var face = c.Parts.Single(p => p.Role == "Face");
        Assert.DoesNotContain(face.VisibleMeshes, i => face.Model.Meshes[i].MaskGroup is 3 or 4);

        // The sword hangs from R_Weapon: the character's right hand is at +X in Godot space (mirrored from FromSoftware's -X).
        var sword = c.Parts.Single(p => p.Role == "RightWeapon");
        Assert.InRange(sword.Transform.Translation.X, 0.5f, 0.7f);
        Assert.InRange(sword.Transform.Translation.Y, 0.8f, 1.1f);
        Assert.NotNull(c.Parts.Single(p => p.Role == "Head").Model.Materials[0].Albedo);
    }

    [Fact]
    public void Bare_character_shows_the_skin()
    {
        if (Files() is not var (data, reg)) return;
        var c = new Ds3CharacterAssembler([data], new Ds3ModelTable(reg)).Assemble(null, null, null, null, null, null);
        var face = Assert.Single(c.Parts);
        Assert.True(face.VisibleMeshes.Count > 20);
    }
}
