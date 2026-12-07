using System.Text;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds3-ai mAA_BB_00_00: DS1 battle AI -> DS3. Both games compile AI to the same Lua 5.0 bytecode (header 1B 4C 75 61
/// 50 01 04 08 04 06 08 09 in DSR and DS3 alike), so DS1's goal scripts go into the DS3 map luabnd unchanged; the
/// goal registry (luainfo) and global name list (luagnl) are rewritten in DS3's layout (64-bit long format).
/// Check (API): every global name a DS1 script uses must be defined by DS3 (DS3's aiCommon / map scripts' string
/// constants, the DS3 luagnl, or the DS1 scripts themselves); the missing ones are listed, they are what the L3 launch
/// test has to watch.
/// </summary>
public static class Ds3Ai
{
    const string DsrScript = @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS REMASTERED\script";

    public static int Run(string[] args)
    {
        string map = args[1];
        var src = BND3.Read(Path.Combine(DsrScript, map + ".luabnd.dcx"));
        string target = MapIds.Target(map);
        var donor = BND4.Read(Path.Combine(Program.DataDir, "script", "m30_00_00_00.luabnd.dcx"));
        var bnd = new BND4 { Format = donor.Format, BigEndian = false, Unicode = true, Extended = donor.Extended, Unk04 = donor.Unk04, Unk05 = donor.Unk05, Version = donor.Version, BitBigEndian = donor.BitBigEndian, Files = new() };
        string bin = @"N:\FDP\data\INTERROOT_win64\script\ai\out\bin\";
        var problems = new List<string>();

        int lua = 0;
        foreach (var f in src.Files.Where(f => f.Name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)))
        {
            if (!Encoding.ASCII.GetString(f.Bytes, 0, 12).SequenceEqual(Encoding.ASCII.GetString(donor.Files[0].Bytes, 0, 12))) problems.Add($"{f.Name}: bytecode header differs from DS3's");
            bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, f.ID, bin + Path.GetFileName(f.Name), f.Bytes));
            lua++;
        }
        var gnlSrc = src.Files.FirstOrDefault(f => f.Name.EndsWith(".luagnl"));
        var infoSrc = src.Files.FirstOrDefault(f => f.Name.EndsWith(".luainfo"));
        var dsGnl = LUAGNL.Read(donor.Files.First(f => f.Name.EndsWith(".luagnl")).Bytes);
        var dsInfo = LUAINFO.Read(donor.Files.First(f => f.Name.EndsWith(".luainfo")).Bytes);
        var gnl = new LUAGNL(false, dsGnl.LongFormat) { Globals = gnlSrc != null ? LUAGNL.Read(gnlSrc.Bytes).Globals : new() };
        var info = new LUAINFO(false, dsInfo.LongFormat) { Goals = infoSrc != null ? LUAINFO.Read(infoSrc.Bytes).Goals : new() };
        bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 1000000, $@"N:\FDP\data\INTERROOT_win64\script\ai\{target}.luagnl", gnl.Write()));
        bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 1000001, $@"N:\FDP\data\INTERROOT_win64\script\ai\{target}.luainfo", info.Write()));

        // API check: names the DS1 scripts use vs everything DS3's scripts know
        var ds3Names = new HashSet<string>(dsGnl.Globals);
        foreach (string p in Directory.GetFiles(Path.Combine(Program.DataDir, "script"), "*.luabnd.dcx"))
            foreach (var f in BND4.Read(p).Files.Where(f => f.Name.EndsWith(".lua"))) ds3Names.UnionWith(Strings(f.Bytes));
        var ds1Own = new HashSet<string>(bnd.Files.Where(f => f.Name.EndsWith(".lua")).SelectMany(f => FunctionNames(f.Bytes)));
        var missing = new SortedDictionary<string, int>();
        foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".lua")))
            foreach (string s in Strings(f.Bytes).Where(IsApiName))
                if (!ds3Names.Contains(s) && !ds1Own.Contains(s)) missing[s] = missing.GetValueOrDefault(s) + 1;

        string outDir = Path.Combine(Program.BuildDir, "script"); Directory.CreateDirectory(outDir);
        string outPath = Path.Combine(outDir, $"{target}.luabnd.dcx");
        bnd.Write(outPath, new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
        Console.WriteLine($"{map}.luabnd: {lua} DS1 goal scripts, {info.Goals.Count} goals registered, {gnl.Globals.Count} globals -> {outPath}");
        Console.WriteLine($"API names used by DS1 and unknown to DS3: {missing.Count}" + (missing.Count > 0 ? ": " + string.Join(", ", missing.Take(40).Select(m => $"{m.Key} x{m.Value}")) : ""));
        foreach (var p in problems) Console.WriteLine("  " + p);
        return problems.Count > 0 ? 2 : 0;
    }

    /// <summary>String constants of a Lua 5.0 chunk (scanned: printable runs that look like identifiers).</summary>
    static IEnumerable<string> Strings(byte[] b)
    {
        var sb = new StringBuilder();
        foreach (byte c in b)
        {
            if (c is >= 0x20 and < 0x7F) { sb.Append((char)c); continue; }
            if (sb.Length >= 3) yield return sb.ToString();
            sb.Clear();
        }
    }

    static IEnumerable<string> FunctionNames(byte[] b) => Strings(b).Where(s => s.Contains('_') || char.IsUpper(s[0]));

    /// <summary>Names that look like engine API: CamelCase identifiers, goal ids (GOAL_*), constants (ARM_*, TARGET_*, ...).</summary>
    static bool IsApiName(string s) =>
        s.Length >= 4 && s.All(c => char.IsLetterOrDigit(c) || c == '_') && char.IsLetter(s[0]) &&
        (s.StartsWith("GOAL_") || s.StartsWith("TARGET_") || s.StartsWith("AI_") || s.StartsWith("ARM_") || s.StartsWith("POINT_") || s.StartsWith("DIST_") ||
         (char.IsUpper(s[0]) && s.Any(char.IsLower) && !s.Contains('_')));
}
