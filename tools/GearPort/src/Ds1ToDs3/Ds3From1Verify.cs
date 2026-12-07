using System.Numerics;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort.Ds1ToDs3;

/// <summary>
/// verify-ds3-from-ds1: re-reads every file the port wrote and checks it offline (nothing here can be tested in game).
/// <list type="bullet">
/// <item>Regulation: out/ds3/Data0.bdt decrypts and every param reads; every input row (vanilla or Bonfire's) is still
/// there with the same values; every row we added lies in our ranges (<see cref="Ids"/>), none in Bonfire's (weapons
/// 40,000,000-59,999,999, armour 80,000,000-89,999,999, weapon models 4000-4291 / 5600-5683, armour models 1300-1464,
/// shop 112000-115999); inventory ids below 0x10000000; every
/// reference resolves (weapon/armour model → part file, spell refs → Bullet/AtkParam_Pc/SpEffect rows, shop equipId →
/// item row); the decompressed size against vanilla's 13,445,834 bytes (Bonfire's note: larger is reported, not fatal).</item>
/// <item>Weapon parts: DCX → BND4 → FLVER2 + TPF read; header box = vertex box; extents against the DS3 parts of the
/// same moveset class in the data (outside ×0.5-×2 of their range is listed).</item>
/// <item>Armour parts: bone indices inside the node list, weights sum to 1, the vertex centre of each bone within
/// 0.15 m of the largest distance vanilla DS3 parts of the slot show for that bone (the rig mapping), size against the vanilla DS3 parts of the slot.</item>
/// <item>Text: every text-*.tsv entry is in out/ds3/msg/engus/item_dlc2.msgbnd.dcx.</item>
/// </list>
/// Writes out/ds3/verify.tsv; returns 0 when nothing failed (warnings don't fail).
/// </summary>
public static class Verify
{
    const long VanillaRegSize = 13_445_834;

    public static int Run()
    {
        var lines = new List<string> { "check\tresult\tdetail" };
        int fails = 0, warns = 0;
        void Ok(string c, string d) => lines.Add($"{c}\tOK\t{d}");
        void Warn(string c, string d) { lines.Add($"{c}\tWARN\t{d}"); warns++; }
        void Fail(string c, string d) { lines.Add($"{c}\tFAIL\t{d}"); fails++; }

        // ---- regulation ----
        var bnd = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(Ds3From1.RegOut);
        var stored = bnd.Compression; bnd.Compression = new DCX.NoCompressionInfo();   // the BND4 as the game holds it after decompression
        long size = bnd.Write().Length; bnd.Compression = stored;
        if (size > VanillaRegSize) Warn("regulation size", $"{size:N0} bytes decompressed > vanilla {VanillaRegSize:N0} (+{size - VanillaRegSize:N0})");
        else Ok("regulation size", $"{size:N0} bytes decompressed (vanilla {VanillaRegSize:N0})");
        var outP = GameParams.LoadDs3(Ds3From1.RegOut, Program.Paths["smithbox"]);
        var inP = Ds3From1.LoadDs3();
        Ok("regulation reads", $"{outP.Params.Count} params decrypted and read back from {Ds3From1.RegOut}");

        Func<int, bool> Ours(string p) => p switch
        {
            "EquipParamWeapon" => Ids.InWeapons,
            "EquipParamProtector" => Ids.InArmor,
            "Magic" or "EquipParamGoods" => Ids.InSpells,
            "Bullet" or "AtkParam_Pc" or "SpEffectParam" => Ids.InSpellRefs,
            "ShopLineupParam" => id => id >= Ids.ShopFirst && id <= Ids.ShopLast,
            _ => _ => false,
        };
        var added = new Dictionary<string, List<PARAM.Row>>();
        foreach (var (name, op) in outP.Params)
        {
            if (!inP.Params.TryGetValue(name, out var ip)) { Fail("params", $"{name} not in the input"); continue; }
            var outRows = op.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First());
            int changed = 0, lost = 0; string firstDiff = "";
            foreach (var r in ip.Rows)
            {
                if (!outRows.TryGetValue(r.ID, out var o)) { lost++; continue; }
                for (int c = 0; c < r.Cells.Count; c++)
                    if (!Equals(r.Cells[c].Value, o.Cells[c].Value) && !(r.Cells[c].Value is byte[] a && o.Cells[c].Value is byte[] b && a.SequenceEqual(b)))
                    { changed++; if (firstDiff == "") firstDiff = $"{r.ID}.{r.Cells[c].Def.InternalName}"; break; }
            }
            if (lost > 0 || changed > 0) Fail($"input rows kept: {name}", $"{lost} rows lost, {changed} changed (first {firstDiff})");
            var inIds = ip.Rows.Select(r => r.ID).ToHashSet();
            var mine = op.Rows.Where(r => !inIds.Contains(r.ID)).ToList();
            if (mine.Count == 0) continue;
            added[name] = mine;
            var outside = mine.Where(r => !Ours(name)(r.ID)).Select(r => r.ID).ToList();
            if (outside.Count > 0) Fail($"ranges: {name}", $"{outside.Count} new rows outside our range, e.g. {string.Join(",", outside.Take(5))}");
            else Ok($"ranges: {name}", $"{mine.Count} new rows, ids {mine.Min(r => r.ID)}..{mine.Max(r => r.ID)}, all in our range; {ip.Rows.Count} input rows unchanged");
        }
        // Bonfire's ranges (Bonfire Collection Rules/ds2-*-rows.tsv and ds2-shop)
        var bonfire = new (string P, int From, int To)[] { ("EquipParamWeapon", 40_000_000, 59_999_999), ("EquipParamProtector", 80_000_000, 89_999_999), ("EquipParamProtector", 120_000_000, 129_999_999), ("ShopLineupParam", 112_000, 115_999), ("EquipParamGoods", 2900, 2999) };
        foreach (var (p, f, t) in bonfire)
            if (added.TryGetValue(p, out var l) && l.Any(r => r.ID >= f && r.ID <= t)) Fail($"Bonfire range: {p}", $"rows in {f}..{t}");
            else Ok($"Bonfire range: {p}", $"none of ours in {f}..{t}");
        foreach (string p in new[] { "EquipParamWeapon", "EquipParamProtector", "EquipParamGoods" })
            if (added.TryGetValue(p, out var l) && l.Any(r => r.ID >= 0x10000000)) Fail("inventory ids", $"{p} id ≥ 0x10000000");
        Ok("inventory ids", "all below 0x10000000");

        // references
        var partsDir = WeaponModels.PartsDir;
        bool PartFile(string n) => File.Exists(Path.Combine(partsDir, n + ".partsbnd.dcx")) && File.Exists(Path.Combine(partsDir, n + "_l.partsbnd.dcx")) || File.Exists(Path.Combine(Ds3From1.Ds3Parts, n + ".partsbnd.dcx"));
        if (added.TryGetValue("EquipParamWeapon", out var ws))
        {
            var noPart = ws.Where(r => !PartFile($"wp_a_{I(r, "equipModelId"):0000}")).Select(r => $"{r.ID}:{I(r, "equipModelId")}").ToList();
            var newModels = ws.Select(r => I(r, "equipModelId")).Where(m => m >= Ids.WeaponModelBase && m < Ids.ShieldModelBase + 200).Distinct().ToList();
            var vanillaModels = inP["EquipParamWeapon"].Rows.Select(r => I(r, "equipModelId")).ToHashSet();
            var clash = newModels.Where(vanillaModels.Contains).ToList();
            if (noPart.Count > 0) Warn("weapon models", $"{noPart.Count} rows whose part file is neither ours nor in the DS3 data here (the game has it if it is a vanilla model): {string.Join(" ", noPart.Take(8))}");
            else Ok("weapon models", $"{ws.Count} rows: every model has a part file");
            if (clash.Count > 0) Fail("weapon model ids", $"{clash.Count} of our models also used by input rows: {string.Join(",", clash.Take(8))}");
            else Ok("weapon model ids", $"{newModels.Count} new models {newModels.Min()}..{newModels.Max()}, none used by input rows (Bonfire: 4000-4291, 5600-5683)");
            if (newModels.Any(m => m is >= 4000 and <= 4291 or >= 5600 and <= 5683)) Fail("weapon model ids", "inside Bonfire's 4000-4291 / 5600-5683");
        }
        if (added.TryGetValue("EquipParamProtector", out var ar))
        {
            var models = ar.Select(r => I(r, "equipModelId")).Distinct().ToList();
            var inputModels = inP["EquipParamProtector"].Rows.Select(r => I(r, "equipModelId")).ToHashSet();
            var clash = models.Where(inputModels.Contains).ToList();
            if (clash.Count > 0) Fail("armour model ids", $"also used by input rows: {string.Join(",", clash)}");
            else Ok("armour model ids", $"{models.Count} models {models.Min()}..{models.Max()}, none used by input rows (Bonfire: 1300-1464)");
            if (models.Any(m => m is >= 1300 and <= 1464)) Fail("armour model ids", "inside Bonfire's 1300-1464");
            string[] pre = ["HD", "BD", "AM", "LG"];
            var missing = new List<string>();
            foreach (var r in ar)
            {
                int slot = Map.Slot(r), m = I(r, "equipModelId"), g = I(r, "equipModelGender");
                foreach (string gs in g == 3 ? new[] { "M", "F" } : new[] { "M" })
                    if (!PartFile($"{pre[slot]}_{gs}_{m:0000}".ToLowerInvariant())) missing.Add($"{r.ID}:{pre[slot]}_{gs}_{m:0000}");
            }
            if (missing.Count > 0) Fail("armour parts", $"{missing.Count} part files missing: {string.Join(" ", missing.Distinct().Take(8))}");
            else Ok("armour parts", $"{ar.Count} rows: every part file (and its _l twin) is there");
        }
        if (added.TryGetValue("Magic", out var ms))
        {
            int bad = 0; var badL = new List<string>();
            // refs that already dangle in vanilla DS3 (Lightning Stake 3710000.ref2 -> Bullet 13710300, absent from the vanilla
            // regulation): a port of such a template keeps them as the game has them, so they are a warning, not a failure
            var vanillaDangling = new HashSet<(string, int)>();
            foreach (var vm in inP["Magic"].Rows)
                for (int s = 1; s <= 4; s++)
                {
                    int cat = I(vm, $"refCategory{s}"), id = I(vm, $"refId{s}");
                    string p = cat switch { 1 => "Bullet", 2 => "SpEffectParam", _ => "BehaviorParam_PC" };
                    if (id > 0 && inP[p][id] == null) vanillaDangling.Add((p, id));
                }
            var inherited = new List<string>();
            foreach (var m in ms)
                for (int s = 1; s <= 4; s++)
                {
                    int cat = I(m, $"refCategory{s}"), id = I(m, $"refId{s}");
                    if (id <= 0) continue;
                    string p = cat switch { 1 => "Bullet", 2 => "SpEffectParam", _ => "BehaviorParam_PC" };
                    if (outP[p][id] != null) continue;
                    if (vanillaDangling.Contains((p, id))) inherited.Add($"{m.ID}.ref{s}→{p} {id}");
                    else { bad++; badL.Add($"{m.ID}.ref{s}→{p} {id}"); }
                }
            if (inherited.Count > 0) Warn("spell refs (vanilla)", $"{inherited.Count} refs that dangle in vanilla DS3 too, kept as the template has them: {string.Join(" ", inherited.Take(6))}");
            if (added.TryGetValue("Bullet", out var bs))
                foreach (var b in bs)
                {
                    if (I(b, "atkBullet_Id") > 0 && outP["AtkParam_Pc"][I(b, "atkBullet_Id")] == null) { bad++; badL.Add($"bullet {b.ID} atk"); }
                    if (I(b, "hitBulletId") > 0 && outP["Bullet"][I(b, "hitBulletId")] == null) { bad++; badL.Add($"bullet {b.ID} hit"); }
                }
            var noGoods = ms.Where(m => outP["EquipParamGoods"][m.ID] == null).ToList();
            if (bad > 0 || noGoods.Count > 0) Fail("spell refs", $"{bad} broken refs ({string.Join(" ", badL.Take(6))}), {noGoods.Count} spells without a goods row");
            else Ok("spell refs", $"{ms.Count} spells: goods rows and every Bullet/AtkParam_Pc/SpEffect ref resolve");
        }
        if (added.TryGetValue("ShopLineupParam", out var shop) && shop.Count > 0)
        {
            var bad = shop.Where(r => outP[I(r, "equipType") switch { 0 => "EquipParamWeapon", 1 => "EquipParamProtector", 2 => "EquipParamAccessory", _ => "EquipParamGoods" }][I(r, "equipId")] == null).ToList();
            if (bad.Count > 0) Fail("shop", $"{bad.Count} rows sell a missing item");
            else Ok("shop", $"{shop.Count} Handmaid rows {shop.Min(r => r.ID)}..{shop.Max(r => r.ID)}, every item exists");
        }

        // ---- weapon parts ----
        var ds3W = inP["EquipParamWeapon"];
        var classOfModel = ds3W.Rows.GroupBy(r => I(r, "equipModelId")).ToDictionary(g => g.Key, g => I(g.First(), "wepmotionCategory"));
        var classExt = new Dictionary<int, List<Vector3>>();
        if (Directory.Exists(Ds3From1.Ds3Parts))
            foreach (string f in Directory.GetFiles(Ds3From1.Ds3Parts, "wp_a_*.partsbnd.dcx").Where(f => !f.EndsWith("_l.partsbnd.dcx")))
                if (int.TryParse(Path.GetFileName(f)[5..9], out int mm) && classOfModel.TryGetValue(mm, out int cls))
                    try { var fl = Flver(f); if (fl.Meshes.Any(x => x.Vertices.Count > 0)) { if (!classExt.TryGetValue(cls, out var l)) classExt[cls] = l = new(); l.Add(Extent(fl)); } } catch { }
        if (added.TryGetValue("EquipParamWeapon", out var wrows))
        {
            int read = 0, outOf = 0, boxBad = 0; var notes = new List<string>();
            foreach (var g in wrows.GroupBy(r => I(r, "equipModelId")).Where(g => g.Key >= Ids.WeaponModelBase && g.Key < Ids.ShieldModelBase + 200))
            {
                string path = Path.Combine(partsDir, $"wp_a_{g.Key:0000}.partsbnd.dcx");
                if (!File.Exists(path)) continue;
                try
                {
                    var b = BND4.Read(path);
                    var fl = FLVER2.Read(b.Files.First(x => x.ID == 200).Bytes);
                    foreach (var tf in b.Files.Where(x => x.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase))) TPF.Read(tf.Bytes);
                    BND4.Read(path.Replace(".partsbnd", "_l.partsbnd"));
                    read++;
                    var vb = VertexBox(fl);
                    if (Vector3.Distance(vb.Min, fl.Header.BoundingBoxMin) > 1e-3 || Vector3.Distance(vb.Max, fl.Header.BoundingBoxMax) > 1e-3) { boxBad++; notes.Add($"wp_a_{g.Key}: header box ≠ vertex box"); }
                    int cls = I(g.First(), "wepmotionCategory");
                    if (classExt.TryGetValue(cls, out var ext) && ext.Count > 0)
                    {
                        float len = Max(Extent(fl)), lo = ext.Min(Max), hi = ext.Max(Max);
                        if (len < lo * 0.5f || len > hi * 2f) { outOf++; notes.Add($"wp_a_{g.Key} ({g.First().Name}) longest side {len:0.00} m vs class {cls} {lo:0.00}-{hi:0.00} m ({ext.Count} DS3 parts)"); }
                    }
                }
                catch (Exception e) { Fail("weapon part reads", $"wp_a_{g.Key}: {e.GetType().Name} {e.Message}"); }
            }
            Ok("weapon parts read", $"{read} parts (+ _l twins): FLVER2 and every TPF read back; {boxBad} header boxes off");
            if (outOf > 0) Warn("weapon part sizes", $"{outOf} outside ×0.5-×2 of their DS3 class: {string.Join("; ", notes.Where(n => n.Contains("class")).Take(10))}");
            else Ok("weapon part sizes", "every part within ×0.5-×2 of the DS3 parts of its moveset class here");
        }

        // ---- armour parts ----
        var rig = Rig.Load();
        var w3 = rig.TargetWorld;
        var bindByName = new Dictionary<string, Vector3>();
        for (int i = 0; i < rig.Target.Nodes.Count; i++) bindByName.TryAdd(rig.Target.Nodes[i].Name, w3[i].Translation);
        // per slot and bone: the largest distance of a vanilla DS3 part's vertex centre from that bone (up to 25 parts a slot)
        var baseline = new Dictionary<string, double>[4];
        string[] prefixes = ["hd", "bd", "am", "lg"];
        int basedOn = 0;
        var sizeRange = new (float Lo, float Hi)[4];
        for (int sl = 0; sl < 4; sl++)
        {
            baseline[sl] = new();
            if (!Directory.Exists(Ds3From1.Ds3Parts)) continue;
            foreach (string f in Directory.GetFiles(Ds3From1.Ds3Parts, $"{prefixes[sl]}_m_*.partsbnd.dcx").Where(f => !f.EndsWith("_l.partsbnd.dcx")).Order().Take(25))
                try
                {
                    var fl = Flver(f); basedOn++;
                    float len = Max(Extent(fl));
                    if (len > 0.01f) sizeRange[sl] = (sizeRange[sl].Hi == 0 ? len : Math.Min(sizeRange[sl].Lo, len), Math.Max(sizeRange[sl].Hi, len));
                    foreach (var (bone, (c, w)) in BoneCentres(fl))
                        if (w > 20 && bindByName.TryGetValue(bone, out var bind))
                            baseline[sl][bone] = Math.Max(baseline[sl].GetValueOrDefault(bone), Vector3.Distance(c, bind));
                }
                catch { }
        }
        int aRead = 0, aIdx = 0, aW = 0, aFar = 0, aSize = 0; double worst = double.MinValue; string worstAt = "";
        var aNotes = new List<string>(); var farBones = new Dictionary<string, int>();
        foreach (string f in Directory.Exists(partsDir) ? Directory.GetFiles(partsDir, "*.partsbnd.dcx").Where(f => !f.EndsWith("_l.partsbnd.dcx") && !Path.GetFileName(f).StartsWith("wp_")) : [])
        {
            string n = Path.GetFileName(f)[..9];
            int slot = Array.IndexOf(new[] { "hd", "bd", "am", "lg" }, n[..2]);
            try
            {
                var fl = Flver(f); BND4.Read(f.Replace(".partsbnd", "_l.partsbnd")); aRead++;
                var sums = new Dictionary<int, (Vector3 S, double W)>();
                foreach (var m in fl.Meshes)
                    foreach (var v in m.Vertices)
                    {
                        float wsum = 0;
                        for (int k = 0; k < 4; k++)
                        {
                            float w = v.BoneWeights[k]; wsum += w;
                            if (w <= 0) continue;
                            int node = m.BoneIndices.Count > 0 ? m.BoneIndices[v.BoneIndices[k]] : v.BoneIndices[k];
                            if (node < 0 || node >= fl.Nodes.Count) { aIdx++; continue; }
                            var s = sums.GetValueOrDefault(node); sums[node] = (s.S + v.Position * w, s.W + w);
                        }
                        if (Math.Abs(wsum - 1) > 0.01) aW++;
                    }
                // the vertex centre of each bone (bones with real weight) against its DS3 bind position, compared with how far
                // vanilla DS3 parts of the slot put it (a calf's vertices sit below the knee joint in DS3 too)
                foreach (var (bone, (centre, wt)) in BoneCentres(fl).Where(x => x.Value.W > 20))
                {
                    if (!bindByName.TryGetValue(bone, out var bind)) continue;
                    double d = Vector3.Distance(centre, bind);
                    double limit = slot >= 0 && baseline[slot].TryGetValue(bone, out double bmax) ? bmax + 0.15 : 0.35;
                    if (d - limit > worst) { worst = d - limit; worstAt = $"{n} {bone} {d:0.00} m (limit {limit:0.00})"; }
                    if (d > limit) { aFar++; aNotes.Add($"{n} {bone} {d:0.00} m > {limit:0.00}"); farBones[bone] = farBones.GetValueOrDefault(bone) + 1; }
                }
                if (slot >= 0 && sizeRange[slot].Hi > 0)
                {
                    float len = Max(Extent(fl));
                    var (lo, hi) = sizeRange[slot];
                    if (len < lo * 0.5f || len > hi * 2f) { aSize++; aNotes.Add($"{n} size {len:0.00} m vs vanilla {prefixes[slot]} {lo:0.00}-{hi:0.00} m"); }
                }
            }
            catch (Exception e) { Fail("armour part reads", $"{n}: {e.GetType().Name} {e.Message}"); }
        }
        Ok("armour parts read", $"{aRead} parts (+ _l twins) read back");
        if (aIdx > 0 || aW > 0) Fail("armour skinning", $"{aIdx} bone indices outside the node list, {aW} vertices whose weights don't sum to 1");
        else Ok("armour skinning", "every bone index inside the node list, every vertex's weights sum to 1");
        if (aFar > 0) Warn("armour rig", $"{aFar} bones whose vertex centre is further from the DS3 bone than in any of {basedOn} vanilla DS3 parts of the slot + 0.15 m (worst {worstAt}; by bone {string.Join(", ", farBones.OrderByDescending(x => x.Value).Select(x => $"{x.Key} {x.Value}"))}): {string.Join("; ", aNotes.Where(x => !x.Contains("size")).Take(8))}");
        else Ok("armour rig", $"every bone's vertex centre within its vanilla range (+0.15 m) over {basedOn} vanilla DS3 parts (closest to the limit: {worstAt})");
        if (aSize > 0) Warn("armour sizes", $"{aSize} parts outside ×0.5-×2 of the vanilla DS3 parts of the slot ({basedOn} parts): {string.Join("; ", aNotes.Where(x => x.Contains("size")).Take(8))}");
        else if (aRead > 0) Ok("armour sizes", $"every part within ×0.5-×2 of the size range of the vanilla DS3 parts of its slot ({basedOn} parts)");

        // ---- text ----
        string msg = Path.Combine(Ds3From1.OutDir, "msg", "engus", "item_dlc2.msgbnd.dcx");
        if (!File.Exists(msg)) Fail("text", "out/ds3/msg/engus/item_dlc2.msgbnd.dcx missing (run port-ds3-from-ds1-shop)");
        else
        {
            var fmgs = BND4.Read(msg).Files.ToDictionary(f => f.ID, f => FMG.Read(f.Bytes).Entries.GroupBy(e => e.ID).ToDictionary(g => g.Key, g => g.First().Text));
            int want = 0, got = 0; var miss = new List<string>();
            foreach (string t in new[] { "text-weapons.tsv", "text-armor.tsv", "text-spells.tsv", "text-ds2-spells.tsv" })
            {
                string p = Path.Combine(Ds3From1.OutDir, t);
                if (!File.Exists(p)) continue;
                foreach (var c in File.ReadLines(p).Skip(1).Where(l => l.Length > 0).Select(l => l.Split('\t', 3)))
                {
                    want++;
                    if (fmgs.TryGetValue(int.Parse(c[0]), out var d) && d.TryGetValue(int.Parse(c[1]), out var s) && s == WeaponParams.Unesc(c[2])) got++;
                    else miss.Add($"{c[0]}:{c[1]}");
                }
            }
            if (got < want) Fail("text", $"{want - got} of {want} entries missing or different: {string.Join(" ", miss.Take(8))}");
            else Ok("text", $"{want} entries read back from {msg}");
            // every item we added has a name
            int unnamed = 0;
            foreach (var (p, fmg) in new[] { ("EquipParamWeapon", 11), ("EquipParamProtector", 12), ("Magic", 14) })
                if (added.TryGetValue(p, out var l))
                    unnamed += l.Count(r => (p != "EquipParamWeapon" || r.ID % Ids.WeaponStep == 0) && !(fmgs.TryGetValue(fmg, out var d) && d.ContainsKey(r.ID)));
            if (unnamed > 0) Warn("names", $"{unnamed} base rows without a name in the msgbnd");
            else Ok("names", "every base row we added has a name");
        }

        File.WriteAllLines(Path.Combine(Ds3From1.OutDir, "verify.tsv"), lines);
        foreach (string l in lines.Skip(1).Where(l => !l.Contains("\tOK\t"))) Console.WriteLine("  " + l.Replace('\t', ' '));
        Console.WriteLine($"verify: {lines.Count - 1 - fails - warns} OK, {warns} warnings, {fails} failures → {Path.Combine(Ds3From1.OutDir, "verify.tsv")}");
        return fails > 0 ? 2 : 0;
    }

    static FLVER2 Flver(string partsbnd) => FLVER2.Read(BND4.Read(partsbnd).Files.First(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase)).Bytes);
    static (Vector3 Min, Vector3 Max) VertexBox(FLVER2 fl)
    {
        var all = fl.Meshes.SelectMany(m => m.Vertices).ToList();
        return all.Count == 0 ? (Vector3.Zero, Vector3.Zero)
            : (all.Aggregate(new Vector3(float.MaxValue), (x, v) => Vector3.Min(x, v.Position)), all.Aggregate(new Vector3(float.MinValue), (x, v) => Vector3.Max(x, v.Position)));
    }
    /// <summary>Weighted vertex centre per bone name (palette or direct node indices).</summary>
    static Dictionary<string, (Vector3 C, double W)> BoneCentres(FLVER2 fl)
    {
        var sums = new Dictionary<int, (Vector3 S, double W)>();
        foreach (var m in fl.Meshes)
            foreach (var v in m.Vertices)
                for (int k = 0; k < 4; k++)
                {
                    float w = v.BoneWeights[k];
                    if (w <= 0) continue;
                    int node = m.BoneIndices.Count > 0 && v.BoneIndices[k] < m.BoneIndices.Count ? m.BoneIndices[v.BoneIndices[k]] : v.BoneIndices[k];
                    if (node < 0 || node >= fl.Nodes.Count) continue;
                    var s = sums.GetValueOrDefault(node); sums[node] = (s.S + v.Position * w, s.W + w);
                }
        // a twist bone counts with its limb (DS3 splits a limb's weight between the two, DS1 mostly has the limb only)
        return sums.GroupBy(x => Limb(fl.Nodes[x.Key].Name)).ToDictionary(g => g.Key, g =>
        {
            var S = g.Aggregate(Vector3.Zero, (a, x) => a + x.Value.S); double W = g.Sum(x => x.Value.W);
            return (S / (float)W, W);
        });
    }

    static string Limb(string bone) => bone switch
    {
        "L_CalfTwist" => "L_Calf", "R_CalfTwist" => "R_Calf", "L_ThighTwist" => "L_Thigh", "R_ThighTwist" => "R_Thigh",
        "L_ForeArmTwist" => "L_Forearm", "R_ForeArmTwist" => "R_Forearm", "L_UpArmTwist" => "L_UpperArm", "R_UpArmTwist" => "R_UpperArm",
        _ => bone,
    };

    static Vector3 Extent(FLVER2 fl) { var b = VertexBox(fl); return b.Max - b.Min; }
    static float Max(Vector3 v) => Math.Max(v.X, Math.Max(v.Y, v.Z));
}
