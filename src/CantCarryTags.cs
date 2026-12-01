using SoulsFormats;

namespace GearPort;

/// <summary>
/// port-tags --game ds3|ds2 --file FILE: the "can't carry" description lines (anim survey 2026-12-01) for ported items in DS3
/// and DS2, the counterpart of port-dsr-tags for DSR. A ported item whose special the target game cannot host still works as
/// its template; its long description gets one line "&lt;Thing&gt; not available in DS2|DS3: &lt;reason&gt;" right after
/// the first line (the "From DSx" origin tag), as DSR's "Spell parry: no effect in DS1".
/// <list type="bullet">
/// <item>ds3 (Rules/ds3-tags.tsv): FILE = an item_dlc2.msgbnd.dcx (Bonfire Collection's data\ds3-build\msg\engus); entries
/// id..id+9999 (infusions) of every weapon long-description FMG (25, DLC1 222, DLC2 262).</item>
/// <item>ds2 (Rules/ds2-tags.tsv): FILE = a detailedexplanation.fmg (the Collection DS2 pack's gamedata\menu\text\english);
/// entry id.</item>
/// </list>
/// Rules: "id  name  line  [replaces]"; replaces = an older line for the same thing that is taken out first. Idempotent (a
/// line already there is left alone). FILE is edited in place: give a copy, never a live file.
/// </summary>
public static class CantCarryTags
{
    static string Rules(string name) => Program.Paths.TryGetValue("rules", out var r) ? r : Path.Combine(AppContext.BaseDirectory, "Rules", name);

    public static int Run()
    {
        string game = Program.Paths.GetValueOrDefault("game", "");
        if (game is not ("ds2" or "ds3") || !Program.Paths.TryGetValue("file", out var file) || !File.Exists(file))
        { Console.Error.WriteLine("port-tags --game ds3|ds2 --file FILE (ds3: an item_dlc2.msgbnd.dcx, ds2: a detailedexplanation.fmg; a copy)"); return 1; }
        string rules = Rules($"{game}-tags.tsv");
        var want = File.ReadLines(rules).Where(l => !l.StartsWith('#') && l.Trim() != "").Select(l => l.Split('\t'))
            .Select(c => (Id: int.Parse(c[0]), Line: c[2], Replaces: c.Length > 3 ? c[3] : "")).ToList();
        int span = game == "ds3" ? 10000 : 1;
        int n = 0; var report = new List<string>();
        byte[]? Tag(byte[] fmgBytes, string what)
        {
            var fmg = FMG.Read(fmgBytes); int k = 0;
            foreach (var e in fmg.Entries.Where(e => e.Text != null))
                foreach (var w in want.Where(w => e.ID >= w.Id && e.ID < w.Id + span))
                {
                    string t = e.Text;
                    if (w.Replaces != "") t = string.Join("\n", t.Split('\n').Where(l => l.TrimEnd('\r') != w.Replaces)).TrimEnd('\n');
                    if (!t.Split('\n').Any(l => l.TrimEnd('\r') == w.Line))
                    {
                        int nl = t.IndexOf('\n');
                        t = nl < 0 ? t + "\n" + w.Line : t[..(nl + 1)] + w.Line + "\n" + t[(nl + 1)..];
                    }
                    if (t != e.Text) { e.Text = t; k++; report.Add($"{what} {e.ID}: {w.Line}"); }
                }
            n += k;
            return k > 0 ? fmg.Write() : null;
        }
        if (game == "ds2")
        {
            if (Tag(File.ReadAllBytes(file), Path.GetFileName(file)) is { } b) AtomicFile.WriteAllBytes(file, b);
        }
        else
        {
            var raw = DCX.Decompress(File.ReadAllBytes(file), out var comp); var bnd = BND4.Read(raw.ToArray());
            foreach (var f in bnd.Files.Where(f => f.ID is 25 or 222 or 262))
                if (Tag(f.Bytes.ToArray(), $"{f.ID} {Path.GetFileName(f.Name)}") is { } b) f.Bytes = b;
            if (n > 0) AtomicFile.WriteAllBytes(file, DCX.Compress(bnd.Write(), comp));
        }
        foreach (var l in report) Console.WriteLine(l);
        Console.WriteLine($"port-tags {game}: {n} entries changed in {file} ({rules})");
        return 0;
    }
}
