using SoulsFormats;

namespace GearPort;

/// <summary>tae-list ANIBND [FILTER] (2026-11-16, spell-look): the TAE files of an anibnd and, per TAE, its animation id
/// range and count; with FILTER (a substring of the TAE file name, or "id:N" for one animation id) every animation of the
/// matching TAEs: id, clip import (ImportHKXSourceAnimID / AnimFileReference), event count and event types. Read-only.</summary>
public static class TaeList
{
    public static int Run(string[] args)
    {
        var pos = Program.WithoutOptions(args);
        string filter = pos.Length > 2 ? pos[2] : "";
        long want = filter.StartsWith("id:") ? long.Parse(filter[3..]) : -1;
        // a loose DS2 TAE (c000100_pl.tae, 2026-12-03): every event of animation id:N (type, start-end s, params hex)
        if (pos[1].EndsWith(".tae", StringComparison.OrdinalIgnoreCase))
        {
            var t2 = Lordran.Tools.Formats.Ds2TaeFile.Read(File.ReadAllBytes(pos[1]));
            foreach (var a in t2.Anims.Where(a => want < 0 || a.Id == want))
            {
                var ev = Lordran.Tools.Formats.Ds2TaeFile.Events(a);
                Console.WriteLine($"{a.Id}\t{ev.Count} events");
                if (want >= 0) foreach (var e in ev) Console.WriteLine($"  {e.Type}\t{e.Start:0.###}-{e.End:0.###}\t{Convert.ToHexString(e.Params)}");
            }
            return 0;
        }
        if (pos[1] == "ds2")
        {   // tae-list ds2 ANIM...: DS2 c000100_pl events of attackAnims (and the c0001 clip each plays)
            var src = MovesetsDsr.Ds2ClipSource.Open(Movesets.Ds2MovesetPorter.Ds2DataDir());
            if (pos.Length > 3 && pos[2] == "class")
            {
                foreach (var n in src.Named().Where(n => n.Cc == int.Parse(pos[3])).OrderBy(n => n.Hh).ThenBy(n => n.Nn)) Console.WriteLine($"a{n.Cc:D2}_{n.Hh:D2}_{n.Nn:D4} clip {n.Clip} {src.Clip(n.Clip).Duration:0.000} s tae {src.HasTae(n.Cc * 1_000_000 + n.Hh * 10_000 + n.Nn)}");
                return 0;
            }
            foreach (int anim in pos.Skip(2).Select(int.Parse))
            {
                var (clip, how) = src.ClipOf(anim);
                Console.WriteLine($"ds2 {anim}: {how}{(clip >= 0 ? $", {src.Clip(clip).Duration:0.000} s" : "")}");
                foreach (var e in src.Events(anim)) Console.WriteLine($"   type {e.Type}\t{e.S:0.000}-{e.E:0.000}");
            }
            return 0;
        }
        if (BND3.Is(pos[1])) return Dsr(pos);
        var bnd = BND4.Read(pos[1]);
        foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase)))
        {
            TAE tae;
            try { tae = TAE.Read(f.Bytes); } catch (Exception e) { Console.WriteLine($"{Path.GetFileName(f.Name)}: unreadable ({e.Message})"); continue; }
            var ids = tae.Animations.Select(a => a.ID).ToList();
            string name = Path.GetFileName(f.Name.Replace('\\', '/'));
            if (want < 0 && (filter.Length == 0 || !name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            {
                if (filter.Length == 0) Console.WriteLine($"{name}\tid {tae.ID}\t{ids.Count} anims\t{(ids.Count > 0 ? ids.Min() : 0)}..{(ids.Count > 0 ? ids.Max() : 0)}");
                continue;
            }
            foreach (var a in tae.Animations.Where(a => want < 0 || a.ID == want))
            {
                string imp = a.MiniHeader is TAE.Animation.AnimMiniHeader.ImportOtherAnim io ? $"import {io.ImportFromAnimID}"
                           : a.MiniHeader is TAE.Animation.AnimMiniHeader.Standard st ? $"std hkx {(st.ImportsHKX ? st.ImportHKXSourceAnimID.ToString() : "own")}" : "?";
                var types = string.Join(",", a.Events.GroupBy(e => e.Type).OrderBy(g => g.Key).Select(g => $"{g.Key}x{g.Count()}"));
                Console.WriteLine($"{name}\t{a.ID}\t{imp}\t{a.Events.Count} events\t{types}");
                if (want >= 0)
                    foreach (var e in a.Events.OrderBy(e => e.StartTime))
                    {
                        var p = e.GetParameterBytes(false);
                        Console.WriteLine($"   type {e.Type}\t{e.StartTime:0.000}-{e.EndTime:0.000}\t{string.Join(",", Enumerable.Range(0, p.Length / 4).Select(i => BitConverter.ToInt32(p, i * 4)))}");
                    }
            }
        }
        return 0;
    }

    /// <summary>DSR (BND3 c0000.anibnd.dcx): tae-list ANIBND CAT [LOCAL...] lists TAE a{CAT}'s entries (import / clip) and,
    /// for the listed locals (all when none), every event: type, start-end, parameter ints. Without CAT: the TAE ids.</summary>
    static int Dsr(string[] pos)
    {
        var bnd = BND3.Read(pos[1]);
        var taes = bnd.Files.Where(f => f.ID >= 5000000 && f.ID < 6000000).ToDictionary(f => f.ID - 5000000, f => f);
        if (pos.Length < 3) { Console.WriteLine(string.Join(" ", taes.Keys.OrderBy(k => k).Select(k => $"a{k}"))); return 0; }
        int cat = int.Parse(pos[2]);
        var want = pos.Skip(3).Select(int.Parse).ToHashSet();
        var tae = MovesetsDsr.DsrTae.Read(taes[cat].Bytes);
        foreach (var a in tae.Anims.Where(a => want.Count == 0 || want.Contains((int)a.Id)))
        {
            string how = a.FileType == 1 ? $"import {a.ImportFromId}" : a.ImportsHkx ? $"hkx {a.ImportHkxSourceId}" : $"own clip {cat * 10000 + a.Id}";
            Console.WriteLine($"a{cat} {a.Id}\t{how}\t{a.Events.Count} events");
            if (want.Count == 0) continue;
            foreach (var e in a.Events.OrderBy(e => e.Start))
            {
                var p = e.Params ?? [];
                var ints = Enumerable.Range(0, p.Length / 4).Select(i => BitConverter.ToInt32(p, i * 4));
                Console.WriteLine($"   type {e.Type}\t{e.Start:0.000}-{e.End:0.000}\t{string.Join(",", ints)}");
            }
        }
        return 0;
    }
}
