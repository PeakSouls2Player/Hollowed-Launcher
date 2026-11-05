using System.Globalization;
using DSCollection.Core.Difficulty;
using DSCollection.Core.Launch;
using DSCollection.Core.Lore;
using DSCollection.Core.Maps;
using DSCollection.Core.Model;

namespace DSCollection.Core.Wiki;

/// <summary>
/// A jump into the Codex from inside a game, as the overlay sends it on the pipe (<c>open_codex\t&lt;query&gt;</c>):
/// the item highlighted in the game's inventory, the NPC being talked to, or the area of the bonfire being rested at.
/// Anything else in the query is a plain search.
/// <list type="bullet">
/// <item><c>item:&lt;game&gt;:&lt;category&gt;:&lt;id&gt;</c>, category weapon | armor | ring | goods | spell | any. With "any",
/// DSR and DS3 ids carry their category in the top nibble as the games keep them in inventory (0 weapon, 1 armor,
/// 2 ring, 4 goods); DS2 ids are one range.</item>
/// <item><c>npc:&lt;game&gt;:&lt;name&gt;</c>, the NPC's name as the game shows it.</item>
/// <item><c>area:&lt;game&gt;:&lt;map id&gt;[:x,y,z]</c>, the map block (m30_00_00_00) and, where a block holds several areas,
/// the player's position to pick the nearest bonfire's area.</item>
/// </list>
/// </summary>
public abstract record CodexLink(Game Game)
{
    public sealed record Item(Game Game, ItemCategory? Category, int Id) : CodexLink(Game);
    public sealed record Npc(Game Game, string Name) : CodexLink(Game);
    public sealed record Area(Game Game, string MapId, float[]? Position) : CodexLink(Game);

    /// <summary>The link a query names, or null for a plain search.</summary>
    public static CodexLink? Parse(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        var parts = query.Trim().Split(':', 4);
        if (parts.Length < 3 || ParseGame(parts[1]) is not { } game) return null;
        switch (parts[0].ToLowerInvariant())
        {
            case "item" when parts.Length == 4 && int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int id):
            {
                ItemCategory? cat = parts[2].ToLowerInvariant() switch
                {
                    "weapon" => ItemCategory.Weapon, "armor" => ItemCategory.Armor, "ring" => ItemCategory.Ring,
                    "goods" => ItemCategory.Goods, "spell" => ItemCategory.Spell, "any" => null,
                    _ => ItemCategory.Other,
                };
                if (cat == ItemCategory.Other) return null;
                return new Item(game, cat, id);
            }
            case "npc":
            {
                string name = string.Join(':', parts.Skip(2)).Trim();
                return name.Length == 0 ? null : new Npc(game, name);
            }
            case "area":
            {
                string map = parts[2].Trim();
                if (map.Length == 0) return null;
                float[]? pos = null;
                if (parts.Length == 4)
                {
                    var xyz = parts[3].Split(',');
                    if (xyz.Length == 3 && xyz.All(v => float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
                        pos = xyz.Select(v => float.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
                }
                return new Area(game, map, pos);
            }
            default:
                return null;
        }
    }

    static Game? ParseGame(string id) => id.Trim().ToLowerInvariant() switch
    {
        "dsr" or "ds1" => Game.Dsr, "ds2" => Game.Ds2, "ds3" => Game.Ds3, _ => null,
    };

    /// <summary>DSR / DS3 inventory ids keep the category in the top nibble; the rest is the param row.</summary>
    public static (ItemCategory? Category, int Row) Split(Game game, int id)
    {
        if (game == Game.Ds2) return (null, id);
        uint u = unchecked((uint)id);
        int row = (int)(u & 0x0FFFFFFF);
        return (u >> 28) switch
        {
            0 => (ItemCategory.Weapon, row), 1 => (ItemCategory.Armor, row), 2 => (ItemCategory.Ring, row),
            4 => (ItemCategory.Goods, row), _ => (null, row),
        };
    }

    /// <summary>
    /// The item's text entry: the exact id among each entry's variants, else the plain item an upgrade or infusion
    /// came from (weapons step by 100 per infusion and 1 per level in DS3, by 1 per level and 100 per path in DSR).
    /// DSR's spells live in the goods range but are filed as spells.
    /// </summary>
    public static LoreEntry? FindItem(IEnumerable<LoreEntry> text, Item item)
    {
        var (split, row) = item.Category is null ? Split(item.Game, item.Id) : (item.Category, item.Id);
        var candidates = text.Where(e => e.Game == item.Game).ToList();
        IEnumerable<LoreEntry> Of(ItemCategory? c) =>
            c is null ? candidates : candidates.Where(e => e.Category == c || c == ItemCategory.Goods && e.Category == ItemCategory.Spell);
        foreach (int id in new[] { row, row - row % 100, row - row % 1000, row - row % 10000 }.Distinct())
        {
            if (Of(split).FirstOrDefault(e => e.Id == id || e.Ids.Contains(id)) is { } hit) return hit;
        }
        return null;
    }

    /// <summary>
    /// The area a rested-at bonfire is in: the map block's only area, else the area of the nearest bonfire of that block
    /// (the atlas keeps bonfire places; data/difficulty/bonfires.tsv their areas), else the block's first area, else its
    /// name. Null when the atlas does not know the block.
    /// </summary>
    public static string? AreaName(MapAtlas? atlas, TierTable? tiers, Area link)
    {
        if (atlas?.Maps.FirstOrDefault(m => m.Id.Equals(link.MapId, StringComparison.OrdinalIgnoreCase)) is not { } map) return null;
        if (map.Areas.Count == 1) return map.Areas[0];
        if (link.Position is { } p && tiers != null)
        {
            // Atlas bonfires are stored moved by the map's offset; the game position is the overlay's.
            float x = p[0] + map.OffsetX, z = p[2] + map.OffsetZ;
            var nearest = atlas.Bonfires.Where(b => b.Map == map.Id)
                .OrderBy(b => (b.X - x) * (b.X - x) + (b.Z - z) * (b.Z - z))
                .Select(b => TierBonfire(tiers, link.Game, b.Id))
                .FirstOrDefault(b => b != null);
            if (nearest != null) return nearest.Area;
        }
        return map.Areas.Count > 0 ? map.Areas[0] : map.Name;
    }

    /// <summary>An atlas bonfire (the save's last-bonfire id) in the tier table: DSR and DS2 share ids; DS3's table
    /// keys BonfireWarpParam rows, whose lit flag gives the entity (<see cref="BonfireBoot.Ds3EntityFromLitFlag"/>),
    /// and the save keeps that entity's id.</summary>
    static BonfireTier? TierBonfire(TierTable tiers, Game game, int atlasId) => game switch
    {
        Game.Ds3 => tiers.Bonfires.FirstOrDefault(b => b.Game == game && b.LitFlag is int f && BonfireBoot.Ds3EntityFromLitFlag((uint)f) == atlasId),
        _ => tiers.Bonfires.FirstOrDefault(b => b.Game == game && (b.Id == atlasId || b.Id == atlasId - 1000)),
    };
}
