using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// package [--mod-dir NAME]: lays the built files out for Mod Engine 0.1.13 in data\ds3-build\package\ (nothing is
/// copied into the game folder; installing is a separate, approved step):
/// - package\{NAME}\... mirrors DS3's data paths (map\..., chr\..., obj\..., script\..., action\script\...);
/// - params as our encrypted regulation (Data0.bdt at the package root, served by me3). Never a loose
///   param\gameparam\gameparam.parambnd.dcx: me3 turns the game's regulation file off in favour of loose params when one exists, and DS3 crashed at boot reading ours (test E).
///   (old note: the regulation stays
///   untouched);
/// - package\modengine.ini: mod dir \{NAME}, blockNetworkAccess=1, useAlternateSaveFile=1, loadLooseParams=1,
///   cacheFilePaths=0 and the debug log on (testing); package\dinput8.dll = Mod Engine as shipped.
/// Check: every staged file is listed in package\manifest.tsv with its size; the ini keeps the network block on.
/// </summary>
public static class Package
{
    public static int Run(string[] args)
    {
        string modName = "bonfire";
        for (int i = 1; i < args.Length; i++) if (args[i] == "--mod-dir") modName = args[++i];
        string build = Program.BuildDir, pkg = Path.Combine(build, "package"), mod = Path.Combine(pkg, modName);
        if (Directory.Exists(pkg)) Directory.Delete(pkg, true);
        Directory.CreateDirectory(mod);
        var manifest = new List<string>();
        void Put(string src, string rel)
        {
            string dst = Path.Combine(mod, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(src, dst, true);
            manifest.Add($"{rel}\t{new FileInfo(dst).Length}");
        }

        foreach (string f in Directory.GetFiles(Path.Combine(build, "map"), "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(Path.Combine(build, "map"), f);
            if (rel.EndsWith(".tsv")) continue;
            Put(f, Path.Combine("map", rel));
        }
        foreach (string chrDir in Directory.GetDirectories(Path.Combine(build, "chr")))
            foreach (string f in Directory.GetFiles(chrDir, "*.dcx")) Put(f, Path.Combine("chr", Path.GetFileName(f)));
        foreach (string f in Directory.GetFiles(Path.Combine(build, "obj"), "*.objbnd.dcx")) Put(f, Path.Combine("obj", Path.GetFileName(f)));
        if (Directory.Exists(Path.Combine(build, "msg"))) foreach (string f in Directory.GetFiles(Path.Combine(build, "msg"), "*.dcx", SearchOption.AllDirectories)) Put(f, Path.GetRelativePath(build, f));
        foreach (string f in Directory.GetFiles(Path.Combine(build, "event"), "*.emevd.dcx")) Put(f, Path.Combine("event", Path.GetFileName(f)));
        foreach (string f in Directory.GetFiles(Path.Combine(build, "script"), "*.luabnd.dcx")) Put(f, Path.Combine("script", Path.GetFileName(f)));
        // talk scripts: the bonfire flame (c1000, TalkID from vanilla m30) talks through the map's talkesdbnd; the arena
        // slots ship none, so the bonfire couldn't be rested at (Majula, 2026-10-27). Each built slot gets m30's.
        foreach (string msbFile in Directory.GetFiles(Path.Combine(build, "map", "mapstudio"), "*.msb.dcx"))
        {
            string slot = Path.GetFileName(msbFile)[..12];
            string own = Path.Combine(build, "script", "talk", $"{slot}.talkesdbnd.dcx");
            Put(File.Exists(own) ? own : Path.Combine(Program.DataDir, "script", "talk", "m30_00_00_00.talkesdbnd.dcx"), Path.Combine("script", "talk", $"{slot}.talkesdbnd.dcx"));
        }
        foreach (string f in Directory.GetFiles(Path.Combine(build, "action", "script"))) Put(f, Path.Combine("action", "script", Path.GetFileName(f)));

        // equipment parts (ds2-weapons, ds2-armor): DS2 weapons, shields and armour as DS3 parts files
        // a converter still running (ds2-armor takes hours) may be writing a part: only finished pairs (the _l twin is
        // written last) that aren't locked go in; the rest come with the next package
        int partsSkipped = 0;
        if (Directory.Exists(Path.Combine(build, "parts")))
            foreach (string f in Directory.GetFiles(Path.Combine(build, "parts"), "*.partsbnd.dcx").Where(f => !f.EndsWith("_l.partsbnd.dcx")))
            {
                string twin = f.Replace(".partsbnd.dcx", "_l.partsbnd.dcx");
                try
                {
                    if (!File.Exists(twin)) { partsSkipped++; continue; }
                    Put(f, Path.Combine("parts", Path.GetFileName(f))); Put(twin, Path.Combine("parts", Path.GetFileName(twin)));
                }
                catch (IOException) { partsSkipped++; }
            }
        if (partsSkipped > 0) Console.WriteLine($"  {partsSkipped} parts still being written, left for the next package");

        // travel images (ds2-travel: menu\mapimage\14.tpf.dcx for our travel list)
        if (Directory.Exists(Path.Combine(build, "menu"))) foreach (string f in Directory.GetFiles(Path.Combine(build, "menu"), "*.dcx", SearchOption.AllDirectories)) Put(f, Path.GetRelativePath(build, f));

        // sound banks (ds2-sound): fdp_sm/xm for the slots, served under sound\
        if (Directory.Exists(Path.Combine(build, "sound"))) foreach (string f in Directory.GetFiles(Path.Combine(build, "sound"))) Put(f, Path.Combine("sound", Path.GetFileName(f)));

        // slot lighting: vanilla gparam donors (Rules\gparam.tsv) under the slot's own drawparam name
        foreach (var c in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "gparam.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')))
        {
            // a converted lighting file (ds2-lighting) wins over the plain donor
            string converted = Path.Combine(build, "param", "drawparam", $"{c[0]}.gparam.dcx");
            Put(File.Exists(converted) ? converted : Path.Combine(Program.DataDir, "param", "drawparam", $"{c[1]}.gparam.dcx"), Path.Combine("param", "drawparam", $"{c[0]}.gparam.dcx"));
        }

        // me3 serves the encrypted regulation itself (Data0.bdt at the package root)
        File.Copy(Path.Combine(build, "Data0.bdt"), Path.Combine(mod, "Data0.bdt"), true);
        manifest.Add($"Data0.bdt\t{new FileInfo(Path.Combine(mod, "Data0.bdt")).Length}");

        string me = @"C:\Modding\BonfireCollection\tools\modengine1\ModEngine-0.1.13";
        File.Copy(Path.Combine(me, "dinput8.dll"), Path.Combine(pkg, "dinput8.dll"), true);
        string ini = File.ReadAllText(Path.Combine(me, "modengine.ini"))
            .Replace("blockNetworkAccess=0", "blockNetworkAccess=1")
            .Replace("useAlternateSaveFile=0", "useAlternateSaveFile=1")
            .Replace("loadLooseParams=0", "loadLooseParams=1")
            .Replace("modOverrideDirectory=\"\\mod\"", $"modOverrideDirectory=\"\\{modName}\"")
            .Replace("cacheFilePaths=1", "cacheFilePaths=0")
            .Replace("showDebugLog=0", "showDebugLog=1");
        File.WriteAllText(Path.Combine(pkg, "modengine.ini"), ini);
        File.WriteAllLines(Path.Combine(pkg, "manifest.tsv"), manifest.Order());

        bool guard = ini.Contains("blockNetworkAccess=1") && ini.Contains("useAlternateSaveFile=1") && ini.Contains($"\\{modName}");
        long total = manifest.Sum(m => long.Parse(m.Split('\t')[1]));
        Console.WriteLine($"package: {manifest.Count} files, {total / (1024 * 1024)} MB in {mod}; modengine.ini network block {(guard ? "ON" : "MISSING")}, separate save ON, loose params ON");
        return guard ? 0 : 2;
    }
}
