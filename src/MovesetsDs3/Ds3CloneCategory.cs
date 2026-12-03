using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.MovesetsDs3;

/// <summary>
/// <c>ds3-clone-category --build DIR --from F --to N --weapons ID[+ID] [--drop L,L...] [--set field=v;field=v] [--apply 1]</c>
/// (2026-12-03, hks casting pass): gives weapons a copy of a vanilla moveset category under a new number, so that DS3's
/// c0000.hks can treat the new number differently from F (the hks patch in scratch\everyitem\hks adds N to its
/// hard-coded casting / twinblade lists; F itself stays as vanilla). aN.tae = aF.tae with TAE id 2000 + N, every own-clip
/// entry importing aF's clip (as port-ds3-specials' "N&lt;-F"), minus the --drop local ids (entries the new category never
/// plays, e.g. the R2 heavies of a casting weapon: R2 casts; dropped ids fall back to the row's wepmotionCategory, as every
/// override-only category does). Each kept entry is registered in c0000.behbnd (a clone of aF's selector child; at most
/// <see cref="Ds3Behavior.MaxCmsgChildren"/> per selector, checked before anything is written). The weapon family
/// (ID..ID+9999) gets spAtkCategory N and the --set fields. Writes DIR\Data0.bdt, DIR\chr\c0000.anibnd.dcx and
/// DIR\chr\c0000.behbnd.dcx in place (run it on a copy); without --apply 1 only the report.
/// --replace-from F2 [--replace L,L...] (queue 2026-12-03, Sanctum Repeating Crossbow): the listed entries come from aF2 instead
/// (its events, importing aF2's clip; registered on aF2's selector children), e.g. a294 (Repeat Fire art) with a084's triple
/// shots. Without --replace it lists both TAEs' entries and their bullet events (type 2: judge) and writes nothing.
/// </summary>
public static class Ds3CloneCategory
{
    public static int Run(string[] args)
    {
        var P = Program.Paths;
        string build = P["build"];
        int from = int.Parse(P["from"]), to = int.Parse(P["to"]);
        var weapons = P["weapons"].Split('+').Select(int.Parse).ToList();
        var drop = P.GetValueOrDefault("drop", "")!.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).ToHashSet();
        string sets = P.GetValueOrDefault("set", "") ?? "";
        bool apply = P.GetValueOrDefault("apply") == "1";
        int from2 = P.TryGetValue("replace-from", out var rf) ? int.Parse(rf) : -1;
        var replace = P.GetValueOrDefault("replace", "")!.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).ToHashSet();

        var reg = new Ds1ToDs3.Ds3Regulation(Path.Combine(build, "Data0.bdt"));
        var wp = reg["EquipParamWeapon"];
        string aniPath = Path.Combine(build, "chr", "c0000.anibnd.dcx"), behPath = Path.Combine(build, "chr", "c0000.behbnd.dcx");
        var (ani, aniComp) = Ds3MovesetCore.ReadBnd(aniPath);
        var (beh, behComp) = Ds3MovesetCore.ReadBnd(behPath);

        static string Leaf(BinderFile f) => Path.GetFileName(f.Name.Replace('\\', '/'));
        if (ani.Files.Any(f => f.ID == 5_000_000 + to || Leaf(f).Equals($"a{to:D3}.tae", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException($"a{to:D3}.tae exists already");
        var users = wp.Rows.Where(r => I(r, "spAtkCategory") == to).Select(r => r.ID).ToList();
        if (users.Count > 0) throw new InvalidDataException($"category {to} is used by EquipParamWeapon {string.Join(",", users.Take(5))}");
        var b = new Ds3Behavior(beh);
        if (b.UsedCategories().Contains(to)) throw new InvalidDataException($"c0000.behbnd has a{to:D3} clips already");
        var src = ani.Files.FirstOrDefault(f => Leaf(f).Equals($"a{from:D2}.tae", StringComparison.OrdinalIgnoreCase) || Leaf(f).Equals($"a{from:D3}.tae", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"no a{from}.tae");

        TAE? t2 = null;
        if (from2 > 0)
        {
            var src2 = ani.Files.FirstOrDefault(f => Leaf(f).Equals($"a{from2:D2}.tae", StringComparison.OrdinalIgnoreCase) || Leaf(f).Equals($"a{from2:D3}.tae", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException($"no a{from2}.tae");
            t2 = TAE.Read(src2.Bytes);
            if (replace.Count == 0)
            {
                static string Shots(TAE.Animation a) => string.Join(" ", a.Events.Where(e => e.Type == 2).Select(e => BitConverter.ToInt32(e.GetParameterBytes(false), 8)));
                foreach (var (name, tt) in new[] { ($"a{from}", TAE.Read(src.Bytes)), ($"a{from2}", t2) })
                    Console.WriteLine($"{name}: " + string.Join(", ", tt.Animations.Select(a => $"{a.ID:D6}" + (Shots(a) is { Length: > 0 } s ? $" [judge {s}]" : ""))));
                return 0;
            }
            var miss = replace.Where(l => !t2.Animations.Any(a => a.ID == l)).ToList();
            if (miss.Count > 0) throw new InvalidDataException($"a{from2} has no {string.Join(",", miss)}");
        }

        // regulation: the weapon families
        var notes = new List<string>();
        int motion = -1;
        foreach (int wid in weapons)
        {
            var fam = wp.Rows.Where(r => r.ID >= wid && r.ID < wid + 10000).ToList();
            if (fam.Count == 0) throw new InvalidDataException($"no weapon row {wid}");
            foreach (var r in fam)
            {
                if (I(r, "spAtkCategory") != from) throw new InvalidDataException($"{r.ID} has spAtkCategory {I(r, "spAtkCategory")}, not {from}");
                Set(r, "spAtkCategory", to);
                foreach (var kv in sets.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.Split('=')))
                {
                    if (!Has(r, kv[0])) throw new InvalidDataException($"EquipParamWeapon has no field {kv[0]}");
                    notes.Add($"{r.ID} {kv[0]} {Get(r, kv[0])}->{kv[1]}");
                    Set(r, kv[0], double.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture));
                }
                motion = I(r, "wepmotionCategory");
            }
            Console.WriteLine($"{wid}: {fam.Count} row(s) spAtkCategory {from} -> {to}");
        }

        // TAE clone
        var t = TAE.Read(src.Bytes);
        t.ID = 2000 + to;
        int dropped = t.Animations.RemoveAll(a => drop.Contains(a.ID));
        // --replace: those entries from aF2 (own clips import aF2's clip)
        if (t2 != null)
            foreach (long l in replace)
            {
                t.Animations.RemoveAll(a => a.ID == l);
                var a2 = t2.Animations.First(a => a.ID == l);
                if (a2.MiniHeader is TAE.Animation.AnimMiniHeader.Standard s2 && (!s2.ImportsHKX || s2.ImportHKXSourceAnimID <= 0)) { s2.ImportsHKX = true; s2.ImportHKXSourceAnimID = from2 * 1_000_000 + (int)l; }
                t.Animations.Add(a2);
            }
        t.Animations.Sort((x, y) => x.ID.CompareTo(y.ID));
        foreach (var an in t.Animations.Where(a => !replace.Contains(a.ID)))
            // own clip = Standard without an import, or with ImportsHKX set but no source (a137 033500 is one)
            if (an.MiniHeader is TAE.Animation.AnimMiniHeader.Standard st && (!st.ImportsHKX || st.ImportHKXSourceAnimID <= 0)) { st.ImportsHKX = true; st.ImportHKXSourceAnimID = from * 1_000_000 + (int)an.ID; }
        string dir = src.Name[..(src.Name.Length - Leaf(src).Length)];
        ani.Files.Add(new BinderFile(src.Flags, 5_000_000 + to, dir + $"a{to:D3}.tae", t.Write()));
        ani.Files.Sort((x, y) => x.ID.CompareTo(y.ID));
        Console.WriteLine($"a{to:D3}.tae: {t.Animations.Count} entries from a{from:D3} ({dropped} dropped: {string.Join(",", drop.Order())}" + (replace.Count > 0 ? $"; {replace.Count} from a{from2:D3}: {string.Join(",", replace.Order())}" : "") + ")");

        // behaviour
        var regs = t.Animations.Select(an => new Ds3Behavior.Registration(to, (int)an.ID, replace.Contains(an.ID) ? new List<int> { from2, motion } : new List<int> { from, motion })).ToList();
        var counts = b.Register(regs, out var names);
        b.Save(names);
        int none = counts.Count(kv => kv.Value == 0);
        Console.WriteLine($"behaviour: {regs.Count} entries, {counts.Values.Sum()} selector slots, {none} without a weapon selector (TAE-only)");
        int maxKids = Ds3Behavior.CheckCapacity(beh, "ds3-clone-category");
        Console.WriteLine($"behaviour: largest attack selector {maxKids} clips (limit {Ds3Behavior.MaxCmsgChildren})");
        foreach (var n in notes) Console.WriteLine("  " + n);
        if (!apply) { Console.WriteLine("report only (--apply 1 writes)"); return 0; }
        reg.Save("EquipParamWeapon");
        File.WriteAllBytes(aniPath, aniComp != null ? DCX.Compress(ani.Write(), aniComp) : ani.Write());
        File.WriteAllBytes(behPath, behComp != null ? DCX.Compress(beh.Write(), behComp) : beh.Write());
        Console.WriteLine($"written: {Path.Combine(build, "Data0.bdt")}, {aniPath}, {behPath}");
        return 0;
    }
}

/// <summary><c>ds3-cmsg-top BEHBND [N]</c> (queue 2026-12-03, DS3 headroom): the N fullest attack selectors (CMSGs) of a
/// c0000.behbnd with their child counts (limit <see cref="Ds3Behavior.MaxCmsgChildren"/>). Read-only.</summary>
public static class Ds3CmsgTop
{
    public static int Run(string[] args)
    {
        var a = Program.WithoutOptions(args);
        var (beh, _) = Ds3MovesetCore.ReadBnd(a[1]);
        int n = a.Length > 2 ? int.Parse(a[2]) : 10;
        foreach (var m in new Ds3Behavior(beh).Cmsgs.OrderByDescending(m => m.Children.Count).Take(n))
            Console.WriteLine($"{m.Children.Count,4} / {Ds3Behavior.MaxCmsgChildren}  {m.Name}");
        return 0;
    }
}