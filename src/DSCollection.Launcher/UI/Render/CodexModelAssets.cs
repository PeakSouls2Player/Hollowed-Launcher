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
/// as their own game draws them (DS3's counterpart only where a DS1 or DS2 item's own part is missing), enemies and
/// NPCs from data/codex/models.tsv through <see cref="BossModels"/>, armoured NPCs in their own game's gear.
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

    /// <summary>An item drawn in 3D: its part, and whether that is its own game's (false: its DS3 counterpart).</summary>
    public sealed record ItemModel(PartModel Part, bool Own);

    /// <summary>Weapons, shields, catalysts and armor have parts; rings, goods and spells never do.</summary>
    public static bool MayHaveModel(ItemCategory category) => category is ItemCategory.Weapon or ItemCategory.Armor;

    /// <summary>
    /// An item as the Codex and the Inventory draw it: its own game's part, the DS3 counterpart only where that is
    /// missing. Off the main thread; null when the player's game data has no part for it.
    /// </summary>
    public static async Task<ItemModel?> ItemModelAsync(Game game, InventoryItem item)
    {
        if (!MayHaveModel(item.Category)) return null;
        var part = await OwnItemAsync(game, item.Category, item.Id).ConfigureAwait(false);
        bool own = part != null || game == Game.Ds3;
        part ??= await CharacterAssets.ItemPartAsync(game, item).ConfigureAwait(false);
        return part == null ? null : new ItemModel(part, own);
    }

    /// <summary>The stage's caption for an item: its length, and when it is drawn as its DS3 counterpart.</summary>
    public static string Caption(ItemModel model)
    {
        var size = SizeOf(model.Part);
        float length = Math.Max(size.X, Math.Max(size.Y, size.Z));
        string body = model.Own ? "" : "  ·  drawn as its Dark Souls III counterpart";
        return $"{length:0.##} m{body}  ·  drag to turn";
    }

    /// <summary>
    /// A DS1 or DS2 item's own part, as its own game draws it: DSR's EquipParam model, DS2's part model number
    /// (data/codex/ds2-item-models.tsv). Null for DS3 items and when the game's files lack it.
    /// </summary>
    static async Task<PartModel?> OwnItemAsync(Game game, ItemCategory category, int id)
    {
        if (game == Game.Dsr) return await CharacterAssets.DsrItemPartAsync(category, id).ConfigureAwait(false);
        if (game != Game.Ds2 || !Ds2Items.Value.TryGetValue(id, out var m) || m.Model <= 0) return null;
        if (m.Slot == "-")
            return await CharacterAssets.Ds2PartAsync("weapon", $"wp_{m.Model:D4}_m").ConfigureAwait(false)
                   ?? await CharacterAssets.Ds2PartAsync("shield", $"sd_{m.Model:D4}_m").ConfigureAwait(false);
        var (folder, prefix) = m.Slot switch { "head" => ("head", "hd"), "chest" => ("body", "bd"), "hands" => ("arm", "am"), _ => ("leg", "lg") };
        return await CharacterAssets.Ds2PartAsync(folder, $"{prefix}_{m.Model:D4}_m").ConfigureAwait(false);
    }

    /// <summary>data/codex/ds2-item-models.tsv: DS2 item id to its part model number and armor slot ("-" for weapons).</summary>
    static readonly Lazy<Dictionary<int, (int Model, string Slot)>> Ds2Items = new(() =>
        Rows(Path.Combine("data", "codex", "ds2-item-models.tsv"), "category").Where(f => f.Length >= 4 && int.TryParse(f[1], out _) && int.TryParse(f[2], out _))
            .GroupBy(f => int.Parse(f[1])).ToDictionary(g => g.Key, g => (int.Parse(g.First()[2]), g.First()[3])));

    /// <summary>data/codex/ds2-npc-gear.tsv: an NpcPlayerStatusParam row's gear as part model numbers.</summary>
    static readonly Lazy<Dictionary<int, HumanFigure>> Ds2Npcs = new(() =>
        Rows(Path.Combine("data", "codex", "ds2-npc-gear.tsv"), "status_id").Where(f => f.Length >= 8 && int.TryParse(f[0], out _))
            .GroupBy(f => int.Parse(f[0])).ToDictionary(g => g.Key, g =>
            {
                var f = g.First();
                static int? Id(string s) => int.TryParse(s.Trim(), out int v) ? v : null;
                return new HumanFigure(f[1], Id(f[2]), Id(f[3]), Id(f[4]), Id(f[5]), Id(f[6]), Id(f[7]));
            }));

    /// <summary>A table's rows split on tabs, without comments or its header (the line starting with <paramref name="header"/>).</summary>
    static IEnumerable<string[]> Rows(string relative, string header) =>
        DataFiles.FindUp(relative) is { } path
            ? File.ReadLines(path).Where(l => l.Length > 0 && !l.StartsWith('#') && !l.StartsWith(header)).Select(l => l.Split('\t'))
            : [];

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
    /// An armoured NPC in their own gear, as their own game draws it: DS3's CharaInitParam row on DS3's body, DSR's on
    /// DSR's body with DSR's parts (DS3 counterparts only if DSR's data is missing), DS2's NpcPlayerStatusParam gear
    /// (data/codex/ds2-npc-gear.tsv) with DS2's parts. Off the main thread; null when the row or the 3D data is missing.
    /// </summary>
    public static async Task<AssembledCharacter?> HumanAsync(CodexModelEntry row, string name)
    {
        if (row.CharaInit is not int init) return null;
        if (row.Game == Game.Ds2)
            return Ds2Npcs.Value.TryGetValue(init, out var npc)
                ? await CharacterAssets.AssembleFiguresAsync(Game.Ds2, [npc with { Name = name }]).ConfigureAwait(false) : null;
        var figure = await Task.Run(() => GearOf(row.Game)?.Figure(init, name)).ConfigureAwait(false);
        if (figure == null) return null;
        if (row.Game == Game.Dsr && await CharacterAssets.AssembleDsrFigureAsync(figure).ConfigureAwait(false) is { Parts.Count: > 0 } own) return own;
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
