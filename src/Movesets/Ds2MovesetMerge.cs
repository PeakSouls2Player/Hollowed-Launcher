using System.Security.Cryptography;
using static GearPort.Cells;

namespace GearPort.Movesets;

public static partial class Ds2MovesetPorter
{
    /// <summary>
    /// merge-ds2's moveset step (rule MV7): the attack animations of out\ds2\movesets\weapons.txt are REBUILT on the pack's own
    /// c0001.anibnd.dcx / c000100_pl/_snd/_sfx.tae (Echoes' DS1 gestures already edit them additively: Ds1Gestures GS1), so
    /// both additions coexist; files the pack lacks come from vanilla (<see cref="Ds2DataDir"/>). The pack's own copies are
    /// kept in <paramref name="backup"/>\gamedata\... and refreshed when Echoes rebuilt the pack (moveset.sha256 = what this
    /// step wrote last), so merging twice gives the same pack. The params (WAC/WAM/PlayerDamageParam rows, WeaponParam
    /// pointer) do not depend on the base: only clip indices and node ids do, and nothing outside the files refers to them.
    /// Returns 0 when there is nothing to merge or the build verified, 3 when clips still need converting (port-ds2-movesets
    /// --budget, rule MV10), else 2 (nothing written).
    /// </summary>
    public static int MergeIntoPack(string pack, string backup, List<string> log)
    {
        string list = Path.Combine(Program.Paths["out"], "ds2", "movesets", WeaponList);
        if (!File.Exists(list)) { log.Add("movesets: none (no out\\ds2\\movesets\\weapons.txt)"); return 0; }
        var weapons = LoadWeapons(File.ReadAllLines(list).Where(l => l.Trim().Length > 0).Select(int.Parse));
        if (weapons == null) return 2;
        string P(string root, string rel) => Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        string hashes = Path.Combine(backup, "moveset.sha256");
        var written = File.Exists(hashes) ? File.ReadAllLines(hashes).Select(l => l.Split(' ')).Where(a => a.Length == 2).ToDictionary(a => a[1], a => a[0]) : [];
        foreach (string rel in FileRels)
        {
            string inPack = P(pack, "gamedata/" + rel), saved = P(backup, "gamedata/" + rel);
            bool ours = File.Exists(inPack) && written.TryGetValue(rel, out var h) && h == Hash(inPack);
            if (File.Exists(inPack) && !ours) { Directory.CreateDirectory(Path.GetDirectoryName(saved)!); File.Copy(inPack, saved, overwrite: true); }
            else if (!File.Exists(inPack) && File.Exists(saved)) File.Delete(saved);   // Echoes no longer ships it: vanilla base
        }
        var vanilla = BaseFile;
        BaseFile = rel => File.Exists(P(backup, "gamedata/" + rel)) ? P(backup, "gamedata/" + rel) : vanilla(rel);
        try
        {
            string reg = Path.Combine(Program.Paths["out"], "ds2", "regulation.bnd");
            var b = BuildAll(weapons, reg);
            if (b.Pending > 0)
            {
                log.Add($"movesets: {b.Pending} clips not converted yet (budget): run port-ds2-movesets --budget N --resume 1 until it exits 0, then merge again");
                return 3;
            }
            if (b.Files.Count == 0) { log.AddRange(b.Problems.Select(p => "movesets PROBLEM: " + p)); return 2; }
            var v = VerifyAll(b, reg);
            log.AddRange(b.Report.Where(l => !l.StartsWith("    ")).Select(l => "movesets: " + l));
            log.AddRange(v.Report.Select(l => "movesets: " + l));
            if (b.Problems.Count + v.Problems.Count > 0)
            {
                log.AddRange(b.Problems.Concat(v.Problems).Select(p => "movesets PROBLEM: " + p));
                return 2;
            }
            var lines = new List<string>();
            foreach (var (rel, bytes) in b.Files)
            {
                string dst = P(pack, "gamedata/" + rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.WriteAllBytes(dst, bytes);
                lines.Add($"{Hash(dst)} {rel}");
            }
            Directory.CreateDirectory(backup);
            File.WriteAllLines(hashes, lines);
            log.Add($"movesets: {b.Weapons.Sum(w => w.Uses.Count)} weapon slots of {b.Weapons.Count(w => w.Ported)} weapons, {b.Ports.Count} ported attacks, on the pack's {string.Join(", ", FileRels.Select(r => File.Exists(P(backup, "gamedata/" + r)) ? r + " (pack)" : r + " (vanilla)"))}");
            return 0;
        }
        finally { BaseFile = vanilla; }
    }

    /// <summary><c>merge-ds2-movesets --pack DIR</c>: only the animation files of <see cref="MergeIntoPack"/> (merge-ds2 runs it
    /// too, with the params); backups in DIR\..\gearport-backup like merge-ds2's.</summary>
    public static int MergeCommand()
    {
        if (!Program.Paths.TryGetValue("pack", out string? pack) || !Directory.Exists(pack)) { Console.Error.WriteLine("merge-ds2-movesets needs --pack DIR"); return 1; }
        var log = new List<string>();
        int rc = MergeIntoPack(pack, Path.GetFullPath(Path.Combine(pack, "..", "gearport-backup")), log);
        foreach (string l in log) Console.WriteLine(l);
        return rc;
    }

    static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    /// <summary>
    /// <c>merge-ds2-moveset-rows --pack PACK --stage DIR [--ds1-weapons ID+ID] [--apply 1]</c> (2026-12-02, anim survey: DS1
    /// catalysts' own R2s): the params of the DS1 front-end's weapons (port-ds2-movesets --ds1 1; out\ds2\movesets\ds1-k.tsv,
    /// weapons-ds1.txt) from out\ds2\regulation.bnd into a COPY of the pack's regulation, nothing else: per weapon its
    /// WeaponActionCategoryParam WacId(k), its WeaponAttackMotionParam / PlayerDamageParam id block WamId(k, 0) + 0..999 and
    /// WeaponParam.weaponActionCategoryId. The pack's c0001 / c000100 files come from port-ds2-movesets' own output
    /// (out\ds2\movesets\morpheme4, timeact): with the same weapon lists they are byte-identical to the pack's. Rows already
    /// equal are counted, not rewritten; the decompressed size is checked against DS2's regulation buffer.
    /// The pack's WAM rows of six DS1 weapons carry port-ds2-bullets' bullets (Rules/bullet-ports-ds2.tsv anim lines) that
    /// out\ds2\regulation.bnd lacks: give --ds1-weapons the new weapons only, or run port-ds2-bullets on the result after.
    /// Writes DIR\title\enc_regulation.bnd.dcx (only with --apply 1).
    /// </summary>
    public static int MergeDs1RowsCommand()
    {
        if (!Program.Paths.TryGetValue("pack", out var pack) || !Program.Paths.TryGetValue("stage", out var stage))
        { Console.Error.WriteLine("merge-ds2-moveset-rows needs --pack PACK --stage DIR"); return 1; }
        bool apply = Program.Paths.GetValueOrDefault("apply") == "1";
        string regIn = Path.Combine(pack, "title", "enc_regulation.bnd.dcx");
        byte[] encrypted = File.ReadAllBytes(regIn);
        var reg = SoulsFormats.BND4.Read(Lordran.Tools.Formats.Ds2RegulationCipher.Decrypt(encrypted));
        var dst = GameParams.LoadDs2(reg, Program.Paths["smithbox"]);
        var mine = GameParams.LoadDs2(Path.Combine(Program.Paths["out"], "ds2", "regulation.bnd"), Program.Paths["smithbox"]);
        var kOf = File.ReadLines(Path.Combine(MovesetDir, "ds1-k.tsv")).Skip(1).Select(l => l.Split('\t')).ToDictionary(c => int.Parse(c[0]), c => int.Parse(c[1]));
        var ids = Program.Paths.TryGetValue("ds1-weapons", out var ow) ? (ow == "none" ? [] : ow.Split('+', ',').Select(int.Parse).ToList())
            : File.ReadLines(Path.Combine(MovesetDir, "weapons-ds1.txt")).Where(l => l.Trim().Length > 0).Select(int.Parse).ToList();
        string gearTsv = Path.Combine(Program.Paths["out"], "ds2", "ds1-to-ds2-gear.tsv");
        var head = File.ReadLines(gearTsv).First().Split('\t');
        var item = File.ReadLines(gearTsv).Skip(1).Select(l => l.Split('\t')).Where(c => c.Length == head.Length && c[Array.IndexOf(head, "result")] == "ok"
            && int.TryParse(c[Array.IndexOf(head, "ds2Item")], out _) && int.TryParse(c[Array.IndexOf(head, "ds1Id")], out _))
            .GroupBy(c => int.Parse(c[Array.IndexOf(head, "ds1Id")])).ToDictionary(g => g.Key, g => int.Parse(g.First()[Array.IndexOf(head, "ds2Item")]));
        static bool Same(SoulsFormats.PARAM.Row a, SoulsFormats.PARAM.Row b) => a.Cells.Zip(b.Cells).All(c => c.First.Value is byte[] x && c.Second.Value is byte[] y ? x.SequenceEqual(y) : Equals(c.First.Value, c.Second.Value));
        int same = 0, written = 0, skipped = 0;
        var log = new List<string>();
        // --ds3-weapons (install-prep15, 2026-12-03): DS3 ports given by DS3 id (out\ds3-to-ds2-weapons.tsv; k = K(DS2 item)), e.g.
        // a shield-scope port, merged the same way; they are listed after the DS1 ones (ids above 10,000,000 never clash)
        var ds3Item = new Dictionary<int, int>();
        if (Program.Paths.TryGetValue("ds3-weapons", out var d3))
        {
            var map = File.ReadLines(Path.Combine(Program.Paths["out"], "ds3-to-ds2-weapons.tsv")).Skip(1).Select(l => l.Split('\t'))
                .Where(c => c.Length > 9 && int.TryParse(c[8], out _)).ToDictionary(c => int.Parse(c[0]), c => int.Parse(c[8]));
            foreach (int id in d3.Split('+', ',').Select(int.Parse))
                if (map.TryGetValue(id, out int it)) { ds3Item[id] = it; kOf[id] = Ds2MovesetPorter.K(it); item[id] = it; ids.Add(id); }
                else log.Add($"DS3 {id}: not in out\\ds3-to-ds2-weapons.tsv: skipped");
        }
        foreach (int id in ids)
        {
            string game = ds3Item.ContainsKey(id) ? "DS3" : "DS1";
            if (!kOf.TryGetValue(id, out int k) || !item.TryGetValue(id, out int ds2Item)) { log.Add($"DS1 {id}: no k / no DS2 item: skipped"); skipped++; continue; }
            int wacId = WacId(k), lo = WamId(k, 0), hi = lo + 1000;
            var myWp = mine["WeaponParam"][ds2Item]; var wp = dst["WeaponParam"][ds2Item];
            if (myWp == null || wp == null) { log.Add($"{game} {id}: WeaponParam {ds2Item} missing ({(wp == null ? "pack" : "out")}): skipped"); skipped++; continue; }
            if (mine["WeaponActionCategoryParam"][wacId] == null || I(myWp, "weaponActionCategoryId") != wacId) { log.Add($"{game} {id} ({ds2Item}): not ported in out: skipped"); skipped++; continue; }
            int changed = 0, rows = 0;
            foreach (string pn in new[] { "WeaponActionCategoryParam", "WeaponAttackMotionParam", "PlayerDamageParam" })
            {
                bool InBlock(SoulsFormats.PARAM.Row r) => pn == "WeaponActionCategoryParam" ? r.ID == wacId : r.ID >= lo && r.ID < hi;
                var src = mine[pn].Rows.Where(InBlock).ToList(); var have = dst[pn].Rows.Where(InBlock).ToList();
                rows += src.Count;
                if (src.Count == have.Count && src.Zip(have).All(p => p.First.ID == p.Second.ID && Same(p.First, p.Second))) continue;
                dst[pn].Rows.RemoveAll(InBlock);
                foreach (var r in src) dst[pn].Rows.Add(Clone(dst[pn], r, r.ID, r.Name ?? ""));
                dst[pn].Rows.Sort((a, b) => a.ID.CompareTo(b.ID));
                changed++;
            }
            int wac0 = I(wp, "weaponActionCategoryId");
            if (wac0 != wacId) { Set(wp, "weaponActionCategoryId", wacId); changed++; }
            if (changed == 0) same++;
            else { written++; log.Add($"{game} {id} {myWp.Name} -> DS2 {ds2Item}: WAC {wacId} + {rows} rows (WAC / WAM / PlayerDamageParam {lo}..{hi - 1}); weaponActionCategoryId {wac0} -> {wacId}"); }
        }
        foreach (string l in log) Console.WriteLine(l);
        Console.WriteLine($"{ids.Count} weapons (DS1 + --ds3-weapons): {same} already as out, {written} written, {skipped} skipped");
        if (!apply || written == 0) { Console.WriteLine(apply ? "nothing to write" : "report only (--apply 1 writes)"); return 0; }
        foreach (var f in reg.Files)
            if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) is var n && n is "WeaponParam" or "WeaponActionCategoryParam" or "WeaponAttackMotionParam" or "PlayerDamageParam")
                f.Bytes = dst[n].Write();
        byte[] plain = Lordran.Tools.Formats.Ds2RegulationCipher.WriteBnd(reg);
        long regSize = plain.AsSpan(0, 4).SequenceEqual("DCX\0"u8) ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(plain.AsSpan(0x1C)) : plain.Length;
        if (regSize > MergeDs2.Ds2RegulationLimit) { Console.WriteLine($"regulation would decompress to {regSize:N0} bytes, over {MergeDs2.Ds2RegulationLimit:N0}: nothing written"); return 2; }
        string outPath = Path.Combine(stage, "title", "enc_regulation.bnd.dcx");
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllBytes(outPath, Lordran.Tools.Formats.Ds2RegulationCipher.Encrypt(plain, encrypted));
        Console.WriteLine($"written: {outPath} (regulation {regSize:N0} bytes decompressed; vanilla cap 10,485,728, Echoes loader {MergeDs2.Ds2RegulationLimit:N0})");
        return 0;
    }
}
