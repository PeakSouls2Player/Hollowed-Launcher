using SoulsFormats;

namespace GearPort;

/// <summary>
/// fix-text --file FMG [--check 1]: puts right item text entries that a port left on a game's own placeholder text
/// (2026-12-03 text cleanup: DS2 52700000 Soul of Quelaag, a DS1 boss soul ported into the Collection DS2 pack, showed
/// DS2's unused "no text" entry as its name and "no text / no text" as its description). Rules\text-fixes.tsv:
/// "file  id  when  text" (file = the FMG's file name, e.g. itemname.fmg; \n = line break). An entry whose text, without
/// the "From DSx" origin line and can't-carry lines (<see cref="MergeDs2Text.Core"/>), is exactly <c>when</c> gets
/// <c>text</c>; a "From DSx" first line (DSCollection's OriginTagStep) stays on top. Any other text is left alone
/// (a later hand edit wins), so it is idempotent and safe to run after every pack build (Ds2Collection\tag-text.cmd).
/// A rule whose id has no entry adds it. FILE is edited in place: give a copy, never a live file.
/// --check 1: change nothing; exit 2 (listing them) while any rule's entry is missing, empty or still <c>when</c>.
/// </summary>
public static class TextFixes
{
    static string RulesFile => Program.Paths.TryGetValue("rules", out var r) ? r : Path.Combine(AppContext.BaseDirectory, "Rules", "text-fixes.tsv");

    static string Unescape(string s) => s.Replace("\\n", "\n");

    public static int Run()
    {
        bool check = Program.Paths.GetValueOrDefault("check", "0") == "1";
        if (!Program.Paths.TryGetValue("file", out var file) || !File.Exists(file) || !file.EndsWith(".fmg", StringComparison.OrdinalIgnoreCase))
        { Console.Error.WriteLine("fix-text --file FMG [--check 1] (a copy of e.g. the DS2 pack's itemname.fmg / detailedexplanation.fmg; Rules\\text-fixes.tsv)"); return 1; }
        string name = Path.GetFileName(file);
        var rules = File.ReadLines(RulesFile).Where(l => !l.StartsWith('#') && l.Trim() != "").Select(l => l.Split('\t'))
            .Where(c => c.Length >= 4 && c[0].Equals(name, StringComparison.OrdinalIgnoreCase))
            .Select(c => (Id: int.Parse(c[1]), When: Unescape(c[2]), Text: Unescape(c[3]))).ToList();
        var fmg = FMG.Read(file);
        int changed = 0; var problems = new List<string>();
        foreach (var r in rules)
        {
            var entries = fmg.Entries.Where(e => e.ID == r.Id).ToList();
            if (check)
            {
                if (entries.Count == 0 || entries.Any(e => string.IsNullOrEmpty(e.Text))) problems.Add($"MISSING {name} {r.Id}");
                else if (entries.Any(e => MergeDs2Text.Core(e.Text) == r.When)) problems.Add($"STILL {name} {r.Id}: {r.When.Replace("\n", "\\n")}");
                continue;
            }
            if (entries.Count == 0) { fmg.Entries.Add(new FMG.Entry(r.Id, r.Text)); changed++; Console.WriteLine($"added {name} {r.Id}"); continue; }
            foreach (var e in entries)
            {
                if (!string.IsNullOrEmpty(e.Text) && MergeDs2Text.Core(e.Text) != r.When) continue;   // already right, or a later edit
                var lines = (e.Text ?? "").Replace("\r", "").Split('\n');
                string origin = lines.Length > 1 && System.Text.RegularExpressions.Regex.IsMatch(lines[0], @"^From DS[123]$") ? lines[0] + "\n" : "";
                e.Text = origin + r.Text; changed++;
                Console.WriteLine($"fixed {name} {r.Id}");
            }
        }
        if (check)
        {
            foreach (var p in problems) Console.WriteLine(p);
            Console.WriteLine(problems.Count == 0 ? $"fix-text check: all {rules.Count} rules in place in {file}" : $"fix-text check FAILED: {problems.Count} of {rules.Count} rules in {file}");
            return problems.Count == 0 ? 0 : 2;
        }
        if (changed > 0) { fmg.Entries.Sort((x, y) => x.ID.CompareTo(y.ID)); AtomicFile.WriteAllBytes(file, fmg.Write()); }
        Console.WriteLine($"fix-text {name}: {rules.Count} rules, {changed} entries changed" + (changed > 0 ? "" : ", file not written"));
        return 0;
    }
}
