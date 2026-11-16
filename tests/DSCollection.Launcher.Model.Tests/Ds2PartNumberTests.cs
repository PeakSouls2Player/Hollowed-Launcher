using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// DS2's own item models by part number (the Appearance page's DS2 world): a shield's number names a shield, not the weapon
/// that shares it. Real files: DSC_DS2_MODELS (a folder with parts\weapon and parts\shield, e.g. BonfireCollection\data\ds2\model).
/// </summary>
public class Ds2PartNumberTests
{
    [Theory]
    [InlineData(11290000, true)]   // Loyce Shield
    [InlineData(11590000, true)]   // Havel's Greatshield
    [InlineData(11000000, true)]   // Buckler
    [InlineData(1290000, false)]   // a weapon with the same part number
    [InlineData(1650000, false)]   // Scimitar
    [InlineData(12460100, false)]  // armour
    public void Shield_items_are_told_by_their_id(int id, bool shield) => Assert.Equal(shield, Ds2CharacterAssembler.IsShieldItem(id));

    [Fact]
    public void A_shields_part_number_draws_the_shield_not_the_weapon_sharing_it()
    {
        string? dir = Environment.GetEnvironmentVariable("DSC_DS2_MODELS");
        if (dir == null || !Directory.Exists(Path.Combine(dir, "parts", "shield"))) return;
        var ds2 = new Ds2CharacterAssembler([dir], new Ds2GearMap(Path.Combine(dir, "no-gearport")));
        // 1290 is both wp_1290_m and Loyce Shield's sd_1290_m.
        if (ds2.LoadPart("weapon", "wp_1290_m") == null || ds2.LoadPart("shield", "sd_1290_m") == null) return;
        var asShield = ds2.Assemble(null, null, null, null, null, 1290, modelNumbers: true, leftShield: true);
        Assert.Equal("sd_1290_m", asShield.Parts.Single(p => p.Role == "LeftWeapon").Model.Name, ignoreCase: true);
        // An NPC's own numbers (no hint) keep the folder order: a weapon first.
        var asWeapon = ds2.Assemble(null, null, null, null, null, 1290, modelNumbers: true);
        Assert.Equal("wp_1290_m", asWeapon.Parts.Single(p => p.Role == "LeftWeapon").Model.Name, ignoreCase: true);
    }
}
