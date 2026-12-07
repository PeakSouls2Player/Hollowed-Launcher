using SoulsFormats;

namespace GearPort.MovesetsDs3;

/// <summary>
/// <c>ds3-register-aliased --beh IN.behbnd.dcx --to OUT.behbnd.dcx --regs REGS[,REGS] --cats 298,299,317 [--cap 6642]</c>
/// (2026-12-03, binding cap): registers categories in c0000.behbnd from the movesets fronts' regs.tsv (category, local, kind,
/// source, templates) like <see cref="Ds3MovesetCore.Assemble"/>, but an entry that plays another clip (kind "hkx": the
/// category's own clip of another id; "import": another category's TAE entry) gets a clip generator whose animationName is
/// that clip's existing name, so only kind "clip" entries add animation names.
/// Why: DS3 gives a clip generator an animation (internalId) only for the first ~6643 names of hkbCharacterStringData
/// (boots ctd/cte, scratch\everyitem\hks\SURVEY.md (e)); a name past that leaves the generator invalid and the selector plays
/// its first child. The build fails when an added name would land above --cap (default 6642, the highest index seen bound).
/// The TAE and clips are not touched (take the anibnds the same regs.tsv were assembled into).
/// </summary>
public static class Ds3AliasRegister
{
    public static int Run(string[] args)
    {
        var P = Program.Paths;
        var cats = P["cats"].Split(',').Select(int.Parse).ToHashSet();
        int cap = int.Parse(P.GetValueOrDefault("cap", "6642")!);
        bool aliasOn = P.GetValueOrDefault("alias", "1") != "0";   // --alias 0: every entry its own name (plain registration)
        var (beh, comp) = Ds3MovesetCore.ReadBnd(P["beh"]);
        var (_, charNames, _) = Ds3Behavior.Read(beh);
        var known = charNames.ToHashSet();
        var regs = new List<Ds3Behavior.Registration>();
        var own = new List<string>();
        foreach (string f in P["regs"].Split(','))
            foreach (var l in File.ReadAllLines(f).Skip(1))
            {
                var c = l.Split('\t');
                int cat = int.Parse(c[0]), local = int.Parse(c[1]);
                if (!cats.Contains(cat)) continue;
                var tpl = c[4].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
                string? alias = null;
                if (aliasOn && c[2] is "hkx" or "import")
                {
                    int src = int.Parse(c[3]);
                    alias = Ds3Behavior.AnimName(src / 1_000_000, src % 1_000_000);
                }
                else if (c[2] is not ("clip" or "hkx" or "import")) throw new InvalidDataException($"{f}: unknown kind {c[2]} ({cat} {local})");
                else own.Add(Ds3Behavior.AnimName(cat, local));
                // (with --alias 0 hkx / import entries land here too and keep their own name)
                regs.Add(new(cat, local, tpl, alias));
            }
        // every alias must name a registered animation: an existing one, or a clip this run adds
        var bad = regs.Where(r => r.ClipName != null && !known.Contains(r.ClipName) && !own.Contains(r.ClipName)).ToList();
        if (bad.Count > 0) throw new InvalidDataException($"alias names not in the behaviour: {string.Join(", ", bad.Select(r => $"{r.Category}/{r.Local}->{r.ClipName}"))}");
        var b = new Ds3Behavior(beh);
        var counts = b.Register(regs, out var names);
        int first = charNames.Count, last = first + names.Count - 1;
        Console.WriteLine($"{regs.Count} entries ({regs.Count(r => r.ClipName != null)} aliased to an existing clip name), {counts.Values.Sum()} selector slots, " +
                          $"{names.Count} new animation names at index {first}-{last} (cap {cap})");
        foreach (var r in regs.Where(r => r.ClipName != null)) Console.WriteLine($"  a{r.Category:D3}_{r.Local:D6} -> clip {r.ClipName}");
        if (last > cap) { Console.WriteLine($"FAILED: animation name index {last} is above the cap {cap}: nothing written"); return 2; }
        b.Save(names);
        int maxKids = Ds3Behavior.CheckCapacity(beh, "ds3-register-aliased");
        Console.WriteLine($"largest attack selector {maxKids} clips (limit {Ds3Behavior.MaxCmsgChildren})");
        File.WriteAllBytes(P["to"], comp != null ? DCX.Compress(beh.Write(), comp) : beh.Write());
        Console.WriteLine($"written {P["to"]}");
        return 0;
    }
}
