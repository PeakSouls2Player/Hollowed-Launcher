using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;
using Xunit.Abstractions;
using static DSCollection.Core.Tests.Migration.TestData;

namespace DSCollection.Core.Tests.Migration;

/// <summary>
/// Milestone 2 end to end, on COPIES of Michael's real saves (data/saves is never written; SHA-256 checked):
/// for every character of every save and every other game, Import -> Plan into a throwaway slot of a copy of the target
/// save -> the real writer -> re-read the output -> compare with the plan -> ReadBack -> Plan back into the source slot of
/// a copy of the source save -> write -> re-read -> compare with the original character (A -> B -> A).
/// Outputs: scratch/migrations/&lt;src&gt;-&lt;slot&gt;-to-&lt;target&gt;.sl2 (+ "-back.sl2") and scratch/migrations/results.json,
/// which docs/milestone2-results.md summarises. Skipped when data/saves is absent.
/// </summary>
public class EndToEndMigrationTests(ITestOutputHelper output)
{
    /// <summary>A save file and the label used in output file names.</summary>
    sealed record SaveFile(string Label, Game Game, string File, int TargetSlot, string TargetWhy);

    // Target slots are throwaway characters (no save has an empty slot the writers can fill: every writer refuses a free slot).
    static readonly SaveFile[] Files =
    [
        new("dsr", Game.Dsr, "DRAKS0005.sl2", 5, "HAVAL, Warrior SL 4, 0:00:11 played, no boss flags"),
        new("ds2", Game.Ds2, "DS2SOFS0000.sl2", 3, "\"test\", Sorcerer SL 11, 0:10:55 played"),
        new("ds3", Game.Ds3, "DS30000.sl2", 2, "MP (3rd load-screen slot), Knight SL 9, 0:03:40 played"),
        new("ds3bc", Game.Ds3, "BonfireCollection.sl2", 2, "MP (3rd load-screen slot), Knight SL 9, 0:06:37 played"),
    ];

    public sealed class Outcome
    {
        public string Source { get; set; } = "";
        public int SourceSlot { get; set; }
        public string SourceName { get; set; } = "";
        public string Target { get; set; } = "";
        public int TargetSlot { get; set; }
        public string OutputFile { get; set; } = "";
        public string BackFile { get; set; } = "";
        public bool ImportOk { get; set; }
        public bool ForwardPlanOk { get; set; }
        public bool ForwardWriteOk { get; set; }
        public bool ForwardVerifyOk { get; set; }
        public bool ReadBackOk { get; set; }
        public bool BackPlanOk { get; set; }
        public bool BackWriteOk { get; set; }
        public bool RoundTripOk { get; set; }
        public bool BackFileByteIdentical { get; set; }
        public bool Pass { get; set; }
        public string ForwardStats { get; set; } = "";
        public int ItemsWritten { get; set; }
        public int ItemsVaulted { get; set; }
        public int ItemsKept { get; set; }
        /// <summary>Soul items converted by value (item standard rule "value"; counted in ItemsVaulted too: the originals wait in the stash).</summary>
        public int ItemsConverted { get; set; }
        public long SoulsAdded { get; set; }
        /// <summary>Master entries written / vaulted per catalog category (weapon, armor, ring, goods, ammo, ...); converted soul items count as written goods.</summary>
        public Dictionary<string, int> WrittenByCategory { get; set; } = [];
        public Dictionary<string, int> VaultedByCategory { get; set; } = [];
        public int Displaced { get; set; }
        public List<string> Lossy { get; set; } = [];
        public List<string> Vaulted { get; set; } = [];
        public List<string> NeedsInGameCheck { get; set; } = [];
        public List<string> Problems { get; set; } = [];
        public List<string> WriterWarnings { get; set; } = [];
        public List<string> ChangedEntries { get; set; } = [];
        public List<string> BackChangedEntries { get; set; } = [];
        public List<string> Notes { get; set; } = [];
    }

    static string Root => TestData.RepoRoot;
    static string OutDir => Path.Combine(Root, "scratch", "migrations");
    static string InDir => Path.Combine(OutDir, "inputs");

    /// <summary>DSC_MATRIX_PRUNE=1: delete each run's .sl2 outputs once they are checked (the matrix writes about 850 MB
    /// otherwise), except the four in-game test files. Every check and results.json are the same either way.</summary>
    static bool Prune => Environment.GetEnvironmentVariable("DSC_MATRIX_PRUNE") == "1";
    static readonly string[] InGameTestFiles = ["dsr-4-to-ds3.sl2", "dsr-4-to-ds3bc.sl2", "ds3-1-to-dsr.sl2", "dsr-4-to-ds2.sl2"];

    static void PruneOutputs(params string[] paths)
    {
        if (!Prune) return;
        foreach (var p in paths)
            if (!InGameTestFiles.Contains(Path.GetFileName(p)) && File.Exists(p)) File.Delete(p);
    }

    static ISaveWriter Writer(Game g) => g switch
    {
        Game.Dsr => new DsrSaveWriter(),
        Game.Ds2 => new Ds2SaveWriter(),
        Game.Ds3 => new Ds3SaveWriter(),
        _ => throw new ArgumentOutOfRangeException(nameof(g)),
    };

    static string Canon(string? infusion) => infusion == null ? "" : infusion.ToLowerInvariant();

    static string ItemSig(ItemCategory c, int id, int q, int u, string? inf) => $"{c}:{id}x{q}+{u}{(inf == null ? "" : "/" + Canon(inf))}";

    static List<string> Held(GameCharacter c) =>
        c.Inventory.Where(i => !i.InStorage).Select(i => ItemSig(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion)).Order(StringComparer.Ordinal).ToList();

    static List<string> Stored(GameCharacter c) =>
        c.Inventory.Where(i => i.InStorage).Select(i => ItemSig(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion)).Order(StringComparer.Ordinal).ToList();

    /// <summary>Multiset difference, as readable lines.</summary>
    static List<string> Diff(IReadOnlyList<string> want, IReadOnlyList<string> got)
    {
        var w = want.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var h = got.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var lines = new List<string>();
        foreach (var k in w.Keys.Union(h.Keys).Order(StringComparer.Ordinal))
        {
            int a = w.GetValueOrDefault(k), b = h.GetValueOrDefault(k);
            if (a != b) lines.Add($"{k}: expected {a}, found {b}");
        }
        return lines;
    }

    static string Eq(Loadout? l) => l == null ? "null" :
        $"R[{string.Join(",", l.RightHand)}] L[{string.Join(",", l.LeftHand)}] H{l.Head} C{l.Chest} A{l.Hands} G{l.Legs} Rings[{string.Join(",", l.Rings)}]";

    static Loadout? PlannedEquip(WritePlan plan, GameCharacter existing)
    {
        if (plan.Equipped is not { } pe || plan.Items == null) return existing.Equipped;
        int? Id(int? k) => k is int i ? plan.Items[i].Id : null;
        return new Loadout(pe.RightHand.Select(Id).ToArray(), pe.LeftHand.Select(Id).ToArray(), Id(pe.Head), Id(pe.Chest), Id(pe.Hands), Id(pe.Legs),
            pe.Rings.Select(Id).ToArray(), []);
    }

    /// <summary>Compares a re-read slot with the plan: name, stats, SL, souls, held inventory, equipment.</summary>
    static List<string> VerifyAgainstPlan(WritePlan plan, GameCharacter before, GameCharacter after)
    {
        var p = new List<string>();
        if (plan.Name != null && plan.Name != after.Name) p.Add($"name: planned '{plan.Name}', read '{after.Name}'");
        if (plan.Stats != null && !plan.Stats.SequenceEqual(StatTranslator.StatsOf(after)))
            p.Add($"stats: planned [{string.Join(" ", plan.Stats)}], read [{string.Join(" ", StatTranslator.StatsOf(after))}]");
        if (plan.SoulLevel is int sl && sl != after.SoulLevel) p.Add($"SL: planned {sl}, read {after.SoulLevel}");
        if (plan.Souls is long s && s != after.Souls) p.Add($"souls: planned {s}, read {after.Souls}");
        if (plan.Items != null)
        {
            var want = plan.Items.Select(i => ItemSig(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion)).Order(StringComparer.Ordinal).ToList();
            var d = Diff(want, Held(after));
            if (d.Count > 0) p.Add("inventory: " + string.Join("; ", d.Take(12)) + (d.Count > 12 ? $"; {d.Count - 12} more" : ""));
        }
        var se = Diff(Stored(before), Stored(after));
        if (se.Count > 0) p.Add("storage changed: " + string.Join("; ", se.Take(6)));
        var eq = PlannedEquip(plan, before);
        if (Eq(eq) != Eq(after.Equipped)) p.Add($"equipped: planned {Eq(eq)}, read {Eq(after.Equipped)}");
        return p;
    }

    /// <summary>A->B->A: the source slot after the round trip must equal the original character.</summary>
    static List<string> CompareCharacters(GameCharacter orig, GameCharacter back)
    {
        var p = new List<string>();
        if (orig.Name != back.Name) p.Add($"name: '{orig.Name}' became '{back.Name}'");
        if (!StatTranslator.StatsOf(orig).SequenceEqual(StatTranslator.StatsOf(back)))
            p.Add($"stats: [{string.Join(" ", StatTranslator.StatsOf(orig))}] became [{string.Join(" ", StatTranslator.StatsOf(back))}]");
        if (orig.SoulLevel != back.SoulLevel) p.Add($"SL: {orig.SoulLevel} became {back.SoulLevel}");
        if (orig.Souls != back.Souls) p.Add($"souls: {orig.Souls} became {back.Souls}");
        var d = Diff(Held(orig), Held(back));
        if (d.Count > 0) p.Add("inventory: " + string.Join("; ", d.Take(12)) + (d.Count > 12 ? $"; {d.Count - 12} more" : ""));
        var sd = Diff(Stored(orig), Stored(back));
        if (sd.Count > 0) p.Add("storage: " + string.Join("; ", sd.Take(6)));
        if (Eq(orig.Equipped) != Eq(back.Equipped)) p.Add($"equipped: {Eq(orig.Equipped)} became {Eq(back.Equipped)}");
        return p;
    }

    static string Json(object o) => JsonSerializer.Serialize(o);

    /// <summary>The other slots of the file must read exactly as before.</summary>
    static List<string> OtherSlotsUnchanged(IReadOnlyList<GameCharacter> before, IReadOnlyList<GameCharacter> after, int slot)
    {
        var p = new List<string>();
        var b = before.Where(c => c.Slot != slot).ToDictionary(c => c.Slot);
        var a = after.Where(c => c.Slot != slot).ToDictionary(c => c.Slot);
        if (!b.Keys.Order().SequenceEqual(a.Keys.Order())) p.Add($"occupied slots changed: [{string.Join(",", b.Keys.Order())}] -> [{string.Join(",", a.Keys.Order())}]");
        foreach (var (k, c) in b)
            // Warnings are left out: the DS3 reader adds "file is not named DS30000.sl2" for any other file name (observed).
            if (a.TryGetValue(k, out var c2) && Json(c with { Warnings = [] }) != Json(c2 with { Warnings = [] })) p.Add($"slot {k} reads differently after the write");
        return p;
    }

    /// <summary>
    /// Container check written here from the BND4 layout in docs/research/save-*.md (no reader or writer code): u32 entry count
    /// at 0x0C, 0x20-byte entry headers from 0x40 (+0x08 i64 size, +0x10 u32 data offset, +0x14 u32 UTF-16 name offset); each
    /// entry starts with MD5(rest of the entry). Checks: same length, valid MD5s, every byte outside the changed entries
    /// identical, the changed set equals ChangedEntries and lies within <paramref name="allowed"/>.
    /// </summary>
    static List<string> ContainerCheck(string inputPath, string outputPath, IReadOnlyList<string> changedEntries, IReadOnlySet<string> allowed)
    {
        var p = new List<string>();
        byte[] a = File.ReadAllBytes(inputPath), b = File.ReadAllBytes(outputPath);
        if (a.Length != b.Length) { p.Add($"length {a.Length} -> {b.Length}"); return p; }
        if (!b.AsSpan(0, 4).SequenceEqual("BND4"u8)) { p.Add("output is not BND4"); return p; }
        int n = BitConverter.ToInt32(b, 0x0C);
        var mask = new bool[b.Length];
        var differ = new List<string>();
        for (int i = 0; i < n; i++)
        {
            int h = 0x40 + 0x20 * i;
            long size = BitConverter.ToInt64(b, h + 8);
            int off = BitConverter.ToInt32(b, h + 0x10), nameOff = BitConverter.ToInt32(b, h + 0x14);
            int e = nameOff; while (b[e] != 0 || b[e + 1] != 0) e += 2;
            string name = Encoding.Unicode.GetString(b, nameOff, e - nameOff);
            var blob = b.AsSpan(off, (int)size);
            if (!MD5.HashData(blob[16..]).AsSpan().SequenceEqual(blob[..16])) p.Add($"{name}: MD5 invalid");
            if (!a.AsSpan(off, (int)size).SequenceEqual(blob)) differ.Add(name);
            for (int k = off; k < off + size; k++) mask[k] = true;
        }
        for (int k = 0; k < b.Length; k++)
            if (!mask[k] && a[k] != b[k]) { p.Add($"byte 0x{k:X} outside every entry changed"); break; }
        if (!differ.Order().SequenceEqual(changedEntries.Order())) p.Add($"entries that differ [{string.Join(",", differ)}] != ChangedEntries [{string.Join(",", changedEntries)}]");
        foreach (var d in differ) if (!allowed.Contains(d)) p.Add($"entry {d} changed but should not");
        return p;
    }

    static IReadOnlySet<string> AllowedEntries(Game g, int slot) => g switch
    {
        Game.Dsr => new HashSet<string> { $"USER_DATA{slot - 1:000}", "USER_DATA010" },
        Game.Ds2 => new HashSet<string> { $"USER_DATA{slot:000}", "USER_DATA000", "USER_DATA022" },
        _ => new HashSet<string> { $"USER_DATA{slot:000}", "USER_DATA010" },
    };

    static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    [SavesFact]
    public void EveryCharacterToEveryOtherGameAndBack()
    {
        Directory.CreateDirectory(InDir);
        var shaBefore = Files.ToDictionary(f => f.File, f => Sha(Save(f.File)));
        // Copies of the real saves are the writers' inputs; the originals are never handed to a writer.
        var copy = new Dictionary<string, string>();
        foreach (var f in Files)
        {
            var dst = Path.Combine(InDir, f.File);
            File.Copy(Save(f.File), dst, overwrite: true);
            Assert.Equal(shaBefore[f.File], Sha(dst));
            copy[f.Label] = dst;
        }

        var outcomes = new List<Outcome>();
        foreach (var src in Files)
        {
            var srcChars = MigrationSaves.Read(src.Game, copy[src.Label]);
            foreach (var c in srcChars)
                foreach (var tgt in Files.Where(t => t.Game != src.Game))
                {
                    var o = Run(src, c, tgt, copy);
                    outcomes.Add(o);
                    PruneOutputs(Path.Combine(Root, o.OutputFile), Path.Combine(Root, o.BackFile));
                    output.WriteLine($"{(o.Pass ? "PASS" : "FAIL")} {o.Source}-{o.SourceSlot} ({o.SourceName}) -> {o.Target} slot {o.TargetSlot}: " +
                        $"written {o.ItemsWritten}, vaulted {o.ItemsVaulted}, lossy {o.Lossy.Count}{(o.Problems.Count > 0 ? " | " + string.Join(" | ", o.Problems) : "")}");
                }
        }

        File.WriteAllText(Path.Combine(OutDir, "results.json"), JsonSerializer.Serialize(outcomes, new JsonSerializerOptions { WriteIndented = true }));
        foreach (var f in Files) Assert.Equal(shaBefore[f.File], Sha(Save(f.File)));
        foreach (var f in Files) Assert.Equal(shaBefore[f.File], Sha(copy[f.Label]));   // writers never write their input

        // DS2 slot 4 (all stats 1, an edited character) is refused at import, as in milestone 1: that is the expected outcome.
        var unexpected = outcomes.Where(o => !o.Pass && !(o.Source == "ds2" && o.SourceSlot == 4 && !o.ImportOk)).ToList();
        Assert.True(unexpected.Count == 0, string.Join("\n", unexpected.Select(o => $"{o.Source}-{o.SourceSlot} -> {o.Target}: {string.Join(" | ", o.Problems)}")));
    }

    /// <summary>
    /// A -> B -> C -> A through all three games (DS3 = BonfireCollection.sl2 copy, mods on), each step written, re-read and
    /// read back. The character must come home exactly as it left. Outputs: scratch/migrations/chain/.
    /// </summary>
    [SavesFact]
    public void EveryCharacterThroughAllThreeGamesAndHome()
    {
        var dir = Path.Combine(OutDir, "chain");
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(InDir);
        var copy = new Dictionary<string, string>();
        foreach (var f in Files)
        {
            var dst = Path.Combine(InDir, f.File);
            if (!File.Exists(dst) || Sha(dst) != Sha(Save(f.File))) File.Copy(Save(f.File), dst, overwrite: true);
            copy[f.Label] = dst;
        }
        var byGame = new Dictionary<Game, SaveFile> { [Game.Dsr] = Files[0], [Game.Ds2] = Files[1], [Game.Ds3] = Files[3] };
        var failures = new List<string>();
        int runs = 0;
        foreach (var src in Files)
            foreach (var c in MigrationSaves.Read(src.Game, copy[src.Label]))
            {
                var m = M;
                LauncherCharacter ch;
                try { ch = m.Import(c, src.Game, MigrationSaves.StartingClass(src.Game, copy[src.Label], c.Slot)!); }
                catch (MigrationRefusedException) { continue; }
                runs++;
                var route = src.Game switch
                {
                    Game.Dsr => new[] { Game.Ds3, Game.Ds2 },
                    Game.Ds2 => new[] { Game.Dsr, Game.Ds3 },
                    _ => new[] { Game.Ds2, Game.Dsr },
                };
                string tag = $"{src.Label}-{c.Slot}";
                try
                {
                    foreach (var g in route)
                    {
                        var t = byGame[g];
                        var existing = MigrationSaves.Read(g, copy[t.Label]).Single(x => x.Slot == t.TargetSlot);
                        var (plan, rep) = m.Plan(ch, g, t.TargetSlot, existing, new MigrationOptions { TargetClass = MigrationSaves.StartingClass(g, copy[t.Label], t.TargetSlot) });
                        if (!rep.Ok) throw new InvalidOperationException($"plan {g}: {string.Join("; ", rep.Problems)}");
                        var outPath = Path.Combine(dir, $"{tag}-via-{t.Label}.sl2");
                        if (File.Exists(outPath)) File.Delete(outPath);
                        var wr = Writer(g).Write(copy[t.Label], outPath, plan);
                        if (!wr.Ok) throw new InvalidOperationException($"write {g}: {string.Join("; ", wr.Problems)}");
                        var after = MigrationSaves.Read(g, outPath).Single(x => x.Slot == t.TargetSlot);
                        var vp = VerifyAgainstPlan(plan, existing, after);
                        if (vp.Count > 0) throw new InvalidOperationException($"verify {g}: {string.Join("; ", vp)}");
                        var rb = m.ReadBackDetailed(rep.Committed!, g, after);
                        if (rb.Problems.Count > 0 || rb.Changed) throw new InvalidOperationException($"readback {g}: {string.Join("; ", rb.Problems.Concat(rb.Notes))}");
                        ch = rb.Character;
                    }
                    var (back, rep2) = m.Plan(ch, src.Game, c.Slot, c);
                    if (!rep2.Ok || rep2.Vaulted.Count > 0 || rep2.Lossy.Count > 0)
                        throw new InvalidOperationException($"home plan: {string.Join("; ", rep2.Problems.Concat(rep2.Vaulted.Select(v => "vaulted " + v.Key)).Concat(rep2.Lossy.Select(l => l.ToString())))}");
                    var homePath = Path.Combine(dir, $"{tag}-home.sl2");
                    if (File.Exists(homePath)) File.Delete(homePath);
                    var wr2 = Writer(src.Game).Write(copy[src.Label], homePath, back);
                    if (!wr2.Ok) throw new InvalidOperationException($"home write: {string.Join("; ", wr2.Problems)}");
                    var home = MigrationSaves.Read(src.Game, homePath).Single(x => x.Slot == c.Slot);
                    var rt = CompareCharacters(c, home);
                    if (rt.Count > 0) throw new InvalidOperationException($"home: {string.Join("; ", rt)}");
                    bool identical = File.ReadAllBytes(homePath).AsSpan().SequenceEqual(File.ReadAllBytes(copy[src.Label]));
                    output.WriteLine($"PASS {tag} ({c.Name}) {src.Game} -> {route[0]} -> {route[1]} -> {src.Game}; home file byte-identical to the input: {identical}");
                }
                catch (InvalidOperationException ex)
                {
                    failures.Add($"{tag} ({c.Name}): {ex.Message}");
                    output.WriteLine($"FAIL {tag} ({c.Name}): {ex.Message}");
                }
                PruneOutputs(Directory.GetFiles(dir, $"{tag}-*.sl2"));
            }
        Assert.Equal(14, runs);
        Assert.True(failures.Count == 0, string.Join("\n", failures));
        foreach (var f in Files) Assert.Equal(Sha(Save(f.File)), Sha(copy[f.Label]));
    }

    /// <summary>
    /// MIKEBTC (Michael confirmed SL 25, Battle Axe +3 in game) goes to DS3 (BonfireCollection copy), "plays" there (a second
    /// write to the DS3 output stands in for the game: +1 STR and SL, 5000 souls, Battle Axe +2 -> +3), is read back and goes
    /// home to DSR. Expected (one launcher point = one native point; level by fraction of the maximum, docs/migration.md 2):
    /// STR +1, SL 26, souls 5000, Battle Axe +3/10 -> round(3 x 15 / 10) = +5/15; everything else exactly as before.
    /// </summary>
    [SavesFact]
    public void MikebtcPlaysInDs3AndBringsTheProgressHome()
    {
        var dir = Path.Combine(OutDir, "progress");
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(InDir);
        string dsrIn = Path.Combine(InDir, "DRAKS0005.sl2"), ds3In = Path.Combine(InDir, "BonfireCollection.sl2");
        foreach (var (f, d) in new[] { ("DRAKS0005.sl2", dsrIn), ("BonfireCollection.sl2", ds3In) })
            if (!File.Exists(d) || Sha(d) != Sha(Save(f))) File.Copy(Save(f), d, overwrite: true);
        string p1 = Path.Combine(dir, "dsr-4-to-ds3bc.sl2"), p2 = Path.Combine(dir, "dsr-4-to-ds3bc-played.sl2"), p3 = Path.Combine(dir, "dsr-4-home-after-ds3.sl2");
        foreach (var x in new[] { p1, p2, p3 }) if (File.Exists(x)) File.Delete(x);

        var m = M;
        var mike = MigrationSaves.Read(Game.Dsr, dsrIn).Single(c => c.Slot == 4);
        var ch = m.Import(mike, Game.Dsr, MigrationSaves.StartingClass(Game.Dsr, dsrIn, 4)!);
        var existing = MigrationSaves.Read(Game.Ds3, ds3In).Single(c => c.Slot == 2);
        var (plan, rep) = m.Plan(ch, Game.Ds3, 2, existing, new MigrationOptions { TargetClass = MigrationSaves.StartingClass(Game.Ds3, ds3In, 2) });
        Assert.True(rep.Ok, string.Join("; ", rep.Problems));
        var w1 = new Ds3SaveWriter().Write(ds3In, p1, plan);
        Assert.True(w1.Ok, string.Join("; ", w1.Problems));

        // "Play": STR +1 (SL +1), 5000 souls, the Battle Axe one level up, the same equipment.
        int str3 = StatTranslator.StatNames(Game.Ds3).ToList().IndexOf("STR");
        var st = plan.Stats!.ToArray(); st[str3]++;
        int axe = plan.Items!.ToList().FindIndex(i => i.CanonicalKey == "battle-axe");
        Assert.True(axe >= 0);
        var items = plan.Items!.ToList();
        items[axe] = items[axe] with { Id = items[axe].Id + 1, Upgrade = items[axe].Upgrade + 1 };
        var played = plan with { Stats = st, SoulLevel = plan.SoulLevel + 1, Souls = 5000, Items = items, MakeLastPlayed = false };
        var w2 = new Ds3SaveWriter().Write(p1, p2, played);
        Assert.True(w2.Ok, string.Join("; ", w2.Problems));

        var after = MigrationSaves.Read(Game.Ds3, p2).Single(c => c.Slot == 2);
        Assert.Empty(VerifyAgainstPlan(played, existing, after));
        var rb = m.ReadBackDetailed(rep.Committed!, Game.Ds3, after);
        Assert.Empty(rb.Problems);
        Assert.True(rb.Changed);
        output.WriteLine("read-back notes: " + string.Join(" | ", rb.Notes));

        var (back, rep2) = m.Plan(rb.Character, Game.Dsr, 4, mike);
        Assert.True(rep2.Ok, string.Join("; ", rep2.Problems));
        Assert.Empty(rep2.Vaulted);
        output.WriteLine("home lossy: " + string.Join(" | ", rep2.Lossy));
        var w3 = new DsrSaveWriter().Write(dsrIn, p3, back);
        Assert.True(w3.Ok, string.Join("; ", w3.Problems));
        var home = MigrationSaves.Read(Game.Dsr, p3).Single(c => c.Slot == 4);

        int strR = StatTranslator.StatNames(Game.Dsr).ToList().IndexOf("STR");
        var want = StatTranslator.StatsOf(mike); want[strR]++;
        Assert.Equal(want, StatTranslator.StatsOf(home));
        Assert.Equal(mike.SoulLevel + 1, home.SoulLevel);
        Assert.Equal(5000, home.Souls);
        var axeBefore = mike.Inventory.Single(i => i.Id - i.Id % 1000 == 701000 && !i.InStorage);
        var axeHome = home.Inventory.Single(i => i.Id - i.Id % 1000 == 701000 && !i.InStorage);
        Assert.Equal(3, axeBefore.Upgrade);
        Assert.Equal(5, axeHome.Upgrade);
        // Everything else comes home unchanged.
        static List<string> Rest(GameCharacter c) => Held(c).Where(x => !x.StartsWith("Weapon:7010", StringComparison.Ordinal)).ToList();
        Assert.Equal(Rest(mike), Rest(home));
        Assert.Equal(Eq(mike.Equipped).Replace(axeBefore.Id.ToString(), "AXE"), Eq(home.Equipped).Replace(axeHome.Id.ToString(), "AXE"));
        Assert.Equal(Sha(Save("DRAKS0005.sl2")), Sha(dsrIn));
    }

    Outcome Run(SaveFile src, GameCharacter c, SaveFile tgt, Dictionary<string, string> copy)
    {
        var o = new Outcome { Source = src.Label, SourceSlot = c.Slot, SourceName = c.Name, Target = tgt.Label, TargetSlot = tgt.TargetSlot };
        var outPath = Path.Combine(OutDir, $"{src.Label}-{c.Slot}-to-{tgt.Label}.sl2");
        var backPath = Path.Combine(OutDir, $"{src.Label}-{c.Slot}-to-{tgt.Label}-back.sl2");
        foreach (var p in new[] { outPath, backPath, outPath + ".rejected", backPath + ".rejected" }) if (File.Exists(p)) File.Delete(p);
        o.OutputFile = Path.GetRelativePath(Root, outPath);
        o.BackFile = Path.GetRelativePath(Root, backPath);
        var m = M;
        try
        {
            // ---- import
            var cls = MigrationSaves.StartingClass(src.Game, copy[src.Label], c.Slot);
            LauncherCharacter ch;
            try { ch = m.Import(c, src.Game, cls!); o.ImportOk = true; }
            catch (MigrationRefusedException ex) { o.Problems.Add("import refused: " + ex.Message); return o; }

            // ---- plan into the target's throwaway slot
            var tgtChars = MigrationSaves.Read(tgt.Game, copy[tgt.Label]);
            var existing = tgtChars.Single(x => x.Slot == tgt.TargetSlot);
            var tcls = MigrationSaves.StartingClass(tgt.Game, copy[tgt.Label], tgt.TargetSlot);
            // DS30000.sl2 is the vanilla game: the DS3 writer refuses Bonfire Collection rows there, so mod items are vaulted.
            bool mods = tgt.Label != "ds3";
            var (plan, rep) = m.Plan(ch, tgt.Game, tgt.TargetSlot, existing,
                new MigrationOptions { TargetClass = tcls, MakeLastPlayed = true, AllowModItems = mods });
            o.Lossy = rep.Lossy.Select(l => l.ToString()).ToList();
            o.NeedsInGameCheck = rep.NeedsInGameCheck.ToList();
            o.Vaulted = rep.Vaulted.Select(v => $"{v.Key}: {v.Reason}").ToList();
            o.ItemsWritten = rep.Written.Count;
            o.ItemsVaulted = rep.Vaulted.Count;
            o.ItemsKept = rep.Kept.Count;
            o.ItemsConverted = rep.Converted.Count;
            o.SoulsAdded = rep.SoulsAdded;
            string CatOf(string key) => Catalog[key] is { } it ? ItemCatalog.CategoryToken(it.Category) : "unknown";
            var conv = rep.Converted.Select(v => v.Uid).ToHashSet();
            foreach (var e in ch.Inventory)
            {
                var d = rep.Written.ContainsKey(e.Uid) || conv.Contains(e.Uid) ? o.WrittenByCategory : o.VaultedByCategory;
                d[CatOf(e.Key)] = d.GetValueOrDefault(CatOf(e.Key)) + 1;
            }
            o.Notes.AddRange(rep.Notes);
            if (!rep.Ok) { o.Problems.AddRange(rep.Problems.Select(p => "plan: " + p)); return o; }
            // Every canonical item of the master is either written or vaulted (none silently dropped).
            if (rep.Written.Count + rep.Vaulted.Count != ch.Inventory.Count)
            { o.Problems.Add($"plan: {ch.Inventory.Count} master items but {rep.Written.Count} written + {rep.Vaulted.Count} vaulted"); return o; }
            o.ForwardPlanOk = true;
            o.ForwardStats = $"SL {plan.SoulLevel} [{string.Join(" ", plan.Stats ?? [])}] souls {plan.Souls}";
            o.Displaced = rep.Committed!.Vault(tgt.Game).Displaced.Count;

            // ---- write the target copy
            var wr = Writer(tgt.Game).Write(copy[tgt.Label], outPath, plan);
            o.WriterWarnings.AddRange(wr.Warnings);
            o.ChangedEntries = wr.ChangedEntries.ToList();
            if (!wr.Ok) { o.Problems.AddRange(wr.Problems.Select(p => "write: " + p)); return o; }
            o.ForwardWriteOk = true;
            var cc = ContainerCheck(copy[tgt.Label], outPath, wr.ChangedEntries, AllowedEntries(tgt.Game, tgt.TargetSlot));
            if (cc.Count > 0) { o.Problems.AddRange(cc.Select(p => "container: " + p)); return o; }

            // ---- re-read and compare with the plan
            var afterAll = MigrationSaves.Read(tgt.Game, outPath);
            var after = afterAll.SingleOrDefault(x => x.Slot == tgt.TargetSlot);
            if (after == null) { o.Problems.Add("re-read: target slot missing"); return o; }
            var vp = VerifyAgainstPlan(plan, existing, after);
            vp.AddRange(OtherSlotsUnchanged(tgtChars, afterAll, tgt.TargetSlot));
            if (vp.Count > 0) { o.Problems.AddRange(vp.Select(p => "verify: " + p)); return o; }
            o.ForwardVerifyOk = true;

            // ---- read the written slot back into the master
            var rb = m.ReadBackDetailed(rep.Committed!, tgt.Game, after);
            if (rb.Problems.Count > 0) { o.Problems.AddRange(rb.Problems.Select(p => "readback: " + p)); return o; }
            if (rb.Changed) o.Notes.Add("read-back of the untouched written slot reported changes: " + string.Join("; ", rb.Notes));
            o.ReadBackOk = !rb.Changed;
            if (rb.Changed) { o.Problems.Add("readback: an untouched slot read back as changed: " + string.Join("; ", rb.Notes.Take(5))); return o; }

            // ---- back into the source slot of a copy of the source save
            var (back, rep2) = m.Plan(rb.Character, src.Game, c.Slot, c, new MigrationOptions { MakeLastPlayed = false });
            if (!rep2.Ok) { o.Problems.AddRange(rep2.Problems.Select(p => "back plan: " + p)); return o; }
            if (rep2.Vaulted.Count > 0) o.Problems.Add("back plan: still vaulted at home: " + string.Join("; ", rep2.Vaulted.Select(v => v.Key)));
            if (rep2.Lossy.Count > 0) o.Problems.Add("back plan: lossy at home: " + string.Join("; ", rep2.Lossy));
            o.BackPlanOk = rep2.Vaulted.Count == 0 && rep2.Lossy.Count == 0;
            var wr2 = Writer(src.Game).Write(copy[src.Label], backPath, back);
            o.BackChangedEntries = wr2.ChangedEntries.ToList();
            if (!wr2.Ok) { o.Problems.AddRange(wr2.Problems.Select(p => "back write: " + p)); return o; }
            o.BackWriteOk = true;
            var cc2 = ContainerCheck(copy[src.Label], backPath, wr2.ChangedEntries, AllowedEntries(src.Game, c.Slot));
            if (cc2.Count > 0) { o.Problems.AddRange(cc2.Select(p => "back container: " + p)); return o; }
            var homeAll = MigrationSaves.Read(src.Game, backPath);
            var home = homeAll.Single(x => x.Slot == c.Slot);
            var rt = CompareCharacters(c, home);
            rt.AddRange(VerifyAgainstPlan(back, c, home));
            rt.AddRange(OtherSlotsUnchanged(MigrationSaves.Read(src.Game, copy[src.Label]), homeAll, c.Slot));
            // The vault keeps the target slot's displaced gear and nothing of the master is left behind in another vault.
            var committed = rep2.Committed!;
            if (committed.Vault(src.Game).Held.Count > 0) rt.Add($"vault: {committed.Vault(src.Game).Held.Count} entries still held for {src.Game}");
            if (rt.Count > 0) { o.Problems.AddRange(rt.Select(p => "round trip: " + p)); return o; }
            o.RoundTripOk = true;
            o.BackFileByteIdentical = File.ReadAllBytes(backPath).AsSpan().SequenceEqual(File.ReadAllBytes(copy[src.Label]));
            o.Pass = o.BackPlanOk;
        }
        catch (Exception ex)
        {
            o.Problems.Add($"exception: {ex.GetType().Name}: {ex.Message}");
        }
        return o;
    }
}
