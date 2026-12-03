using SoulsFormats;

namespace GearPort;

/// <summary>
/// port-tags --game ds3|ds2 --file FILE: the "can't carry" description lines (anim survey 2026-12-01) for ported items in DS3
/// and DS2, the counterpart of port-dsr-tags for DSR. A ported item whose special the target game cannot host still works as
/// its template; its long description gets one line "&lt;Thing&gt; not available in DS2|DS3: &lt;reason&gt;" right after
/// the first line when that is the "From DSx" origin tag (DSCollection's OriginTagStep), else as the first line, so the
/// origin tag the launcher puts on top at the next launch lands right above it (as DSR's "Spell parry: no effect in DS1").
/// <list type="bullet">
/// <item>ds3 (Rules/ds3-tags.tsv): FILE = an item_dlc2.msgbnd.dcx (Bonfire Collection's data\ds3-build\msg\engus); entries
/// id..id+9999 (infusions) of every weapon long-description FMG (25, DLC1 222, DLC2 262).</item>
/// <item>ds2 (Rules/ds2-tags.tsv): FILE = a detailedexplanation.fmg (the Collection DS2 pack's gamedata\menu\text\english);
/// entry id. Ds2Collection's tag-text.cmd runs it (and the check) after every pack build / ds1gear apply.</item>
/// </list>
/// Rules: "id  name  line  [replaces]"; replaces = an older line for the same thing that is taken out first. Idempotent (a
/// line already there is left alone). line "-" (2026-12-03) = retired: the item now carries the thing; only the line in
/// "replaces" is taken out. FILE is edited in place: give a copy, never a live file.
/// --check 1: change nothing; exit 2 (listing them) unless every rule line is in place (in its entry, at its place, the
/// replaced line gone).
/// </summary>
public static class CantCarryTags
{
    static string Rules(string name) => Program.Paths.TryGetValue("rules", out var r) ? r : Path.Combine(AppContext.BaseDirectory, "Rules", name);

    static readonly System.Text.RegularExpressions.Regex OriginLine = new(@"^From DS[123]\r?$");

    /// <summary>Index of the line the tag line belongs at: 1 after a "From DSx" first line, else 0.</summary>
    static int Slot(string[] lines) => lines.Length > 0 && OriginLine.IsMatch(lines[0]) ? 1 : 0;

    public static int Run()
    {
        string game = Program.Paths.GetValueOrDefault("game", "");
        bool check = Program.Paths.GetValueOrDefault("check", "0") == "1";
        if (game is not ("ds2" or "ds3") || !Program.Paths.TryGetValue("file", out var file) || !File.Exists(file))
        { Console.Error.WriteLine("port-tags --game ds3|ds2 --file FILE [--check 1] (ds3: an item_dlc2.msgbnd.dcx, ds2: a detailedexplanation.fmg; a copy)"); return 1; }
        string rules = Rules($"{game}-tags.tsv");
        var want = File.ReadLines(rules).Where(l => !l.StartsWith('#') && l.Trim() != "").Select(l => l.Split('\t'))
            .Select(c => (Id: int.Parse(c[0]), Name: c[1], Line: c[2], Replaces: c.Length > 3 ? c[3] : "")).ToList();
        int span = game == "ds3" ? 10000 : 1;
        int n = 0; var report = new List<string>();
        var seen = new HashSet<int>();
        byte[]? Tag(byte[] fmgBytes, string what)
        {
            var fmg = FMG.Read(fmgBytes); int k = 0;
            foreach (var e in fmg.Entries.Where(e => e.Text != null))
                foreach (var w in want.Where(w => e.ID >= w.Id && e.ID < w.Id + span))
                {
                    seen.Add(w.Id);
                    var lines = e.Text.Split('\n');
                    if (check)
                    {
                        int at = Array.FindIndex(lines, l => l.TrimEnd('\r') == w.Line);
                        if (w.Line != "-" && at != Slot(lines)) report.Add($"MISSING {what} {e.ID} ({w.Name}): {w.Line}" + (at < 0 ? "" : $" (at line {at + 1}, not {Slot(lines) + 1})"));
                        if (w.Replaces != "" && lines.Any(l => l.TrimEnd('\r') == w.Replaces)) report.Add($"STALE {what} {e.ID} ({w.Name}): {w.Replaces}");
                        continue;
                    }
                    string t = e.Text;
                    if (w.Replaces != "") t = string.Join("\n", t.Split('\n').Where(l => l.TrimEnd('\r') != w.Replaces)).TrimEnd('\n');
                    lines = t.Split('\n');
                    if (w.Line != "-" && !lines.Any(l => l.TrimEnd('\r') == w.Line))
                        t = string.Join("\n", lines.Take(Slot(lines)).Append(w.Line).Concat(lines.Skip(Slot(lines))));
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
        foreach (var w in want.Where(w => !seen.Contains(w.Id))) report.Add($"MISSING {w.Id} ({w.Name}): no such entry in {Path.GetFileName(file)}");
        foreach (var l in report) Console.WriteLine(l);
        if (check)
        {
            Console.WriteLine(report.Count == 0
                ? $"port-tags {game} check: all {want.Count} rule lines in place in {file}"
                : $"port-tags {game} check FAILED: {report.Count} problem(s) in {file} ({rules})");
            return report.Count == 0 ? 0 : 2;
        }
        Console.WriteLine($"port-tags {game}: {n} entries changed in {file} ({rules})");
        return 0;
    }
}
