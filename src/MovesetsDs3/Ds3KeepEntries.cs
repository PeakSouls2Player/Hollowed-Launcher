using SoulsFormats;

namespace GearPort.MovesetsDs3;

/// <summary>
/// <c>ds3-keep-entries --ani IN.anibnd.dcx --to OUT.anibnd.dcx --keep 298:30000+34000,299:34000</c> (2026-12-03, entry budget):
/// keeps only the listed TAE entries of the listed categories (every other category untouched).
/// Why: DS3 gives each TAE entry of c0000.anibnd a global animation index in file order (vanilla categories below 268:
/// 7961 entries; a268-a297: 922 more, a298 starts at 8883) and binds only indexes up to ~8892 (8892 played, 8897 did not;
/// boots cte1/cte3/p4a, scratch\everyitem\hks\SURVEY.md (g)). A category added past that has to fit its few essential
/// entries into the room left; the rest fall back to the weapon's class category.
/// </summary>
public static class Ds3KeepEntries
{
    public static int Run(string[] args)
    {
        var P = Program.Paths;
        if (P.GetValueOrDefault("list") == "1")
        {
            // --list 1: every TAE file in binder order with its entry count and the global index range its entries get
            var (lb, _) = Ds3MovesetCore.ReadBnd(P["ani"]);
            int pos = 0;
            foreach (var f in lb.Files.Where(x => x.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase)))
            {
                int n = 0;
                try { n = f.Bytes.Length > 0 ? TAE.Read(f.Bytes).Animations.Count : 0; } catch { n = -1; }
                Console.WriteLine($"{f.ID - 5_000_000}	{n}	{pos}	{pos + Math.Max(n, 0) - 1}");
                pos += Math.Max(n, 0);
            }
            Console.WriteLine($"total	{pos}");
            return 0;
        }
        var keep = P["keep"].Split(',').Select(x => x.Split(':')).ToDictionary(x => int.Parse(x[0]), x => x[1].Split('+').Select(long.Parse).ToHashSet());
        var (ani, comp) = Ds3MovesetCore.ReadBnd(P["ani"]);
        // --from OTHER.anibnd.dcx: the kept categories' TAE files are taken from there (added, or replacing this binder's)
        if (P.TryGetValue("from", out var fromPath))
        {
            var (other, _) = Ds3MovesetCore.ReadBnd(fromPath);
            foreach (int cat in keep.Keys)
            {
                var src = other.Files.FirstOrDefault(x => x.ID == 5_000_000 + cat) ?? throw new InvalidDataException($"{fromPath} has no a{cat:D3}.tae");
                ani.Files.RemoveAll(x => x.ID == src.ID);
                int at = ani.Files.FindIndex(x => x.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase) && x.ID > src.ID);
                ani.Files.Insert(at < 0 ? ani.Files.Count : at, new BinderFile(src.Flags, src.ID, src.Name, src.Bytes));
                Console.WriteLine($"a{cat:D3}.tae taken from {fromPath}");
            }
        }
        foreach (var (cat, ids) in keep)
        {
            var f = ani.Files.FirstOrDefault(x => x.ID == 5_000_000 + cat) ?? throw new InvalidDataException($"no a{cat:D3}.tae");
            var t = TAE.Read(f.Bytes);
            var missing = ids.Where(i => t.Animations.All(a => a.ID != i)).ToList();
            if (missing.Count > 0) throw new InvalidDataException($"a{cat:D3} has no entry {string.Join(",", missing)}");
            // an entry kept must not import one that goes (ImportOtherAnim inside the category)
            foreach (var a in t.Animations.Where(a => ids.Contains(a.ID)))
                if (a.MiniHeader is TAE.Animation.AnimMiniHeader.ImportOtherAnim imp && imp.ImportFromAnimID / 1_000_000 == cat && !ids.Contains(imp.ImportFromAnimID % 1_000_000))
                    throw new InvalidDataException($"a{cat:D3} {a.ID} imports {imp.ImportFromAnimID}, which is not kept");
            int before = t.Animations.Count;
            t.Animations = t.Animations.Where(a => ids.Contains(a.ID)).ToList();
            f.Bytes = t.Write();
            Console.WriteLine($"a{cat:D3}: {before} -> {t.Animations.Count} entries ({string.Join(",", t.Animations.Select(a => a.ID))})");
        }
        // --drop C,C: remove those categories' TAE files altogether (their weapons must not use them)
        foreach (var c in P.GetValueOrDefault("drop", "")!.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse))
            Console.WriteLine($"a{c:D3}.tae: {(ani.Files.RemoveAll(x => x.ID == 5_000_000 + c) > 0 ? "removed" : "not there")}");
        // --move-before N: the kept categories' TAE files go right before aN.tae in the binder (file order may decide their
        // animation index: a317 would otherwise come after the 102 entries of vanilla a300-a316)
        if (P.TryGetValue("move-before", out var mb))
        {
            int target = 5_000_000 + int.Parse(mb);
            var moved = ani.Files.Where(x => keep.ContainsKey(x.ID - 5_000_000) && x.ID > target).ToList();
            foreach (var m in moved) ani.Files.Remove(m);
            int at = ani.Files.FindIndex(x => x.ID == target);
            if (at < 0) throw new InvalidDataException($"no a{mb}.tae to move before");
            ani.Files.InsertRange(at, moved);
            Console.WriteLine($"moved before a{mb}.tae: {string.Join(", ", moved.Select(x => x.ID - 5_000_000))}");
        }
        File.WriteAllBytes(P["to"], comp != null ? DCX.Compress(ani.Write(), comp) : ani.Write());
        Console.WriteLine($"written {P["to"]}");
        return 0;
    }
}
