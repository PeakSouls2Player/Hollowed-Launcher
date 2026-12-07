using System.Numerics;
using System.Text.RegularExpressions;
using Lordran.Tools.Textures;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// port-dsr-armor: every DS3 armour piece into DSR, after port-dsr-weapons (reads and rewrites out\dsr's params and text).
/// <list type="bullet">
/// <item>Same English name in DSR, or the same set with the piece word swapped (Gauntlets/Gloves...): DSR's own piece.</item>
/// <item>Ids: one DSR model per DS3 model (a set), 3000 + k (vanilla DSR models stop at 9740 but none are in 3000-3999...
/// OBSERVED: the 3xxx range holds only 3320-3322 and 3460, skipped); pieces 8,000,000 + 10,000·k + 1000·slot (slot 0 head,
/// 1 body, 2 arms, 3 legs; OBSERVED free).</item>
/// <item>Parts (OBSERVED on DSR's own, e.g. BD_A_9200): parts\{HD,BD,AM,LG}_{M,F,A}_NNNN.partsbnd.dcx plus an identical
/// _M copy (its FLVER named ..._M.flver); one TPF (id 100: name, _s, _n) and one FLVER v2000C (id 200) holding the whole
/// 80-node player skeleton, skinned meshes with palettes (vanilla up to 38 bones; split above that) and six face sets
/// (None, LOD 1/2, MotionBlur ×3). A DS3 set with male and female parts takes gender 3 (M and F files), one with a single
/// sex takes 0 (A file).</item>
/// <item>Rig: DS3's Rig (port-ds2-armor) with the DSR template part's skeleton as target; DSR's bone names are DS2's
/// (L_ForeTwist, LUpArmTwist, LCalfTwist).</item>
/// <item>Display groups (#NN#) are resolved as for DS2 (kept when DS3 shows them with this piece and the naked rows), so
/// the DSR materials carry no group.</item>
/// <item>Materials: DSR's part MTDs (P_DullLeather[DSB], P_Metal[DSB] for DS3 metal MTDs, P_Leather[DSB]_Alp for alpha
/// tested, skin as P_DullLeather with DS3's skin texture). Textures: albedo DXT1/DXT5, normal BC5 (X = R, Y = G),
/// reflectance → specular colour DXT1, capped at 1024 px.</item>
/// <item>Numbers: the shared DSR piece of the same slot nearest in DS3 physical absorption and weight is the template;
/// defences scale by DS3 (1 − cut rate) source ÷ template, resistances by DS3 resistance ratio, weight by DS3 weight
/// ratio. The template keeps poise, durability, upgrade path, icon and its hide flags.</item>
/// </list>
/// </summary>
public static class DsrArmor
{
    public const int ModelBase = 3000, IdBase = 8_000_000, MaxPalette = 38;
    /// <summary>Sets 50 and up: 12,000,000 + 10,000·(set − 50) + 1000·slot. Before 2026-11-09 they took 8,500,000 + ..., the
    /// ids of port-dsr-ds2-armor's first ten sets, which removed them (33 DS3 pieces, Wolf Knight, Dragonslayer...).</summary>
    const int ArmorModelLimit = DsrFromDs2.ArmorModelBase;
    public const int HighBase = 12_000_000, LowSets = 50;
    public static int PieceId(int set, int slot) => (set < LowSets ? IdBase + 10_000 * set : HighBase + 10_000 * (set - LowSets)) + 1000 * slot;
    public static bool IsOurs(int id) => id is >= IdBase and < IdBase + 10_000 * LowSets || id is >= HighBase and < HighBase + 1_000_000;
    static readonly string[] Prefix = ["HD", "BD", "AM", "LG"], Folder = ["Head", "Body", "Arm", "Leg"];
    static readonly string[] TemplatePart = ["HD_A_9200", "BD_A_9200", "AM_A_9200", "LG_M_9200"];
    static readonly (string Ds3, string Dsr)[] Absorb =
        [("PhysDamageCutRate", "defensePhysics"), ("SlashDamageCutRate", "defenseSlash"), ("StrikeDamageCutRate", "defenseBlow"), ("ThrustDamageCutRate", "defenseThrust"),
         ("MagicDamageCutRate", "defenseMagic"), ("FireDamageCutRate", "defenseFire"), ("ThunderDamageCutRate", "defenseThunder")];
    static readonly (string Ds3, string Dsr)[] Resist =
        [("resistPoison", "resistPoison"), ("resistToxic", "resistDisease"), ("resistBlood", "resistBlood"), ("resistCurse", "resistCurse")];

    public static int Run()
    {
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var ds3Text = ItemText.FromBinders(Program.Paths["ds3-msg"]);
        string paramPath = File.Exists(DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx")) ? DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx")
            : Program.Paths.GetValueOrDefault("dsr-param", DsrWeapons.DsrData("param", "GameParam.parambnd.dcx"));
        string msgPath = File.Exists(DsrWeapons.OutDsr("msg", "ENGLISH", "item.msgbnd.dcx")) ? DsrWeapons.OutDsr("msg", "ENGLISH", "item.msgbnd.dcx")
            : Program.Paths.GetValueOrDefault("dsr-msg", DsrWeapons.DsrData("msg", "item.msgbnd.dcx"));
        var paramBnd = BND3.Read(paramPath);
        var dsr = GameParams.LoadDsr(paramPath, Program.Paths["smithbox"]);
        var msg = new DsrMsg(msgPath);
        var protectors = dsr["EquipParamProtector"];
        // a rerun on out\dsr starts from no GearPort armour
        protectors.Rows.RemoveAll(r => IsOurs(r.ID));
        dsr["ShopLineupParam"].Rows.RemoveAll(r => I(r, "equipType") == 1 && IsOurs(I(r, "equipId")));
        string partsDir = DsrWeapons.DsrData("parts"), outParts = DsrWeapons.OutDsr("parts");
        Directory.CreateDirectory(outParts);

        var dsrPieces = protectors.Rows.Where(r => r.ID % 1000 == 0 && r.ID >= 10000 && r.ID < 7_000_000 && I(r, "equipModelId") > 0
            && msg.Get(12, r.ID) is var n && n != "" && !n.StartsWith('[')).ToList();
        var byName = dsrPieces.GroupBy(r => Survey.Norm(msg.Get(12, r.ID))).ToDictionary(g => g.Key, g => g.First());
        PARAM.Row? Same(string name)
        {
            if (byName.TryGetValue(Survey.Norm(name), out var hit)) return hit;
            foreach (var cls in ArmorMap.PieceWords)
                foreach (string w in cls.Where(w => name.EndsWith(" " + w, StringComparison.OrdinalIgnoreCase)))
                    foreach (string alt in cls.Where(a => a != w))
                        if (byName.TryGetValue(Survey.Norm(name[..^w.Length] + alt), out hit)) return hit;
            return null;
        }
        int DsrSlot(PARAM.Row r) => I(r, "headEquip") != 0 ? 0 : I(r, "bodyEquip") != 0 ? 1 : I(r, "armEquip") != 0 ? 2 : 3;

        var pieces = ds3["EquipParamProtector"].Rows.Where(r => r.ID % 1000 == 0 && r.ID >= 1_000_000).Select(r => (Row: r, Name: ds3Text.GetDs3(12, r.ID)))   // DLC sets: FMG 212/252
            .Where(t => t.Name != "" && !t.Name.Contains('?')).OrderBy(t => t.Row.ID).ToList();
        var shared = pieces.Select(p => (D3: p.Row, R: Same(p.Name))).Where(p => p.R != null).Select(p => (p.D3, R: p.R!))
            .Where(p => DsrSlot(p.R) == ArmorMap.ArmorSlot(p.D3)).ToList();

        var ds3Skel = FLVER2.Read(BND4.Read(Program.Data("ds3", "c0000.chrbnd.dcx")).Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
        var templates = TemplatePart.Select(t => Path.Combine(partsDir, t + ".partsbnd.dcx")).ToArray();
        // the bind pose comes from DSR's c0000 (its parts' node lists are not a full hierarchy: hands and feet hang loose)
        var dsrSkel = FLVER2.Read(BND3.Read(DsrWeapons.DsrData("chr", "c0000.chrbnd.dcx")).Files.First(f => f.ID == 200).Bytes);
        var rig = new Ds2Armor.Rig(ds3Skel, dsrSkel.Nodes);
        var rigs = templates.Select(_ => rig).ToArray();
        var frame = rigs[1].FrameCheck();
        Console.WriteLine($"DS3 → DSR rig frame check: {frame.Bones} bones, worst {frame.Worst} {frame.MaxDeg:0.00}°");
        Directory.CreateDirectory(DsrWeapons.OutDsr());
        File.WriteAllLines(DsrWeapons.OutDsr("rig-frames.tsv"), rigs[1].FrameReport());
        if (Program.Paths.ContainsKey("frames-only")) return 0;
        var common = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        foreach (string f in Directory.GetFiles(Path.Combine(Program.Paths["data"], "ds3", "parts"), "common_body*.tpf.dcx"))
            foreach (var t in TPF.Read(f).Textures) common.TryAdd(t.Name, t);
        var naked = Enumerable.Range(0, 4).Select(s => ds3["EquipParamProtector"][900_000 + s * 1000]!).ToArray();

        var usedModels = protectors.Rows.Select(r => I(r, "equipModelId")).ToHashSet();
        var modelOf = new Dictionary<int, (int Model, int Set)>();
        // sets already handed out keep their set number and model (saves carry the ids); 2026-11-09 every DS3 piece is its own
        // DSR item (Michael 2026-11-08: same-named armour is each game's own), so pieces DSR has under the same name are ported
        // too, and the DLC sets (names only in the DLC FMGs) come in
        foreach (var r in DsrWeapons.Rows(DsrWeapons.PrevDsr("armor.tsv")).Where(r => r["result"] is "ok" or "pending" && int.TryParse(r["dsrId"], out _)))
        {
            int pid = int.Parse(r["dsrId"]), set = (pid / 10_000 * 10_000 - IdBase) / 10_000;   // old ids: all 8,000,000 + 10,000·set
            if (pid >= HighBase) set = LowSets + (pid - HighBase) / 10_000;
            int m3 = I(ds3["EquipParamProtector"][int.Parse(r["ds3Id"])]!, "equipModelId"), dm = int.Parse(r["dsrModel"]);
            if (!modelOf.TryGetValue(m3, out var had) || had.Model is < ModelBase or >= ModelBase + 500)
                modelOf[m3] = (dm is >= ModelBase and < ModelBase + 500 ? dm : had.Model is >= ModelBase and < ModelBase + 500 ? had.Model : -1, set);
        }
        int nextSet = modelOf.Count == 0 ? 0 : modelOf.Values.Max(v => v.Set) + 1;
        usedModels.UnionWith(modelOf.Values.Select(v => v.Model));
        int nextModel = ModelBase;
        var lines = new List<string> { "ds3Id\tname\tslot\tresult\tdsrId\tdsrModel\tgender\ttemplate\tnotes" };
        var newRows = new List<PARAM.Row>();
        var shopItems = new List<(int, int, int, string)>();
        int ok = 0, same = 0, failed = 0, pending = 0;
        foreach (var (src, name) in pieces)
        {
            int slot = ArmorMap.ArmorSlot(src);
            if (Same(name) is not null) same++;
            int ds3Model = I(src, "equipModelId");
            if (!modelOf.TryGetValue(ds3Model, out var mm) || mm.Model < 0)
            {
                while (usedModels.Contains(nextModel)) nextModel++;
                modelOf[ds3Model] = mm = (nextModel++, mm.Model < 0 && modelOf.ContainsKey(ds3Model) ? mm.Set : nextSet++);
                if (mm.Model >= ArmorModelLimit) throw new InvalidOperationException($"DS3 armour models reached {ArmorModelLimit} (port-dsr-ds2-armor's range)");
            }
            int id = PieceId(mm.Set, slot);
            var notes = new List<string>();
            int gender = 0, model = mm.Model;
            var t = shared.Where(s => DsrSlot(s.R) == slot)
                .OrderBy(s => Math.Abs(Get(s.D3, "PhysDamageCutRate") - Get(src, "PhysDamageCutRate")) * 100 + Math.Abs(Get(s.D3, "weight") - Get(src, "weight"))).First();

            // DS3 model 0: the row has no mesh in DS3 (Man Serpent's Mask 59500000). Carried as a real item on DSR's bare model 0,
            // nothing hidden, not a template's look (it came out as Havel's Helm); the description says why (2026-11-16).
            bool noMesh = ds3Model == 0;
            if (noMesh) { model = 0; gender = 0; notes.Add("no mesh in DS3: bare (model 0)"); }
            else try
            {
                var have = new[] { "m", "f" }.Where(g => HasMesh(Path.Combine(Program.Paths["data"], "ds3", "parts", $"{Prefix[slot].ToLowerInvariant()}_{g}_{ds3Model:D4}.partsbnd.dcx"))).ToList();
                if (have.Count == 0) throw new FileNotFoundException($"no DS3 part {Prefix[slot]}_?_{ds3Model:D4}");
                gender = have.Count == 2 ? 3 : 0;
                foreach (string g in have)
                {
                    string part = $"{Prefix[slot]}_{(have.Count == 2 ? g.ToUpperInvariant() : "A")}_{model:D4}";
                    if (DsrWeapons.PartDone(part + "_M.partsbnd.dcx", ConverterVersions.DsrArmor)) continue;
                    if (Program.OutOfTime) { pending++; throw new TimeoutException("left for the next run"); }
                    var bnds = Convert(Path.Combine(Program.Paths["data"], "ds3", "parts", $"{Prefix[slot].ToLowerInvariant()}_{g}_{ds3Model:D4}.partsbnd.dcx"),
                        templates[slot], TemplatePart[slot], part, slot, rigs[slot], dsrSkel, src, naked, common, notes);
                    AtomicFile.WriteAllBytes(Path.Combine(outParts, part + ".partsbnd.dcx"), bnds.Main);
                    AtomicFile.WriteAllBytes(Path.Combine(outParts, part + "_M.partsbnd.dcx"), bnds.M);   // written last: marks the part done
                }
            }
            catch (TimeoutException) { lines.Add($"{src.ID}\t{name}\t{slot}\tpending\t{id}\t{model}"); continue; }
            catch (Exception e) { notes.Add($"model FAILED: {e.Message}; the template's model"); failed++; model = I(t.R, "equipModelId"); gender = I(t.R, "equipModelGender"); }

            var row = Clone(protectors, t.R, id, name);
            Set(row, "equipModelId", model); Set(row, "equipModelGender", gender);
            if (noMesh) foreach (var c in row.Cells.Where(c => c.Def.InternalName.StartsWith("invisibleFlag"))) c.Value = System.Convert.ChangeType(0, c.Value.GetType());
            foreach (var o in Enumerable.Range(0, 16).Select(i => i == 0 ? "originEquipPro" : $"originEquipPro{i}"))
                if (I(row, o) is int oid && oid >= t.R.ID && oid < t.R.ID + 1000) Set(row, o, id + (oid - t.R.ID));
            foreach (var (a3, ar) in Absorb)
            {
                double ta = 1 - Get(t.D3, a3), sa = 1 - Get(src, a3);
                Set(row, ar, Math.Round(Get(t.R, ar) * (ta > 1e-3 ? sa / ta : 1)));
            }
            foreach (var (r3, rr) in Resist)
                Set(row, rr, Math.Round(Get(t.R, rr) * (Get(t.D3, r3) > 0 ? Get(src, r3) / Get(t.D3, r3) : 1)));
            if (Get(t.D3, "weight") > 0) Set(row, "weight", Math.Round(Get(t.R, "weight") * Get(src, "weight") / Get(t.D3, "weight"), 1));
            newRows.Add(row);
            msg.CloneFamily(t.R.ID, id, msg.Get(12, t.R.ID), name, "");
            string caption = DsrMsg.Caption(ds3Text.GetDs3(26, src.ID));
            if (caption != "") foreach (int f in new[] { 26, 108 }) if (msg.Get(f, t.R.ID) != "" || f == 26) msg.Set(f, id, "\n" + caption);
            if (noMesh) msg.Set(26, id, msg.Get(26, id).TrimEnd() + "\n\nNo model in DS1: has no mesh in DS3");
            shopItems.Add((id, 1, DsrShop.Price(dsr["ShopLineupParam"], t.R.ID, 1, 1500), name));
            lines.Add($"{src.ID}\t{name}\t{slot}\tok\t{id}\t{model}\t{gender}\t{t.R.ID} {msg.Get(12, t.R.ID)}\t{string.Join("; ", notes)}");
            ok++;
        }

        if (pending > 0)
        {
            File.WriteAllLines(DsrWeapons.OutDsr("armor.tsv"), lines);
            Console.WriteLine($"DSR armour: {pending} parts left for the next run (params written on the last run)");
            return 3;
        }
        protectors.Rows.AddRange(newRows);
        protectors.Rows = protectors.Rows.OrderBy(r => r.ID).ToList();
        if (Program.TestShops)
            File.WriteAllLines(DsrWeapons.OutDsr("armor-shops.tsv"), DsrShop.Add(dsr["ShopLineupParam"], shopItems,
                (1200, 1299, "Undead Merchant - Female"), (1600, 1699, "Patches"), (1700, 1799, "Shiva of the East"), (1500, 1599, "Domhnall of Zena")));
        foreach (var f in paramBnd.Files)
        {
            string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
            if (n is "EquipParamProtector" or "ShopLineupParam") f.Bytes = dsr[n].Write();
        }
        Directory.CreateDirectory(DsrWeapons.OutDsr("param", "GameParam"));
        AtomicFile.Save(DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx"), t => paramBnd.Write(t));
        msg.Write(DsrWeapons.OutDsr("msg", "ENGLISH", "item.msgbnd.dcx"));
        File.WriteAllLines(DsrWeapons.OutDsr("armor.tsv"), lines);
        Console.WriteLine($"DSR armour: {ok} new pieces on {modelOf.Count} models ({failed} without a model), {same} already in DSR → {DsrWeapons.OutDsr()}");
        return failed > 0 ? 2 : 0;
    }

    /// <summary>Whether a DS2 (.flv) or DS3 (id 200 / .flver) part binder exists and draws anything.</summary>
    public static bool HasMesh(string path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            var b = BND4.Read(path);
            var f = b.Files.FirstOrDefault(x => x.ID == 200 && FLVER2.Is(x.Bytes)) ?? b.Files.FirstOrDefault(x => x.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase) || x.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase));
            return f != null && FLVER2.Read(f.Bytes).Meshes.Any(m => m.Vertices.Count > 0);
        }
        catch { return false; }
    }

    enum Kind { Armour, Metal, Alpha, Skin }

    static Kind KindOf(FLVER2.Material m)
    {
        string mtd = Path.GetFileNameWithoutExtension(m.MTD.Replace('\\', '/'));
        if (mtd.Contains("Skin", StringComparison.OrdinalIgnoreCase) || mtd.StartsWith("P_Body", StringComparison.OrdinalIgnoreCase)) return Kind.Skin;
        if (mtd.Contains("Alp", StringComparison.OrdinalIgnoreCase) || mtd.EndsWith("_al", StringComparison.OrdinalIgnoreCase) || mtd.Contains("_al_", StringComparison.OrdinalIgnoreCase)) return Kind.Alpha;
        if (mtd.Contains("Metal", StringComparison.OrdinalIgnoreCase)) return Kind.Metal;
        return Kind.Armour;
    }

    static string Mtd(Kind k) => @"N:\FRPG\data\INTERROOT_x64\mtd\parts\" + k switch
    {
        Kind.Metal => "P_Metal[DSB].mtd",
        Kind.Alpha => "P_Leather[DSB]_Alp.mtd",
        _ => "P_DullLeather[DSB].mtd",
    };

    /// <summary>run 19: DS3's tiling chainmail textures (other\systex.tpf.dcx: Chainmail_7000_*, Chainmailrust_*), which chain
    /// layers of DS3 armour draw at 30-50x tiling (Chain set, Wolf Knight, Elite Knight ...). The old-shader names
    /// Chainmail_a/_r/_n/_s (female parts) have no texture of their own in DS3's data: they map to the _7000 set.</summary>
    static readonly Lazy<Dictionary<string, TPF.Texture>> SysChain = new(() =>
    {
        var d = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        string path = Path.Combine(Program.Paths["data"], "ds3", "other", "systex.tpf.dcx");
        if (!File.Exists(path)) return d;
        foreach (var t in TPF.Read(path).Textures.Where(t => t.Name.StartsWith("Chainmail", StringComparison.OrdinalIgnoreCase))) d[t.Name] = t;
        foreach (var s in new[] { "a", "r", "n", "s" })
            if (d.TryGetValue($"Chainmail_7000_{s}", out var t)) d.TryAdd($"Chainmail_{s}", t);
        return d;
    });

    /// <summary>run 19: DS2's shared part textures (model\parts\common.commonbnd.dcx: the naked body skin BD_1001_M/F_*
    /// that DS2 armour such as the Imperious set draws where skin shows), else grey.</summary>
    static readonly Lazy<Dictionary<string, TPF.Texture>> Ds2Common = new(() =>
    {
        var d = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        string path = Path.Combine(Program.Paths["data"], "ds2", "model", "parts", "common.commonbnd.dcx");
        if (!File.Exists(path)) return d;
        foreach (var f in BND4.Read(path).Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
            foreach (var t in TPF.Read(f.Bytes).Textures) d.TryAdd(t.Name, t);
        return d;
    });

    /// <summary>One DS3 part as a DSR part binder and its _M twin.</summary>
    static (byte[] Main, byte[] M) Convert(string ds3Part, string templatePath, string templateName, string part, int slot, Ds2Armor.Rig rig, FLVER2 skel, PARAM.Row piece,
                                           PARAM.Row[] naked, Dictionary<string, TPF.Texture> common, List<string> notes)
    {
        var bnd = BND4.Read(ds3Part);
        var src = FLVER2.Read((bnd.Files.FirstOrDefault(f => f.ID == 200) ?? bnd.Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase))).Bytes);
        if (src.Meshes.Sum(m => m.Vertices.Count) == 0) throw new InvalidDataException("DS3 part has no mesh");
        var tex = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
            foreach (var x in TPF.Read(f.Bytes).Textures) tex[x.Name] = x;
        foreach (var (k, v) in common) tex.TryAdd(k, v);
        foreach (var (k, v) in SysChain.Value) tex.TryAdd(k, v);
        // run 19: a female part may draw textures packed only in the male part (and the other way round), as in Ds2Armor:
        // 10 DSR sets' _F_ parts (Jailer, Fire Keeper, Drakeblood, Drang, Wolf Knight, Dragonslayer, ...) came out all grey
        string other = Regex.Replace(Path.GetFileName(ds3Part), @"^(\w\w)_([mf])_", m => $"{m.Groups[1].Value}_{(m.Groups[2].Value is "f" or "F" ? "m" : "f")}_", RegexOptions.IgnoreCase);
        string otherPath = Path.Combine(Path.GetDirectoryName(ds3Part)!, other);
        if (File.Exists(otherPath) && !string.Equals(otherPath, ds3Part, StringComparison.OrdinalIgnoreCase))
            foreach (var f in BND4.Read(otherPath).Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
                foreach (var x in TPF.Read(f.Bytes).Textures) tex.TryAdd(x.Name, x);
        bool Keep(FLVER2.Material m)
        {
            var g = Regex.Match(m.Name, @"#(\d+)#");
            if (!g.Success) return true;
            string field = $"Mask{int.Parse(g.Groups[1].Value):D2}";
            return !Has(piece, field) || I(piece, field) != 0 || naked.Where((n, s) => s != slot).Any(n => I(n, field) != 0);
        }
        return Core(src, tex, Keep, false, templatePath, templateName, part, slot, rig, skel, notes);
    }

    /// <summary>A DS2 part binder (hd/bd/am/lg_NNNN_m|f.bnd: one .flv, one TPF per texture) as a DSR part; no display groups.</summary>
    public static (byte[] Main, byte[] M) ConvertDs2(string ds2Part, string templatePath, string templateName, string part, int slot, Ds2Armor.Rig rig, FLVER2 skel, List<string> notes)
    {
        var bnd = BND4.Read(ds2Part);
        var src = FLVER2.Read(bnd.Files.First(f => f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)).Bytes);
        if (src.Meshes.Sum(m => m.Vertices.Count) == 0) throw new InvalidDataException("DS2 part has no mesh");
        var tex = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
            foreach (var x in TPF.Read(f.Bytes).Textures) tex[x.Name] = x;
        // run 19: a DS2 part whose textures live only in the other gender's binder (Imperious Helm: hd_5110_f.bnd draws
        // HD_5110_F_* and packs no TPF; hd_5110_m.bnd packs HD_5110_M_* for the same mesh): take those, by either name
        string other = Regex.Replace(Path.GetFileName(ds2Part), @"_([mf])(\.|_l\.)", m => $"_{(m.Groups[1].Value is "f" or "F" ? "m" : "f")}{m.Groups[2].Value}", RegexOptions.IgnoreCase);
        string otherPath = Path.Combine(Path.GetDirectoryName(ds2Part)!, other);
        if (File.Exists(otherPath) && !string.Equals(otherPath, ds2Part, StringComparison.OrdinalIgnoreCase))
            foreach (var f in BND4.Read(otherPath).Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
                foreach (var x in TPF.Read(f.Bytes).Textures)
                {
                    tex.TryAdd(x.Name, x);
                    tex.TryAdd(Regex.Replace(x.Name, @"_([MF])_", m => m.Groups[1].Value is "M" or "m" ? "_F_" : "_M_", RegexOptions.IgnoreCase), x);
                }
        foreach (var (k, v) in Ds2Common.Value) tex.TryAdd(k, v);   // run 19: skin under DS2 armour (BD_1001_M_1_d ...)
        return Core(src, tex, _ => true, true, templatePath, templateName, part, slot, rig, skel, notes);
    }

    static (byte[] Main, byte[] M) Core(FLVER2 src, Dictionary<string, TPF.Texture> tex, Func<FLVER2.Material, bool> Keep, bool ds2, string templatePath, string templateName,
                                        string part, int slot, Ds2Armor.Rig rig, FLVER2 skel, List<string> notes)
    {
        var tBnd = BND3.Read(templatePath);
        var tFlv = FLVER2.Read(tBnd.Files.First(f => f.ID == 200).Bytes);
        var tTpf = TPF.Read(tBnd.Files.First(f => f.ID == 100).Bytes);
        var tMesh = tFlv.Meshes.First(m => m.Dynamic == 1);
        int layout = tMesh.VertexBuffers[0].LayoutIndex, normalW = tMesh.Vertices.Count > 0 ? tMesh.Vertices[0].NormalW : 127;
        int modelNode = tMesh.NodeIndex;
        var faceFlags = tMesh.FaceSets.Select(f => f.Flags).Distinct().ToList();

        static int Group(FLVER2.Material m) => Regex.Match(m.Name, @"#(\d+)#") is { Success: true } g ? int.Parse(g.Groups[1].Value) : -1;
        int fallback = src.Meshes.Any(sm => Keep(src.Materials[sm.MaterialIndex])) ? -2 : src.Meshes.Min(sm => Group(src.Materials[sm.MaterialIndex]));
        var rebind = src.Nodes.Select(n => rig.Rebind(n.Name)).ToArray();
        // c0000 node → the template part's node of the same name (or its nearest ancestor the part has)
        var partIndex = tFlv.Nodes.Select((n, i) => (n.Name, i)).GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().i, StringComparer.OrdinalIgnoreCase);
        int ToPart(int c)
        {
            for (int x = c; x >= 0; x = skel.Nodes[x].ParentIndex) if (partIndex.TryGetValue(skel.Nodes[x].Name, out int pi)) return pi;
            return partIndex.GetValueOrDefault("Pelvis", 1);
        }
        var target = src.Nodes.Select(n => ToPart(rig.Map(n.Name))).ToArray();

        var dst = new FLVER2 { Header = tFlv.Header, BufferLayouts = tFlv.BufferLayouts, GXLists = tFlv.GXLists, Dummies = tFlv.Dummies };
        dst.Nodes = tFlv.Nodes.Select(n => new FLVER.Node(n)).ToList();
        foreach (var n in dst.Nodes) n.Name = n.Name.Replace(templateName, part, StringComparison.OrdinalIgnoreCase);
        string texDir = $@"N:\FRPG\data\Model\parts\{Folder[slot]}\{part}\tex\";
        var textures = new List<TPF.Texture>();
        var texNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // DS3 albedo name → DSR stem
        var matIndex = new Dictionary<int, int>();
        int dropped = 0;
        var tiling = new Dictionary<int, (Vector2 Tile, int K)>();   // run 19: material → chain-layer tiling (filled below)

        int Material(int i)
        {
            if (matIndex.TryGetValue(i, out int have)) return have;
            var sm = src.Materials[i];
            var kind = KindOf(sm);
            string Find(string role) => sm.Textures.FirstOrDefault(x => x.ParamName.Contains(role, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(x.Path)
                && !Path.GetFileName(x.Path.Replace('\\', '/')).StartsWith("SYSTEX", StringComparison.OrdinalIgnoreCase)) is { } x ? Path.GetFileNameWithoutExtension(x.Path.Replace('\\', '/')) : "";   // run 19: by file name (DS3 chainmail sits under ...\SysTex\)
            // run 19: DS3 parts on the old C[ARSN] shaders (many female parts: Jailer, Drakeblood, Smough, Wolf Knight ...) name
            // their textures g_DiffuseTexture / g_SpecularTexture / g_BumpmapTexture, not SAT_Equip ..._AlbedoMap_0: both are read
            string Pick(string sat, string old) => Find(ds2 ? old : sat) is { Length: > 0 } s ? s : ds2 ? "" : Find(old);
            string a = Pick("AlbedoMap_0", "g_DiffuseTexture"), r = Pick("ReflectanceMap_0", "g_SpecularTexture"), nm = Pick("NormalMap_0", "g_BumpmapTexture");
            // run 19: a reference to a texture the part does not pack (DS3 Elite Knight / Smough / Eastern draw BD_M_7200_* etc.,
            // pack their own) → the part's own texture of the same role (as Ds2Armor), instead of grey. Only for part-texture
            // names (HD_/BD_/AM_/LG_...): DS3's tiling shared textures (Chainmail_a, Chainmail_7000_a) and dummy128 stay a flat
            // fill, since a body albedo tiled over a chain mesh looks worse than grey metal.
            string Own(string s, string[] ends)
            {
                if (ds2 || s.Length == 0 || tex.ContainsKey(s) || !Regex.IsMatch(s, @"^(HD|BD|AM|LG)_", RegexOptions.IgnoreCase)) return s;
                string pre = part[..2];
                return tex.Keys.Where(k => k.StartsWith(pre, StringComparison.OrdinalIgnoreCase) && ends.Any(e => k.EndsWith(e, StringComparison.OrdinalIgnoreCase))).OrderBy(k => k).FirstOrDefault() ?? s;
            }
            a = Own(a, ["_a", "_d"]); r = Own(r, ["_r", "_s"]); nm = Own(nm, ["_n"]);
            if (tiling.TryGetValue(i, out var tk) && tk.K > 1)
            {
                // the k x k repeat copies of a tiling layer's textures (see the UV note above)
                string Rep(string s)
                {
                    if (s.Length == 0 || !tex.TryGetValue(s, out var t0)) return s;
                    string n = $"{s}@x{tk.K}";
                    if (!tex.ContainsKey(n)) tex[n] = new TPF.Texture(n, t0.Format, t0.Flags1, Repeated(t0.Bytes, tk.K), t0.Platform);
                    return n;
                }
                a = Rep(a); r = Rep(r); nm = Rep(nm);
            }
            string key = $"{a}|{r}|{nm}";
            if (!texNames.TryGetValue(key, out string? stem))
            {
                stem = $"{part}_{texNames.Count + 1}";
                texNames[key] = stem;
                var like = tTpf.Textures[0];
                TPF.Texture T(string n, (byte[] Bytes, byte Format) d) { var mb = Dds.EnsureMips(d.Bytes); return new(n, d.Format, like.Flags1, mb, like.Platform) { Type = like.Type, Mipmaps = (byte)Dds.Read(mb).Mips.Count }; }   // run 19: full mip chain
                var fa = Ds2Armor.PartWriter.SharedFill(a); var fr = Ds2Armor.PartWriter.SharedFill(r);   // run 19: holeblack_* / Reflectance_RRR_GGG_BBB by name
                textures.Add(T(stem, tex.TryGetValue(a, out var ta) ? Color(ta.Bytes) : (Dds.Encode(fa is { } ca ? Solid(ca.R, ca.G, ca.B, 255) : Solid(128, 128, 128, 255), BcFormat.BC1, false), (byte)0)));
                textures.Add(T(stem + "_s", tex.TryGetValue(r, out var tr) ? (ds2 ? DsrFromDs2.Specular(tr.Bytes) : Color(tr.Bytes, opaque: true)) : (Dds.Encode(fr is { } cr ? Solid(cr.R, cr.G, cr.B, 255) : Solid(30, 30, 30, 255), BcFormat.BC1, false), (byte)0)));
                textures.Add(T(stem + "_n", (tex.TryGetValue(nm, out var tn) ? (ds2 ? DsrFromDs2.Normal(tn.Bytes) : Normal(tn.Bytes)) : Dds.Encode(Solid(128, 128, 0, 255), BcFormat.BC5, false), (byte)36)));
                if (!tex.ContainsKey(a) && fa == null) notes.Add($"material {sm.Name}: no albedo{(a.Length > 0 ? $" ({a})" : "")}, grey");
            }
            string matName = Regex.Replace(sm.Name, @"#\d+#", "").Trim();
            var dm = new FLVER2.Material(matName == "" ? $"{part}_{dst.Materials.Count}" : matName, Mtd(kind), 0) { GXIndex = -1, Index = 0 };
            dm.Textures.Add(new FLVER2.Texture("g_Diffuse", texDir + stem + ".tga", Vector2.One, 0, 0, 0, 0, 0));
            dm.Textures.Add(new FLVER2.Texture("g_Specular", texDir + stem + "_s.tga", Vector2.One, 0, 0, 0, 0, 0));
            dm.Textures.Add(new FLVER2.Texture("g_Bumpmap", texDir + stem + "_n.tga", Vector2.One, 0, 0, 0, 0, 0));
            dm.Textures.Add(new FLVER2.Texture("g_DetailBumpmap", "", Vector2.One, 0, 0, 0, 0, 0));
            matIndex[i] = dst.Materials.Count;
            dst.Materials.Add(dm);
            return matIndex[i];
        }

        // run 19: a chain layer tiles DS3's shared chainmail texture 30-50 times (FLVER texture TilingScale, which DSR's
        // material doesn't carry): the tiling goes into the mesh's UVs instead (DSR samples with wrap)
        static Vector2 Tile(FLVER2.Material m)
        {
            var chain = m.Textures.Where(t => !string.IsNullOrEmpty(t.Path) && Path.GetFileNameWithoutExtension(t.Path.Replace('\\', '/')).StartsWith("Chainmail", StringComparison.OrdinalIgnoreCase)
                && !t.ParamName.Contains("BlendEdge", StringComparison.OrdinalIgnoreCase) && !t.ParamName.Contains("_m", StringComparison.Ordinal)).ToList();
            if (chain.Count == 0) return Vector2.One;
            var s = chain.OrderByDescending(t => t.TilingScale.X * t.TilingScale.Y).First().TilingScale;
            return s.X > 1 || s.Y > 1 ? s : Vector2.One;
        }

        // DSR stores UVs as Short2 / 1024 (|uv| < 32): a 50x tiling over a UV span of 2 doesn't fit. The texture then carries
        // k x k repeats of itself (k a power of two) and the UVs only tiling / k, re-centred per mesh by whole numbers.
        if (!ds2)
            foreach (var sm in src.Meshes.Where(m => m.Vertices.Count > 0))
            {
                var t = Tile(src.Materials[sm.MaterialIndex]);
                if (t == Vector2.One) continue;
                var uv = sm.Vertices.Select(v => v.UVs.Count > 0 ? v.UVs[0] : Vector3.Zero).ToList();
                float span = Math.Max((uv.Max(u => u.X) - uv.Min(u => u.X)) * t.X, (uv.Max(u => u.Y) - uv.Min(u => u.Y)) * t.Y);
                int k = 1; while (span / k > 56 && k < 32) k *= 2;
                tiling[sm.MaterialIndex] = (t, Math.Max(k, tiling.GetValueOrDefault(sm.MaterialIndex).K));
            }

        foreach (var sm in src.Meshes.Where(m => m.Vertices.Count > 0))
        {
            var mat = src.Materials[sm.MaterialIndex];
            if (!Keep(mat) && Group(mat) != fallback) { dropped++; continue; }
            var tile = tiling.TryGetValue(sm.MaterialIndex, out var tk) ? tk.Tile / tk.K : Vector2.One;
            // every vertex in the DSR rig: skeleton node → weight
            var verts = new List<(FLVER.Vertex V, List<(int Node, float W)> Infl)>(sm.Vertices.Count);
            foreach (var v in sm.Vertices)
            {
                var infl = new List<(int Node, float W)>();
                for (int k = 0; k < 4; k++)
                {
                    if (v.BoneWeights[k] <= 0) continue;
                    int bi = v.BoneIndices[k];
                    infl.Add((sm.BoneIndices.Count > 0 ? sm.BoneIndices[Math.Min(bi, sm.BoneIndices.Count - 1)] : bi, v.BoneWeights[k]));
                }
                if (infl.Count == 0) infl.Add((sm.BoneIndices.Count > 0 ? sm.BoneIndices[Math.Min(v.BoneIndices[0], sm.BoneIndices.Count - 1)] : v.BoneIndices[0], 1f));
                float sum = infl.Sum(x => x.W);
                Vector3 pos = Vector3.Zero, nrm = Vector3.Zero, tan = Vector3.Zero;
                var dstW = new Dictionary<int, float>();
                foreach (var (node0, w0) in infl)
                {
                    int node = Math.Clamp(node0, 0, src.Nodes.Count - 1);
                    float w = w0 / sum; var M = rebind[node];
                    pos += w * Vector3.Transform(v.Position, M);
                    nrm += w * Vector3.TransformNormal(v.Normal, M);
                    if (v.Tangents.Count > 0) tan += w * Vector3.TransformNormal(new Vector3(v.Tangents[0].X, v.Tangents[0].Y, v.Tangents[0].Z), M);
                    dstW[target[node]] = dstW.GetValueOrDefault(target[node]) + w;
                }
                var nv = new FLVER.Vertex(v) { Position = pos, Normal = nrm.LengthSquared() > 1e-12f ? Vector3.Normalize(nrm) : Vector3.UnitY, NormalW = normalW };
                nv.Tangents = [new Vector4(tan.LengthSquared() > 1e-12f ? Vector3.Normalize(tan) : Vector3.UnitX, v.Tangents.Count > 0 ? v.Tangents[0].W : 1)];
                nv.Bitangent = Vector4.Zero;
                nv.UVs = [v.UVs.Count > 0 ? v.UVs[0] * new Vector3(tile.X, tile.Y, 1) : Vector3.Zero];
                nv.Colors = [new FLVER.VertexColor(1f, 1f, 1f, 1f)];
                var top = dstW.OrderByDescending(x => x.Value).Take(4).ToList();
                float ts = top.Sum(x => x.Value);
                verts.Add((nv, top.Select(x => (x.Key, x.Value / ts)).ToList()));
            }
            if (tile != Vector2.One && verts.Count > 0)
            {
                // whole-number shift (invisible under wrap) to centre the tiled UVs on 0, inside DSR's Short2 range
                float cu = MathF.Round((verts.Min(x => x.V.UVs[0].X) + verts.Max(x => x.V.UVs[0].X)) / 2), cv = MathF.Round((verts.Min(x => x.V.UVs[0].Y) + verts.Max(x => x.V.UVs[0].Y)) / 2);
                foreach (var (v, _) in verts) v.UVs[0] = new Vector3(Math.Clamp(v.UVs[0].X - cu, -31.9f, 31.9f), Math.Clamp(v.UVs[0].Y - cv, -31.9f, 31.9f), v.UVs[0].Z);
            }
            var fs = sm.FaceSets.FirstOrDefault(f => f.Flags == FLVER2.FaceSet.FSFlags.None) ?? sm.FaceSets[0];
            var tris = fs.Triangulate(allowPrimitiveRestarts: true, includeDegenerateFaces: false);

            // split into DSR meshes of at most MaxPalette bones and 65535 vertices
            int dm = Material(sm.MaterialIndex);
            var palette = new List<int>(); var map = new Dictionary<int, int>(); var outV = new List<FLVER.Vertex>(); var outT = new List<int>();
            void Flush()
            {
                if (outT.Count == 0) return;
                dst.Meshes.Add(new FLVER2.Mesh
                {
                    MaterialIndex = dm, NodeIndex = modelNode, BoneIndices = palette, Dynamic = 1, UseBoneWeights = true,
                    VertexBuffers = [new FLVER2.VertexBuffer(layout)],
                    FaceSets = faceFlags.Select(fl => new FLVER2.FaceSet(fl, false, fs.CullBackfaces, fs.Unk06, new List<int>(outT))).ToList(),
                    Vertices = outV,
                });
                palette = new(); map = new(); outV = new(); outT = new();
            }
            for (int i = 0; i + 2 < tris.Count; i += 3)
            {
                var nodes = new[] { tris[i], tris[i + 1], tris[i + 2] }.SelectMany(x => verts[x].Infl.Select(n => n.Node)).Distinct().ToList();
                if (palette.Union(nodes).Count() > MaxPalette || outV.Count + 3 > ushort.MaxValue) Flush();
                foreach (int nd in nodes) if (!palette.Contains(nd)) palette.Add(nd);
                foreach (int x in new[] { tris[i], tris[i + 1], tris[i + 2] })
                {
                    if (!map.TryGetValue(x, out int at))
                    {
                        var (v, infl) = verts[x];
                        var nv = new FLVER.Vertex(v) { BoneIndices = new FLVER.VertexBoneIndices(), BoneWeights = new FLVER.VertexBoneWeights() };
                        nv.Tangents = new(v.Tangents); nv.UVs = new(v.UVs); nv.Colors = new(v.Colors);
                        for (int k = 0; k < infl.Count; k++) { nv.BoneIndices[k] = palette.IndexOf(infl[k].Node); nv.BoneWeights[k] = infl[k].W; }
                        map[x] = at = outV.Count;
                        outV.Add(nv);
                    }
                    outT.Add(at);
                }
            }
            Flush();
        }
        if (dst.Meshes.Count == 0) throw new InvalidDataException("every mesh is in a hidden display group");
        var allV = dst.Meshes.SelectMany(m => m.Vertices).ToList();
        dst.Header.BoundingBoxMin = allV.Aggregate(new Vector3(float.MaxValue), (a, v) => Vector3.Min(a, v.Position));
        dst.Header.BoundingBoxMax = allV.Aggregate(new Vector3(float.MinValue), (a, v) => Vector3.Max(a, v.Position));
        if (modelNode >= 0) { dst.Nodes[modelNode].BoundingBoxMin = dst.Header.BoundingBoxMin; dst.Nodes[modelNode].BoundingBoxMax = dst.Header.BoundingBoxMax; }
        if (dropped > 0) notes.Add($"{part}: {dropped} meshes in hidden display groups left out");

        tTpf.Textures = textures;
        byte[] tpfBytes = tTpf.Write();
        byte[] Build(bool m)
        {
            var b = BND3.Read(m ? templatePath.Replace(".partsbnd", "_M.partsbnd") : templatePath);
            foreach (var f in b.Files)
            {
                if (f.ID == 100) f.Bytes = tpfBytes;
                else if (f.ID == 200) f.Bytes = dst.Write();
                f.Name = f.Name.Replace(templateName, part, StringComparison.OrdinalIgnoreCase);
            }
            b.Files = b.Files.Where(f => f.ID is 100 or 200).ToList();
            return b.Write();
        }
        return (Build(false), File.Exists(templatePath.Replace(".partsbnd", "_M.partsbnd")) ? Build(true) : Build(false));
    }

    static Image Solid(byte r, byte g, byte b, byte a)
    {
        var img = new Image(4, 4);
        for (int i = 0; i < img.Pixels.Length; i++) img.Pixels[i] = new Rgba(r, g, b, a);
        return img;
    }

    static Image Capped(byte[] dds)
    {
        var img = Dds.Read(dds).DecodeTop();
        if (img.Width <= DsrWeaponModel.MaxTexture && img.Height <= DsrWeaponModel.MaxTexture) return img;
        double s = (double)DsrWeaponModel.MaxTexture / Math.Max(img.Width, img.Height);
        return img.ResizeArea(Math.Max(4, (int)(img.Width * s)), Math.Max(4, (int)(img.Height * s)));
    }

    static (byte[] Bytes, byte Format) Color(byte[] dds, bool opaque = false)
    {
        var img = Capped(dds);
        return !opaque && img.Pixels.Any(p => p.A < 250) ? (Dds.Encode(img, BcFormat.BC3), (byte)5) : (Dds.Encode(img, BcFormat.BC1), (byte)0);
    }

    /// <summary>run 19: a texture holding k x k downscaled copies of itself (BC3, same size), for tiling layers whose UV
    /// tiling DSR's Short2 UVs can't hold in full.</summary>
    static byte[] Repeated(byte[] dds, int k)
    {
        var img = Dds.Read(dds).DecodeTop();
        var small = img.ResizeArea(Math.Max(1, img.Width / k), Math.Max(1, img.Height / k));
        var outImg = new Image(small.Width * k, small.Height * k);
        for (int y = 0; y < outImg.Height; y++)
            for (int x = 0; x < outImg.Width; x++) outImg[x, y] = small[x % small.Width, y % small.Height];
        return Dds.Encode(outImg, BcFormat.BC3, false);
    }

    static byte[] Normal(byte[] dds)
    {
        var img = Capped(dds);
        for (int i = 0; i < img.Pixels.Length; i++) img.Pixels[i] = new Rgba(img.Pixels[i].R, img.Pixels[i].G, 0, 255);
        return Dds.Encode(img, BcFormat.BC5);
    }
}
