using System.Security.Cryptography;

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
}
