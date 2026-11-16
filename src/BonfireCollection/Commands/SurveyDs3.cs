using System.Text;
using Lordran.Tools.Formats.Havok;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// survey-ds3 [--data DIR] [--game DIR] [--out DIR]
/// Phase 0.1: what DS3 is made of, read from the extracted data (extract-ds3) and the game's regulation. Writes
/// survey\*.tsv plus survey\summary.md: file inventory, per-map MSB3 counts and entity-ID ranges, Havok SDK versions
/// and class usage per file kind, param row counts and ID ranges, EMEVD event-ID ranges. Read-only.
/// </summary>
public static class SurveyDs3
{
    public static int Run(string[] args)
    {
        string data = Program.DataDir, game = Program.DefaultDs3Root, outDir = Path.Combine(Program.DataDir, "survey");
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--data": data = args[++i]; break;
                case "--game": game = args[++i]; break;
                case "--out": outDir = args[++i]; break;
                default: Console.Error.WriteLine($"unknown option {args[i]}"); return 1;
            }
        }
        Directory.CreateDirectory(outDir);
        var summary = new StringBuilder("# DS3 survey (Phase 0.1)\n\n");

        Inventory(data, outDir, summary);
        Maps(data, outDir, summary);
        Havok(data, outDir, summary);
        Params(game, outDir, summary);
        Events(data, outDir, summary);

        File.WriteAllText(Path.Combine(outDir, "summary.md"), summary.ToString());
        Console.WriteLine($"wrote {outDir}");
        return 0;
    }

    static string Kind(string path)
    {
        string name = Path.GetFileName(path).ToLowerInvariant();
        if (name.EndsWith(".dcx")) name = name[..^4];
        int dot = name.IndexOf('.');
        return dot < 0 ? "(none)" : name[dot..];
    }

    static IEnumerable<string> GameFiles(string data) =>
        Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\keys\") && !f.Contains(@"\survey\") && !f.EndsWith(".tsv"));

    // ---- inventory -------------------------------------------------------------------------------------------------

    static void Inventory(string data, string outDir, StringBuilder summary)
    {
        Console.WriteLine("inventory ...");
        var rows = GameFiles(data)
            .GroupBy(f => (Top: Path.GetRelativePath(data, f).Split('\\')[0], Kind: Kind(f)))
            .Select(g => (g.Key.Top, g.Key.Kind, Count: g.Count(), Bytes: g.Sum(f => new FileInfo(f).Length),
                Dcx: DcxType(g.First())))
            .OrderBy(r => r.Top).ThenByDescending(r => r.Bytes).ToList();
        using var w = new StreamWriter(Path.Combine(outDir, "inventory.tsv"));
        w.WriteLine("dir\tkind\tfiles\tbytes\tdcx");
        foreach (var r in rows)
            w.WriteLine($"{r.Top}\t{r.Kind}\t{r.Count}\t{r.Bytes}\t{r.Dcx}");
        summary.AppendLine($"## Inventory\n\n{rows.Sum(r => r.Count)} files, {rows.Sum(r => r.Bytes) / (1024 * 1024)} MB, " +
            $"{rows.Select(r => r.Kind).Distinct().Count()} file kinds. DCX types: " +
            string.Join(", ", rows.GroupBy(r => r.Dcx).Select(g => $"{g.Key} ({g.Sum(r => r.Count)})")) + ". See inventory.tsv.\n");
    }

    static string DcxType(string path)
    {
        if (!path.EndsWith(".dcx")) return "-";
        try
        {
            using var fs = File.OpenRead(path);
            DCX.Decompress(fs, out var info);
            return info.Type.ToString();
        }
        catch (Exception e) { return "ERR " + e.GetType().Name; }
    }

    // ---- maps ------------------------------------------------------------------------------------------------------

    static void Maps(string data, string outDir, StringBuilder summary)
    {
        Console.WriteLine("maps ...");
        using var w = new StreamWriter(Path.Combine(outDir, "maps.tsv"));
        w.WriteLine("map\tmapPieces\tobjects\tenemies\tplayers\tcollisions\tconnectCollisions\tregions\tevents\tmodels\tentityIdMin\tentityIdMax\tentityIds\thkxHi\thkxLo\tnvm");
        int maps = 0, fails = 0;
        var maxima = new Dictionary<string, (int Value, string Map)>();
        void Max(string what, int v, string map) { if (!maxima.TryGetValue(what, out var m) || v > m.Value) maxima[what] = (v, map); }

        foreach (string msbPath in Directory.GetFiles(Path.Combine(data, "map", "mapstudio"), "*.msb.dcx").Order())
        {
            string map = Path.GetFileName(msbPath)[..12];
            try
            {
                var msb = MSB3.Read(msbPath);
                var parts = msb.Parts.GetEntries();
                var ids = parts.Select(p => p is MSB3.Part part ? part.EntityID : -1).Where(id => id > 0).ToList();
                string mapDir = Path.Combine(data, "map", map);
                int hi = CountBinder(Path.Combine(mapDir, $"h{map[1..]}.hkxbhd"));
                int lo = CountBinder(Path.Combine(mapDir, $"l{map[1..]}.hkxbhd"));
                int nvm = CountBnd(Path.Combine(mapDir, $"{map}.nvmhktbnd.dcx"));
                int regions = msb.Regions.GetEntries().Count, events = msb.Events.GetEntries().Count;
                w.WriteLine(string.Join('\t', map, msb.Parts.MapPieces.Count, msb.Parts.Objects.Count, msb.Parts.Enemies.Count,
                    msb.Parts.Players.Count, msb.Parts.Collisions.Count, msb.Parts.ConnectCollisions.Count, regions, events,
                    msb.Models.GetEntries().Count, ids.Count > 0 ? ids.Min() : 0, ids.Count > 0 ? ids.Max() : 0, ids.Count, hi, lo, nvm));
                Max("parts", parts.Count, map);
                Max("enemies", msb.Parts.Enemies.Count, map);
                Max("collisions", msb.Parts.Collisions.Count, map);
                Max("regions", regions, map);
                Max("events", events, map);
                Max("models", msb.Models.GetEntries().Count, map);
                Max("hkx hi files", hi, map);
                Max("navmeshes", nvm, map);
                maps++;
            }
            catch (Exception e)
            {
                w.WriteLine($"{map}\tERROR {e.GetType().Name}: {e.Message}");
                fails++;
            }
        }

        var mapDirs = Directory.GetDirectories(Path.Combine(data, "map"), "m??_??_??_??").Select(Path.GetFileName).ToList();
        var areas = mapDirs.Select(d => d![..3]).Distinct().Order().ToList();
        var free = Enumerable.Range(10, 90).Select(n => $"m{n}").Where(a => !areas.Contains(a)).ToList();
        summary.AppendLine($"## Maps\n\n{maps} MSB3 files read, {fails} failed. Area IDs in base data: {string.Join(" ", areas)}. " +
            $"Unused m10-m99 area IDs in base data: {string.Join(" ", free.Take(40))}{(free.Count > 40 ? " ..." : "")}.\n\n" +
            "Vanilla maxima (a port map should stay at or under these):\n\n" +
            string.Join("\n", maxima.Select(m => $"- {m.Key}: {m.Value.Value} ({m.Value.Map})")) + "\n\nSee maps.tsv.\n");
    }

    static int CountBinder(string bhd)
    {
        if (!File.Exists(bhd)) return 0;
        try { return BXF4.Read(bhd, Path.ChangeExtension(bhd, ".hkxbdt")).Files.Count; } catch { return -1; }
    }

    static int CountBnd(string path)
    {
        if (!File.Exists(path)) return 0;
        try { return BND4.Read(path).Files.Count; } catch { return -1; }
    }

    // ---- Havok -----------------------------------------------------------------------------------------------------

    sealed class HkStats
    {
        public int Files, Packfiles, Tagfiles, Unreadable;
        public long MaxBytes;
        public string MaxFile = "";
        public Dictionary<string, int> Sdk = new(), Classes = new();
    }

    static void Havok(string data, string outDir, StringBuilder summary)
    {
        Console.WriteLine("havok ...");
        var stats = new SortedDictionary<string, HkStats>();
        void Add(string kind, string name, byte[] bytes)
        {
            if (!stats.TryGetValue(kind, out var s)) stats[kind] = s = new HkStats();
            s.Files++;
            try
            {
                if (DCX.Is(bytes)) bytes = DCX.Decompress(bytes);
                if (bytes.Length > s.MaxBytes) { s.MaxBytes = bytes.Length; s.MaxFile = name; }
                if (bytes.Length > 8 && BitConverter.ToUInt32(bytes, 0) == 0x57E0E057)
                {
                    var pf = new HkPackfile(bytes);
                    s.Packfiles++;
                    Inc(s.Sdk, pf.ContentsVersion);
                    foreach (var (_, cls) in pf.Objects) Inc(s.Classes, cls);
                }
                else if (bytes.Length > 8 && Encoding.ASCII.GetString(bytes, 4, 4) == "TAG0")
                {
                    var tf = new HkTagfile(bytes);
                    s.Tagfiles++;
                    Inc(s.Sdk, "tag " + tf.Sdk);
                    foreach (var it in tf.Items.Where(i => i.Type != null && i.IsPtr)) Inc(s.Classes, it.Type!.Name);
                }
                else s.Unreadable++;
            }
            catch { s.Unreadable++; }
        }

        // map collision (hi/lo) and navmesh: all maps
        foreach (string mapDir in Directory.GetDirectories(Path.Combine(data, "map"), "m??_??_??_??"))
        {
            string map = Path.GetFileName(mapDir);
            foreach (var (prefix, kind) in new[] { ("h", "map collision hi (h*.hkxbhd)"), ("l", "map collision lo (l*.hkxbhd)") })
            {
                string bhd = Path.Combine(mapDir, $"{prefix}{map[1..]}.hkxbhd");
                if (!File.Exists(bhd)) continue;
                try
                {
                    foreach (var f in BXF4.Read(bhd, Path.ChangeExtension(bhd, ".hkxbdt")).Files) Add(kind, f.Name, f.Bytes);
                }
                catch { Add(kind, bhd, Array.Empty<byte>()); }
            }
            string nvm = Path.Combine(mapDir, $"{map}.nvmhktbnd.dcx");
            if (File.Exists(nvm))
                foreach (var f in BND4.Read(nvm).Files) Add("navmesh (nvmhktbnd)", f.Name, f.Bytes);
        }

        // characters: every anibnd / behbnd / chrbnd hkx (animations, skeletons, behaviors, ragdolls)
        foreach (string path in Directory.GetFiles(Path.Combine(data, "chr")).Order())
        {
            string kind = Kind(path);
            if (kind is not (".anibnd" or ".behbnd" or ".chrbnd")) continue;
            try
            {
                foreach (var f in BND4.Read(path).Files.Where(f => f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)
                                                                    || f.Name.EndsWith(".hkx.dcx", StringComparison.OrdinalIgnoreCase)))
                {
                    string sub = kind == ".anibnd" ? (Path.GetFileName(f.Name).StartsWith('a') ? "anim" : "skeleton/other") : "hkx";
                    Add($"chr {kind} {sub}", f.Name, f.Bytes);
                }
            }
            catch { Add($"chr {kind}", path, Array.Empty<byte>()); }
        }

        using var w = new StreamWriter(Path.Combine(outDir, "havok.tsv"));
        w.WriteLine("kind\tclass\tobjects");
        var sb = new StringBuilder("## Havok\n\n| file kind | files | packfile | tagfile | unreadable | SDK | largest |\n|---|---|---|---|---|---|---|\n");
        foreach (var (kind, s) in stats)
        {
            sb.AppendLine($"| {kind} | {s.Files} | {s.Packfiles} | {s.Tagfiles} | {s.Unreadable} | " +
                $"{string.Join(", ", s.Sdk.Select(v => $"{v.Key} ({v.Value})"))} | {s.MaxBytes / 1024} KB |");
            foreach (var (cls, n) in s.Classes.OrderByDescending(c => c.Value))
                w.WriteLine($"{kind}\t{cls}\t{n}");
        }
        sb.AppendLine("\nTop classes per kind:\n");
        foreach (var (kind, s) in stats)
            sb.AppendLine($"- {kind}: {string.Join(", ", s.Classes.OrderByDescending(c => c.Value).Take(8).Select(c => $"{c.Key} {c.Value}"))}");
        summary.AppendLine(sb + "\nSee havok.tsv for every class.\n");
    }

    static void Inc(Dictionary<string, int> d, string key) => d[key] = d.TryGetValue(key, out int n) ? n + 1 : 1;

    // ---- params ----------------------------------------------------------------------------------------------------

    static void Params(string game, string outDir, StringBuilder summary)
    {
        Console.WriteLine("params ...");
        string regulation = Path.Combine(game, "Data0.bdt");
        using var w = new StreamWriter(Path.Combine(outDir, "params.tsv"));
        w.WriteLine("param\ttype\trows\tidMin\tidMax");
        try
        {
            var bnd = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regulation);
            int n = 0, rows = 0;
            foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".param")).OrderBy(f => f.Name))
            {
                var p = PARAM.Read(f.Bytes);
                var ids = p.Rows.Select(r => r.ID).ToList();
                w.WriteLine($"{Path.GetFileNameWithoutExtension(f.Name)}\t{p.ParamType}\t{ids.Count}\t{(ids.Count > 0 ? ids.Min() : 0)}\t{(ids.Count > 0 ? ids.Max() : 0)}");
                n++; rows += ids.Count;
            }
            summary.AppendLine($"## Params\n\nRegulation (Data0.bdt) decrypted: {bnd.Files.Count} files, {n} params, {rows} rows. See params.tsv.\n");
        }
        catch (Exception e)
        {
            summary.AppendLine($"## Params\n\nFAILED to read regulation: {e.GetType().Name}: {e.Message}\n");
        }
    }

    // ---- events ----------------------------------------------------------------------------------------------------

    static void Events(string data, string outDir, StringBuilder summary)
    {
        Console.WriteLine("events ...");
        using var w = new StreamWriter(Path.Combine(outDir, "events.tsv"));
        w.WriteLine("file\tevents\tinstructions\tidMin\tidMax");
        int files = 0, fails = 0;
        foreach (string path in Directory.GetFiles(Path.Combine(data, "event"), "*.emevd.dcx").Order())
        {
            try
            {
                var e = EMEVD.Read(path);
                var ids = e.Events.Select(x => x.ID).ToList();
                w.WriteLine($"{Path.GetFileName(path)}\t{e.Events.Count}\t{e.Events.Sum(x => x.Instructions.Count)}\t{(ids.Count > 0 ? ids.Min() : 0)}\t{(ids.Count > 0 ? ids.Max() : 0)}");
                files++;
            }
            catch (Exception ex) { w.WriteLine($"{Path.GetFileName(path)}\tERROR {ex.Message}"); fails++; }
        }
        summary.AppendLine($"## Events\n\n{files} EMEVD files read, {fails} failed. See events.tsv.\n");
    }
}
