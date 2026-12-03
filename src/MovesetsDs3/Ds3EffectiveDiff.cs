using System.Text;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.MovesetsDs3;

/// <summary>
/// <c>ds3-effective-diff --before-chr DIR --before-reg DATA0 --after-chr DIR --after-reg DATA0 [--report FILE]</c> (2026-12-03,
/// read-only): what every DS3 weapon row plays, before and after a build. Per distinct (spAtkCategory, wepmotionCategory)
/// pair of EquipParamWeapon and per animation id L of either TAE: the TAE the game takes it from (the override when it has
/// L, else the class), the final entry after ImportOtherAnim chains (= the events), the clip, and whether a behaviour
/// selector of animId L holds a child named for the chosen category (no child: the selector plays another clip). Lists
/// every (row group, L) that differs; exit 2 if a row outside --expect-rows ID+ID differs.
/// </summary>
public static class Ds3EffectiveDiff
{
    sealed class Side
    {
        public readonly Dictionary<int, TAE> Taes = [];
        public readonly HashSet<string> Children = [];   // "animId|aCCC_LLLLLL"
        public readonly List<(int Id, int Sp, int Mo)> Rows = [];
        public Side(string chr, string reg)
        {
            var (ani, _) = Ds3MovesetCore.ReadBnd(Path.Combine(chr, "c0000.anibnd.dcx"));
            foreach (var f in ani.Files.Where(f => f.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase) && f.Bytes.Length > 0))
            {
                string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
                if (int.TryParse(n[1..], out int k)) try { Taes[k] = TAE.Read(f.Bytes); } catch { }
            }
            var (beh, _) = Ds3MovesetCore.ReadBnd(Path.Combine(chr, "c0000.behbnd.dcx"));
            var b = new Ds3Behavior(beh);
            foreach (var m in b.Cmsgs) foreach (var k in m.Children) if (k >= 0 && b.ClipAnim.TryGetValue(k, out var a)) Children.Add($"{m.AnimId}|{a}");
            var wp = new Ds1ToDs3.Ds3Regulation(reg)["EquipParamWeapon"];
            foreach (var r in wp.Rows) Rows.Add((r.ID, I(r, "spAtkCategory"), I(r, "wepmotionCategory")));
        }
        public IEnumerable<long> Ids(int t) => Taes.TryGetValue(t, out var x) ? x.Animations.Select(a => a.ID) : [];
        string Final(int t, long l, int depth = 0)
        {
            if (depth > 6 || !Taes.TryGetValue(t, out var x) || x.Animations.FirstOrDefault(a => a.ID == l) is not { } e) return "broken";
            return e.MiniHeader switch
            {
                TAE.Animation.AnimMiniHeader.ImportOtherAnim imp => Final(imp.ImportFromAnimID / 1_000_000, imp.ImportFromAnimID % 1_000_000, depth + 1),
                TAE.Animation.AnimMiniHeader.Standard s when s.ImportsHKX && s.ImportHKXSourceAnimID > 0 => $"a{t}#{l}@{s.ImportHKXSourceAnimID}",
                _ => $"a{t}#{l}@{t * 1_000_000 + l}",
            };
        }
        public string Play(int sp, int mo, long l)
        {
            int t = sp != 0 && sp != mo && Taes.TryGetValue(sp, out var o) && o.Animations.Any(a => a.ID == l) ? sp : mo;
            if (!Taes.TryGetValue(t, out var c) || !c.Animations.Any(a => a.ID == l)) return "-";
            string child = Ds3Behavior.AnimName(t, (int)l);
            bool hosted = Children.Contains($"{l}|{child}");
            return $"{Final(t, l)}{(hosted ? "" : " (no selector child " + child + ")")}";
        }
    }

    public static int Run(string[] args)
    {
        var a = new Side(Program.Paths["before-chr"], Program.Paths["before-reg"]);
        var b = new Side(Program.Paths["after-chr"], Program.Paths["after-reg"]);
        var expect = Program.Paths.GetValueOrDefault("expect-rows", "").Split('+', ',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();
        var before = a.Rows.ToDictionary(r => r.Id);
        var after = b.Rows.ToDictionary(r => r.Id);
        var sb = new StringBuilder("rows\tbefore spAtk/motion\tafter spAtk/motion\tlocal\tbefore\tafter\n");
        int pairs = 0, diffs = 0; var badRows = new HashSet<int>();
        var groups = after.Values.GroupBy(r => (Bs: before.TryGetValue(r.Id, out var x) ? (x.Sp, x.Mo) : (-1, -1), As: (r.Sp, r.Mo)));
        foreach (var g in groups)
        {
            var (bs, asd) = g.Key;
            var ids = a.Ids(bs.Item1).Concat(a.Ids(bs.Item2)).Concat(b.Ids(asd.Sp)).Concat(b.Ids(asd.Mo)).Distinct().Order().ToList();
            pairs++;
            foreach (long l in ids)
            {
                string x = bs.Item1 < 0 ? "(no row)" : a.Play(bs.Item1, bs.Item2, l), y = b.Play(asd.Sp, asd.Mo, l);
                if (x == y) continue;
                diffs++;
                var rows = g.Select(r => r.Id).ToList();
                foreach (int r in rows.Where(r => !expect.Contains(r))) badRows.Add(r);
                sb.Append($"{(rows.Count <= 6 ? string.Join(",", rows) : $"{rows.Count} rows ({rows[0]}...)")}\t{bs.Item1}/{bs.Item2}\t{asd.Sp}/{asd.Mo}\t{l:D6}\t{x}\t{y}\n");
            }
        }
        string report = Program.Paths.GetValueOrDefault("report", Path.Combine(Program.Paths["out"], "ds3-effective-diff.tsv"));
        File.WriteAllText(report, sb.ToString());
        Console.WriteLine($"ds3-effective-diff: {after.Count} rows in {pairs} (spAtk, motion) groups; {diffs} (group, id) differences; rows outside --expect-rows that differ: {badRows.Count}{(badRows.Count > 0 ? " (" + string.Join(",", badRows.Take(10)) + ")" : "")}; report {report}");
        return badRows.Count == 0 ? 0 : 2;
    }
}
