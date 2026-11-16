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
        var bnd = BND4.Read(pos[1]);
        string filter = pos.Length > 2 ? pos[2] : "";
        long want = filter.StartsWith("id:") ? long.Parse(filter[3..]) : -1;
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
            }
        }
        return 0;
    }
}
