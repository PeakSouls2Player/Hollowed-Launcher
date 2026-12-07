using System.Security.Cryptography;
using Lordran.Tools.Formats.Morpheme;
using SoulsFormats;

namespace Lordran.Tools.Commands;

/// <summary>
/// nmb-ids PACKDIR [--vanilla DIR] [--id 0xID]: Morpheme asset-id check over every anibnd DS2 would load with the pack
/// installed (the vanilla anibnds, a pack file of the same name replacing its vanilla one, plus the pack's own).
/// <para>Why (session 9, track npcidle, rule I1b): DS2 shares NMB objects by asset id. The bundle loader FUN_1404e0f40
/// looks every bundle's id up in the global asset manager (FUN_1405f5aa0: one hash map keyed by the id alone) and, when
/// it is registered already, only adds a reference (FUN_1405f5c00) and drops this file's copy; the clip container is
/// named <c>MorphemeAnimContainer_%08x</c> after the network def's id (FUN_1404e1d10) and an existing container only
/// receives clips into its empty slots (FUN_1404deb10). So two anibnds that use one id for different content get
/// whichever was loaded first, and two anibnds with one network-def id share one NetworkDef and one clip set.
/// Registered types (FUN_1404e0f40): every bundle type below 13 except 7 (character controller) and 12 (file header);
/// 13 (file-name table: one id 0x3B6C719A in every vanilla NMB) is not registered by its id but named
/// <c>MorphemeFileNameLookUpTable_%08x</c> after the network def's id (0x1404e0fd4 / 0x1404e11b3), so it is shared
/// together with the network def.</para>
/// Reports (a) network-def ids used by more than one anibnd (always a problem when a pack file is one of them: one
/// NetworkDef, one clip container), (b) other registered ids whose content differs between anibnds: vanilla-only (the
/// baseline: vanilla shares 2,000+ ids this way, e.g. c1030 runs c0001's tracks), pack copies equal to a vanilla
/// anibnd's content ("as vanilla"), and new pack content under a shared id (a problem); exit 1 on any problem.
/// </summary>
public static class NmbIdsCmd
{
    public sealed record Entry(string File, bool Pack, uint Type, uint Id, string Hash, string Guid);

    /// <summary>Bundle types DS2's NMB loader registers in the global asset manager by id.</summary>
    public static bool Registered(uint type) => type < 13 && type != 7 && type != 12;

    /// <summary>Every bundle of the anibnd's NMB (type, id, MD5 of its data, GUID); empty when the file holds no NMB.</summary>
    public static List<Entry> Read(string path, bool pack)
    {
        byte[] raw = File.ReadAllBytes(path);
        if (DCX.Is(raw)) raw = DCX.Decompress(raw);
        IEnumerable<BinderFile> files = BND4.Is(raw) ? BND4.Read(raw).Files : BND3.Is(raw) ? BND3.Read(raw).Files : [];
        var nmbFile = files.FirstOrDefault(f => f.Name.EndsWith(".nmb", StringComparison.OrdinalIgnoreCase));
        if (nmbFile == null) return [];
        var nmb = NmbFile.Read(nmbFile.Bytes);
        string name = Path.GetFileName(path);
        return nmb.Bundles.Select(b => new Entry(name, pack, b.Type, b.AssetId, Convert.ToHexString(MD5.HashData(b.Data)), Convert.ToHexString(b.Guid))).ToList();
    }

    /// <summary>The anibnds DS2 would load: vanilla ones not replaced by a pack file of the same name, plus the pack's.</summary>
    public static List<(string Path, bool Pack)> Effective(string? packDir, string vanillaDir)
    {
        var pack = packDir == null ? [] : Directory.GetFiles(packDir, "*.anibnd.dcx", SearchOption.AllDirectories)
            .Where(p => !p.EndsWith(".extanibnd.dcx", StringComparison.OrdinalIgnoreCase)).ToList();
        var packNames = pack.Select(p => Path.GetFileName(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var list = Directory.GetFiles(vanillaDir, "*.anibnd.dcx", SearchOption.TopDirectoryOnly)
            .Where(p => !packNames.Contains(Path.GetFileName(p))).OrderBy(p => p, StringComparer.Ordinal).Select(p => (p, false)).ToList();
        list.AddRange(pack.OrderBy(p => p, StringComparer.Ordinal).Select(p => (p, true)));
        return list;
    }

    public static int Run(string[] args)
    {
        if (args.Length < 2) { Console.Error.WriteLine("usage: nmb-ids PACKDIR [--vanilla DIR] [--id 0xID]"); return 2; }
        string packDir = args[1];
        string vanilla = Path.Combine(ExtractDs2.DefaultOut, "morpheme4", "chr");
        uint? only = null;
        for (int i = 2; i < args.Length; i++)
        {
            if (args[i] == "--vanilla") vanilla = args[++i];
            else if (args[i] == "--id") only = Convert.ToUInt32(args[++i].Replace("0x", "", StringComparison.OrdinalIgnoreCase), 16);
        }
        var eff = Effective(packDir, vanilla);
        var all = new List<Entry>();
        int replaced = Directory.GetFiles(vanilla, "*.anibnd.dcx").Length - eff.Count(e => !e.Pack);
        foreach (var (p, isPack) in eff) all.AddRange(Read(p, isPack));
        Console.WriteLine($"nmb-ids: {eff.Count(e => !e.Pack)} vanilla anibnds ({replaced} replaced by the pack), {eff.Count(e => e.Pack)} pack anibnds, {all.Count} NMB bundles");
        if (only != null)
        {
            foreach (var e in all.Where(e => e.Id == only)) Console.WriteLine($"  0x{e.Id:X8} type {e.Type} in {(e.Pack ? "PACK " : "")}{e.File} (data md5 {e.Hash[..8]}, guid {e.Guid.ToLowerInvariant()})");
            return 0;
        }
        int packProblems = 0;
        // (a) network defs (type 10) shared between anibnds: one NetworkDef + one MorphemeAnimContainer for all of them
        var nets = all.Where(e => e.Type == 10).GroupBy(e => e.Id).Where(g => g.Count() > 1).ToList();
        int vanillaNets = 0;
        foreach (var g in nets)
        {
            bool pack = g.Any(e => e.Pack);
            if (pack) packProblems++; else vanillaNets++;
            if (pack) Console.WriteLine($"SHARED NETWORK DEF 0x{g.Key:X8}: {string.Join(", ", g.Select(e => (e.Pack ? "PACK " : "") + e.File))}");
        }
        Console.WriteLine($"network defs: {all.Count(e => e.Type == 10)}, distinct ids {all.Where(e => e.Type == 10).Select(e => e.Id).Distinct().Count()}; shared: {nets.Count} ({vanillaNets} vanilla-only)");
        // (b) registered ids whose content differs between anibnds: the first loaded wins for everybody (c0001, the
        // player's, is resident from boot, so it always wins its ids). Vanilla itself does this (the baseline: e.g. c1021,
        // c1030, c1240 … hold c0001's event-track ids with other content and so run the player's tracks). A pack copy is
        // a problem only when its content under the id is new (no vanilla anibnd holds the id with that content): then
        // what it was built with is not what it gets (always, if c0001 holds the id; else by load order), or it hands its
        // own content to the vanilla characters that load after it. Pack content equal to a vanilla anibnd's shares
        // exactly as that vanilla character does ("as vanilla").
        var conflicts = all.Where(e => Registered(e.Type) && e.Type != 10).GroupBy(e => e.Id)
            .Where(g => g.Select(e => (e.Type, e.Hash)).Distinct().Count() > 1).ToList();
        // a pack file replacing the vanilla anibnd of its name (rule I1c: c0001.anibnd) loads where that file did: its
        // bundles equal to the replaced file's are that file's own (as vanilla); only changed ones are new content
        var replacedVanilla = Directory.GetFiles(vanilla, "*.anibnd.dcx")
            .Where(p => eff.Any(e => e.Pack && Path.GetFileName(e.Path).Equals(Path.GetFileName(p), StringComparison.OrdinalIgnoreCase)))
            .SelectMany(p => Read(p, false)).ToLookup(e => e.Id);
        int vanillaOnly = 0, asVanilla = 0, shown = 0;
        var byFile = new SortedDictionary<string, SortedDictionary<uint, int>>(StringComparer.OrdinalIgnoreCase);
        var vanillaTypes = new SortedDictionary<uint, int>();
        foreach (var g in conflicts)
        {
            if (!g.Any(e => e.Pack))
            {
                vanillaOnly++;
                foreach (var t in g.Select(e => e.Type).Distinct()) vanillaTypes[t] = vanillaTypes.GetValueOrDefault(t) + 1;
                continue;
            }
            var vanillaVariants = g.Where(e => !e.Pack).Concat(replacedVanilla[g.Key]).Select(e => (e.Type, e.Hash)).ToHashSet();
            var fresh = g.Where(e => e.Pack && !vanillaVariants.Contains((e.Type, e.Hash))).ToList();
            if (fresh.Count == 0) { asVanilla++; continue; }
            packProblems++;
            foreach (var e in fresh)
            {
                if (!byFile.TryGetValue(e.File, out var t)) byFile[e.File] = t = new SortedDictionary<uint, int>();
                t[e.Type] = t.GetValueOrDefault(e.Type) + 1;
            }
            var resident = g.FirstOrDefault(e => !e.Pack && e.File.Equals("c0001.anibnd.dcx", StringComparison.OrdinalIgnoreCase));
            if (shown++ < 25)
            {
                var variants = g.GroupBy(e => (e.Type, e.Hash)).Select(v => $"[type {v.Key.Type} md5 {v.Key.Hash[..8]}: {string.Join(" ", v.Select(e => (e.Pack ? "PACK " : "") + e.File).Distinct())}]");
                Console.WriteLine($"CONTENT CONFLICT 0x{g.Key:X8} ({(resident != null ? "c0001 holds it: the pack copy always gets the player's" : "load order decides")}): {string.Join(" ", variants)}");
            }
        }
        if (shown > 25) Console.WriteLine($"  … {shown - 25} more");
        foreach (var (file, t) in byFile) Console.WriteLine($"  PACK {file}: new content under shared ids, by bundle type {string.Join(", ", t.Select(kv => $"{kv.Key}: {kv.Value}"))}");
        Console.WriteLine($"registered ids (not network defs) with different content: {conflicts.Count} = {vanillaOnly} vanilla-only (baseline{(vanillaTypes.Count > 0 ? ": by type " + string.Join(", ", vanillaTypes.Select(kv => $"{kv.Key}: {kv.Value}")) : "")}) + {asVanilla} where the pack copies equal a vanilla anibnd's + {conflicts.Count - vanillaOnly - asVanilla} with new pack content");
        Console.WriteLine(packProblems == 0 ? "nmb-ids: 0 pack problems" : $"nmb-ids: {packProblems} pack problems");
        return packProblems == 0 ? 0 : 1;
    }
}
