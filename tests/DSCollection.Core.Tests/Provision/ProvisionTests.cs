using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DSCollection.Core.Games;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;
using Xunit.Abstractions;
using static DSCollection.Core.Tests.Migration.TestData;
using SavesFact = DSCollection.Core.Tests.Migration.SavesFactAttribute;

namespace DSCollection.Core.Tests.Provision;

/// <summary>
/// Slot provisioning (docs/research/provision.md) on COPIES of Michael's real saves (data/saves is never written; SHA-256
/// checked before and after): every empty slot of every save is provisioned from a template the game wrote, re-read and
/// checked; then the master is written into the new slot, read back, and written home, where the file must be
/// byte-identical to the original save. Outputs: scratch/provision/ (results.json lists every run and the world state each
/// new slot starts with). Skipped when data/saves is absent.
/// </summary>
public class ProvisionSaveTests(ITestOutputHelper output)
{
    static string OutDir => Path.Combine(RepoRoot, "scratch", "provision");
    static string InDir => Path.Combine(OutDir, "inputs");

    /// <summary>Templates: DSR HAVAL (slot 5, 11 s, Asylum cell), DS2 "test" (slot 3, 10:55, Things Betwixt), DS3 MP (slot 2, 3:40; a copy for restores).</summary>
    static readonly (Game Game, string File, int TemplateSlot)[] Saves =
    [
        (Game.Dsr, "DRAKS0005.sl2", 5),
        (Game.Ds2, "DS2SOFS0000.sl2", 3),
        (Game.Ds3, "DS30000.sl2", 2),
        (Game.Ds3, "BonfireCollection.sl2", 2),
    ];

    static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    static Dictionary<string, string> CopyInputs()
    {
        Directory.CreateDirectory(InDir);
        var copy = new Dictionary<string, string>();
        foreach (var (_, f, _) in Saves)
        {
            var dst = Path.Combine(InDir, f);
            if (!File.Exists(dst) || Sha(dst) != Sha(Save(f))) File.Copy(Save(f), dst, overwrite: true);
            copy[f] = dst;
        }
        return copy;
    }

    static Dictionary<string, string> ShaOfReal() => Saves.ToDictionary(s => s.File, s => Sha(Save(s.File)));

    static string Fresh(string path)
    {
        foreach (var p in new[] { path, path + ".rejected" }) if (File.Exists(p)) File.Delete(p);
        return path;
    }

    static IReadOnlySet<string> Allowed(Game g, int slot) => NewSlotWriter.AllowedEntries(g, slot);

    /// <summary>
    /// Independent container check (written from the BND4 layout, no Core code): same length, every MD5 valid, every byte
    /// outside the changed entries identical, the changed entries within <paramref name="allowed"/>. Returns the changed names.
    /// </summary>
    static List<string> ContainerCheck(string inputPath, string outputPath, IReadOnlySet<string> allowed, List<string> problems)
    {
        byte[] a = File.ReadAllBytes(inputPath), b = File.ReadAllBytes(outputPath);
        var changed = new List<string>();
        if (a.Length != b.Length) { problems.Add($"length {a.Length} -> {b.Length}"); return changed; }
        int n = BitConverter.ToInt32(b, 0x0C);
        var mask = new bool[b.Length];
        for (int i = 0; i < n; i++)
        {
            int h = 0x40 + 0x20 * i;
            long size = BitConverter.ToInt64(b, h + 8);
            int off = BitConverter.ToInt32(b, h + 0x10), nameOff = BitConverter.ToInt32(b, h + 0x14);
            int e = nameOff; while (b[e] != 0 || b[e + 1] != 0) e += 2;
            string name = Encoding.Unicode.GetString(b, nameOff, e - nameOff);
            var blob = b.AsSpan(off, (int)size);
            if (!MD5.HashData(blob[16..]).AsSpan().SequenceEqual(blob[..16])) problems.Add($"{name}: MD5 invalid");
            if (!a.AsSpan(off, (int)size).SequenceEqual(blob)) changed.Add(name);
            for (int k = off; k < off + size; k++) mask[k] = true;
        }
        for (int k = 0; k < b.Length; k++) if (!mask[k] && a[k] != b[k]) { problems.Add($"byte 0x{k:X} outside every entry changed"); break; }
        foreach (var d in changed) if (!allowed.Contains(d)) problems.Add($"entry {d} changed but should not");
        return changed;
    }

    static string Json(GameCharacter c) => JsonSerializer.Serialize(c with { Warnings = [] });

    static List<string> OthersUnchanged(IReadOnlyList<GameCharacter> before, IReadOnlyList<GameCharacter> after, int slot)
    {
        var p = new List<string>();
        var b = before.Where(c => c.Slot != slot).Select(Json).ToList();
        var a = after.Where(c => c.Slot != slot).Select(Json).ToList();
        if (!b.SequenceEqual(a)) p.Add($"other characters differ ({b.Count} before, {a.Count} after)");
        return p;
    }

    static string ItemSig(ItemCategory c, int id, int q, int u, string? inf) => $"{c}:{id}x{q}+{u}{(string.IsNullOrEmpty(inf) ? "" : "/" + inf.ToLowerInvariant())}";

    static List<string> VerifyAgainstPlan(WritePlan plan, GameCharacter after)
    {
        var p = new List<string>();
        if (plan.Name != null && plan.Name != after.Name) p.Add($"name: planned '{plan.Name}', read '{after.Name}'");
        if (plan.Stats != null && !plan.Stats.SequenceEqual(StatTranslator.StatsOf(after))) p.Add("stats differ from the plan");
        if (plan.SoulLevel is int sl && sl != after.SoulLevel) p.Add($"SL: planned {sl}, read {after.SoulLevel}");
        if (plan.Souls is long s && s != after.Souls) p.Add($"souls: planned {s}, read {after.Souls}");
        if (plan.Items != null)
        {
            var want = plan.Items.Select(i => ItemSig(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion)).Order(StringComparer.Ordinal).ToList();
            var got = after.Inventory.Where(i => !i.InStorage).Select(i => ItemSig(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion)).Order(StringComparer.Ordinal).ToList();
            if (!want.SequenceEqual(got)) p.Add($"inventory: planned {want.Count}, read {got.Count}");
        }
        return p;
    }

    /// <summary>One provisioned slot, for results.json and docs/research/provision.md.</summary>
    public sealed class SlotRun
    {
        public string Save { get; set; } = "";
        public int Slot { get; set; }
        public bool Ok { get; set; }
        public bool ContinueReady { get; set; }
        public List<string> ChangedEntries { get; set; } = [];
        public SlotWorldState? StartsWith { get; set; }
        public List<string> Problems { get; set; } = [];
        public List<string> Warnings { get; set; } = [];
    }

    /// <summary>One master written into a new slot and home again.</summary>
    public sealed class MasterRun
    {
        public string Master { get; set; } = "";
        public string Target { get; set; } = "";
        public int Slot { get; set; }
        public bool Ok { get; set; }
        public bool MakeLastPlayed { get; set; }
        public string Plan { get; set; } = "";
        public int Written { get; set; }
        public int Vaulted { get; set; }
        public int Displaced { get; set; }
        public List<string> ChangedEntries { get; set; } = [];
        public bool ReadBackUnchanged { get; set; }
        public bool HomeByteIdentical { get; set; }
        public List<string> Problems { get; set; } = [];
    }

    [SavesFact]
    public void Every_empty_slot_of_every_save_takes_a_provisioned_slot()
    {
        var real = ShaOfReal();
        var copy = CopyInputs();
        var dir = Path.Combine(OutDir, "slots");
        Directory.CreateDirectory(dir);
        var runs = new List<SlotRun>();
        var failures = new List<string>();
        foreach (var (game, file, tslot) in Saves)
        {
            var prov = SlotProvisioners.For(game);
            var template = prov.Capture(copy[file], tslot);
            var before = MigrationSaves.Read(game, copy[file]);
            var empty = prov.EmptySlots(copy[file]);
            Assert.Equal(game switch { Game.Dsr => [6, 7, 8, 9, 10], Game.Ds2 => [5, 6, 7, 8, 9, 10], _ => new[] { 3, 4, 5, 6, 7, 8, 9 } }, empty.Order());
            foreach (int d in empty)
            {
                string outPath = Fresh(Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(file)}-slot{d}.sl2"));
                var r = prov.Provision(copy[file], outPath, template, d);
                var run = new SlotRun { Save = file, Slot = d, Ok = r.Ok, ContinueReady = r.ContinueReady, ChangedEntries = r.ChangedEntries.ToList(), StartsWith = r.StartsWith, Problems = r.Problems.ToList(), Warnings = r.Warnings.ToList() };
                runs.Add(run);
                if (!r.Ok) { failures.Add($"{file} slot {d}: {string.Join(" | ", r.Problems)}"); continue; }
                var p = new List<string>();
                var changed = ContainerCheck(copy[file], outPath, Allowed(game, d), p);
                if (!changed.Order().SequenceEqual(r.ChangedEntries.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase))
                    p.Add($"changed entries [{string.Join(",", changed)}] != reported [{string.Join(",", r.ChangedEntries)}]");
                var after = MigrationSaves.Read(game, outPath);
                p.AddRange(OthersUnchanged(before, after, d));
                var ch = after.SingleOrDefault(c => c.Slot == d);
                if (ch == null) p.Add("new slot does not read");
                else
                {
                    var src = before.Single(c => c.Slot == tslot);
                    // The new slot is the template character; DS2 resets the play time (it exists only in the Data List record).
                    var want = game == Game.Ds2 ? src with { Slot = d, PlayTimeSeconds = 0 } : src with { Slot = d };
                    if (Json(want) != Json(ch)) p.Add("new slot does not read as the template character");
                    if (MigrationSaves.StartingClass(game, outPath, d) != MigrationSaves.StartingClass(game, copy[file], tslot)) p.Add("class differs from the template's");
                }
                if (game == Game.Dsr) Assert.Equal(d == 6, r.ContinueReady);
                if (p.Count > 0) { run.Problems.AddRange(p); failures.Add($"{file} slot {d}: {string.Join(" | ", p)}"); }
                output.WriteLine($"{(p.Count == 0 ? "PASS" : "FAIL")} {file} slot {d}: {r.StartsWith}; continue ready {r.ContinueReady}");
                // Disk space: keep the first new slot of each save as an example, delete the rest once checked.
                if (p.Count == 0 && d != empty[0]) File.Delete(outPath);
            }
        }
        File.WriteAllText(Path.Combine(OutDir, "slots.json"), JsonSerializer.Serialize(runs, new JsonSerializerOptions { WriteIndented = true }));
        Assert.Equal(25, runs.Count);
        Assert.True(failures.Count == 0, string.Join("\n", failures));
        foreach (var (_, f, _) in Saves) { Assert.Equal(real[f], Sha(Save(f))); Assert.Equal(real[f], Sha(copy[f])); }
    }

    /// <summary>
    /// The decision's flow (DS3 is home): every importable DS3 character (both DS3 files) is written into every empty DSR and
    /// DS2 slot, read back, and written home into a copy of its DS3 save, which must come out byte-identical. DS3 restores
    /// (for completeness): DSR MIKEBTC and DS2 MIKE into every empty slot of both DS3 files, and home again.
    /// </summary>
    [SavesFact]
    public void Master_goes_into_every_new_slot_and_comes_home_byte_identical()
    {
        var real = ShaOfReal();
        var copy = CopyInputs();
        var dir = Path.Combine(OutDir, "masters");
        Directory.CreateDirectory(dir);
        var m = M;
        var nsw = new NewSlotWriter(m);
        var templates = Saves.ToDictionary(s => s.File, s => SlotProvisioners.For(s.Game).Capture(copy[s.File], s.TemplateSlot));
        var runs = new List<MasterRun>();
        var failures = new List<string>();

        var jobs = new List<(Game SrcGame, string SrcFile, GameCharacter Src, Game Target, string TargetFile)>();
        foreach (var f in new[] { "DS30000.sl2", "BonfireCollection.sl2" })
            foreach (var c in MigrationSaves.Read(Game.Ds3, copy[f]))
            {
                jobs.Add((Game.Ds3, f, c, Game.Dsr, "DRAKS0005.sl2"));
                jobs.Add((Game.Ds3, f, c, Game.Ds2, "DS2SOFS0000.sl2"));
            }
        var mikebtc = MigrationSaves.Read(Game.Dsr, copy["DRAKS0005.sl2"]).Single(c => c.Slot == 4);
        var mike = MigrationSaves.Read(Game.Ds2, copy["DS2SOFS0000.sl2"]).Single(c => c.Slot == 1);
        foreach (var f in new[] { "DS30000.sl2", "BonfireCollection.sl2" })
        {
            jobs.Add((Game.Dsr, "DRAKS0005.sl2", mikebtc, Game.Ds3, f));
            jobs.Add((Game.Ds2, "DS2SOFS0000.sl2", mike, Game.Ds3, f));
        }

        foreach (var (srcGame, srcFile, src, target, targetFile) in jobs)
        {
            var prov = SlotProvisioners.For(target);
            var empties = prov.EmptySlots(copy[targetFile]);
            foreach (int d in empties)
            {
                string tag = $"{Path.GetFileNameWithoutExtension(srcFile)}-{src.Slot}-to-{Path.GetFileNameWithoutExtension(targetFile)}-{d}";
                var run = new MasterRun { Master = $"{srcFile} slot {src.Slot} {src.Name}", Target = targetFile, Slot = d };
                runs.Add(run);
                try
                {
                    var master = m.Import(src, srcGame, MigrationSaves.StartingClass(srcGame, copy[srcFile], src.Slot)!);
                    bool vanillaDs3 = target == Game.Ds3 && targetFile == "DS30000.sl2";
                    var opt = new NewSlotOptions
                    {
                        Slot = d,
                        AllowDs3Restore = target == Game.Ds3,
                        Migration = new MigrationOptions { MakeLastPlayed = true, AllowModItems = !vanillaDs3 },
                    };
                    string outPath = Fresh(Path.Combine(dir, tag + ".sl2"));
                    var r = nsw.Write(master, target, copy[targetFile], templates[targetFile], outPath, opt);
                    if (!r.Ok) throw new InvalidOperationException("new-slot write: " + string.Join(" | ", r.Problems));
                    Assert.Equal(d, r.Slot);
                    run.MakeLastPlayed = r.Plan!.MakeLastPlayed;
                    run.Plan = $"SL {r.Plan.SoulLevel} [{string.Join(" ", r.Plan.Stats ?? [])}] souls {r.Plan.Souls}";
                    run.Written = r.Report!.Written.Count;
                    run.Vaulted = r.Report.Vaulted.Count;
                    run.Displaced = r.Committed!.Vault(target).Displaced.Count;
                    var p = new List<string>();
                    run.ChangedEntries = ContainerCheck(copy[targetFile], outPath, Allowed(target, d), p);
                    var before = MigrationSaves.Read(target, copy[targetFile]);
                    var afterAll = MigrationSaves.Read(target, outPath);
                    p.AddRange(OthersUnchanged(before, afterAll, d));
                    var after = afterAll.Single(c => c.Slot == d);
                    p.AddRange(VerifyAgainstPlan(r.Plan, after));
                    if (r.Committed.Links[target].Slot != d) p.Add("the committed master is not linked to the new slot");
                    if (p.Count > 0) throw new InvalidOperationException("verify: " + string.Join(" | ", p));

                    // Read back the untouched new slot: nothing may change.
                    var rb = m.ReadBackDetailed(r.Committed, target, after);
                    if (rb.Problems.Count > 0 || rb.Changed) throw new InvalidOperationException("read-back: " + string.Join(" | ", rb.Problems.Concat(rb.Notes)));
                    run.ReadBackUnchanged = true;

                    // Home: into the source slot of a copy of the source save; byte-identical to the original.
                    var (back, rep2) = m.Plan(rb.Character, srcGame, src.Slot, src, new MigrationOptions { MakeLastPlayed = false });
                    if (!rep2.Ok || rep2.Vaulted.Count > 0 || rep2.Lossy.Count > 0)
                        throw new InvalidOperationException("home plan: " + string.Join(" | ", rep2.Problems.Concat(rep2.Vaulted.Select(v => "vaulted " + v.Key)).Concat(rep2.Lossy.Select(l => l.ToString()))));
                    string homePath = Fresh(Path.Combine(dir, tag + "-home.sl2"));
                    var wr2 = NewSlotWriter.DefaultWriter(srcGame).Write(copy[srcFile], homePath, back);
                    if (!wr2.Ok) throw new InvalidOperationException("home write: " + string.Join(" | ", wr2.Problems));
                    run.HomeByteIdentical = File.ReadAllBytes(homePath).AsSpan().SequenceEqual(File.ReadAllBytes(copy[srcFile]));
                    if (!run.HomeByteIdentical) throw new InvalidOperationException("home file is not byte-identical to the source save");
                    File.Delete(homePath); // identical to the input
                    // Disk space: keep one example per target (the first DS3 character / first master into the first new slot).
                    bool example = d == empties[0] && srcFile != "BonfireCollection.sl2" && (srcGame != Game.Ds3 || src.Slot == 1);
                    if (!example) File.Delete(outPath);
                    run.Ok = true;
                }
                catch (Exception ex) when (ex is InvalidOperationException or MigrationRefusedException)
                {
                    run.Problems.Add(ex.Message);
                    failures.Add($"{tag}: {ex.Message}");
                }
                output.WriteLine($"{(run.Ok ? "PASS" : "FAIL")} {tag}: {run.Plan}; written {run.Written}, vaulted {run.Vaulted}, displaced {run.Displaced}, last-played {run.MakeLastPlayed}");
            }
        }
        File.WriteAllText(Path.Combine(OutDir, "masters.json"), JsonSerializer.Serialize(runs, new JsonSerializerOptions { WriteIndented = true }));
        // 6 DS3 masters x (5 DSR + 6 DS2 slots) + 2 masters x 2 DS3 files x 7 slots.
        Assert.Equal(6 * 11 + 2 * 2 * 7, runs.Count);
        Assert.True(failures.Count == 0, string.Join("\n", failures));
        // DSR: only slot 6 (the next one after HAVAL, no gap) can be made the Continue slot.
        Assert.All(runs.Where(r => r.Target == "DRAKS0005.sl2"), r => Assert.Equal(r.Slot == 6, r.MakeLastPlayed));
        foreach (var (_, f, _) in Saves) { Assert.Equal(real[f], Sha(Save(f))); Assert.Equal(real[f], Sha(copy[f])); }
    }

    [SavesFact]
    public void Refusals_write_nothing_and_say_what_to_ask()
    {
        var real = ShaOfReal();
        var copy = CopyInputs();
        var dir = Path.Combine(OutDir, "refusals");
        Directory.CreateDirectory(dir);
        string dsr = copy["DRAKS0005.sl2"], ds2 = copy["DS2SOFS0000.sl2"], ds3 = copy["DS30000.sl2"];
        var pDsr = SlotProvisioners.For(Game.Dsr); var pDs2 = SlotProvisioners.For(Game.Ds2); var pDs3 = SlotProvisioners.For(Game.Ds3);

        // Played slots are never templates; DS2 slot 4 is a pre-creation slot.
        foreach (int s in new[] { 1, 3, 4 }) Assert.Throws<TemplateRefusedException>(() => pDsr.Capture(dsr, s));
        Assert.Throws<TemplateRefusedException>(() => pDsr.Capture(dsr, 7));           // empty
        var achilles = pDsr.Capture(dsr, 2);                                              // 96 s in the Asylum: the backup template
        Assert.Equal("Achilles", achilles.Character.Name);
        foreach (int s in new[] { 1, 2, 4 }) Assert.Throws<TemplateRefusedException>(() => pDs2.Capture(ds2, s));
        Assert.Equal([5, 2], pDsr.FindTemplates(dsr).Where(c => c.Usable).Select(c => c.Slot));
        Assert.Equal([3], pDs2.FindTemplates(ds2).Where(c => c.Usable).Select(c => c.Slot));

        var tDsr = pDsr.Capture(dsr, 5); var tDs2 = pDs2.Capture(ds2, 3); var tDs3 = pDs3.Capture(ds3, 2);

        void Refused(ProvisionResult r, string path, ProvisionAsk ask)
        {
            Assert.False(r.Ok);
            Assert.Equal(ask, r.Ask);
            if (ask != ProvisionAsk.None) Assert.False(string.IsNullOrWhiteSpace(r.AskUser));
            Assert.False(File.Exists(path));
            output.WriteLine($"refused ({r.Ask}): {string.Join(" | ", r.Problems)}{(r.AskUser != null ? " -> ask: " + r.AskUser : "")}");
        }
        string Out(string n) => Fresh(Path.Combine(dir, n));

        // Occupied targets: never another character's slot.
        string o;
        Refused(pDsr.Provision(dsr, o = Out("dsr-occupied.sl2"), tDsr, 5), o, ProvisionAsk.None);
        Refused(pDs2.Provision(ds2, o = Out("ds2-precreation.sl2"), tDs2, 4), o, ProvisionAsk.None);
        Refused(pDs3.Provision(ds3, o = Out("ds3-occupied.sl2"), tDs3, 0), o, ProvisionAsk.None);
        // No template: ask to confirm the save's own fresh slot (DSR HAVAL, DS2 "test"); DS3: create the character in DS3.
        var nt = pDsr.Provision(dsr, o = Out("dsr-none.sl2"), null);
        Refused(nt, o, ProvisionAsk.ConfirmTemplate);
        Assert.Contains("HAVAL", nt.AskUser);
        nt = pDs2.Provision(ds2, o = Out("ds2-none.sl2"), null);
        Refused(nt, o, ProvisionAsk.ConfirmTemplate);
        Assert.Contains("'test'", nt.AskUser);
        Refused(pDs3.Provision(ds3, o = Out("ds3-none.sl2"), null), o, ProvisionAsk.CreateCharacterInDs3);
        // A template of another game, or one whose part was edited.
        Refused(pDsr.Provision(dsr, o = Out("dsr-wronggame.sl2"), tDs2), o, ProvisionAsk.ReplaceTemplate);
        var tampered = tDsr with { Parts = new Dictionary<string, byte[]>(tDsr.Parts) { [DsrSlotProvisioner.PartRecord] = new byte[400] } };
        Refused(pDsr.Provision(dsr, o = Out("dsr-tampered.sl2"), tampered), o, ProvisionAsk.ReplaceTemplate);
        // The input is never the output; a missing save asks to start the game once.
        Assert.False(pDsr.Provision(dsr, dsr, tDsr).Ok);
        Refused(pDsr.Provision(Path.Combine(dir, "missing.sl2"), o = Out("dsr-missing-out.sl2"), tDsr), o, ProvisionAsk.StartGameOnce);

        // Migration layer: DS3 is home; a linked master is written in place, not copied again.
        var m = M; var nsw = new NewSlotWriter(m);
        var ds3c = MigrationSaves.Read(Game.Ds3, ds3).Single(c => c.Slot == 1);
        var master = m.Import(ds3c, Game.Ds3, MigrationSaves.StartingClass(Game.Ds3, ds3, 1)!);
        var dsrMaster = m.Import(MigrationSaves.Read(Game.Dsr, dsr).Single(c => c.Slot == 4), Game.Dsr, MigrationSaves.StartingClass(Game.Dsr, dsr, 4)!);
        var w = nsw.Write(dsrMaster, Game.Ds3, ds3, tDs3, o = Out("nsw-ds3.sl2"));
        Assert.False(w.Ok); Assert.Equal(ProvisionAsk.CreateCharacterInDs3, w.Ask); Assert.False(File.Exists(o));
        var linkedDs3 = nsw.Write(master, Game.Ds3, ds3, tDs3, o = Out("nsw-ds3-linked.sl2"));
        Assert.False(linkedDs3.Ok); Assert.Contains("already linked", linkedDs3.Problems[0]); Assert.False(File.Exists(o));
        var first = nsw.Write(master, Game.Dsr, dsr, null, o = Out("nsw-dsr-none.sl2"));
        Assert.False(first.Ok); Assert.Equal(ProvisionAsk.ConfirmTemplate, first.Ask); Assert.False(File.Exists(o));
        var ok = nsw.Write(master, Game.Dsr, dsr, null, o = Out("nsw-dsr-capture.sl2"), new NewSlotOptions { CaptureTemplateFromSave = true });
        Assert.True(ok.Ok, string.Join(" | ", ok.Problems));
        Assert.Equal(5, ok.CapturedTemplate!.SourceSlot);
        Assert.Equal(6, ok.Slot);
        var again = nsw.Write(ok.Committed!, Game.Dsr, o, tDsr, Out("nsw-dsr-again.sl2"));
        Assert.False(again.Ok);
        Assert.Contains(again.Problems, p => p.Contains("already linked", StringComparison.Ordinal));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));

        foreach (var (_, f, _) in Saves) { Assert.Equal(real[f], Sha(Save(f))); Assert.Equal(real[f], Sha(copy[f])); }
    }

    /// <summary>Filling DSR slots 6-10 one after another (each new file the next input) works; the 11th asks to free a slot.</summary>
    [SavesFact]
    public void A_full_save_asks_to_free_a_slot()
    {
        var real = ShaOfReal();
        var copy = CopyInputs();
        var dir = Path.Combine(OutDir, "full");
        Directory.CreateDirectory(dir);
        foreach (var (game, file, tslot, expect) in new[] { (Game.Dsr, "DRAKS0005.sl2", 5, 5), (Game.Ds2, "DS2SOFS0000.sl2", 3, 6) })
        {
            var p = SlotProvisioners.For(game);
            var t = p.Capture(copy[file], tslot);
            string input = copy[file];
            var filled = new List<int>();
            for (int i = 0; i < expect; i++)
            {
                string outPath = Fresh(Path.Combine(dir, $"{game}-fill{i + 1}.sl2"));
                var r = p.Provision(input, outPath, t);
                Assert.True(r.Ok, string.Join(" | ", r.Problems));
                filled.Add(r.Slot!.Value);
                // DSR: each new slot is the next after the last, so Continue follows it every time.
                if (game == Game.Dsr) Assert.True(r.ContinueReady);
                input = outPath;
            }
            Assert.Equal(game == Game.Dsr ? [6, 7, 8, 9, 10] : new[] { 5, 6, 7, 8, 9, 10 }, filled);
            var full = p.Provision(input, Fresh(Path.Combine(dir, $"{game}-fill-full.sl2")), t);
            Assert.False(full.Ok);
            Assert.Equal(ProvisionAsk.FreeSlot, full.Ask);
            output.WriteLine($"{game}: filled {string.Join(",", filled)}; then: {full.AskUser}");
            var chars = MigrationSaves.Read(game, input);
            Assert.Equal(10, chars.Count);
            if (game == Game.Dsr)
            {
                // Serials 1..10, each unique; save stamps unique.
                var f = DsrSaveFile.Open(input);
                var serials = Enumerable.Range(1, 10).Select(s => BitConverter.ToUInt32(f.Character(s)!, DsrSlotProvisioner.Serial)).ToList();
                Assert.Equal(Enumerable.Range(1, 10).Select(x => (uint)x), serials);
                Assert.Equal(10, Enumerable.Range(1, 10).Select(s => BitConverter.ToInt64(f.Character(s)!, DsrSaveLayout.SaveTimestamp)).Distinct().Count());
                Assert.Equal(9, f.Menu![DsrSaveLayout.MenuLastSlot]);
            }
        }
        foreach (var f in Directory.GetFiles(dir, "*.sl2")) File.Delete(f); // disk space: the chain is re-made by the test
        foreach (var (_, f, _) in Saves) { Assert.Equal(real[f], Sha(Save(f))); Assert.Equal(real[f], Sha(copy[f])); }
    }

    /// <summary>The launcher's one call: the template store captures the player's own fresh slot once, then reuses it.</summary>
    [SavesFact]
    public void The_template_store_captures_once_and_reuses_it()
    {
        var real = ShaOfReal();
        var copy = CopyInputs();
        var root = Path.Combine(Path.GetTempPath(), "dsc-templates-" + Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(OutDir, "store");
        Directory.CreateDirectory(dir);
        try
        {
            var store = new SlotTemplateStore(root);
            foreach (var (game, file, slot, name) in new[] { (Game.Dsr, "DRAKS0005.sl2", 6, "HAVAL"), (Game.Ds2, "DS2SOFS0000.sl2", 5, "test") })
            {
                string o1 = Fresh(Path.Combine(dir, $"{game}-1.sl2")), o2 = Fresh(Path.Combine(dir, $"{game}-2.sl2"));
                var ask = store.Provision(game, copy[file], o1);
                Assert.False(ask.Ok);
                Assert.Equal(ProvisionAsk.ConfirmTemplate, ask.Ask);
                Assert.False(File.Exists(store.PathFor(game)));
                var r1 = store.Provision(game, copy[file], o1, captureFromSave: true);
                Assert.True(r1.Ok, string.Join(" | ", r1.Problems));
                Assert.Equal(slot, r1.Slot);
                Assert.Contains(name, r1.TemplateId);
                Assert.True(File.Exists(store.PathFor(game)));
                var r2 = store.Provision(game, copy[file], o2);   // the stored template, no capture
                Assert.True(r2.Ok);
                Assert.Equal(r1.TemplateId, r2.TemplateId);
                Assert.True(File.ReadAllBytes(o1).AsSpan().SequenceEqual(File.ReadAllBytes(o2)));
                output.WriteLine($"{game}: {r1.TemplateId} -> slot {r1.Slot}");
                File.WriteAllText(store.PathFor(game), File.ReadAllText(store.PathFor(game))[..200]);   // a damaged (truncated) file
                var bad = store.Provision(game, copy[file], Fresh(Path.Combine(dir, $"{game}-3.sl2")));
                Assert.Equal(ProvisionAsk.ReplaceTemplate, bad.Ask);
                File.Delete(o1); File.Delete(o2);
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
        foreach (var (_, f, _) in Saves) { Assert.Equal(real[f], Sha(Save(f))); Assert.Equal(real[f], Sha(copy[f])); }
    }

    [SavesFact]
    public void A_template_survives_save_and_load_and_rejects_edits()
    {
        var copy = CopyInputs();
        var dir = Path.Combine(Path.GetTempPath(), "dsc-provision-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var (game, file, tslot) in Saves)
            {
                var t = SlotProvisioners.For(game).Capture(copy[file], tslot);
                string path = Path.Combine(dir, $"{game}-{Path.GetFileNameWithoutExtension(file)}.json");
                t.Save(path);
                Assert.Throws<IOException>(() => t.Save(path));
                Assert.Throws<IOException>(() => t.Save(Path.ChangeExtension(path, ".sl2")));
                var back = SlotTemplate.Load(path);
                Assert.Equal(t.Game, back.Game);
                Assert.Equal(t.SourceSlot, back.SourceSlot);
                Assert.Equal(t.SteamId, back.SteamId);
                Assert.Equal(JsonSerializer.Serialize(t.Character), JsonSerializer.Serialize(back.Character));
                foreach (var (k, v) in t.Parts) Assert.True(v.AsSpan().SequenceEqual(back.Parts[k]), k);
                // An edited part no longer matches its hash.
                var json = File.ReadAllText(path);
                var doc = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
                string firstPart = t.Parts.Keys.First();
                string b64 = doc["Parts"].GetProperty(firstPart).GetString()!;
                string edited = (b64[0] == 'A' ? "B" : "A") + b64[1..];
                File.WriteAllText(path, json.Replace(b64, edited));
                Assert.Throws<InvalidDataException>(() => SlotTemplate.Load(path));
            }
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }
}

/// <summary>Provisioning checks that need no real save.</summary>
public class ProvisionTests
{
    [Fact]
    public void Every_ask_has_a_sentence_for_every_game()
    {
        foreach (var ask in Enum.GetValues<ProvisionAsk>().Where(a => a != ProvisionAsk.None))
            foreach (var g in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
                Assert.False(string.IsNullOrWhiteSpace(SlotProvisioners.AskText(ask, g)), $"{ask} {g}");
        Assert.Contains("Undead Asylum", SlotProvisioners.AskText(ProvisionAsk.CreateFreshCharacter, Game.Dsr));
        Assert.Contains("Things Betwixt", SlotProvisioners.AskText(ProvisionAsk.CreateFreshCharacter, Game.Ds2));
    }

    [Fact]
    public void A_template_with_a_wrong_format_or_hash_is_refused()
    {
        var parts = new Dictionary<string, byte[]> { ["entry"] = [1, 2, 3] };
        var t = new SlotTemplate
        {
            Game = Game.Dsr, Kind = "fresh", SourceFileName = "x.sl2", SourceSha256 = "", SourceSlot = 1, CapturedUtc = DateTimeOffset.UnixEpoch,
            Character = new SlotWorldState { Name = "X" }, Parts = parts, PartSha256 = new Dictionary<string, string> { ["entry"] = SlotTemplate.Sha([1, 2, 3]) },
        };
        t.Validate();
        Assert.Throws<InvalidDataException>(() => (t with { Format = "other" }).Validate());
        Assert.Throws<InvalidDataException>(() => (t with { FormatVersion = 2 }).Validate());
        Assert.Throws<InvalidDataException>(() => (t with { PartSha256 = new Dictionary<string, string> { ["entry"] = "00" } }).Validate());
        Assert.Throws<InvalidDataException>(() => (t with { PartSha256 = new Dictionary<string, string> { ["entry"] = t.PartSha256["entry"], ["record"] = "00" } }).Validate());
        // A synthetic DSR template is refused by the provisioner before anything is read from the save.
        var r = SlotProvisioners.For(Game.Dsr).Provision("/nonexistent/DRAKS0005.sl2", Path.Combine(Path.GetTempPath(), $"dsc-{Guid.NewGuid():N}.sl2"), t);
        Assert.False(r.Ok);
        Assert.Equal(ProvisionAsk.StartGameOnce, r.Ask);
    }

    [Fact]
    public void The_new_slot_writer_needs_a_master_and_refuses_a_linked_game()
    {
        var w = new NewSlotWriter(Migration.TestData.M);
        var none = w.Write(null!, Game.Dsr, "/nonexistent/DRAKS0005.sl2", null, "/tmp/x.sl2");
        Assert.Equal(ProvisionAsk.CreateCharacterInDs3, none.Ask);
        var ch = new LauncherCharacter { Name = "M" };
        ch.Links[Game.Dsr] = new GameLink { Slot = 3, ClassName = "Warrior" };
        var linked = w.Write(ch, Game.Dsr, "/nonexistent/DRAKS0005.sl2", null, "/tmp/x.sl2");
        Assert.False(linked.Ok);
        Assert.Contains("already linked", linked.Problems[0]);
        var missing = w.Write(new LauncherCharacter { Name = "M" }, Game.Dsr, "/nonexistent/DRAKS0005.sl2", null, "/tmp/x.sl2");
        Assert.Equal(ProvisionAsk.StartGameOnce, missing.Ask);
    }
}
