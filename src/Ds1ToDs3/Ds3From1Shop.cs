using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.Ds1ToDs3;

/// <summary>
/// port-ds3-from-ds1-shop [--test-shops 1] [--price N] [--shared 1] [--msg-in DIR]: Bonfire Collection's ds2-shop with DS1 as the source.
/// <list type="bullet">
/// <item>Shop (test builds only, --test-shops 1; otherwise earlier rows are removed): every ported weapon/shield/ammo (equipType 0), armour piece (1) and spell (3, a goods item, as DS3's own
/// sorcery shop rows are) for sale at the Shrine Handmaid, whose talk script opens ShopLineupParam 110000-119899.
/// Bonfire takes the free ids from 112000 for its ~784 DS2 items (≈112000-112830); ours take the free ids from 116000,
/// so the two never meet. Each row copies the Handmaid's Dagger row (110000): unlimited stock (sellQuantity -1), no
/// stock/release flag (always on sale), default 100 souls. With --shared 1 the DS1 items DS3 already has under the same
/// name are put on sale too (DS3's own rows), so every DS1 item is obtainable at once.</item>
/// <item>Text: out/ds3/text-{weapons,armor,spells}.tsv into the item FMGs of every item msgbnd the input folder holds
/// (item_dlc2, and item_dlc1 if present; --msg-in DIR, default the folder of the ds3-msg input, e.g. Bonfire's
/// data/ds3-build/msg/engus to build on its names), written to out/ds3/msg/engus/ with DCX_DFLT_10000_44_9 as Bonfire
/// writes them. Weapons 11 (names) / 21 / 25, armour 12 / 22 / 26, spells 10 and 14 (names) / 20 + 28 / 24 + 29.</item>
/// </list>
/// </summary>
public static class Shop
{
    public const int First = Ids.ShopFirst, Last = Ids.ShopLast;

    public static int Run()
    {
        int price = Program.Paths.TryGetValue("price", out var pr) ? int.Parse(pr) : 100;
        bool withShared = Program.Paths.GetValueOrDefault("shared") == "1";
        var items = new List<(int Id, byte Type, string Name)>();
        void From(string tsv, byte type)
        {
            if (!File.Exists(tsv)) return;
            var t = new Ds3From1.Table(tsv);
            foreach (var c in t.Rows.Where(c => c[t["result"]] == "new" || withShared && c[t["result"]] == "shared"))
                if (int.TryParse(c[t["ds3Id"]], out int id) && id > 0) items.Add((id, type, c[t["name"]]));
        }
        From(Map.WeaponsTsv, 0); From(Map.ArmorTsv, 1); From(Map.SpellsTsv, 3);
        items = items.DistinctBy(x => (x.Id, x.Type)).ToList();

        var reg = Ds3Regulation.Open();
        var p = reg["ShopLineupParam"];
        // only items whose row exists (a step that hasn't run leaves its items out)
        string ParamOf(byte type) => type switch { 0 => "EquipParamWeapon", 1 => "EquipParamProtector", _ => "EquipParamGoods" };
        var missing = items.Where(x => reg[ParamOf(x.Type)][x.Id] == null).ToList();
        items = items.Except(missing).ToList();

        var ours = items.Select(x => (x.Id, (int)x.Type)).ToHashSet();
        // rerunnable: drop rows in our range the input regulation doesn't have that sell one of our items
        var inputShop = Ds3From1.LoadDs3()["ShopLineupParam"].Rows.Select(r => r.ID).ToHashSet();
        int removed = p.Rows.RemoveAll(r => r.ID >= First && r.ID <= Last && !inputShop.Contains(r.ID) && ours.Contains((I(r, "equipId"), I(r, "equipType"))));
        if (!Program.TestShops)
        {
            // ported gear is found in DS1 and carried over; the Handmaid only sells it in a test build (--test-shops 1)
            reg.Save("ShopLineupParam");
            Console.WriteLine($"Shrine Handmaid: no DS1 items on sale (--test-shops 1 for a test build){(removed > 0 ? $"; {removed} earlier rows removed" : "")} → {Ds3From1.RegOut}");
            File.WriteAllLines(Path.Combine(Ds3From1.OutDir, "shop.tsv"), new[] { "shopId\tequipId\tequipType\tname" });
            return Text();
        }
        var template = p[110000]!;
        var used = p.Rows.Select(r => r.ID).ToHashSet();
        int id = First, added = 0, firstId = 0, lastId = 0;
        foreach (var (item, type, name) in items)
        {
            while (used.Contains(id)) id++;
            if (id > Last) { Console.Error.WriteLine($"Handmaid shop range full after {added} items"); return 2; }
            var r = Ds3From1.AddRow(p, template, id, $"[DS1] {name}");
            Set(r, "equipId", item); Set(r, "equipType", type); Set(r, "value", price); Set(r, "sellQuantity", -1);
            Set(r, "eventFlag_forStock", 0); Set(r, "eventFlag_forRelease", 0);
            used.Add(id); added++;
            if (firstId == 0) firstId = id;
            lastId = id;
        }
        reg.Save("ShopLineupParam");
        Console.WriteLine($"Shrine Handmaid: {added} DS1 items on sale at {price} souls (ShopLineupParam {firstId}..{lastId}){(missing.Count > 0 ? $"; {missing.Count} items left out (no row yet: run their step first)" : "")}{(removed > 0 ? $" ({removed} earlier rows replaced)" : "")} → {Ds3From1.RegOut}");
        File.WriteAllLines(Path.Combine(Ds3From1.OutDir, "shop.tsv"), new[] { "shopId\tequipId\tequipType\tname" }
            .Concat(p.Rows.Where(r => r.ID >= First && r.ID <= Last && !inputShop.Contains(r.ID)).Select(r => $"{r.ID}\t{I(r, "equipId")}\t{I(r, "equipType")}\t{r.Name}"))
            .Concat(missing.Select(x => $"\t{x.Id}\t{x.Type}\t{x.Name} (LEFT OUT: no param row)")));
        return Text();
    }

    /// <summary>The text-*.tsv files into out/ds3/msg/engus/item_dlc*.msgbnd.dcx.</summary>
    public static int Text()
    {
        string msgIn = Program.Paths.GetValueOrDefault("msg-in") ?? Path.GetDirectoryName(Program.Paths["ds3-msg"])!;
        string msgOut = Path.Combine(Ds3From1.OutDir, "msg", "engus"); Directory.CreateDirectory(msgOut);
        var entries = new Dictionary<int, Dictionary<int, string>>();
        foreach (string f in new[] { "text-weapons.tsv", "text-armor.tsv", "text-spells.tsv", "text-ds2-spells.tsv" })
        {
            string path = Path.Combine(Ds3From1.OutDir, f);
            if (!File.Exists(path)) { Console.WriteLine($"  {f} missing: its step hasn't run"); continue; }
            foreach (var c in File.ReadLines(path).Skip(1).Where(l => l.Length > 0).Select(l => l.Split('\t', 3)))
            {
                if (!entries.TryGetValue(int.Parse(c[0]), out var d)) entries[int.Parse(c[0])] = d = new();
                d[int.Parse(c[1])] = WeaponParams.Unesc(c[2]);
            }
        }
        int written = 0;
        var report = new List<string>();
        foreach (string bnd in new[] { "item_dlc1.msgbnd.dcx", "item_dlc2.msgbnd.dcx" })
        {
            string src = Path.Combine(msgIn, bnd);
            if (!File.Exists(src)) { report.Add($"{bnd}: not in {msgIn}, skipped"); continue; }
            var b = BND4.Read(src);
            int n = 0;
            foreach (var (fmgId, d) in entries)
            {
                var f = b.Files.FirstOrDefault(x => x.ID == fmgId);
                if (f == null) { report.Add($"{bnd}: no FMG {fmgId}"); continue; }
                var fmg = FMG.Read(f.Bytes);
                fmg.Entries.RemoveAll(e => d.ContainsKey(e.ID));
                foreach (var (id, text) in d) { fmg.Entries.Add(new FMG.Entry(id, text)); n++; }
                fmg.Entries.Sort((a, c) => a.ID.CompareTo(c.ID));
                f.Bytes = fmg.Write();
            }
            b.Write(Path.Combine(msgOut, bnd), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
            report.Add($"{bnd}: {n} entries in FMGs {string.Join(",", entries.Keys.Order())}");
            written++;
        }
        foreach (string l in report) Console.WriteLine($"  {l}");
        Console.WriteLine($"item text: {entries.Sum(e => e.Value.Count)} entries into {written} msgbnd(s) → {msgOut}");
        return written > 0 ? 0 : 2;
    }
}
