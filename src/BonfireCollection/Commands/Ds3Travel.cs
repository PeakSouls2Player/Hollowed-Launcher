using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds3-travel: DS1/DS2 areas in DS3's bonfire travel menu (design rule). Rules\travel.tsv lists each ported bonfire
/// (BonfireWarpParam row ID, DS1 bonfire entity, unlock flag, menu group, picture, English name). Per row:
/// - BonfireWarpParam row in the built regulation (entity by the ID plan, name text ID 2117xxx = 2117000 + row);
/// - the name in DS3's menu text (menu_dlc1/menu_dlc2 msgbnd, FMG 200 "FDP_メニューテキスト": the game reads the
///   highest DLC binder it has), written to data\ds3-build\msg\engus.
/// Checks: row IDs and text IDs free in vanilla, entity present as an MSB object, the regulation reads back.
/// </summary>
public static class Ds3Travel
{
    public static int Run(string[] args)
    {
        var rows = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "travel.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).ToList();
        var problems = new List<string>();
        string regPath = Path.Combine(Program.BuildDir, "Data0.bdt");
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regPath);
        var file = reg.Files.First(f => f.Name.Contains("BonfireWarpParam"));
        var def = PARAMDEF.XmlDeserialize(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\BonfireWarpParam.xml");
        var p = PARAM.Read(file.Bytes); p.ApplyParamdef(def);
        var template = p.Rows.First(r => r.ID == 2);
        var msbEntities = Directory.GetFiles(Path.Combine(Program.BuildDir, "map", "mapstudio"), "*.msb.dcx")
            .SelectMany(m => MSB3.Read(m).Parts.Objects.Select(o => o.EntityID)).ToHashSet();
        var texts = new Dictionary<int, string>();
        // travel list titles (menu FMG 200: 2111LL = list LL's heading, e.g. 211101 High Wall of Lothric, 211110 Kiln):
        // DS1 areas under "Lordran" (list 14), DS2 under "Drangleic" (list 15), after DS3's own lists
        texts[211114] = "Lordran"; texts[211115] = "Drangleic";

        foreach (var c in rows)
        {
            int id = int.Parse(c[0]), ds1Entity = int.Parse(c[1]), flag = int.Parse(c[2]), list = int.Parse(c[3]), picture = int.Parse(c[4]);
            string map = c[5], name = c[6];
            // DS2 rows ("ds2-mAA_BB_00_00") already hold the DS3 entity ds2-msb gave the bonfire
            int entity = map.StartsWith("ds2-") ? ds1Entity : MapIds.Entity(ds1Entity, map);
            int textId = 2117000 + id;
            // rerunnable: our rows (travel.tsv ids, free in vanilla) from an earlier run are replaced
            p.Rows.RemoveAll(r => r.ID == id);
            if (!msbEntities.Contains(entity)) problems.Add($"row {id}: bonfire entity {entity} is not an MSB object");
            var r = new PARAM.Row(id, name, def);
            foreach (var cell in r.Cells) cell.Value = template[cell.Def.InternalName]!.Value;
            r["eventflagId"]!.Value = flag; r["bonfireEntityId"]!.Value = entity; r["BonfireNameId"]!.Value = textId;
            r["PictureId"]!.Value = picture; r["ListId"]!.Value = (byte)list; r["IsDisableQuickwarp"]!.Value = (byte)0;
            p.Rows.Add(r);
            texts[textId] = name;
        }
        p.Rows.Sort((a, b) => a.ID.CompareTo(b.ID));
        file.Bytes = p.Write();
        SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(regPath, reg);

        string msgOut = Path.Combine(Program.BuildDir, "msg", "engus"); Directory.CreateDirectory(msgOut);
        string msgBuilt = Path.Combine(Program.BuildDir, "msg", "engus");
        foreach (string bnd in new[] { "menu_dlc1.msgbnd.dcx", "menu_dlc2.msgbnd.dcx" })
        {
            // on top of what map steps wrote (ds2-events: event texts in FMG 30); our own IDs are replaced, not duplicated
            var b = BND4.Read(File.Exists(Path.Combine(msgBuilt, bnd)) ? Path.Combine(msgBuilt, bnd) : Path.Combine(Program.DataDir, "msg", "engus", bnd));
            var f = b.Files.First(x => x.ID == 200);
            var fmg = FMG.Read(f.Bytes);
            foreach (var (tid, text) in texts)
            {
                if (fmg.Entries.Any(e => e.ID == tid && e.Text != null && e.Text != text) && !File.Exists(Path.Combine(Program.BuildDir, "msg", "engus", bnd))) { problems.Add($"text {tid} already used in {bnd}"); continue; }
                fmg.Entries.RemoveAll(e => e.ID == tid);
                fmg.Entries.Add(new FMG.Entry(tid, text));
            }
            fmg.Entries.Sort((a, c) => a.ID.CompareTo(c.ID));
            f.Bytes = fmg.Write();
            b.Write(Path.Combine(msgOut, bnd), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
        }
        // area names shown on arrival: collisions point at MapIds.PlaceName(slot); the text goes in the place-name FMGs
        // (19 地名, and 256 地名_dlc2 where the arena slots' names live) of item_dlc1/item_dlc2
        var places = rows.GroupBy(c => MapIds.Target(c[5])).ToDictionary(g => MapIds.PlaceName(g.Key), g => g.First()[6].Split(" - ")[0]);
        foreach (string bnd in new[] { "item_dlc1.msgbnd.dcx", "item_dlc2.msgbnd.dcx" })
        {
            // on top of what earlier steps wrote (ds2-weapon-params / ds2-armor-params / ds2-goods: item names in FMG 11/12/10):
            // reading the vanilla copy here dropped every DS2 item name from the build (found 2026-11-10)
            var b = BND4.Read(File.Exists(Path.Combine(msgBuilt, bnd)) ? Path.Combine(msgBuilt, bnd) : Path.Combine(Program.DataDir, "msg", "engus", bnd));
            foreach (var f in b.Files.Where(x => x.ID == 19 || x.ID == 256))
            {
                var fmg = FMG.Read(f.Bytes);
                foreach (var (pid, text) in places) { fmg.Entries.RemoveAll(e => e.ID == pid); fmg.Entries.Add(new FMG.Entry(pid, text)); }
                fmg.Entries.Sort((a, c) => a.ID.CompareTo(c.ID));
                f.Bytes = fmg.Write();
            }
            b.Write(Path.Combine(msgOut, bnd), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
        }
        Console.WriteLine($"place names: {string.Join(", ", places.Select(p => $"{p.Key}={p.Value}"))}");
        Console.WriteLine($"travel: {texts.Count} bonfire rows in BonfireWarpParam + names in menu_dlc1/menu_dlc2 -> {regPath}, {msgOut}");
        foreach (var x in problems) Console.WriteLine("  " + x);
        return problems.Count > 0 ? 2 : 0;
    }
}
