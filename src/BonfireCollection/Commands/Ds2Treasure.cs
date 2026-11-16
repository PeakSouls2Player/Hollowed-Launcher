using System.Numerics;
using Lordran.Tools.Formats;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-treasure TARGET: the item pickups of a slot's DS2 maps (Ds2Group members) as DS3 treasure.
/// DS2 (ds2-obj-survey --lots): a pickup is an object whose MapObjectInstanceParam row has an itemLotId
/// (ItemLotParam2_Other): "[Corpse] Treasure" o00_0240 for items on the ground, "[Chest]" o00_0200/0210 for chests.
/// DS3 (msb-probe --treasures, m30): a Treasure event (ItemLot1, PickupAnimID 60070) on a treasure object o000250.
/// Items: DS2 ItemParam -> its weaponParamId / armorParamId's converted row (Rules\ds2-weapon-rows.tsv,
/// ds2-armor-rows.tsv), else the DS3 good/weapon/ring of the same English name or of the name Rules\ds2-item-map.tsv
/// gives (closest DS3 item), else left out (listed). Chests are
/// pickups at the chest's spot for now (DS3 chests need their open event).
/// Writes Rules\ds2-treasure.tsv (one row per pickup: map, position, yaw, DS3 lot id, pickup flag, DS3 items) for
/// ds2-msb (parts + events) and ds2-treasure-params (ItemLotParam rows). Lot ids 5300000 + 10i (free in vanilla); pickup
/// flags 1TTU5000 + i (the slot's stored flag block, below the event/bonfire flags at 5400+).
/// </summary>
public static class Ds2Treasure
{
    // DS3 ItemLotParam LotItemCategory values (vanilla goods rows: 0x40000000)
    public const uint Weapon = 0x00000000, Protector = 0x10000000, Accessory = 0x20000000, Goods = 0x40000000;

    public static int Run(string[] args)
    {
        string target = args[1], data = Ds2Collision.DefaultData;
        var ds2 = ParamStore.LoadDs2(ExtractDs2.DefaultGame, data);
        var members = Ds2Group.Members(target);
        int area = int.Parse(target[1..3]), block = int.Parse(target[4..6]);
        string Rules(string f) => Path.Combine(AppContext.BaseDirectory, "Rules", f);
        var resolve = Resolver(ds2);

        var lots = ds2.Params["ItemLotParam2_Other"];
        var rows = new List<string> { "# DS2 pickups as DS3 treasure (ds2-treasure); items = category:id:count separated by ,", "# target\tds2Map\tname\tx\ty\tz\tyaw\tlot\tflag\titems" };
        var unmatched = new SortedDictionary<string, int>();
        int i = 0, items = 0;
        foreach (string map in members)
        {
            var inst = ds2.Params[$"mapobjectinstanceparam_{map}"];
            var delta = Ds2Group.PartDelta(map, data);   // MSB object positions
            foreach (var o in MSB2.Read(Path.Combine(data, "map", map, map + ".msb")).Parts.Objects)
            {
                var r = inst[o.MapObjectInstanceParamID];
                int lotId = r == null ? 0 : Convert.ToInt32(r["itemLotId"]!.Value);
                var lot = lotId > 0 ? lots[lotId] : null;
                if (lot == null) continue;
                var got = new List<string>();
                for (int k = 1; k <= 10; k++)
                {
                    int item = Convert.ToInt32(lot[$"itemId{k}"]!.Value), num = Math.Max(1, Convert.ToInt32(lot[$"itemNum{k}"]!.Value));
                    if (item <= 10) continue;
                    string name = ds2.RowName("ItemParam", item) ?? item.ToString();
                    if (resolve(item) is { } d3) got.Add($"{d3.Category:X}:{d3.Id}:{num}");
                    else { unmatched[name] = unmatched.GetValueOrDefault(name) + 1; continue; }
                    items++;
                }
                if (got.Count == 0) continue;
                var pos = o.Position + delta;
                rows.Add($"{target}\t{map}\t{ds2.RowName($"mapobjectinstanceparam_{map}", o.MapObjectInstanceParamID)?.Replace('\t', ' ')}\t{pos.X:0.###}\t{pos.Y:0.###}\t{pos.Z:0.###}\t{o.Rotation.Y:0.##}\t{5300000 + i * 10}\t{(1000 + area * 10 + block) * 10000 + 5000 + i}\t{string.Join(",", got)}");
                i++;
                if (i >= 400) break;
            }
        }
        File.WriteAllLines(Rules("ds2-treasure.tsv"), rows);
        File.WriteAllLines(@"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-treasure.tsv", rows);
        Console.WriteLine($"{target}: {i} DS2 pickups as DS3 treasure ({items} items) -> Rules\\ds2-treasure.tsv");
        if (unmatched.Count > 0) Console.WriteLine($"  {unmatched.Count} DS2 items with no DS3 counterpart yet (left out): {string.Join(", ", unmatched.Select(u => $"{u.Key} x{u.Value}"))}");
        return 0;
    }

    /// <summary>A DS2 ItemParam id -> the DS3 item to give: its weapon/armour param's converted row
    /// (Rules\ds2-weapon-rows.tsv, ds2-armor-rows.tsv), else the DS3 good/weapon/ring of the same English name or of the
    /// name Rules\ds2-item-map.tsv gives; null when DS3 has nothing for it. Shared by treasure and shops.</summary>
    public static Func<int, (uint Category, int Id)?> Resolver(ParamStore ds2)
    {
        string Rules(string f) => Path.Combine(AppContext.BaseDirectory, "Rules", f);
        Dictionary<int, int> Rows(string f) => File.Exists(Rules(f))
            ? File.ReadLines(Rules(f)).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).GroupBy(c => int.Parse(c[0])).ToDictionary(g => g.Key, g => int.Parse(g.First()[1]))
            : new();
        var weapons = Rows("ds2-weapon-rows.tsv"); var armour = Rows("ds2-armor-rows.tsv"); var goods = Rows("ds2-goods-rows.tsv");
        var ds3Items = new Dictionary<string, (uint Category, int Id)>(StringComparer.OrdinalIgnoreCase);
        foreach (string bnd in new[] { "item_dlc2.msgbnd.dcx", "item_dlc1.msgbnd.dcx" })
            foreach (var f in BND4.Read(Path.Combine(Program.DataDir, "msg", "engus", bnd)).Files.Where(f => f.ID is 10 or 11 or 13))
                foreach (var e in FMG.Read(f.Bytes).Entries.Where(e => !string.IsNullOrWhiteSpace(e.Text) && e.ID < 40000000))
                    ds3Items.TryAdd(e.Text.Trim(), (f.ID switch { 10 => Goods, 11 => Weapon, _ => Accessory }, e.ID));
        var rename = File.ReadLines(Rules("ds2-item-map.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).ToDictionary(c => c[0], c => c[1], StringComparer.OrdinalIgnoreCase);
        return item =>
        {
            var ip = ds2.Params["ItemParam"][item];
            string name = ds2.RowName("ItemParam", item) ?? item.ToString();
            int wp = ip == null ? -1 : Convert.ToInt32(ip["weaponParamId"]!.Value), ap = ip == null ? -1 : Convert.ToInt32(ip["armorParamId"]!.Value);
            if (wp > 0 && weapons.TryGetValue(wp, out int w)) return (Weapon, w);
            if (ap > 0 && armour.TryGetValue(ap, out int a)) return (Protector, a);
            if (goods.TryGetValue(item, out int g)) return (Goods, g);   // DS2 key items made DS3 goods (ds2-goods)
            if (ds3Items.TryGetValue(rename.GetValueOrDefault(name, name), out var d3)) return d3;
            // upgraded DS2 rings (Flame Quartz Ring+2) take their base ring's match
            string baseName = System.Text.RegularExpressions.Regex.Replace(name, @"\+\d+$", "");
            if (baseName != name && ds3Items.TryGetValue(rename.GetValueOrDefault(baseName, baseName), out var d3b)) return d3b;
            return null;
        };
    }
}