using Lordran.Tools.Formats;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-travel TARGET: the travel-menu rows (Rules\travel.tsv) and pictures for every DS2 bonfire of a slot.
/// Bonfires get entities TTU1950+k in the order ds2-msb places them (members in order, MSB objects o00_0100 in order).
/// Name: MapObjectBonfireParam row (= the bonfire's MapObjectInstanceParam objCtrlId) community name, "Name - Area" ->
/// Name. Picture: DS2's own bonfire-menu picture for the area (menu\tex\icon\bonfire_area\ic_area_0AABB000N.tpf, 256x128
/// DXT5: taken in-game by FromSoftware) scaled 2x to DS3's 512x256 travel image MENU_MapImage_1014N in our list's
/// archive menu\mapimage\15.tpf.dcx (DS3: one archive per travel list; DS2 = list 15 "Drangleic", DS1 = 14 "Lordran"). Rows 1801 + k (1800 = DS1 Firelink).
/// </summary>
public static class Ds2Travel
{
    public static int Run(string[] args)
    {
        string target = args[1], data = Ds2Collision.DefaultData;
        var ds2 = ParamStore.LoadDs2(ExtractDs2.DefaultGame, data);
        var members = Ds2Group.Members(target);
        int area = int.Parse(target[1..3]), block = int.Parse(target[4..6]);
        var rows = new List<(int Entity, string Map, string Name)>();
        foreach (string m in members)
        {
            var inst = ds2.Params[$"mapobjectinstanceparam_{m}"];
            foreach (var o in MSB2.Read(Path.Combine(data, "map", m, m + ".msb")).Parts.Objects.Where(o => o.ModelName == "o00_0100"))
            {
                int ctrl = inst[o.MapObjectInstanceParamID] is { } ir ? Convert.ToInt32(ir["objCtrlId"]!.Value) : 0;
                string name = ds2.RowName("MapObjectBonfireParam", ctrl) ?? "";
                if (name.Contains(" - ")) name = name[..name.IndexOf(" - ")];
                if (string.IsNullOrWhiteSpace(name) || name == "UNKNOWN") name = $"{m} bonfire {rows.Count(r => r.Map == m) + 1}";
                rows.Add((area * 100000 + block * 10000 + 1950 + rows.Count, m, name.Trim()));
            }
        }
        // pictures: one per member map, from DS2's bonfire-menu area icon
        string mapImageOut = Path.Combine(Program.BuildDir, "menu", "mapimage"); Directory.CreateDirectory(mapImageOut);
        // DS3 keeps one travel image archive per menu list (menu\mapimage\LL.tpf.dcx; 00-12, 98, 99), images
        // MENU_MapImage_1LLN: DS2 rows are list 15 ("Drangleic"; DS1 = 14 "Lordran"), so 15.tpf.dcx with 10151..
        var tpf = TPF.Read(Path.Combine(Program.DataDir, "menu", "mapimage", "12.tpf.dcx"));
        tpf.Textures.Clear();
        var pictureOf = new Dictionary<string, int>();
        foreach (var (m, i) in members.Select((m, i) => (m, i)))
        {
            string icon = Path.Combine(data, "menu", "tex", "icon", "bonfire_area", $"ic_area_0{m[1..3]}{m[4..6]}0000.tpf");
            if (!File.Exists(icon)) continue;
            var img = Lordran.Tools.Textures.Dds.Read(TPF.Read(icon).Textures[0].Bytes).DecodeTop();
            var big = new Lordran.Tools.Textures.Image(img.Width * 2, img.Height * 2);
            for (int y = 0; y < big.Height; y++)
                for (int x = 0; x < big.Width; x++)
                {
                    // bilinear 2x
                    float fx = Math.Max(0, (x - 0.5f) / 2), fy = Math.Max(0, (y - 0.5f) / 2);
                    int x0 = (int)fx, y0 = (int)fy, x1 = Math.Min(img.Width - 1, x0 + 1), y1 = Math.Min(img.Height - 1, y0 + 1);
                    float ax = fx - x0, ay = fy - y0;
                    Lordran.Tools.Textures.Rgba P(int px, int py) => img.Pixels[py * img.Width + px];
                    byte L(Func<Lordran.Tools.Textures.Rgba, byte> c) => (byte)Math.Round(
                        (c(P(x0, y0)) * (1 - ax) + c(P(x1, y0)) * ax) * (1 - ay) + (c(P(x0, y1)) * (1 - ax) + c(P(x1, y1)) * ax) * ay);
                    big.Pixels[y * big.Width + x] = new Lordran.Tools.Textures.Rgba(L(p => p.R), L(p => p.G), L(p => p.B), 255);
                }
            int id = 10151 + i;
            if (id > 10159) break;
            byte[] dds = Textures.WriteDx10(big.Width, big.Height, new List<byte[]> { Lordran.Tools.Textures.Bcn.Encode(Lordran.Tools.Textures.BcFormat.BC1, big) }, Textures.BC1_UNORM);
            tpf.Textures.RemoveAll(t => t.Name == $"MENU_MapImage_{id}");
            tpf.Textures.Add(new TPF.Texture { Name = $"MENU_MapImage_{id}", Format = 0, Type = TPF.TexType.Texture, Bytes = dds });
            pictureOf[m] = id;
        }
        tpf.Write(Path.Combine(mapImageOut, "15.tpf.dcx"));
        if (File.Exists(Path.Combine(mapImageOut, "14.tpf.dcx"))) File.Delete(Path.Combine(mapImageOut, "14.tpf.dcx"));   // older layout

        // travel rows: keep everything that isn't one of this slot's DS2 rows, then add ours
        string rules = @"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\travel.tsv";
        var keep = File.ReadAllLines(rules).Where(l => !(l.Length > 0 && !l.StartsWith('#') && l.Split('\t') is { Length: > 6 } c && c[5] == "ds2-" + members[0])).ToList();
        keep.RemoveAll(l => l.StartsWith("# DS2 neighbours merged"));
        // eventflagId = the bonfire's own lit flag, the one ds2-msb's Register Bonfire uses (1TTU5950 + k), as every
        // vanilla row pairs them. The shared 14000001 we used first is a Firelink bonfire's flag: DS2 bonfires never
        // offered "rest" (Michael 2026-10-28). A DS2 bonfire joins the travel menu once lit, as in both games.
        for (int k = 0; k < rows.Count; k++)
            keep.Add($"{1801 + k}\t{rows[k].Entity}\t{MapIds.BonfireFlag(area, block, k)}\t15\t{pictureOf.GetValueOrDefault(rows[k].Map, 10002)}\tds2-{members[0]}\t{rows[k].Name}");
        File.WriteAllLines(rules, keep);
        Console.WriteLine($"{target}: {rows.Count} DS2 bonfires in the travel menu (rows 1801..{1800 + rows.Count}), {pictureOf.Count} DS2 area pictures -> {mapImageOut}");
        foreach (var r in rows) Console.WriteLine($"  {r.Entity} {r.Name} ({r.Map}, picture {pictureOf.GetValueOrDefault(r.Map, 10002)})");
        return 0;
    }
}
