using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;

/// <summary>
/// "--dump out.txt": a text record of everything observable that the optimisation could have changed, for diffing a build
/// before the change against one after it. For each save copy and for damaged variants of it (one flipped ciphertext byte,
/// a flipped MD5 byte, a truncated file, an entry header pointing past the end, the wrong game's opener): the container
/// Problems or the exception (type + message), SHA-256 of every decrypted entry, and every slot as the reader returns it
/// (JSON). For every migration A -> B (and the plan written back into A): the complete WriteResult (Ok, ChangedEntries,
/// Checks, Problems, Warnings) and the SHA-256 of the output file. Damaged inputs are also given to each writer.
/// </summary>
static class Equivalence
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static void Dump(string outFile, IReadOnlyList<(string Label, Game Game, string File, int TargetSlot)> saves,
        Dictionary<string, string> path, string work)
    {
        var sb = new StringBuilder();
        void W(string s) => sb.AppendLine(s);
        string dmg = Path.Combine(work, "damaged");
        Directory.CreateDirectory(dmg);

        // ---------------- open + read, real and damaged
        var variants = new List<(string Name, Game Game, string Path)>();
        foreach (var s in saves)
        {
            variants.Add(($"{s.Label}", s.Game, path[s.Label]));
            byte[] raw = File.ReadAllBytes(path[s.Label]);
            int entry1 = BitConverter.ToInt32(raw, 0x40 + 0x20 * 1 + 0x10);
            string P(string tag) => Path.Combine(dmg, $"{s.Label}-{tag}.sl2");
            var a = (byte[])raw.Clone(); a[entry1 + 0x1000] ^= 0x5A; File.WriteAllBytes(P("cipherflip"), a); variants.Add(($"{s.Label}-cipherflip", s.Game, P("cipherflip")));
            var b = (byte[])raw.Clone(); b[entry1 + 3] ^= 0x01; File.WriteAllBytes(P("md5flip"), b); variants.Add(($"{s.Label}-md5flip", s.Game, P("md5flip")));
            File.WriteAllBytes(P("truncated"), raw.AsSpan(0, raw.Length / 2).ToArray()); variants.Add(($"{s.Label}-truncated", s.Game, P("truncated")));
            var c = (byte[])raw.Clone(); BitConverter.TryWriteBytes(c.AsSpan(0x40 + 0x20 * 2 + 0x10), raw.Length - 100); File.WriteAllBytes(P("badoffset"), c); variants.Add(($"{s.Label}-badoffset", s.Game, P("badoffset")));
            var d = (byte[])raw.Clone(); d[0x40 + 0x20 * 1] ^= 0x80; File.WriteAllBytes(P("flagflip"), d); variants.Add(($"{s.Label}-flagflip", s.Game, P("flagflip")));
            foreach (var other in new[] { Game.Dsr, Game.Ds2, Game.Ds3 }.Where(g => g != s.Game))
                variants.Add(($"{s.Label}-as-{other}", other, path[s.Label]));
        }
        foreach (var (name, game, p) in variants)
        {
            W($"== open {name}");
            try
            {
                switch (game)
                {
                    case Game.Dsr:
                    {
                        var f = DsrSaveFile.Open(p);
                        Entries(W, f.Problems, f.EntryNames, f.Entry);
                        Slots(W, () => new DsrSaveReader().Read(f), s => new DsrSaveReader().ReadSlot(f, s), 1, 10);
                        break;
                    }
                    case Game.Ds2:
                    {
                        var f = Ds2SaveFile.Open(p);
                        Entries(W, f.Problems, f.EntryNames, f.Entry);
                        Slots(W, null, s => new Ds2SaveReader().ReadSlot(f, s), 1, 10);
                        break;
                    }
                    default:
                    {
                        var f = Ds3SaveFile.Open(p);
                        Entries(W, f.Problems, f.EntryNames, f.Entry);
                        foreach (var n in f.EntryNames.Order(StringComparer.Ordinal)) W($"  loc {n} {f.EntryLocation(n)}");
                        Slots(W, null, s => new Ds3SaveReader().ReadSlot(f, s), 0, 9);
                        break;
                    }
                }
            }
            catch (Exception ex) { W($"  EXCEPTION {ex.GetType().FullName}: {ex.Message}"); }
        }

        // ---------------- migrations (as the e2e test runs them) and damaged inputs to the writers
        var m = new Migrator(ItemCatalog.Load());
        string outDir = Path.Combine(work, "eq-out");
        Directory.CreateDirectory(outDir);
        ISaveWriter Writer(Game g) => g switch { Game.Dsr => new DsrSaveWriter(), Game.Ds2 => new Ds2SaveWriter(), _ => new Ds3SaveWriter() };
        void Result(string tag, WriteResult r, string outPath)
        {
            W($"== write {tag}: Ok={r.Ok} Changed=[{string.Join(",", r.ChangedEntries)}]");
            foreach (var x in r.Checks) W($"  check: {x.Replace(outDir, "<out>").Replace(work, "<work>")}");
            foreach (var x in r.Problems) W($"  problem: {x.Replace(outDir, "<out>").Replace(work, "<work>")}");
            foreach (var x in r.Warnings) W($"  warning: {x.Replace(outDir, "<out>").Replace(work, "<work>")}");
            W($"  output sha256 {(File.Exists(outPath) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(outPath))) : "none")}");
            W($"  rejected file {(File.Exists(outPath + ".rejected") ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(outPath + ".rejected"))) : "none")}");
        }
        foreach (var src in saves)
            foreach (var c in MigrationSaves.Read(src.Game, path[src.Label]))
                foreach (var tgt in saves.Where(t => t.Game != src.Game))
                {
                    string tag = $"{src.Label}-{c.Slot}-to-{tgt.Label}";
                    LauncherCharacter ch;
                    try { ch = m.Import(c, src.Game, MigrationSaves.StartingClass(src.Game, path[src.Label], c.Slot)!); }
                    catch (MigrationRefusedException ex) { W($"== {tag}: import refused: {ex.Message}"); continue; }
                    var existing = MigrationSaves.Read(tgt.Game, path[tgt.Label]).Single(x => x.Slot == tgt.TargetSlot);
                    var (plan, rep) = m.Plan(ch, tgt.Game, tgt.TargetSlot, existing,
                        new MigrationOptions { TargetClass = MigrationSaves.StartingClass(tgt.Game, path[tgt.Label], tgt.TargetSlot), MakeLastPlayed = true, AllowModItems = tgt.Label != "ds3" });
                    W($"== plan {tag}: Ok={rep.Ok} written={rep.Written.Count} vaulted={rep.Vaulted.Count} lossy={rep.Lossy.Count} plan={JsonSerializer.Serialize(plan, Json)}");
                    if (!rep.Ok) continue;
                    string o = Path.Combine(outDir, tag + ".sl2");
                    Result(tag, Writer(tgt.Game).Write(path[tgt.Label], o, plan), o);
                    // The same plan into each damaged variant of the target (refusals and their messages).
                    foreach (var v in new[] { "cipherflip", "md5flip", "truncated", "badoffset", "flagflip" })
                    {
                        if (c.Slot != chars0(src.Label)) continue;
                        string ov = Path.Combine(outDir, $"{tag}-into-{v}.sl2");
                        Result($"{tag} into {v}", Writer(tgt.Game).Write(Path.Combine(dmg, $"{tgt.Label}-{v}.sl2"), ov, plan), ov);
                    }
                    if (!File.Exists(o)) continue;
                    var after = MigrationSaves.Read(tgt.Game, o).Single(x => x.Slot == tgt.TargetSlot);
                    var rb = m.ReadBackDetailed(rep.Committed!, tgt.Game, after);
                    var (back, rep2) = m.Plan(rb.Character, src.Game, c.Slot, c, new MigrationOptions { MakeLastPlayed = false });
                    W($"== back plan {tag}: Ok={rep2.Ok} plan={JsonSerializer.Serialize(back, Json)}");
                    string ob = Path.Combine(outDir, tag + "-back.sl2");
                    if (rep2.Ok) Result(tag + "-back", Writer(src.Game).Write(path[src.Label], ob, back), ob);
                }
        File.WriteAllText(outFile, sb.ToString().Replace(work, "<work>"));

        int chars0(string label) => MigrationSaves.Read(saves.Single(s => s.Label == label).Game, path[label]).First().Slot;
    }

    static void Entries(Action<string> W, IReadOnlyList<string> problems, IReadOnlyCollection<string> names, Func<string, byte[]?> entry)
    {
        foreach (var p in problems) W($"  problem: {p}");
        foreach (var n in names.Order(StringComparer.Ordinal)) W($"  entry {n} {Convert.ToHexString(SHA256.HashData(entry(n)!))}");
    }

    static void Slots(Action<string> W, Func<IReadOnlyList<GameCharacter>>? all, Func<int, GameCharacter?> one, int first, int last)
    {
        for (int s = first; s <= last; s++)
        {
            try { var c = one(s); W($"  slot {s}: {(c == null ? "free" : JsonSerializer.Serialize(c, Json))}"); }
            catch (Exception ex) { W($"  slot {s}: EXCEPTION {ex.GetType().FullName}: {ex.Message}"); }
        }
    }
}
