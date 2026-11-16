using System.Text;
using System.Text.RegularExpressions;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-chr-ids: DS2 character IDs -> DS3 character IDs that vanilla DS3 never uses (Rules\ds2-chr-ids.tsv).
/// DS2 and DS3 number characters in the same cNNNN space; built under its DS2 ID a character REPLACES the vanilla DS3
/// character of that ID for the whole game (DS2 c1000 Forest Grotesque became every bonfire's flame). Scheme (last two
/// digits kept, the DS2 thousands/hundreds moved into blocks vanilla DS3 leaves empty: it has no c4xxx/c7xxx/c8xxx):
///   DS2 c1000-c1599 -> c4000-c4599 (+3000: c1000 -> c4000)     DS2 c2000-c2399 -> c8000-c8399 (+6000: c2021 -> c8021)
///   DS2 c3000-c3399 -> c8400-c8799 (+5400: c3210 -> c8610)     DS2 c5000-c5199 -> c8800-c8999 (+3800)
///   DS2 c6000-c6399 -> c4600-c4999 (-1400: c6010 -> c4610)
///   anything else keeps its ID when vanilla doesn't use it (NPCs c7xxx, DS2 DLC c6500+, the DS1 port c2500); a DS2 ID
///   that would still collide (c0xxx, c8xxx summons) is refused until it gets an explicit row.
/// A row in the TSV wins over the formula (the TSV lists every character we build, so the mapping is reviewable).
/// Uses:
///   ds2-chr-ids [cDS2 ...]   renames built outputs data\ds3-build\chr\cDS2\ -> cDS3\ and action\script\cDS2.hks ->
///                            cDS3.hks, including every name inside the binders that carries the ID (binder entry paths,
///                            Havok strings in behbnd/ragdoll/hkx, FLVER texture paths and material names, TPF texture
///                            names, TAE ID 200000+N and its .sib name, anim-slots.tsv). Merges into an existing cDS3
///                            folder (a rebuild's chr-model step stages under the DS2 ID), then deletes the old outputs.
///                            Idempotent; no argument = every mapped ID. --dry lists only.
///   ds2-chr-ids --map cDS2   prints the DS3 ID (build-ds2-npc.cmd)
///   ds2-chr-ids --check      the rule file and data\ds3-build\chr / action\script against vanilla (data\ds3\index.tsv)
///   ds2-chr-ids --scan FILE.. [--id cNNNN]  where a binder carries an ID (diagnostic)
/// </summary>
public static class Ds2ChrIds
{
    static readonly (int From, int To, int Target)[] Blocks = { (1000, 1599, 4000), (2000, 2399, 8000), (3000, 3399, 8400), (5000, 5199, 8800), (6000, 6399, 4600) };

    static Dictionary<string, string>? rows;
    static HashSet<string>? vanilla;

    static string RulePath => File.Exists(@"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-chr-ids.tsv")
        ? @"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-chr-ids.tsv" : Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-chr-ids.tsv");

    /// <summary>Rule rows: DS2 ID -> DS3 ID.</summary>
    public static IReadOnlyDictionary<string, string> Rows => rows ??= File.Exists(RulePath)
        ? File.ReadLines(RulePath).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).ToDictionary(c => c[0].Trim(), c => c[1].Trim())
        : new Dictionary<string, string>();

    /// <summary>Character IDs vanilla DS3 ships (data\ds3\index.tsv, /chr/cNNNN...).</summary>
    public static HashSet<string> Vanilla => vanilla ??= File.ReadLines(Path.Combine(Program.DataDir, "index.tsv"))
        .Select(l => Regex.Match(l, @"\t/chr/(c\d{4})")).Where(m => m.Success).Select(m => m.Groups[1].Value).ToHashSet();

    /// <summary>The block formula (no rule file).</summary>
    public static string Formula(string ds2)
    {
        int n = int.Parse(ds2[1..5]);
        foreach (var b in Blocks) if (n >= b.From && n <= b.To) return $"c{b.Target + n - b.From:0000}";
        return ds2;
    }

    /// <summary>The DS3 ID a DS2 character is built under.</summary>
    public static string ToDs3(string ds2)
    {
        if (!Regex.IsMatch(ds2, @"^c\d{4}$")) return ds2;
        string id = Rows.TryGetValue(ds2, out var r) ? r : Formula(ds2);
        if (Vanilla.Contains(id)) throw new InvalidOperationException($"{ds2} -> {id} is a vanilla DS3 character ID: add a row to Rules\\ds2-chr-ids.tsv");
        return id;
    }

    /// <summary>The DS2 source ID of a DS3 ID we build (identity when it isn't a mapped one).</summary>
    public static string ToDs2(string ds3)
    {
        foreach (var kv in Rows) if (kv.Value == ds3) return kv.Key;
        if (!Regex.IsMatch(ds3, @"^c\d{4}$")) return ds3;
        int n = int.Parse(ds3[1..5]);
        foreach (var b in Blocks) if (n >= b.Target && n <= b.Target + b.To - b.From) return $"c{b.From + n - b.Target:0000}";
        return ds3;
    }

    public static int Run(string[] args)
    {
        if (args.Length > 2 && args[1] == "--map") { Console.WriteLine(ToDs3(args[2])); return 0; }
        if (args.Length > 1 && args[1] == "--scan") return Scan(args);
        if (args.Length > 1 && args[1] == "--check") return Check();
        bool dry = args.Contains("--dry");
        var ids = args.Skip(1).Where(a => !a.StartsWith("--")).ToList();
        if (ids.Count == 0)
        {
            // every rule row, plus any built folder whose formula ID differs (a character built before its row existed)
            ids = Rows.Keys.ToList();
            foreach (string d in Directory.GetDirectories(Path.Combine(Program.BuildDir, "chr")).Select(Path.GetFileName)!)
                if (Regex.IsMatch(d!, @"^c\d{4}$") && !ids.Contains(d!) && !Rows.Values.Contains(d!) && Formula(d!) != d) ids.Add(d!);
        }
        int renamed = 0, already = 0, missing = 0;
        foreach (string old in ids.Distinct().Order())
        {
            string nu = ToDs3(old);
            if (nu == old) continue;
            string oldDir = Path.Combine(Program.BuildDir, "chr", old), newDir = Path.Combine(Program.BuildDir, "chr", nu);
            string oldHks = Path.Combine(Program.BuildDir, "action", "script", old + ".hks"), newHks = Path.Combine(Program.BuildDir, "action", "script", nu + ".hks");
            if (!Directory.Exists(oldDir) && !File.Exists(oldHks))
            {
                if (Directory.Exists(newDir)) { already++; Console.WriteLine($"  {old} -> {nu}: already renamed"); }
                else { missing++; Console.WriteLine($"  {old} -> {nu}: not built"); }
                continue;
            }
            if (dry) { Console.WriteLine($"  {old} -> {nu}: would rename"); continue; }
            var log = new List<string>();
            // DS2 bone and material names carrying the ID (c1000_00, WP_c1000, WP1_c1030) are kept: FLVER, skeleton,
            // clips, ragdoll and behaviour bind to each other by bone name, ds2-chr-masks finds materials by their DS2
            // name, and a fresh build (DS2 rig) names them the same way. Both are local to the character.
            keep = Bones(Path.Combine(oldDir, $"{old}.chrbnd.dcx")) ?? Bones(Path.Combine(newDir, $"{nu}.chrbnd.dcx")) ?? new();
            keep.UnionWith(keep.Select(b => ReplaceId(b, old, nu)).ToList());
            if (keep.Any(b => IdRegex(old).IsMatch(b))) log.Add($"{keep.Count(b => IdRegex(old).IsMatch(b))} DS2 bone names kept");
            if (Directory.Exists(oldDir))
            {
                foreach (string f in Directory.GetFiles(oldDir, "*", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(oldDir, f);
                    string dst = Path.Combine(newDir, ReplaceId(rel, old, nu));
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    File.WriteAllBytes(dst, Convert(f, File.ReadAllBytes(f), old, nu, log));
                }
                Directory.Delete(oldDir, true);
            }
            if (File.Exists(oldHks))
            {
                File.WriteAllBytes(newHks, ReplaceBytes(File.ReadAllBytes(oldHks), old, nu, out int n));
                if (n > 0) log.Add($"{old}.hks: {n} ID strings");
                File.Delete(oldHks);
            }
            // a renamed output must not keep the ID anywhere (checked on what was just written)
            var left = (Directory.Exists(newDir) ? Directory.GetFiles(newDir, "*", SearchOption.AllDirectories) : Array.Empty<string>()).Append(newHks).Where(File.Exists)
                .SelectMany(f => Find(f, File.ReadAllBytes(f), old)).ToList();
            renamed++;
            Console.WriteLine($"  {old} -> {nu}: {string.Join("; ", log.GroupBy(l => l).Select(g => g.Count() > 1 ? $"{g.Key} x{g.Count()}" : g.Key))}");
            foreach (string l in left) Console.WriteLine($"    STILL CARRIES {old}: {l}");
            if (left.Count > 0) return 3;
        }
        Console.WriteLine($"ds2-chr-ids: {renamed} renamed, {already} already renamed, {missing} not built");
        return 0;
    }

    // ---- renaming --------------------------------------------------------------------------------------------------

    /// <summary>Strings never renamed (the character's bone names).</summary>
    static HashSet<string> keep = new();

    static HashSet<string>? Bones(string chrbnd)
    {
        if (!File.Exists(chrbnd)) return null;
        var f = BND4.Read(chrbnd).Files.FirstOrDefault(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase));
        if (f == null) return null;
        var fl = FLVER2.Read(f.Bytes);
        return fl.Nodes.Select(n => n.Name).Concat(fl.Materials.Select(m => m.Name)).ToHashSet();
    }

    /// <summary>Position i lies in one of the kept names (UTF-8 in Havok, UTF-16 in FLVER), standing as a whole
    /// string: the byte (unit) after it is a terminator. Binary data may precede a Havok string, so only the end is checked.</summary>
    static bool IsKept(ReadOnlySpan<byte> s, int i, bool wide)
    {
        foreach (string k in keep)
        {
            byte[] kb = wide ? Encoding.Unicode.GetBytes(k) : Encoding.UTF8.GetBytes(k);
            int w = wide ? 2 : 1;
            for (int p = Math.Max(0, i - kb.Length + w); p <= i; p += w)
            {
                if (p + kb.Length > s.Length || !s.Slice(p, kb.Length).SequenceEqual(kb)) continue;
                int e = p + kb.Length;
                if (e + w > s.Length || (s[e] == 0 && (!wide || s[e + 1] == 0))) return true;
            }
        }
        return false;
    }

    /// <summary>The whole string (printable run) around position i, for reports.</summary>
    static string Around(ReadOnlySpan<byte> s, int i, bool wide)
    {
        int w = wide ? 2 : 1;
        int a = i, b = i;
        while (Printable(s, a - w, wide)) a -= w;
        while (Printable(s, b, wide)) b += w;
        return wide ? Encoding.Unicode.GetString(s[a..b]) : Encoding.UTF8.GetString(s[a..b]);
    }

    /// <summary>cOLD as a whole ID (not inside a longer word or number), case-insensitive on the c.</summary>
    static Regex IdRegex(string old) => new($@"(?<![A-Za-z0-9])[cC]{old[1..]}(?!\d)");

    static string ReplaceId(string s, string old, string nu) => IdRegex(old).Replace(s, m => (m.Value[0] == 'C' ? "C" : "c") + nu[1..]);

    static byte[] Convert(string name, byte[] bytes, string old, string nu, List<string> log)
    {
        string file = Path.GetFileName(name);
        string ext = Path.GetExtension(name).ToLowerInvariant();
        if (DCX.Is(bytes))
        {
            var raw = DCX.Decompress(bytes, out DCX.CompressionInfo type);
            if (BND4.Is(raw))
            {
                var bnd = BND4.Read(raw);
                foreach (var f in bnd.Files)
                {
                    string nn = ReplaceId(f.Name, old, nu);
                    if (nn != f.Name) log.Add($"{file}: entry names");
                    f.Bytes = Convert(nn, f.Bytes, old, nu, log);
                    f.Name = nn;
                }
                bnd.Compression = type;
                return bnd.Write();
            }
            return DCX.Compress(Convert(name, raw, old, nu, log), type);
        }
        if (BND4.Is(bytes))
        {
            var bnd = BND4.Read(bytes);
            foreach (var f in bnd.Files)
            {
                string nn = ReplaceId(f.Name, old, nu);
                if (nn != f.Name) log.Add($"{file}: entry names");
                f.Bytes = Convert(nn, f.Bytes, old, nu, log);
                f.Name = nn;
            }
            return bnd.Write();
        }
        switch (ext)
        {
            case ".tae":
            {
                var tae = TAE.Read(bytes);
                int oldTae = 200000 + int.Parse(old[1..]);
                bool changed = false;
                if (tae.ID == oldTae) { tae.ID = 200000 + int.Parse(nu[1..]); changed = true; log.Add($"{file}: TAE ID"); }
                if (tae.SibName != null && ReplaceId(tae.SibName, old, nu) is var sib && sib != tae.SibName) { tae.SibName = sib; changed = true; log.Add($"{file}: SibName"); }
                if (tae.SkeletonName != null && ReplaceId(tae.SkeletonName, old, nu) is var sk && sk != tae.SkeletonName) { tae.SkeletonName = sk; changed = true; log.Add($"{file}: SkeletonName"); }
                foreach (var a in tae.Animations)
                    if (a.AnimFileName != null && ReplaceId(a.AnimFileName, old, nu) is var an && an != a.AnimFileName) { a.AnimFileName = an; changed = true; }
                return changed ? tae.Write() : bytes;
            }
            case ".tpf":
            {
                var tpf = TPF.Read(bytes);
                int n = 0;
                foreach (var t in tpf.Textures) { string tn = ReplaceId(t.Name, old, nu); if (tn != t.Name) { t.Name = tn; n++; } }
                if (n > 0) log.Add($"{file}: {n} texture names");
                return n > 0 ? tpf.Write() : bytes;
            }
            case ".flver":
            {
                var fl = FLVER2.Read(bytes);
                int n = 0;
                foreach (var m in fl.Materials)
                {
                    // material names stay DS2's: ds2-chr-masks matches them against the DS2 model (WP1_c1030)
                    foreach (var t in m.Textures) { string tp = ReplaceId(t.Path, old, nu); if (tp != t.Path) { t.Path = tp; n++; } }
                }
                if (n > 0) log.Add($"{file}: {n} material/texture names");
                return n > 0 ? fl.Write() : bytes;
            }
            case ".tsv" or ".txt" or ".xml" or ".hks" or ".lua":
            {
                string s = Encoding.UTF8.GetString(bytes), ns = ReplaceId(s, old, nu);
                if (ns != s) log.Add($"{file}: text");
                return ns == s ? bytes : Encoding.UTF8.GetBytes(ns);
            }
            default:
            {
                // Havok files (behaviour, ragdoll, skeleton, clips, .hkt), .sib, .hkxpwv: the ID is the same length in
                // both games' numbering (cNNNN), so strings are replaced byte for byte and every offset stays valid
                var o = ReplaceBytes(bytes, old, nu, out int n);
                if (n > 0) log.Add($"{file}: {n} ID strings");
                return o;
            }
        }
    }

    /// <summary>Same-length replacement of cOLD (ASCII and UTF-16LE) where it stands as a whole ID.</summary>
    static byte[] ReplaceBytes(byte[] bytes, string old, string nu, out int count)
    {
        count = 0;
        byte[]? o = null;
        foreach (bool wide in new[] { false, true })
        {
            int w = wide ? 2 : 1, len = old.Length * w;
            byte[] pat = wide ? Encoding.Unicode.GetBytes(old) : Encoding.ASCII.GetBytes(old);
            byte[] rep = wide ? Encoding.Unicode.GetBytes(nu) : Encoding.ASCII.GetBytes(nu);
            var span = (o ?? bytes).AsSpan();
            for (int i = 0; i + len <= span.Length; i++)
            {
                if ((span[i] | 0x20) != 'c' || (wide && span[i + 1] != 0) || !span.Slice(i + w, len - w).SequenceEqual(pat.AsSpan(w))) continue;
                if (i >= w && IsAlnum(span, i - w, wide)) continue;
                if (i + len + w <= span.Length && IsDigit(span, i + len, wide)) continue;
                if (keep.Count > 0 && IsKept(span, i, wide)) continue;
                o ??= bytes.ToArray(); span = o.AsSpan();
                rep.AsSpan(w).CopyTo(span.Slice(i + w));   // keep the c / C as it was
                count++;
            }
        }
        return o ?? bytes;
    }

    // UTF-16 names (FLVER materials) may hold Japanese (BD_c1080 色2): any code unit >= 0x20 counts there
    static bool Printable(ReadOnlySpan<byte> s, int k, bool wide) => k >= 0 && k + (wide ? 2 : 1) <= s.Length
        && (wide ? (s[k] | s[k + 1] << 8) is >= 0x20 and not 0xFFFF : s[k] >= 0x20 && s[k] != 0x7F);   // narrow: UTF-8 (Havok)
    static bool IsAlnum(ReadOnlySpan<byte> s, int i, bool wide) => (!wide || s[i + 1] == 0) && char.IsAsciiLetterOrDigit((char)s[i]);
    static bool IsDigit(ReadOnlySpan<byte> s, int i, bool wide) => (!wide || s[i + 1] == 0) && char.IsAsciiDigit((char)s[i]);

    // ---- diagnostics -----------------------------------------------------------------------------------------------

    /// <summary>Where a file (binder entries too) still carries ID: entry names, strings, TAE ID.</summary>
    static IEnumerable<string> Find(string name, byte[] bytes, string id)
    {
        var re = IdRegex(id);
        if (re.IsMatch(Path.GetFileName(name))) yield return $"{name}: name";
        if (DCX.Is(bytes)) bytes = DCX.Decompress(bytes);
        if (BND4.Is(bytes))
        {
            foreach (var f in BND4.Read(bytes).Files)
                foreach (string s in Find($"{Path.GetFileName(name)}|{f.Name}", f.Bytes, id)) yield return s;
            yield break;
        }
        if (name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase) && TAE.Read(bytes).ID == 200000 + int.Parse(id[1..])) yield return $"{name}: TAE ID";
        var o = ReplaceBytes(bytes, id, "c0000", out int n);
        if (n > 0)
        {
            var what = new HashSet<string>();
            for (int i = 0; i < bytes.Length && what.Count < 6; i++)
                if (bytes[i] != o[i]) { bool wide = i + 1 < bytes.Length && bytes[i + 1] == 0; what.Add(Around(bytes, i - (wide ? 2 : 1) * 4, wide)); i += 10; }
            yield return $"{name}: {n} strings ({string.Join(", ", what)})";
        }
    }

    static int Scan(string[] args)
    {
        string? id = null;
        var files = new List<string>();
        for (int i = 2; i < args.Length; i++) if (args[i] == "--id") id = args[++i]; else files.Add(args[i]);
        foreach (string f in files)
        {
            string use = id ?? Regex.Match(Path.GetFileName(f), @"c\d{4}").Value;
            if (use == "") continue;
            keep = Directory.GetFiles(Path.GetDirectoryName(Path.GetFullPath(f))!, "*.chrbnd.dcx").Select(Bones).FirstOrDefault(b => b != null) ?? new();
            var hits = Find(f, File.ReadAllBytes(f), use).ToList();
            Console.WriteLine($"{f} ({use}): {hits.Count} places");
            foreach (string h in hits) Console.WriteLine("  " + h);
        }
        return 0;
    }

    static int Check()
    {
        var problems = new List<string>();
        var targets = new Dictionary<string, string>();
        foreach (var (ds2, ds3) in Rows)
        {
            if (Vanilla.Contains(ds3)) problems.Add($"rule {ds2} -> {ds3}: vanilla DS3 ID");
            if (targets.TryGetValue(ds3, out var other)) problems.Add($"rule {ds2} -> {ds3}: also the target of {other}");
            targets[ds3] = ds2;
            if (ds3 != Formula(ds2)) Console.WriteLine($"  note: {ds2} -> {ds3} differs from the formula ({Formula(ds2)})");
        }
        // a DS2 source ID that another row targets would be renamed into: refuse
        foreach (var (ds2, ds3) in Rows) if (ds2 != ds3 && targets.ContainsKey(ds2)) problems.Add($"{ds2} is both a source and a target");
        int dirs = 0;
        foreach (string d in Directory.GetDirectories(Path.Combine(Program.BuildDir, "chr")).Select(Path.GetFileName)!)
        {
            dirs++;
            if (Vanilla.Contains(d!)) problems.Add($"data\\ds3-build\\chr\\{d}: vanilla DS3 character ID (run ds2-chr-ids)");
            else if (Regex.IsMatch(d!, @"^c\d{4}$") && ToDs3(d!) != d) problems.Add($"data\\ds3-build\\chr\\{d}: a DS2 ID still staged (run ds2-chr-ids {d})");
        }
        foreach (string f in Directory.GetFiles(Path.Combine(Program.BuildDir, "action", "script"), "*.hks").Select(Path.GetFileNameWithoutExtension)!)
            if (Vanilla.Contains(f!)) problems.Add($"action\\script\\{f}.hks: vanilla DS3 character ID");
        foreach (string rule in new[] { "ds2-npcs.tsv", "ds2-enemies.tsv" })
            foreach (var g in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", rule)).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'))
                         .Where(c => Vanilla.Contains(c[1]) || ToDs3(c[1]) != c[1]).GroupBy(c => c[1]))
                problems.Add($"Rules\\{rule}: {g.Count()} rows ({g.First()[2]}...) name the DS2 ID {g.Key}{(Vanilla.Contains(g.Key) ? ", a vanilla DS3 ID" : "")}: built as {ToDs3(g.Key)}");
        // renamed outputs: the DS2 bone names that carry the ID must still be the same in the FLVER and the Havok
        // skeleton (animation binds by bone name), and nothing else may still carry the DS2 ID
        int bound = 0;
        foreach (var (ds2, ds3) in Rows.Where(r => r.Key != r.Value))
        {
            string dir = Path.Combine(Program.BuildDir, "chr", ds3), chrbnd = Path.Combine(dir, $"{ds3}.chrbnd.dcx"), anibnd = Path.Combine(dir, $"{ds3}.anibnd.dcx");
            if (!File.Exists(chrbnd) || !File.Exists(anibnd)) continue;
            var bones = FLVER2.Read(BND4.Read(chrbnd).Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes).Nodes.Select(n => n.Name).Where(n => IdRegex(ds2).IsMatch(n)).ToList();
            var skel = BND4.Read(anibnd).Files.FirstOrDefault(f => Path.GetFileName(f.Name).Equals("skeleton.hkx", StringComparison.OrdinalIgnoreCase));
            if (skel == null) continue;
            var skelBytes = skel.Bytes.ToArray();
            foreach (string b in bones)
                if (skelBytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(b + "\0")) < 0) problems.Add($"{ds3}: FLVER bone '{b}' not in skeleton.hkx");
            bound += bones.Count;
            keep = Bones(chrbnd) ?? new();
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.TopDirectoryOnly).Append(Path.Combine(Program.BuildDir, "action", "script", ds3 + ".hks")).Where(File.Exists))
                foreach (string hit in Find(f, File.ReadAllBytes(f), ds2)) problems.Add($"{ds3} still carries {ds2}: {hit}");
        }
        Console.WriteLine($"  {bound} DS2 bone names carrying their ID checked against the skeletons");
        foreach (string p in problems.Distinct()) Console.WriteLine("  PROBLEM " + p);
        Console.WriteLine($"ds2-chr-ids --check: {Rows.Count} rules, {dirs} built characters, {problems.Distinct().Count()} problems ({Vanilla.Count} vanilla IDs)");
        return problems.Count == 0 ? 0 : 1;
    }
}
