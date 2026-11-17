using System.Text.RegularExpressions;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Core.Lore;

/// <summary>
/// Which game an item comes from, shown on its item info screen in every game (Michael 2026-11-08: "when the player presses
/// show item info on an item in game it should show what game its from by saying DS1 DS2 or DS3"). Every item description
/// (the lore texts the info screen shows) gets a first line "From DS1", "From DS2" or "From DS3".
/// <list type="bullet">
/// <item>The game's own items say that game. An item that exists in a game only through the Collection's mods says the
/// game it came from: GearPort's weapon and armour ports (<see cref="GearPorts"/>), spell ports (<see cref="SpellPorts"/>),
/// Bonfire Collection's DS2 rows in DS3, Echoes of Lordran's DS1 rows in DS2 (the catalog's mod ids).</item>
/// <item>Layered and idempotent: only the first line is touched. A tag already there (this one's, from any earlier run) is
/// taken off before the right one goes on, so a rebuild by GearPort or Bonfire, or a run over tagged text, ends the same.</item>
/// </list>
/// </summary>
public static partial class OriginTags
{
    /// <summary>How the info screen names a game.</summary>
    public static string Label(Game game) => game switch { Game.Dsr => "DS1", Game.Ds2 => "DS2", _ => "DS3" };

    public static string Line(Game origin) => $"From {Label(origin)}";

    [GeneratedRegex(@"^From DS[123]\r?\n")]
    private static partial Regex Tag();

    /// <summary>The text without a tag this put on.</summary>
    public static string Strip(string text) => Tag().Replace(text, "", 1);

    /// <summary>The text with the tag for <paramref name="origin"/> as its first line.</summary>
    public static string Tagged(string text, Game origin) => Line(origin) + "\n" + Strip(text);

    static bool Usable(string? text) =>
        !string.IsNullOrWhiteSpace(text) && Strip(text).Trim() is var t && t.Length > 0 && t != "no text" && !t.StartsWith("%null%");

    /// <summary>
    /// The game an item stored in <paramref name="game"/> as <paramref name="id"/> comes from: <paramref name="game"/> itself
    /// unless the id is a port or a mod row of an item from another game.
    /// </summary>
    public static Game OriginOf(Game game, ItemCategory category, int id, ItemCatalog? catalog)
    {
        if (category is ItemCategory.Weapon && GearPorts.WeaponFamily(game, id) is { } wp) return wp.SourceGame;
        if (category is ItemCategory.Armor && GearPorts.Get(game, id) is { IsArmor: true } ap) return ap.SourceGame;
        if (category is ItemCategory.Spell && SpellPorts.Get(game, id) is { } sp) return sp.SourceGame;
        // GearPort's goods and ring ports (2026-11-16: DSR's ported Lifegem and DS3 rings said "From DS1")
        if (category is ItemCategory.Goods && GoodsPorts.Get(game, id) is { } gp) return gp.SourceGame;
        if (category is ItemCategory.Ring && RingPorts.Get(game, id) is { } rp) return rp.SourceGame;
        if (catalog?.Find(game, category, id) is not { IsMod: true } hit) return game;
        var mod = hit.Item.ModFor(game);
        switch (mod.Source)
        {
            case MappingSource.ModBonfire: return Game.Ds2;
            case MappingSource.ModEchoes or MappingSource.ModEchoesInferred: return Game.Dsr;
        }
        foreach (var g in ItemCatalog.AllGames)
            if (g != game && hit.Item.For(g).Present) return g;
        return game;
    }

    /// <summary>
    /// DSR (item.msgbnd, BND3) and DS3 (item_dlc2.msgbnd, BND4): the description FMGs and their item kind. DSR: the original
    /// texts 24-29 and the Remastered ones 100-109. DS3: base 24-29, Ashes of Ariandel +197, The Ringed City +237.
    /// </summary>
    public static ItemCategory? DescriptionCategory(Game game, int fmgId)
    {
        if (game == Game.Dsr)
            return fmgId switch
            {
                24 or 100 => ItemCategory.Goods, 25 or 106 => ItemCategory.Weapon, 26 or 108 => ItemCategory.Armor,
                27 or 109 => ItemCategory.Ring, 29 or 105 => ItemCategory.Spell, _ => null,
            };
        if (game != Game.Ds3) return null;
        int b = fmgId switch { >= 257 => fmgId - 237, >= 217 and <= 249 => fmgId - 197, _ => fmgId };
        return b switch
        {
            24 => ItemCategory.Goods, 25 => ItemCategory.Weapon, 26 => ItemCategory.Armor,
            27 => ItemCategory.Ring, 29 => ItemCategory.Spell, _ => null,
        };
    }

    /// <summary>Tags (or with <paramref name="on"/> false untags) every description in a DSR or DS3 item binder. Returns
    /// the number of entries changed.</summary>
    public static int Apply(IBinder bnd, Game game, ItemCatalog? catalog, bool on = true)
    {
        int changed = 0;
        foreach (var f in bnd.Files)
        {
            if (DescriptionCategory(game, f.ID) is not { } cat) continue;
            var fmg = FMG.Read(f.Bytes);
            bool dirty = false;
            foreach (var e in fmg.Entries)
            {
                if (!Usable(e.Text)) continue;
                string want = on ? Tagged(e.Text, OriginOf(game, cat, e.ID, catalog)) : Strip(e.Text);
                if (e.Text != want) { e.Text = want; dirty = true; changed++; }
            }
            if (dirty) f.Bytes = fmg.Write();
        }
        return changed;
    }

    /// <summary>DS2 (detailedexplanation.fmg, a version 1 FMG read with <see cref="Difficulty.Ds2Fmg"/>): the same over every
    /// item description. Returns the number of entries changed.</summary>
    public static int ApplyDs2(SortedDictionary<int, string?> entries, ItemCatalog? catalog, bool on = true)
    {
        int changed = 0;
        foreach (var id in entries.Keys.ToList())
        {
            string? text = entries[id];
            if (!Usable(text) || GameText.Ds2Category(id) is not { } cat) continue;
            string want = on ? Tagged(text!, OriginOf(Game.Ds2, cat, id, catalog)) : Strip(text!);
            if (text != want) { entries[id] = want; changed++; }
        }
        return changed;
    }
}

/// <summary>
/// Puts the origin tags (<see cref="OriginTags"/>) into one game's item text file: DSR's item.msgbnd in GearPort's out
/// folder, DS3's item_dlc2.msgbnd in the me3 package that serves it, DS2's detailedexplanation.fmg in the pack. The mod's
/// source files only, never the install. The first write copies the file to &lt;file&gt;.before-origin once, and the file
/// is written over in place (the launcher's mount hard-links mod files into the game folder).
/// </summary>
public static class OriginTagFiles
{
    public const string BackupSuffix = ".before-origin";
    public const string Ds2Relative = @"gamedata\menu\text\english\detailedexplanation.fmg";

    /// <summary>One line for the launch log.</summary>
    public static string Apply(Game game, string path, ItemCatalog? catalog, bool on = true)
    {
        if (!File.Exists(path)) return $"no {Path.GetFileName(path)}, item info as shipped";
        int changed;
        byte[] bytes;
        if (game == Game.Ds2)
        {
            var entries = Difficulty.Ds2Fmg.Read(File.ReadAllBytes(path));
            changed = OriginTags.ApplyDs2(entries, catalog, on);
            bytes = changed == 0 ? [] : Difficulty.Ds2Fmg.Write(entries);
        }
        else
        {
            IBinder bnd = game == Game.Ds3 ? BND4.Read(path) : BND3.Read(path);
            changed = OriginTags.Apply(bnd, game, catalog, on);
            bytes = changed == 0 ? [] : bnd switch { BND3 b3 => b3.Write(), BND4 b4 => b4.Write(), _ => throw new NotSupportedException() };
        }
        string what = on ? "item info shows the game each item is from" : "item info as shipped";
        if (changed == 0) return $"{Path.GetFileName(path)}: {what} (already in place)";
        string backup = path + BackupSuffix;
        if (!File.Exists(backup)) File.Copy(path, backup);
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read))
        {
            fs.SetLength(0);
            fs.Write(bytes);
        }
        return $"{Path.GetFileName(path)}: {what} ({changed} entries written)";
    }
}
