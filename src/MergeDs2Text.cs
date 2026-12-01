using SoulsFormats;

namespace GearPort;

/// <summary>
/// merge-ds2-text --from A --into B --ids FILE [--check 1]: puts an add-only install's own item text entries (ids = FILE, one
/// id per line, '#' comments; e.g. Ds2Collection\ds1gear\install\new-items.tsv) from FMG A into the pack's FMG B, leaving
/// every other entry of B alone. Replaces Ds2Collection\ds1gear\apply.cmd's whole-file copy of its 11-08 itemname /
/// detailedexplanation.fmg, which dropped everything added to the pack text later (DS2 goods, DS3 rings, tag lines).
/// <list type="bullet">
/// <item>An id with no entry (or an empty one) in B gets A's text.</item>
/// <item>An id B already has is kept as B has it: same text once the "From DSx" origin line (DSCollection's OriginTagStep)
/// and can't-carry lines ("... not available in DS1|DS2|DS3: ...", port-tags) are left out = in place; different = B's
/// later edit (e.g. 7917000 Manus Catalyst's hand-written moveset line), kept and listed ("kept").</item>
/// </list>
/// B is written only when an entry was added (so a merge with nothing new leaves it byte-identical). --check 1: changes
/// nothing; exit 2 unless every id with text in A has a non-empty entry in B. Ids with no text in A are skipped.
/// </summary>
public static class MergeDs2Text
{
    static readonly System.Text.RegularExpressions.Regex Decoration =
        new(@"^(From DS[123]|.+ not available in DS[123]: .+)$");

    /// <summary>The text without origin and can't-carry lines, line ends normalised.</summary>
    public static string Core(string? text) => string.Join("\n", (text ?? "").Replace("\r", "").Split('\n')
        .Where(l => !Decoration.IsMatch(l)));

    public static int Run()
    {
        var p = Program.Paths;
        bool check = p.GetValueOrDefault("check", "0") == "1";
        if (!p.TryGetValue("from", out var from) || !p.TryGetValue("into", out var into) || !p.TryGetValue("ids", out var idsFile)
            || !File.Exists(from) || !File.Exists(into) || !File.Exists(idsFile))
        { Console.Error.WriteLine("merge-ds2-text --from FMG --into PACK_FMG --ids FILE [--check 1]"); return 1; }
        var ids = File.ReadLines(idsFile).Select(l => l.Split('\t')[0].Trim()).Where(l => l != "" && !l.StartsWith('#'))
            .Select(int.Parse).Distinct().ToList();
        var a = FMG.Read(from); var b = FMG.Read(into);
        var aById = a.Entries.GroupBy(e => e.ID).ToDictionary(g => g.Key, g => g.Last().Text);
        var bById = b.Entries.GroupBy(e => e.ID).ToDictionary(g => g.Key, g => g.Last());
        string name = Path.GetFileName(into);
        int added = 0, same = 0, kept = 0, empty = 0, missing = 0;
        foreach (var id in ids)
        {
            bById.TryGetValue(id, out var be);
            // an id the install itself has no text for (e.g. 24102100 in both ds1gear FMGs): nothing to merge or check
            if (!aById.TryGetValue(id, out var at) || string.IsNullOrEmpty(at)) { empty++; continue; }
            if (check)
            {
                if (string.IsNullOrEmpty(be?.Text)) { Console.WriteLine($"MISSING {name} {id}"); missing++; }
                continue;
            }
            if (be == null) { b.Entries.Add(new FMG.Entry(id, at)); added++; Console.WriteLine($"added {name} {id}"); }
            else if (string.IsNullOrEmpty(be.Text)) { be.Text = at; added++; Console.WriteLine($"added {name} {id}"); }
            else if (Core(be.Text) == Core(at)) same++;
            else { kept++; Console.WriteLine($"kept {name} {id} (the pack's text differs from {Path.GetFileName(from)}'s; pack's kept)"); }
        }
        if (check)
        {
            Console.WriteLine(missing == 0 ? $"merge-ds2-text check: all {ids.Count - empty} ids with text are in {into}"
                : $"merge-ds2-text check FAILED: {missing} of {ids.Count - empty} ids missing in {into}");
            return missing == 0 ? 0 : 2;
        }
        if (added > 0)
        {
            b.Entries.Sort((x, y) => x.ID.CompareTo(y.ID));
            AtomicFile.WriteAllBytes(into, b.Write());
        }
        Console.WriteLine($"merge-ds2-text {name}: {ids.Count} ids, {added} added, {same} in place, {kept} kept (pack differs), " +
                          $"{empty} without text in the install; no other entry touched ({b.Entries.Count} in file)" +
                          (added > 0 ? "" : ", file not written"));
        return 0;
    }
}