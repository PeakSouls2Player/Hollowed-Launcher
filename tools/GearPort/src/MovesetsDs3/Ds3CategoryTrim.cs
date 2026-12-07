using System.Text;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.MovesetsDs3;

/// <summary>
/// <c>ds3-category-trim --chr DIR --reg DATA0 [--cats 268-299] [--report FILE] [--apply OUTDIR]</c> (2026-12-03): frees behaviour
/// selector room (DS3 indexes each attack selector's clips with a signed byte: at most
/// <see cref="Ds3Behavior.MaxCmsgChildren"/>) by removing entries of ported categories that change nothing. An entry (C, L)
/// is removed only when, for every EquipParamWeapon row whose spAtkCategory is C, the game's fallback without it (the row's
/// wepmotionCategory TAE, entry L) ends in the SAME final TAE entry (same events) and the same clip as aC's entry does
/// (import chains followed). Everything else is kept: a ported clip, own events or a weapon-art import that the class
/// does not have is the item's own. Without --apply only the report (one line per (C, L): kept / trim and why).
/// With --apply: OUTDIR\c0000.anibnd.dcx (aC.tae without the trimmed entries) and OUTDIR\c0000.behbnd.dcx (their selector
/// children removed; the clip generators stay, unreferenced). Clips in c0000_a9x are not touched.
/// </summary>
public static class Ds3CategoryTrim
{
    public sealed record Final(int Tae, long Id, int Clip);

    public static int Run(string[] args)
    {
        string chr = Program.Paths["chr"], regPath = Program.Paths["reg"];
        var range = Program.Paths.GetValueOrDefault("cats", "268-299").Split('-');
        int lo = int.Parse(range[0]), hi = int.Parse(range[^1]);
        var (ani, aniComp) = Ds3MovesetCore.ReadBnd(Path.Combine(chr, "c0000.anibnd.dcx"));
        var (beh, behComp) = Ds3MovesetCore.ReadBnd(Path.Combine(chr, "c0000.behbnd.dcx"));
        var reg = new Ds1ToDs3.Ds3Regulation(regPath);
        var wp = reg["EquipParamWeapon"];
        var taes = new Dictionary<int, (BinderFile F, TAE T)>();
        foreach (var f in ani.Files.Where(f => f.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase) && f.Bytes.Length > 0))
        {
            string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
            if (int.TryParse(n[1..], out int k)) try { taes[k] = (f, TAE.Read(f.Bytes)); } catch { }
        }
        Final? Resolve(int t, long l, int depth = 0)
        {
            if (depth > 6 || !taes.TryGetValue(t, out var x) || x.T.Animations.FirstOrDefault(a => a.ID == l) is not { } e) return null;
            return e.MiniHeader switch
            {
                TAE.Animation.AnimMiniHeader.ImportOtherAnim imp => Resolve(imp.ImportFromAnimID / 1_000_000, imp.ImportFromAnimID % 1_000_000, depth + 1),
                TAE.Animation.AnimMiniHeader.Standard s when s.ImportsHKX && s.ImportHKXSourceAnimID > 0 => new(t, l, s.ImportHKXSourceAnimID),
                _ => new(t, l, t * 1_000_000 + (int)l),
            };
        }
        var users = wp.Rows.GroupBy(r => I(r, "spAtkCategory")).ToDictionary(g => g.Key, g => g.Select(r => (Id: r.ID, Motion: I(r, "wepmotionCategory"))).ToList());
        var rep = new StringBuilder("category\tlocal\tresult\tentry\tfallbacks\tusers\n");
        var trim = new HashSet<(int C, long L)>();
        int kept = 0;
        foreach (int c in taes.Keys.Where(k => k >= lo && k <= hi).Order())
        {
            var us = users.GetValueOrDefault(c) ?? [];
            string who = us.Count == 0 ? "-" : string.Join(",", us.Select(u => $"{u.Id}/a{u.Motion}"));
            foreach (var e in taes[c].T.Animations.OrderBy(a => a.ID))
            {
                var mine = Resolve(c, e.ID);
                var fbs = us.Select(u => u.Motion).Distinct().Select(m => (m, F: Resolve(m, e.ID))).ToList();
                bool same = us.Count > 0 && mine != null && fbs.All(f => f.F == mine);
                string why = us.Count == 0 ? "kept (no weapon row uses the category)" : mine == null ? "kept (entry does not resolve)" : same ? "trim (the class gives the same entry and clip)" : "kept (own)";
                if (same) trim.Add((c, e.ID)); else kept++;
                rep.Append($"{c}\t{e.ID:D6}\t{why}\t{Fmt(mine)}\t{string.Join(" ", fbs.Select(f => $"a{f.m}:{Fmt(f.F)}"))}\t{who}\n");
            }
        }
        string report = Program.Paths.GetValueOrDefault("report", Path.Combine(Program.Paths["out"], "ds3-category-trim.tsv"));
        File.WriteAllText(report, rep.ToString());
        Console.WriteLine($"ds3-category-trim: categories {lo}-{hi}: {trim.Count} entries can go without a behaviour change, {kept} kept; report {report}");
        if (!Program.Paths.TryGetValue("apply", out var outDir)) return 0;
        Directory.CreateDirectory(outDir);
        foreach (var g in trim.GroupBy(t => t.C))
        {
            var (f, t) = taes[g.Key];
            var drop = g.Select(x => x.L).ToHashSet();
            t.Animations = t.Animations.Where(a => !drop.Contains(a.ID)).ToList();
            f.Bytes = t.Write();
        }
        var names = trim.Select(t => Ds3Behavior.AnimName(t.C, (int)t.L)).ToHashSet();
        var b = new Ds3Behavior(beh);
        int removed = b.RemoveChildren(names);
        b.Save([]);
        File.WriteAllBytes(Path.Combine(outDir, "c0000.anibnd.dcx"), aniComp != null ? DCX.Compress(ani.Write(), aniComp) : ani.Write());
        File.WriteAllBytes(Path.Combine(outDir, "c0000.behbnd.dcx"), behComp != null ? DCX.Compress(beh.Write(), behComp) : beh.Write());
        Console.WriteLine($"ds3-category-trim --apply: {trim.Count} TAE entries and {removed} selector children removed → {outDir}");
        return 0;
    }

    static string Fmt(Final? f) => f == null ? "none" : $"a{f.Tae}#{f.Id}@{f.Clip}";
}
