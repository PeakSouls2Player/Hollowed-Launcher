using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Items;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// DS1 and DS2 item numbers, texts and icon numbers as the Inventory's detail card shows them, read from this PC's
/// DSR install and the DS2 mods' regulation (read-only). Skipped where those files are not found.
/// </summary>
public class ItemCatalogDataTests
{
    static readonly LauncherSettings Settings = new();

    public sealed class Ds1DataFact : FactAttribute
    {
        public Ds1DataFact()
        {
            var s = Settings.ResolveDs1ItemSources();
            if (s.GameParams.Count == 0 || s.ParamdefBnd == null || Ds1IconFiles.Find(s.MenuDirs) == null) Skip = "no DSR install found";
        }
    }

    public sealed class Ds2DataFact : FactAttribute
    {
        public Ds2DataFact()
        {
            if (Settings.ResolveDs2ItemSources().Regulations.Count == 0) Skip = "no DS2 regulation (Echoes of Lordran / GearPort) found";
        }
    }

    static Ds1ItemCatalog Ds1()
    {
        var s = Settings.ResolveDs1ItemSources();
        return new Ds1ItemCatalog(s.GameParams, s.ParamdefBnd!, s.Msgbnds);
    }

    static Ds2ItemCatalog Ds2()
    {
        var s = Settings.ResolveDs2ItemSources();
        var defs = DataFiles.FindUp(Path.Combine("data", "ref", "paramdefs", "DS2S"));
        Assert.NotNull(defs);
        return new Ds2ItemCatalog(s.Regulations, defs, s.TextDirs);
    }

    [Fact]
    public void A_ds1_long_description_loses_its_header_lines()
    {
        var (header, body) = Ds1ItemCatalog.SplitHeader("Weapon type: Straight Sword\nAttack type: Regular/Thrust\n\nWidely-used standard straight sword.");
        Assert.Equal("Straight Sword", header["Weapon type"]);
        Assert.Equal("Regular/Thrust", header["Attack type"]);
        Assert.Equal("Widely-used standard straight sword.", body);
        Assert.Empty(Ds1ItemCatalog.SplitHeader("\nArmor of a nameless knight.").Header);
        // the Collection's origin tag above the header stays the lore's first line (OriginTags, 2026-11-08)
        var (h2, b2) = Ds1ItemCatalog.SplitHeader("From DS1\nWeapon type: Straight Sword\nAttack type: Regular/Thrust\n\nWidely-used standard straight sword.");
        Assert.Equal("Straight Sword", h2["Weapon type"]);
        Assert.Equal("From DS1\nWidely-used standard straight sword.", b2);
    }

    [Ds1DataFact]
    public void Ds1_weapon_armor_ring_and_spell_from_dsr_params_and_texts()
    {
        var c = Ds1();
        var longsword = c.Details(new InventoryItem(ItemCategory.Weapon, 201000, 1))!;
        Assert.StartsWith("Straight Sword", longsword.Kind);
        Assert.Equal(3, longsword.Weight);
        Assert.Equal(80, longsword.Stats.Single(s => s is { Group: "Attack", Name: "Physical" }).Value);
        Assert.Equal([("STR", 10), ("DEX", 10)], longsword.Requirements);
        Assert.Equal([("STR", "D"), ("DEX", "D")], longsword.Scaling);
        Assert.DoesNotContain("Weapon type:", longsword.Lore);
        Assert.Equal(7, c.IconId(ItemCategory.Weapon, 201000));

        var armor = c.Details(new InventoryItem(ItemCategory.Armor, 351000, 1))!;  // Elite Knight Armor
        Assert.Equal("Chest", armor.Kind);
        Assert.Equal(39, armor.Stats.Single(s => s is { Group: "Defense", Name: "Physical" }).Value);
        Assert.Equal(20, armor.Stats.Single(s => s.Name == "Poise").Value);
        Assert.Equal("+16", armor.Stats.Single(s => s.Name == "vs Slash").Text);

        Assert.Equal("Boosts maximum equipment load", c.Details(new InventoryItem(ItemCategory.Ring, 100, 1))!.Effect);  // Havel's Ring
        var soulArrow = c.Details(new InventoryItem(ItemCategory.Spell, 3000, 1))!;
        Assert.Equal([1d, 30d], soulArrow.Stats.Select(s => s.Value));
        Assert.Equal([("INT", 10)], soulArrow.Requirements);
        Assert.DoesNotContain(soulArrow.Stats, s => s.Name.Contains("FP"));  // DS1 has no FP
    }

    [Ds1DataFact]
    public void Ds1_icons_are_found_in_the_menu_layout()
    {
        var layout = new Ds1IconLayout(Ds1IconFiles.Find(Settings.ResolveDs1ItemSources().MenuDirs)!);
        Assert.True(layout.Sprites.Count > 900);
        var longsword = layout.Find(7);
        Assert.NotNull(longsword);
        Assert.True(longsword.Value.Width > 0 && longsword.Value.Height > 0);
        Assert.StartsWith("Icon", longsword.Value.Texture);
    }

    [Ds2DataFact]
    public void Ds2_weapon_armor_and_ring_from_the_regulation_and_texts()
    {
        var c = Ds2();
        ItemStat Physical(int upgrade) => c.Details(new InventoryItem(ItemCategory.Weapon, 1000000, 1, upgrade))!  // Dagger
            .Stats.Single(s => s.Name == "Physical");
        Assert.Equal("57", Physical(0).Text);
        Assert.Equal("115", Physical(10).Text);
        Assert.Equal("57 → 115", Physical(5).Text);  // only the two ends are in the params
        var dagger = c.Details(new InventoryItem(ItemCategory.Weapon, 1000000, 1))!;
        Assert.Equal(0.5, dagger.Weight);
        Assert.Equal([("STR", 2), ("DEX", 6)], dagger.Requirements);
        Assert.Empty(dagger.Scaling);
        Assert.NotNull(dagger.Lore);
        Assert.Equal(1000000, c.IconId(ItemCategory.Weapon, 1000000));

        var chest = c.Details(new InventoryItem(ItemCategory.Armor, 21100101, 1))!;
        Assert.Equal(6.5, chest.Weight);
        Assert.Equal(47, chest.Stats.Single(s => s is { Group: "Defense", Name: "Physical" }).Value);
        Assert.Equal(14, chest.Stats.Single(s => s is { Group: "Defense", Name: "Magic" }).Value);  // 1.4 x menuResistanceScale 10

        Assert.Equal("Raises maximum HP", c.Details(new InventoryItem(ItemCategory.Ring, 40010000, 1))!.Effect);
    }

    /// <summary>
    /// The DS1 pieces Echoes of Lordran adds to DS2 (ItemParam 24xxxxxx) live only in the pack's encrypted
    /// enc_regulation.bnd.dcx: read decrypted, they have their own icon (ic_0024001100.tpf), not a blank tile (2026-12-03).
    /// </summary>
    [Ds2DataFact]
    public void Ds2_ported_ds1_armor_has_its_icon_from_the_encrypted_pack_regulation()
    {
        var s = Settings.ResolveDs2ItemSources();
        var c = Ds2();
        int icon = c.IconId(ItemCategory.Armor, 24001100);  // Catarina Helm
        if (!s.Regulations.Any(r => r.EndsWith("enc_regulation.bnd.dcx", StringComparison.OrdinalIgnoreCase))) return;
        Assert.True(icon > 0, "Catarina Helm (24001100) has no iconId");
        Assert.Contains(s.IconDirs, d => File.Exists(Path.Combine(d, $"ic_{icon:D10}.tpf")));
    }

    /// <summary>
    /// GearPort's DSR menu folder (out\dsr\menu) comes before the install's, so the ported items' icons it adds to the DLC
    /// layout and menu_5 are found (2026-12-03: the DS1 world showed them blank or as 3D renders).
    /// </summary>
    [Ds1DataFact]
    public void Ds1_ported_icons_come_from_the_mod_menu_folder()
    {
        var s = Settings.ResolveDs1ItemSources();
        var files = Ds1IconFiles.Find(s.MenuDirs)!;
        string mod = Path.Combine(Settings.ModSourceRoots().DsrSource, "menu");
        if (!File.Exists(Path.Combine(mod, "menu.drb.dcx"))) return;   // no GearPort output on this PC
        Assert.Equal(Path.Combine(mod, "menu.drb.dcx"), files.Dlc, ignoreCase: true);
        Assert.Contains(files.Atlases, a => a.StartsWith(mod, StringComparison.OrdinalIgnoreCase) && a.EndsWith("menu_5.tpf.dcx", StringComparison.OrdinalIgnoreCase));
        Assert.Single(files.Atlases, a => a.EndsWith("menu_5.tpf.dcx", StringComparison.OrdinalIgnoreCase));
        var layout = new Ds1IconLayout(files);
        var catalog = Ds1();
        int icon = catalog.IconId(ItemCategory.Armor, 9710000);  // Catarina Helm, the DS2 piece ported to DSR
        Assert.True(icon > 0);
        Assert.NotNull(layout.Find(icon));
        Assert.NotNull(layout.Find(7));   // the stock icons are still there
    }
}
