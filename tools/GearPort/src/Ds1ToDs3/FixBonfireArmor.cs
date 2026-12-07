using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.Ds1ToDs3;

/// <summary>
/// fix-bonfire-armor-ids --build DIR --vanilla-reg BDT --vanilla-msg DIR --rows TSV[;TSV...]: Bonfire Collection put its DS2 armour
/// at EquipParamProtector 80,000,000 + k·1000, where DS3 has 59 vanilla rows of its own (Alva Helm 80000000 ...), and its
/// rerun RemoveAll(80M..90M) deleted them. This moves Bonfire's rows (the ds3Row column of its Rules/ds2-armor-rows.tsv)
/// to <see cref="NewBase"/> + (id − 80M), points its shop and treasure rows at them, moves their item text, rewrites the
/// ds3Row column of every TSV given (Bonfire's Rules and DSCollection's data/ref copies), and puts the vanilla rows
/// and their text back from the before-equipment regulation and msg folder. Writes DIR/Data0.bdt and DIR/msg/engus.
/// Rerunnable: ids already moved are skipped.
/// </summary>
public static class FixBonfireArmor
{
    public const int OldBase = 80_000_000, NewBase = 120_000_000;   // vanilla protectors end at 99,503,000; GearPort DS1 armour 110M

    public static int Run()
    {
        string build = Program.Paths["build"];
        var table = Ds3From1.Tsv(Program.Paths["rows"].Split(';')[0]).Where(c => int.Parse(c[1]) is >= OldBase and < OldBase + 10_000_000).ToList();
        var rows = table.Select(c => int.Parse(c[1])).ToHashSet();
        // "Balance adjustment armor: head -- バランス調整防具：頭" → the English half; UNKNOWN / unnamed rows get none
        var names = table.Where(c => c.Length > 3).Select(c => (Id: int.Parse(c[1]), Name: c[3].Split(" -- ")[0].Trim()))
            .Where(x => x.Name != "" && x.Name != "UNKNOWN").GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First().Name);
        var reg = new Ds3Regulation(Path.Combine(build, "Data0.bdt"));
        var vanilla = GameParams.LoadDs3(Program.Paths["vanilla-reg"], Program.Paths["smithbox"]);
        var prot = reg["EquipParamProtector"];
        var vprot = vanilla["EquipParamProtector"];

        int moved = 0, restored = 0, shops = 0;
        var map = new Dictionary<int, int>();
        foreach (var r in prot.Rows.Where(r => rows.Contains(r.ID)).ToList())
        {
            int to = NewBase + (r.ID - OldBase);
            // the rows table is authoritative: Bonfire wrote these ids over vanilla's (row names are stripped in a finished
            // regulation, so a name check can't tell them apart)
            map[r.ID] = to;
            prot.Rows.Remove(r);
            Ds3From1.AddRow(prot, r, to, r.Name ?? "");
            moved++;
        }
        foreach (var v in vprot.Rows.Where(r => r.ID >= OldBase && r.ID < OldBase + 10_000_000))
            if (prot[v.ID] == null) { Ds3From1.AddRow(prot, v, v.ID, v.Name ?? ""); restored++; }
        foreach (var s in reg["ShopLineupParam"].Rows)
            if (I(s, "equipType") == 1 && map.TryGetValue(I(s, "equipId"), out int to)) { Set(s, "equipId", to); shops++; }
        // treasure (Bonfire's ds2-treasure lots): armour entries are LotItemCategory 0x10000000
        int lots = 0;
        foreach (var r in reg["ItemLotParam"].Rows)
            for (int i = 1; i <= 8; i++)
                if (Get(r, $"LotItemCategory0{i}") == 0x10000000 && map.TryGetValue(I(r, $"ItemLotId{i}"), out int to)) { Set(r, $"ItemLotId{i}", to); lots++; }
        reg.Save("EquipParamProtector", "ShopLineupParam", "ItemLotParam");

        // the id table every other tool reads (Bonfire's Rules, DSCollection's data/ref): ds3Row column
        foreach (string tsv in Program.Paths["rows"].Split(';'))
        {
            var lines = File.ReadAllLines(tsv).Select(l =>
            {
                var c = l.Split('\t');
                if (l.StartsWith('#') || c.Length < 2 || !int.TryParse(c[1], out int id) || !map.TryGetValue(id, out int to)) return l;
                c[1] = to.ToString();
                return string.Join('\t', c);
            }).ToArray();
            File.WriteAllLines(tsv, lines);
        }

        // text: Bonfire's names move with their rows; the vanilla ids get vanilla's text back
        int texts = 0, named = 0;
        string msgDir = Path.Combine(build, "msg", "engus");
        foreach (string file in new[] { "item_dlc1.msgbnd.dcx", "item_dlc2.msgbnd.dcx" })
        {
            string path = Path.Combine(msgDir, file), vpath = Path.Combine(Program.Paths["vanilla-msg"], file);
            if (!File.Exists(path)) continue;
            var bnd = BND4.Read(path);
            var vbnd = File.Exists(vpath) ? BND4.Read(vpath) : null;
            foreach (var f in bnd.Files)
            {
                var fmg = FMG.Read(f.Bytes);
                var vf = vbnd?.Files.FirstOrDefault(x => x.ID == f.ID);
                var vfmg = vf != null ? FMG.Read(vf.Bytes) : null;
                bool changed = false;
                foreach (var (from, to) in map)
                {
                    // Bonfire's own text only: an entry that is still vanilla's stays with the vanilla row
                    var e = fmg.Entries.FirstOrDefault(x => x.ID == from);
                    string? old = vfmg?.Entries.FirstOrDefault(x => x.ID == from)?.Text;
                    if (e != null && e.Text != old)
                    {
                        fmg.Entries.RemoveAll(x => x.ID == to);
                        fmg.Entries.Add(new FMG.Entry(to, e.Text));
                        if (old != null) e.Text = old; else fmg.Entries.Remove(e);
                        changed = true; texts++;
                    }
                    // a piece with no name of its own gets its DS2 name from the rows table (FMG 12 = armour names)
                    if (f.ID == 12 && names.TryGetValue(from, out var name) && !fmg.Entries.Any(x => x.ID == to && !string.IsNullOrEmpty(x.Text)))
                    {
                        fmg.Entries.RemoveAll(x => x.ID == to);
                        fmg.Entries.Add(new FMG.Entry(to, name));
                        changed = true; named++;
                    }
                }
                if (!changed) continue;
                fmg.Entries.Sort((a, b) => a.ID.CompareTo(b.ID));
                f.Bytes = fmg.Write();
            }
            bnd.Write(path);
        }
        Console.WriteLine($"Bonfire armour: {moved} rows moved {OldBase:N0} → {NewBase:N0}, {restored} vanilla rows put back, {shops} shop rows, {lots} treasure entries {texts} text entries moved, {named} names written → {build}");
        return 0;
    }
}

/// <summary>
/// strip-bonfire-shop --build DIR --rows TSV;TSV: takes Bonfire's DS2 items off the Shrine Handmaid (ShopLineupParam
/// 112000-115999 rows selling an id from its ds2-weapon-rows / ds2-armor-rows tables). Michael's rule: unique items come
/// only from their home game; Bonfire's ds2-shop --test-shops puts them back for a test build.
/// </summary>
public static class StripBonfireShop
{
    public static int Run()
    {
        var ids = Program.Paths["rows"].Split(';').SelectMany(Ds3From1.Tsv).Select(c => int.Parse(c[1])).ToHashSet();
        var reg = new Ds3Regulation(Path.Combine(Program.Paths["build"], "Data0.bdt"));
        int removed = reg["ShopLineupParam"].Rows.RemoveAll(r => r.ID is >= 112_000 and <= 115_999 && ids.Contains(I(r, "equipId")));
        reg.Save("ShopLineupParam");
        Console.WriteLine($"Shrine Handmaid: {removed} Bonfire DS2 rows removed → {Program.Paths["build"]}");
        return 0;
    }
}
