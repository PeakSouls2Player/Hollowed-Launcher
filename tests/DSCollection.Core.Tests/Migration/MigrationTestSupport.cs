using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;

namespace DSCollection.Core.Tests.Migration;

/// <summary>A fact that runs only when Michael's saves are present in data/saves (they are gitignored).</summary>
public sealed class SavesFactAttribute : FactAttribute
{
    public SavesFactAttribute()
    {
        if (TestData.SavesDir == null) Skip = "data/saves (Michael's real saves) is not present";
    }
}

static class TestData
{
    public static string? SavesDir { get; } = ItemCatalog.FindUp("data/saves") is { } d && File.Exists(Path.Combine(d, "DRAKS0005.sl2")) ? d : null;
    /// <summary>The folder holding DSCollection.slnx. (Not "the folder above data/items": the test output folder holds a
    /// copy of data/items too, copied from the referenced dsc project.)</summary>
    public static string RepoRoot { get; } = FindRepoRoot();

    static string FindRepoRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "DSCollection.slnx"))) return d.FullName;
        throw new DirectoryNotFoundException("DSCollection.slnx not found above the test folder");
    }

    static ItemCatalog? _catalog;
    public static ItemCatalog Catalog => _catalog ??= ItemCatalog.Load(Path.Combine(RepoRoot, ItemCatalog.RelativePath));
    public static Migrator M => new(Catalog);

    public static string Save(string name) => Path.Combine(SavesDir!, name);

    /// <summary>
    /// What a correct writer leaves in the slot for <paramref name="plan"/>: the reader would then see exactly the planned
    /// items (plus the untouched storage box), stats, souls and equipment. Ids follow the reader conventions.
    /// </summary>
    public static GameCharacter AfterWrite(WritePlan plan, GameCharacter existing)
    {
        var names = StatTranslator.StatNames(plan.Game);
        var items = plan.Items?.Select(i => new InventoryItem(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion, InStorage: i.InStorage)).ToList()
                    ?? existing.Inventory.Where(i => !i.InStorage).ToList();
        // ReplaceStorage: the plan lists the storage box too; else the writers leave it as it is.
        if (!(plan.Items != null && plan.ReplaceStorage)) items.AddRange(existing.Inventory.Where(i => i.InStorage));
        Loadout? eq = existing.Equipped;
        if (plan.Equipped is { } pe && plan.Items != null)
        {
            int? Id(int? k) => k is int i ? plan.Items[i].Id : null;
            eq = new Loadout(pe.RightHand.Select(Id).ToArray(), pe.LeftHand.Select(Id).ToArray(), Id(pe.Head), Id(pe.Chest), Id(pe.Hands), Id(pe.Legs),
                pe.Rings.Select(Id).ToArray(), existing.Equipped?.Spells ?? []);
        }
        return existing with
        {
            Name = plan.Name ?? existing.Name,
            Stats = plan.Stats is { } s ? names.Select((n, i) => new KeyValuePair<string, int>(n, s[i])).ToArray() : existing.Stats,
            SoulLevel = plan.SoulLevel ?? existing.SoulLevel,
            Souls = plan.Souls ?? existing.Souls,
            Inventory = items,
            Equipped = eq,
        };
    }

    /// <summary>A synthetic character on a class row (no saves needed).</summary>
    public static GameCharacter Character(Game game, int slot, string className, IEnumerable<InventoryItem> items, Loadout? equipped = null, int[]? stats = null, long souls = 1000)
    {
        var b = StatClassTables.Baseline(game, className);
        var st = stats ?? b.Stats.ToArray();
        var names = StatTranslator.StatNames(game);
        return new GameCharacter
        {
            Game = game,
            Slot = slot,
            Name = "TEST",
            SoulLevel = StatTranslator.SoulLevel(game, st, b),
            Stats = names.Select((n, i) => new KeyValuePair<string, int>(n, st[i])).ToArray(),
            Souls = souls,
            Inventory = items.ToList(),
            Equipped = equipped,
            BossesDefeated = [],
        };
    }

    public static Loadout Empty(Game game) => game == Game.Dsr
        ? new Loadout([null, null], [null, null], null, null, null, null, [null, null], [])
        : new Loadout([null, null, null], [null, null, null], null, null, null, null, [null, null, null, null], []);
}
