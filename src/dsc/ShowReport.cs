using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;

namespace DSCollection.Cli;

// ---------------------------------------------------------------- report model (also the --json shape)

public sealed record ShowReport(
    string File,
    string Game,
    string GameName,
    string Detection,
    IReadOnlyList<string> ContainerProblems,
    IReadOnlyList<CharacterReport> Characters,
    IReadOnlyList<string> SlotErrors,
    string Note);

public sealed record CharacterReport(
    int Slot,
    int MenuPosition,
    string Name,
    string? StartingClass,
    string? ClassSource,
    int SoulLevel,
    IReadOnlyDictionary<string, int> Stats,
    LauncherReport Launcher,
    long Souls,
    long? SoulMemory,
    int? Deaths,
    int? PlayTimeSeconds,
    string? PlayTime,
    int? NewGamePlus,
    IReadOnlyList<EquipLine> Equipped,
    IReadOnlyList<InventoryGroup> Inventory,
    BossReport Bosses,
    IReadOnlyList<string> Warnings);

/// <summary>The character translated into launcher points (StatTranslator.Import) and back out to each game.</summary>
public sealed record LauncherReport(
    string Status,
    string? Baseline,
    int? Level,
    IReadOnlyDictionary<string, int>? Points,
    IReadOnlyList<NativePreview> Previews,
    IReadOnlyList<string> Notes);

public sealed record NativePreview(string Game, string Baseline, int SoulLevel, IReadOnlyDictionary<string, int> Stats, int UnplacedPoints, bool SameAsSave);

public sealed record EquipLine(string Slot, int Id, string? Name, int? Upgrade, string? Infusion);

public sealed record InventoryGroup(string Category, int Count, IReadOnlyList<ItemLine> Items);

public sealed record ItemLine(int Id, string? Name, int Quantity, int Upgrade, string? Infusion, bool InStorage);

public sealed record BossReport(int TableRows, int Detectable, string Note, IReadOnlyList<BossLine> Defeated);

public sealed record BossLine(string Id, string Name, string? Area, bool Dlc);

// ---------------------------------------------------------------- builder

public sealed class ShowReportBuilder
{
    readonly DsrItemNames _dsrNames = new();
    readonly Ds2ItemNames _ds2Names = new();
    readonly Ds3ItemNames _ds3Names = new();

    /// <summary>DS2 starting-class byte (character +0x404) values. MIKE 9 / test 7 seen on Michael's save; the rest from sl2-analyzer (docs/research/save-ds2.md).</summary>
    static readonly Dictionary<int, string> Ds2ClassIds = new()
    {
        [1] = "Warrior", [2] = "Knight", [4] = "Bandit", [6] = "Cleric", [7] = "Sorcerer", [8] = "Explorer", [9] = "Swordsman", [10] = "Deprived",
    };

    public ShowReport Build(string path, OpenedSave save, int? onlySlot)
    {
        var characters = new List<CharacterReport>();
        var slotErrors = new List<string>();
        var bossTable = BossTable.Load(save.Game);

        foreach (var (slot, read) in ReadSlots(save))
        {
            if (onlySlot is int s && s != slot) continue;
            try
            {
                var c = read();
                if (c == null) continue;
                characters.Add(Describe(save, c, bossTable));
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or NotSupportedException)
            {
                slotErrors.Add($"slot {slot}: {ex.Message}");
            }
        }
        if (onlySlot is int only && characters.Count == 0 && slotErrors.Count == 0)
            slotErrors.Add($"slot {only}: empty (no character)");

        return new ShowReport(
            File: path,
            Game: Program.GameArg(save.Game),
            GameName: Program.GameName(save.Game),
            Detection: save.HowDetected,
            ContainerProblems: save.Problems,
            Characters: characters,
            SlotErrors: slotErrors,
            Note: "Read-only: dsc opens saves with FileAccess.Read and never writes them.");
    }

    /// <summary>Slot number (as the reader numbers it) and a deferred read, so one bad slot does not hide the others.</summary>
    IEnumerable<(int Slot, Func<GameCharacter?> Read)> ReadSlots(OpenedSave save)
    {
        switch (save.Game)
        {
            case Game.Dsr:
            {
                var reader = new DsrSaveReader(_dsrNames);
                for (int slot = 1; slot <= DsrSaveLayout.SlotCount; slot++) { int s = slot; yield return (s, () => reader.ReadSlot(save.Dsr!, s)); }
                break;
            }
            case Game.Ds2:
            {
                var reader = new Ds2SaveReader(_ds2Names);
                for (int slot = 1; slot <= Ds2SaveLayout.SlotCount; slot++) { int s = slot; yield return (s, () => reader.ReadSlot(save.Ds2!, s)); }
                break;
            }
            case Game.Ds3:
            {
                var reader = new Ds3SaveReader(_ds3Names);
                for (int slot = 0; slot < Ds3SaveFile.SlotCount; slot++) { int s = slot; yield return (s, () => reader.ReadSlot(save.Ds3!, s)); }
                break;
            }
        }
    }

    CharacterReport Describe(OpenedSave save, GameCharacter c, BossTable bossTable)
    {
        var (cls, clsSource) = StartingClass(save, c.Slot);
        var stats = new Dictionary<string, int>();
        foreach (var kv in c.Stats) stats[kv.Key] = kv.Value;

        return new CharacterReport(
            Slot: c.Slot,
            MenuPosition: c.Game == Game.Ds3 ? c.Slot + 1 : c.Slot,
            Name: c.Name,
            StartingClass: cls,
            ClassSource: clsSource,
            SoulLevel: c.SoulLevel,
            Stats: stats,
            Launcher: Translate(c, cls),
            Souls: c.Souls,
            SoulMemory: c.SoulMemory,
            Deaths: c.Deaths,
            PlayTimeSeconds: c.PlayTimeSeconds,
            PlayTime: c.PlayTimeSeconds is int t ? $"{t / 3600}:{t / 60 % 60:D2}:{t % 60:D2}" : null,
            NewGamePlus: c.NewGamePlus,
            Equipped: Equipped(c),
            Inventory: Inventory(c),
            Bosses: Bosses(c, bossTable),
            Warnings: c.Warnings);
    }

    (string? Name, string? Source) StartingClass(OpenedSave save, int slot)
    {
        switch (save.Game)
        {
            case Game.Dsr:
            {
                var d = new DsrSaveReader(_dsrNames).ReadDetails(save.Dsr!, slot);
                return d?.ClassName != null
                    ? (d.ClassName, $"class byte +0x{DsrSaveLayout.Class:X} (id {d.ClassId})")
                    : (null, d == null ? "slot details not readable" : $"class byte reads {d.ClassId}, not 0-9");
            }
            case Game.Ds2:
            {
                var ch = save.Ds2!.Character(slot);
                if (ch == null || ch.Length <= Ds2SaveLayout.StartingClass) return (null, "character entry too short");
                int id = ch[Ds2SaveLayout.StartingClass];
                return Ds2ClassIds.TryGetValue(id, out var n) ? (n, $"class byte +0x{Ds2SaveLayout.StartingClass:X} (id {id})") : (null, $"class byte +0x{Ds2SaveLayout.StartingClass:X} reads {id}, unknown id");
            }
            case Game.Ds3:
            {
                var sd = save.Ds3!.SummaryData;
                if (sd == null || sd.Length < Ds3Summary.EntryBase + Ds3Summary.EntryStride * Ds3SaveFile.SlotCount) return (null, "USER_DATA010 missing");
                int id = new Ds3Summary(sd).StartingClass(slot);
                return id < Ds3Summary.ClassNames.Count ? (Ds3Summary.ClassNames[id], $"USER_DATA010 class byte (id {id})") : (null, $"USER_DATA010 class byte reads {id}, unknown id");
            }
        }
        return (null, null);
    }

    static LauncherReport Translate(GameCharacter c, string? cls)
    {
        if (cls == null)
            return new LauncherReport("not translated: starting class unknown (the class row is the import baseline)", null, null, null, [], []);
        NativeBaseline baseline;
        try { baseline = StatClassTables.Baseline(c.Game, cls); }
        catch (ArgumentException ex) { return new LauncherReport($"not translated: {ex.Message}", null, null, null, [], []); }

        int[] read;
        try { read = StatTranslator.StatsOf(c); }
        catch (ArgumentException ex) { return new LauncherReport($"not translated: {ex.Message}", cls, null, null, [], []); }

        var r = StatTranslator.Import(c.Game, baseline, read, c.SoulLevel);
        if (!r.Accepted)
            return new LauncherReport("refused by StatTranslator.Import", cls, null, null, [], r.Warnings);

        var points = new Dictionary<string, int>();
        foreach (var st in Enum.GetValues<LauncherStat>()) points[LauncherPoints.NameOf(st)] = r.Points[st];

        var notes = new List<string>(r.Warnings);
        var previews = new List<NativePreview>();
        foreach (var g in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
        {
            var b = g == c.Game ? baseline : StatClassTables.Deprived(g);
            var n = StatTranslator.ToNative(g, r.Points, b);
            var named = new Dictionary<string, int>();
            foreach (var kv in n.Named) named[kv.Key] = kv.Value;
            bool same = g == c.Game && n.Stats.SequenceEqual(read) && n.SoulLevel == c.SoulLevel;
            if (g == c.Game && !same) notes.Add($"round trip FAILED: writing back to {Program.GameLabel(g)} would give SL {n.SoulLevel} [{string.Join(" ", n.Stats)}]");
            previews.Add(new NativePreview(Program.GameLabel(g), g == c.Game ? $"{b.ClassName} (this save's class)" : $"{b.ClassName} (default for a new link)", n.SoulLevel, named, n.UnplacedPoints, same));
            foreach (var w in n.Warnings) if (!notes.Contains(w)) notes.Add(w);
        }
        return new LauncherReport("imported (every point above the class row goes to its home launcher stat)", cls, r.Points.Level, points, previews, notes);
    }

    // ---------------------------------------------------------------- equipment and inventory

    List<EquipLine> Equipped(GameCharacter c)
    {
        var list = new List<EquipLine>();
        var lo = c.Equipped;
        if (lo == null) return list;
        void Add(string slot, int? id, ItemCategory kind)
        {
            if (id is not int v) return;
            // Match id AND kind: in DSR a weapon and an armor piece can share a row id (212000 = Straight Sword Hilt / Hard Leather Gauntlets).
            var matches = c.Inventory.Where(i => i.Id == v && !i.InStorage && SameKind(kind, i.Category)).ToList();
            string? name = matches.FirstOrDefault()?.Name ?? FallbackName(c.Game, kind, v);
            int? up = null; string? inf = null;
            if (matches.Count > 0 && matches.All(m => m.Upgrade == matches[0].Upgrade && m.Infusion == matches[0].Infusion))
            { up = matches[0].Upgrade; inf = matches[0].Infusion; }
            list.Add(new EquipLine(slot, v, name, up, inf));
        }
        for (int i = 0; i < lo.RightHand.Length; i++) Add($"R{i + 1}", lo.RightHand[i], ItemCategory.Weapon);
        for (int i = 0; i < lo.LeftHand.Length; i++) Add($"L{i + 1}", lo.LeftHand[i], ItemCategory.Weapon);
        Add("Head", lo.Head, ItemCategory.Armor);
        Add("Chest", lo.Chest, ItemCategory.Armor);
        Add("Hands", lo.Hands, ItemCategory.Armor);
        Add("Legs", lo.Legs, ItemCategory.Armor);
        for (int i = 0; i < lo.Rings.Length; i++) Add($"Ring {i + 1}", lo.Rings[i], ItemCategory.Ring);
        for (int i = 0; i < lo.Spells.Length; i++) Add($"Spell {i + 1}", lo.Spells[i], ItemCategory.Spell);
        return list;
    }

    static bool SameKind(ItemCategory slotKind, ItemCategory itemKind) => slotKind switch
    {
        ItemCategory.Weapon => itemKind is ItemCategory.Weapon or ItemCategory.Ammo,
        ItemCategory.Ring => itemKind is ItemCategory.Ring or ItemCategory.Other, // DS3 covenants are accessory rows filed as Other
        _ => itemKind == slotKind,
    };

    string? FallbackName(Game game, ItemCategory kind, int id) => game switch
    {
        Game.Ds2 => _ds2Names.Get(id),
        Game.Ds3 => _ds3Names.Describe((uint)((kind switch { ItemCategory.Weapon => 0, ItemCategory.Armor => 1, ItemCategory.Ring => 2, _ => 4 }) << 28) | (uint)id, false).Name,
        Game.Dsr => kind switch
        {
            ItemCategory.Weapon => _dsrNames.WeaponName(id),
            ItemCategory.Armor => _dsrNames.ArmorName(id),
            ItemCategory.Ring => _dsrNames.RingName(id),
            _ => null,
        },
        _ => null,
    };

    static readonly ItemCategory[] CategoryOrder =
        [ItemCategory.Weapon, ItemCategory.Armor, ItemCategory.Ring, ItemCategory.Spell, ItemCategory.Ammo, ItemCategory.Goods, ItemCategory.Other];

    static List<InventoryGroup> Inventory(GameCharacter c)
    {
        var groups = new List<InventoryGroup>();
        foreach (bool stored in new[] { false, true })
            foreach (var cat in CategoryOrder)
            {
                var items = c.Inventory.Where(i => i.Category == cat && i.InStorage == stored)
                    .Select(i => new ItemLine(i.Id, i.Name, i.Quantity, i.Upgrade, i.Infusion, i.InStorage)).ToList();
                if (items.Count == 0) continue;
                groups.Add(new InventoryGroup(stored ? $"{cat} (storage box)" : cat.ToString(), items.Count, items));
            }
        return groups;
    }

    // ---------------------------------------------------------------- bosses

    static BossReport Bosses(GameCharacter c, BossTable table)
    {
        int detectable;
        string note;
        switch (c.Game)
        {
            case Game.Dsr:
                detectable = new DsrBossTable(table.Path).Bosses.Count;
                note = "event flags from data/bosses/dsr.tsv (2 sources agree); the flag region is located per save (see warnings)";
                break;
            case Game.Ds2:
                detectable = Ds2EventFlags.BossStateBytes.Count;
                note = $"only {detectable} of {table.Rows.Count} DS2 bosses are detectable (world-entry bytes from sl2-analyzer, single source); an empty list does not mean no boss is dead";
                break;
            default:
                detectable = table.Rows.Count(r => int.TryParse(r.Flag, out int f) && Ds3EventFlags.BlockOf(f) != null);
                note = "event flags from data/bosses/ds3.tsv (2 sources agree); bit layout verified on Michael's saves for blocks 0/3/18 only";
                break;
        }
        if (table.Path == null) note = $"data/bosses/{Program.GameArg(c.Game)}.tsv not found; boss names unavailable. " + note;
        var defeated = c.BossesDefeated.Select(id =>
        {
            var row = table.Rows.FirstOrDefault(r => r.Id == id);
            return row == null ? new BossLine(id, id, null, false) : new BossLine(id, row.Name, row.Area, row.Dlc);
        }).ToList();
        return new BossReport(table.Rows.Count, detectable, note, defeated);
    }
}

/// <summary>data/bosses/&lt;game&gt;.tsv: boss_id, name, area, dlc, optional, defeat_flag, ...</summary>
public sealed record BossRow(string Id, string Name, string Area, bool Dlc, string Flag);

public sealed class BossTable
{
    public string? Path { get; private init; }
    public IReadOnlyList<BossRow> Rows { get; private init; } = [];

    public static BossTable Load(Game game)
    {
        string rel = System.IO.Path.Combine("data", "bosses", Program.GameArg(game) + ".tsv");
        string? path = Program.FindUp(rel);
        if (path == null) return new BossTable();
        var lines = File.ReadAllLines(path);
        if (lines.Length == 0) return new BossTable { Path = path };
        var h = lines[0].Split('\t');
        int Col(string n) => Array.IndexOf(h, n);
        int id = Col("boss_id"), name = Col("name"), area = Col("area"), dlc = Col("dlc"), flag = Col("defeat_flag");
        var rows = new List<BossRow>();
        foreach (var line in lines.Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var c = line.Split('\t');
            string Get(int i) => i >= 0 && i < c.Length ? c[i].Trim() : "";
            rows.Add(new BossRow(Get(id), Get(name), Get(area), Get(dlc) == "yes", Get(flag)));
        }
        return new BossTable { Path = path, Rows = rows };
    }
}
