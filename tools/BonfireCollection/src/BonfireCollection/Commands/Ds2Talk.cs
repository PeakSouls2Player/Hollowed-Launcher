using Lordran.Tools.Formats;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-talk TARGET: talk and shops for the slot's DS2 NPCs (Rules\ds2-npcs.tsv rows of the Ds2Group members).
/// - Talk script: a copy of a vanilla DS3 merchant's (m40 t400901: talk menu "Purchase Item"/"Leave" plus greeting,
///   farewell and hit lines; `esd-dump`) with its int constants moved (ESD opcode 0x82): its shop range 100000-100015
///   -> the NPC's ShopLineupParam range, its talk IDs 90002xxx -> the NPC's own (53000000 + 100n + k). File t5301NN in
///   the slot's talkesdbnd (vanilla m30's scripts kept: the bonfire flame talks through one of them); the NPC's MSB
///   part gets TalkID 5301NN (Rules\ds2-talk.tsv, read by ds2-msb).
/// - Lines: the NPC's DS2 dialogue (talk\MAP.fmg entries in its talk-ID family: chr cNNNN -> 7NNN0000..; ids are
///   NpcTalkParam msgIds), in order, into DS3's talk FMG (会話, id 1) of menu_dlc1/2. No voice yet (DS2 voices are FSB
///   banks like its sound; DS3 shows the subtitle).
/// - Shop: DS2 ShopLineupParam rows named "[NPC name - ...]" -> DS3 ShopLineupParam 1300000 + 1000n + j (copies of the
///   Shrine Handmaid's row 110000), items resolved as for treasure (converted DS2 gear, else the same/closest DS3 item),
///   price = DS2 ItemParam price.
/// </summary>
public static class Ds2Talk
{
    const string TemplateBnd = "m40_00_00_00.talkesdbnd.dcx", TemplateEsd = "t400901";
    const int TemplateShopStart = 100000, TemplateShopEnd = 100015;

    public static int Run(string[] args)
    {
        string target = args[1], data = Ds2Collision.DefaultData;
        var ds2 = ParamStore.LoadDs2(ExtractDs2.DefaultGame, data);
        var members = Ds2Group.Members(target);
        string Rules(string f) => Path.Combine(AppContext.BaseDirectory, "Rules", f);
        var npcs = File.ReadLines(Rules("ds2-npcs.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => members.Contains(c[0]))
            .GroupBy(c => c[1]).Select(g => g.First()).ToList();
        var resolve = Ds2Treasure.Resolver(ds2);

        var template = BND4.Read(Path.Combine(Program.DataDir, "script", "talk", TemplateBnd)).Files.First(f => Path.GetFileNameWithoutExtension(f.Name) == TemplateEsd);
        var talkConsts = new SortedSet<int>();
        foreach (var e in Ints(ESD.Read(template.Bytes))) if (e is >= 90002000 and < 90003000) talkConsts.Add(e);

        // DS2 talk text of every member map
        var lines = new SortedDictionary<int, string>();
        foreach (string m in members)
        {
            string fmgPath = Path.Combine(data, "menu", "text", "english", "talk", m + ".fmg");
            if (File.Exists(fmgPath)) foreach (var e in FMG.Read(fmgPath).Entries.Where(e => !string.IsNullOrWhiteSpace(e.Text))) lines.TryAdd(e.ID, e.Text.Trim());
        }

        // talk binder: m30's scripts (the bonfire flame) + ours, under the slot's path
        var talkBnd = BND4.Read(Path.Combine(Program.DataDir, "script", "talk", "m30_00_00_00.talkesdbnd.dcx"));
        foreach (var f in talkBnd.Files) f.Name = f.Name.Replace("m30_00_00_00", target);
        string dir = Path.GetDirectoryName(talkBnd.Files[0].Name)!;
        int nextId = talkBnd.Files.Max(f => f.ID) + 1;

        var shopDef = PARAMDEF.XmlDeserialize(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\ShopLineupParam.xml");
        string regPath = Path.Combine(Program.BuildDir, "Data0.bdt");
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regPath);
        var shopFile = reg.Files.First(f => Path.GetFileNameWithoutExtension(f.Name) == "ShopLineupParam");
        var shop = PARAM.Read(shopFile.Bytes); shop.ApplyParamdef(shopDef);
        shop.Rows.RemoveAll(r => r.ID >= 1300000 && r.ID < 1400000);   // rerunnable
        var shopTemplate = shop.Rows.First(r => r.ID == 110000);
        var ds2Shop = ds2.Params["ShopLineupParam"];

        var texts = new Dictionary<int, string>();
        var talkRows = new List<string> { "# DS2 NPC -> DS3 TalkID (ds2-talk), read by ds2-msb", "# target\tchr\ttalkId\tname" };
        var report = new List<string>();
        for (int n = 0; n < npcs.Count; n++)
        {
            string chr = npcs[n][1], name = npcs[n][2];
            int family = int.Parse(chr[1..]) / 10 * 10;   // c7045 -> 7040 (talk ids 7040xxxx)
            var mine = lines.Where(l => l.Key / 10000 == family).Select(l => l.Value).ToList();

            // shop
            int shopStart = 1300000 + n * 1000, sold = 0;
            var seen = new HashSet<int>();
            foreach (var r in ds2Shop.Rows.OrderBy(r => r.ID))
            {
                string rn = ds2.RowName("ShopLineupParam", r.ID) ?? "";
                if (!rn.StartsWith("[" + name + " -") && !rn.StartsWith("[" + name + "]")) continue;
                int item = Convert.ToInt32(r["saleItem"]!.Value);
                if (!seen.Add(item)) continue;
                var got = resolve(item);
                if (got == null) continue;
                var row = new PARAM.Row(shopStart + sold, $"[DS2 {name}] {rn}", shopDef);
                foreach (var cell in row.Cells) cell.Value = shopTemplate[cell.Def.InternalName]!.Value;
                void Set(string field, long v) { var c = row[field]!; c.Value = Convert.ChangeType(v, c.Value.GetType()); }
                int price = ds2.Params["ItemParam"][item] is { } ip ? Convert.ToInt32(ip["price"]!.Value) : 100;
                Set("equipId", got.Value.Id); Set("equipType", got.Value.Category switch { Ds2Treasure.Weapon => 0, Ds2Treasure.Protector => 1, Ds2Treasure.Accessory => 2, _ => 3 });
                Set("value", Math.Max(1, price)); Set("sellQuantity", Convert.ToInt32(r["unitSales"]!.Value) is > 0 and var u ? u : -1);
                Set("eventFlag_forStock", 0); Set("eventFlag_forRelease", 0);
                shop.Rows.Add(row);
                if (++sold >= 999) break;
            }

            // talk script: template constants moved
            int talkId = 530100 + n;
            var map = new Dictionary<int, int> { [TemplateShopStart] = shopStart, [TemplateShopEnd] = shopStart + Math.Max(0, sold - 1) };
            int k = 0;
            foreach (int t in talkConsts)
            {
                int ours = 53000000 + n * 100 + k;
                map[t] = ours;
                texts[ours] = mine.Count == 0 ? "..." : mine[Math.Min(k, mine.Count - 1)];
                k++;
            }
            var esd = ESD.Read(template.Bytes);
            Remap(esd, map);
            talkBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, nextId++, $@"{dir}\t{talkId}.esd", esd.Write()));
            talkRows.Add($"{target}\t{chr}\t{talkId}\t{name}");
            report.Add($"{name} ({chr}): t{talkId}, {sold} shop items, {Math.Min(mine.Count, talkConsts.Count)}/{mine.Count} DS2 lines");
        }
        talkBnd.Files.Sort((a, b) => a.ID.CompareTo(b.ID));
        string talkOut = Path.Combine(Program.BuildDir, "script", "talk"); Directory.CreateDirectory(talkOut);
        talkBnd.Write(Path.Combine(talkOut, $"{target}.talkesdbnd.dcx"), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));

        shop.Rows.Sort((a, b) => a.ID.CompareTo(b.ID));
        shopFile.Bytes = shop.Write();
        SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(regPath, reg);

        string msgOut = Path.Combine(Program.BuildDir, "msg", "engus"); Directory.CreateDirectory(msgOut);
        foreach (string bnd in new[] { "menu_dlc1.msgbnd.dcx", "menu_dlc2.msgbnd.dcx" })
        {
            string src = File.Exists(Path.Combine(msgOut, bnd)) ? Path.Combine(msgOut, bnd) : Path.Combine(Program.DataDir, "msg", "engus", bnd);
            var b = BND4.Read(src);
            foreach (var f in b.Files.Where(x => x.ID == 1))
            {
                var fmg = FMG.Read(f.Bytes);
                fmg.Entries.RemoveAll(e => texts.ContainsKey(e.ID));
                foreach (var (id, text) in texts) fmg.Entries.Add(new FMG.Entry(id, text));
                fmg.Entries.Sort((a, c) => a.ID.CompareTo(c.ID));
                f.Bytes = fmg.Write();
            }
            b.Write(Path.Combine(msgOut, bnd), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
        }
        File.WriteAllLines(Rules("ds2-talk.tsv"), talkRows);
        File.WriteAllLines(@"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-talk.tsv", talkRows);
        Console.WriteLine($"{target}: {npcs.Count} DS2 NPCs talk ({talkConsts.Count} template lines each) -> {talkOut}");
        foreach (var r in report) Console.WriteLine("  " + r);
        return 0;
    }

    /// <summary>Every int constant (0x82) in a script's commands and conditions.</summary>
    static IEnumerable<int> Ints(ESD esd)
    {
        foreach (var b in Exprs(esd))
            for (int i = 0; i + 5 <= b.Length; i++) if (b[i] == 0x82) { yield return BitConverter.ToInt32(b, i + 1); i += 4; }
    }

    static IEnumerable<byte[]> Exprs(ESD esd)
    {
        IEnumerable<byte[]> Cond(ESD.Condition c) => new[] { c.Evaluator }.Concat(c.PassCommands.SelectMany(x => x.Arguments)).Concat(c.Subconditions.SelectMany(Cond));
        foreach (var g in esd.StateGroups.Values)
            foreach (var s in g.Values)
            {
                foreach (var a in s.EntryCommands.Concat(s.WhileCommands).Concat(s.ExitCommands).SelectMany(c => c.Arguments)) yield return a;
                foreach (var c in s.Conditions) foreach (var b in Cond(c)) yield return b;
            }
    }

    /// <summary>Replaces int constants in place (same length: opcode 0x82 + int32).</summary>
    static void Remap(ESD esd, Dictionary<int, int> map)
    {
        foreach (var b in Exprs(esd))
            for (int i = 0; i + 5 <= b.Length; i++)
                if (b[i] == 0x82) { int v = BitConverter.ToInt32(b, i + 1); if (map.TryGetValue(v, out int nv)) BitConverter.TryWriteBytes(b.AsSpan(i + 1), nv); i += 4; }
    }
}
