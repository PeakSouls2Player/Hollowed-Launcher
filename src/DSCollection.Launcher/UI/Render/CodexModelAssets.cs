using System.Collections.Concurrent;
using DSCollection.Core.Lore;
using DSCollection.Core.Model;
using DSCollection.Core.Wiki;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.UI.Render;

/// <summary>What a Codex wiki page shows in 3D: an item's part, a creature (posed), or an NPC in their own gear.</summary>
public abstract record CodexModelSource(Game Game, string Name)
{
    public sealed record Item(Game Game, string Name, LoreEntry Entry) : CodexModelSource(Game, Name);
    public sealed record Creature(Game Game, string Name, CodexModelEntry Entry) : CodexModelSource(Game, Name);
    public sealed record Human(Game Game, string Name, CodexModelEntry Entry) : CodexModelSource(Game, Name);
}

/// <summary>
/// The Codex's 3D models, from the player's own game data as on the Bosses page: weapons, shields, catalysts and armor
/// through the item loaders (DS3's models, DS2 and DSR items by their DS3 counterpart), enemies and NPCs from
/// data/codex/models.tsv through <see cref="BossModels"/>, armoured NPCs from CharaInitParam on the player's body.
/// </summary>
public static class CodexModelAssets
{
    static readonly Lazy<CodexModels> Table = new(() => new CodexModels(DataFiles.FindUp(Path.Combine("data", "codex", "models.tsv"))),
        LazyThreadSafetyMode.ExecutionAndPublication);

    public static CodexModels Models => Table.Value;

    /// <summary>
    /// The model a page shows, or null: an item page whose title is one of the game's weapons or armor pieces, or an
    /// enemy or NPC page listed in models.tsv. Category pages ("Axes") name no item and get none.
    /// </summary>
    public static CodexModelSource? Of(WikiPage page, IReadOnlyList<LoreEntry> gameText)
    {
        string title = WikiClassifier.BaseTitle(page.Title);
        if (page.Kind is WikiKind.Enemy or WikiKind.Npc or WikiKind.Other && Models.Find(title, page.Game) is { } row)
            return row.Chr != null ? new CodexModelSource.Creature(row.Game, title, row) : new CodexModelSource.Human(row.Game, title, row);
        if (page.Kind is not (WikiKind.Weapon or WikiKind.Armor or WikiKind.Item or WikiKind.Other)) return null;
        string key = CodexModels.Key(title);
        var hits = gameText.Where(e => e.Category is ItemCategory.Weapon or ItemCategory.Armor && CodexModels.Key(e.Name) == key).ToList();
        var hit = hits.FirstOrDefault(e => e.Game == page.Game) ?? (page.Game == null ? hits.OrderBy(e => e.Game == Game.Ds3 ? 0 : 1).FirstOrDefault() : null);
        return hit == null ? null : new CodexModelSource.Item(hit.Game, title, hit);
    }

    /// <summary>An item's part, off the main thread; null when the game data has no model for it.</summary>
    public static Task<PartModel?> ItemAsync(LoreEntry e) => CharacterAssets.ItemPartAsync(e.Game, new InventoryItem(e.Category, e.Id, 1));

    /// <summary>A creature scaled to the stage's size, with its real size; null when its files are missing.</summary>
    public static Task<BossModel?> CreatureAsync(CodexModelEntry row) => Task.Run(() =>
    {
        try { return BossAssets.CodexChrs.Value.LoadModels(row.Game, $"{row.Game}_{row.Chr}", [row.Chr!])?.ScaledTo(BossAssets.StageSize); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    });

    static readonly ConcurrentDictionary<Game, CharaInitGear?> Gear = new();

    static CharaInitGear? GearOf(Game game) => Gear.GetOrAdd(game, g =>
    {
        var settings = LauncherSettings.Load();
        try
        {
            if (g == Game.Ds3)
                return settings.ResolveDs3Regulation() is { } reg && DataFiles.FindUp(Path.Combine("data", "ref", "paramdefs", "DS3")) is { } defs
                    ? CharaInitGear.FromDs3Regulation(reg, defs) : null;
            string install = settings.InstallDirOf(Game.Dsr);
            return g == Game.Dsr ? CharaInitGear.FromDsrInstall(Path.Combine(install, "param", "GameParam", "GameParam.parambnd.dcx"),
                Path.Combine(install, "paramdef", "paramdef.paramdefbnd.dcx")) : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException) { return null; }
    });

    /// <summary>
    /// An armoured NPC in the gear of their CharaInitParam row, on DS3's body: DSR's rows are drawn as their DS3
    /// counterparts. Off the main thread; null when the row or the 3D data is missing.
    /// </summary>
    public static async Task<AssembledCharacter?> HumanAsync(CodexModelEntry row, string name)
    {
        if (row.CharaInit is not int init) return null;
        var figure = await Task.Run(() => GearOf(row.Game)?.Figure(init, name)).ConfigureAwait(false);
        if (figure == null) return null;
        if (row.Game == Game.Dsr)
        {
            int? Ds3(ItemCategory c, int? id) => id is int i
                ? CharacterAssets.PreviewMap.ToDs3(Game.Dsr, c, i, null) ?? CharacterAssets.PreviewMap.ToDs3(Game.Dsr, c, i - i % 1000, null) : null;
            figure = figure with
            {
                Head = Ds3(ItemCategory.Armor, figure.Head), Chest = Ds3(ItemCategory.Armor, figure.Chest), Hands = Ds3(ItemCategory.Armor, figure.Hands),
                Legs = Ds3(ItemCategory.Armor, figure.Legs), Right = Ds3(ItemCategory.Weapon, figure.Right), Left = Ds3(ItemCategory.Weapon, figure.Left),
            };
        }
        return await CharacterAssets.AssembleFiguresAsync(Game.Ds3, [figure]).ConfigureAwait(false);
    }

    /// <summary>A part's size in metres (its bounding box), for the stage's caption.</summary>
    public static System.Numerics.Vector3 SizeOf(PartModel part)
    {
        var min = new System.Numerics.Vector3(float.MaxValue);
        var max = new System.Numerics.Vector3(float.MinValue);
        foreach (var m in part.Meshes)
            for (int i = 0; i + 2 < m.Positions.Length; i += 3)
            {
                var v = new System.Numerics.Vector3(m.Positions[i], m.Positions[i + 1], m.Positions[i + 2]);
                min = System.Numerics.Vector3.Min(min, v);
                max = System.Numerics.Vector3.Max(max, v);
            }
        return min.X > max.X ? default : max - min;
    }
}
