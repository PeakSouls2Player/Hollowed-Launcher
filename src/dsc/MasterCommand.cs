using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;

namespace DSCollection.Cli;

/// <summary>
/// <c>dsc master</c>: turns a launcher character file into the master TEST character: every stat at 99, max souls, the
/// Estus fully grown, and every shared catalog item (all weapons, shields, catalysts, armor, rings, spells, ammo and
/// goods of all three games) at its highest level, stacks full. For spell and feature testing only; it never touches a
/// save. Write it into a COPY of a save with <c>dsc write</c> (docs/master-test-character.md).
/// </summary>
public static class MasterCommand
{
    public const string Usage = """
          dsc master <launcher.json> --out <master.launcher.json> [--name NAME] [--force]

          The master test character: every launcher stat at 98 points (99 in every game), 999,999,999 souls, Estus
          fully grown, and every shared catalog item at its highest level (stacks at each game's hold cap). Game-bound
          items (keys, Estus, covenants, gestures) and soul items are left out. The input is only
          read; its link to a slot is kept, so `dsc write` can then put the master into a COPY of that save.
        """;

    public const long MaxSouls = 999_999_999;

    public static int Run(string[] args, TextWriter o, TextWriter e)
    {
        if (args.Length < 2 || args.Any(x => x is "-h" or "--help")) { o.WriteLine("Usage:\n" + Usage); return args.Length < 2 ? ExitCodes.Usage : ExitCodes.Ok; }
        try
        {
            var a = CliArgs.Parse(args, 1, new HashSet<string> { "--out", "--name" }, new HashSet<string> { "--force" });
            if (a.Positional.Count != 1) throw new CliException(ExitCodes.Usage, "give exactly one launcher character file");
            string input = a.Positional[0], output = a.Required("--out", "<master.launcher.json>");
            if (!File.Exists(input)) throw new CliException(ExitCodes.NotFound, $"file not found: {input}");
            if (string.Equals(Path.GetFullPath(input), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
                throw new CliException(ExitCodes.OutputConflict, "--out is the input; the input is never written");
            if (File.Exists(output) && !a.Flag("--force")) throw new CliException(ExitCodes.OutputConflict, $"{output} exists (use --force)");
            LauncherCharacter ch;
            try { ch = LauncherCharacter.Load(input); }
            catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException) { throw new CliException(ExitCodes.CannotOpen, ex.Message); }
            var catalog = ItemCatalog.Default ?? throw new CliException(ExitCodes.NotFound, $"{ItemCatalog.RelativePath} not found");

            var counts = Build(ch, catalog, a.Value("--name") ?? "MASTER");
            ch.Save(output);
            o.WriteLine($"Master test character '{ch.Name}': stats 99, {ch.Souls:N0} souls, Estus {ch.Estus.Shards} shards / {ch.Estus.Bones} bones");
            foreach (var (cat, n) in counts.OrderBy(x => x.Key)) o.WriteLine($"  {cat,-9} {n}");
            o.WriteLine($"  total     {ch.Inventory.Count} inventory entries");
            o.WriteLine($"Written: {output}");
            return ExitCodes.Ok;
        }
        catch (CliException ex)
        {
            e.WriteLine($"dsc master: {ex.Message}");
            if (ex.ExitCode == ExitCodes.Usage) e.WriteLine("\nUsage:\n" + Usage);
            return ex.ExitCode;
        }
    }

    /// <summary>Fills <paramref name="ch"/> in place; returns the item count per catalog category.</summary>
    public static Dictionary<CatalogCategory, int> Build(LauncherCharacter ch, ItemCatalog catalog, string name)
    {
        ch.Name = name;
        ch.Points = Enumerable.Repeat(LauncherPoints.MaxPerStat, LauncherPoints.StatCount).ToArray();
        ch.Souls = MaxSouls;
        ch.Estus = new EstusProgress(EstusProgress.MaxShards, EstusProgress.MaxBones);
        ch.Inventory = [];
        ch.Loadout = new LauncherLoadout();
        ch.NextUid = 1;
        var counts = new Dictionary<CatalogCategory, int>();
        foreach (var item in catalog.Items)
        {
            if (item.Scope != ItemScope.Shared || NotItems.Contains(item.Key) || MasterNative(item) is not { } n) continue;
            int qty = 1;
            if (item.Stackable) qty = Math.Max(1, item.HoldCap(n.Game, n.Id)) * n.Units;
            ch.Inventory.Add(new LauncherItem { Uid = ch.NextUid++, Key = item.Key, Quantity = qty, Native = new NativeState { Game = n.Game, Id = n.Id, Level = n.Level } });
            counts[item.Category] = counts.GetValueOrDefault(item.Category) + 1;
        }
        ch.Revision++;
        ch.Validate();
        return counts;
    }

    // Catalog rows no game hands out as an item: DSR's cut sets and spell (not in the DSR writer's item table), and the
    // Path of the Dragon / Egg forms, which are transformations rather than armor.
    static readonly HashSet<string> NotItems =
    [
        "mage-smith-hat", "mage-smith-coat", "mage-smith-gauntlets", "mage-smith-boots",
        "elite-cleric-helm", "elite-cleric-armor", "elite-cleric-gauntlets", "elite-cleric-leggings",
        "no-travel-gear-head", "no-travel-gear-body", "no-travel-gear-arms", "no-travel-gear-legs",
        "dragon-head", "dragon-body", "dragon-arms", "dragon-legs",
        "dragon-head-dsr", "dragon-body-dsr", "dragon-arms-dsr", "dragon-legs-dsr", "dragon-head-ds3", "dragon-body-ds3", "dragon-arms-ds3", "dragon-legs-ds3", "egg", "egg-final-stage", "escape-death",
    ];

    // DS3 first (the home game), then DS2, then DSR: the first game with a vanilla row is the item's native game.
    static readonly Game[] Order = [Game.Ds3, Game.Ds2, Game.Dsr];

    static (Game Game, int Id, int Level, int Units)? MasterNative(CatalogItem item)
    {
        if (item.Standard is { } std)
        {
            if (std.IsEstus || std.Rule is StandardRule.World or StandardRule.Value) return null;
            foreach (var g in Order)
            {
                // The highest tier the game has (Ring+2 over Ring+1), vanilla rows only.
                var row = std.In(g).Where(r => r.Writable && !r.IsMod && !r.Inferred).OrderByDescending(r => r.Tier).FirstOrDefault();
                if (row != null) return (g, row.Id!.Value, 0, Math.Max(1, row.Units));
            }
            return null;
        }
        foreach (var g in Order)
        {
            var m = item.For(g);
            if (!m.Present) continue;
            int level = item.IsWeaponFamily ? UpgradeRules.MaxLevel(g, item, null) ?? 0 : 0;
            // The reader's id convention: a DS3 weapon's id carries its level.
            return (g, ItemCatalog.PlannedId(g, item.ModelCategory, m.Id!.Value, level, 0), level, 1);
        }
        return null;
    }
}
