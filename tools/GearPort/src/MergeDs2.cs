using System.Security.Cryptography;
using Lordran.Tools.Formats;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// merge-ds2 --pack DIR: adds GearPort's DS2 output to an Echoes of Lordran pack folder (the one lordran.ini's pack= names),
/// so the game sees the DS3 gear next to Echoes' DS1 content:
/// <list type="bullet">
/// <item>Regulation (title\enc_regulation.bnd.dcx): every row of out\ds2\regulation.bnd that vanilla DS2 doesn't have
/// (weapons, armour, spells and their bullets/damage) and the new SpEffectSpell events; re-encrypted with a fresh tag
/// (Echoes' Ds2RegulationCipher).</item>
/// <item>Text (gamedata\menu\text\english): itemname = the DS3 names, detailedexplanation = the DS3 long descriptions.</item>
/// <item>Files: out\ds2\pack\** (model parts, icons) into the pack; model parts also into partslq\model_lq\parts.</item>
/// <item>Movesets (port-ds2-movesets): the DS3 attack animations rebuilt additively on the pack's own c0001.anibnd.dcx and
/// c000100 TAEs (Ds2MovesetPorter.MergeIntoPack, rule MV7), with the WeaponActionCategoryParam / WeaponAttackMotionParam rows.</item>
/// <item>Shops (--shop 0 to leave out): the armour at Maughlin the Armourer, the weapons, shields and spells at Sweet
/// Shalquoir (both in Majula), at their DS2 prices.</item>
/// </list>
/// Echoes' build-pack clears its pack folder, so run this again after each Echoes build. The pack's own regulation and
/// text files are saved once to DIR\..\gearport-backup (refreshed when Echoes rebuilt them), and every merge starts from
/// that copy, so merging twice gives the same pack. A row id the pack already uses for something else is reported.
/// </summary>
public static class MergeDs2
{
    static readonly string[] ParamNames = ["ItemParam", "WeaponParam", "WeaponReinforceParam", "ArmorParam", "ArmorReinforceParam",
                                           "SpellParam", "BulletParam", "PlayerDamageParam", "SpellSoulConsumeParam",
                                           "WeaponActionCategoryParam", "WeaponAttackMotionParam"];
    const string RegPath = "title/enc_regulation.bnd.dcx";
    /// <summary>Largest decompressed regulation DS2 SotFS loads. Vanilla DS2's fixed Regulation heap is 10 MiB (0x9FFFE0 free,
    /// 2026-10-30 crash dump); the Echoes loader v2.12 (regheap.c, loader.ini regulation_heap_mb, default 14) grows it to
    /// 14 MiB before WinMain, so the pack's DS2 loads up to 14 MiB - 0x20. Older loaders still crash past 0x9FFFE0.</summary>
    internal const long Ds2RegulationLimit = 0xDFFFE0;
    static readonly string[] TextFiles = ["itemname", "detailedexplanation"];

    public static int Run()
    {
        // --add-only 1 (2026-11-09): add GearPort's new rows, text and files to the pack as it is now, keeping every row, text
        // entry, event and file the pack already has (later patches on top of merge-ds2, such as the DS1 gear, DS1 spells and
        // hex fixes, survive). The pack's regulation and text are saved once to DIR\..\backup-pre-gearport-add.
        bool addOnly = Program.Paths.GetValueOrDefault("add-only", "0") == "1";
        if (!Program.Paths.TryGetValue("pack", out string? pack) || !Directory.Exists(pack))
            return Fail("merge-ds2 needs --pack DIR (an Echoes pack folder, e.g. the pack= of DS2's lordran\\lordran.ini)");
        string outDs2 = Path.Combine(Program.Paths["out"], "ds2");
        if (!File.Exists(Path.Combine(outDs2, "regulation.bnd"))) return Fail("no out\\ds2\\regulation.bnd: run all-ds2 first");
        string Pack(string rel) => Path.Combine(pack, rel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(Pack(RegPath))) return Fail($"{Pack(RegPath)} not found (an Echoes pack always has one)");

        // the pack's own files, before GearPort: kept in gearport-backup, refreshed when Echoes rebuilt the pack
        string backup = Path.GetFullPath(Path.Combine(pack, "..", "gearport-backup"));
        var files = new[] { RegPath }.Concat(TextFiles.Select(n => $"gamedata/menu/text/english/{n}.fmg")).ToList();
        string mergedHash = Path.Combine(backup, "merged.sha256");
        if (addOnly)
        {
            string keep = Path.GetFullPath(Path.Combine(pack, "..", "backup-pre-gearport-add"));
            if (!Directory.Exists(keep))
            {
                foreach (string f in files.Where(f => File.Exists(Pack(f))))
                {
                    string b = Path.Combine(keep, f.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(b)!);
                    File.Copy(Pack(f), b);
                }
                Console.WriteLine($"saved the pack's regulation and text to {keep}");
            }
            backup = keep;
        }
        bool packIsOurs = addOnly || File.Exists(mergedHash) && File.ReadAllText(mergedHash).Trim() == Hash(Pack(RegPath));
        if (!packIsOurs)
        {
            foreach (string f in files.Where(f => File.Exists(Pack(f))))
            {
                string b = Path.Combine(backup, f.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(b)!);
                File.Copy(Pack(f), b, overwrite: true);
            }
            Console.WriteLine($"saved the pack's own regulation and text to {backup}");
        }
        string Original(string f) => addOnly ? Pack(f) : Path.Combine(backup, f.Replace('/', Path.DirectorySeparatorChar));

        // --- movesets first: the rebuild rewrites out\ds2\regulation.bnd (same rows) before it is read below ----------------
        var movesetLog = new List<string>();
        int mvRc = addOnly ? 0 : Movesets.Ds2MovesetPorter.MergeIntoPack(pack, backup, movesetLog);
        if (mvRc == 3)
        {
            foreach (string l in movesetLog) Console.Error.WriteLine(l);
            Console.Error.WriteLine("movesets: clips not converted yet: nothing merged (exit 3)");
            return 3;
        }
        if (mvRc != 0)
        {
            foreach (string l in movesetLog) Console.Error.WriteLine(l);
            return Fail("movesets did not verify on the pack's c0001 / c000100 files: nothing merged");
        }

        // --- regulation ------------------------------------------------------------------------------------------------
        byte[] encrypted = File.ReadAllBytes(Original(RegPath));
        var reg = BND4.Read(Ds2RegulationCipher.Decrypt(encrypted));
        var target = GameParams.LoadDs2(reg, Program.Paths["smithbox"]);
        var mine = GameParams.LoadDs2(Path.Combine(outDs2, "regulation.bnd"), Program.Paths["smithbox"]);
        var vanilla = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        var log = new List<string>();
        int added = 0, conflicts = 0, kept = 0, keptDiff = 0, updated = 0;
        var updateFields = Program.Paths.GetValueOrDefault("update-fields", "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(u => (Param: u.Split('.')[0], Field: u.Split('.')[1])).ToList();
        foreach (string name in ParamNames)
        {
            var dst = target[name];
            foreach (var row in mine[name].Rows.Where(r => vanilla[name][r.ID] == null))
            {
                if (addOnly && dst[row.ID] is { } have)
                {
                    kept++;
                    if (!have.Cells.Zip(row.Cells).All(c => SameValue(c.First.Value, c.Second.Value)))
                    {
                        keptDiff++;
                        // --update-fields Param.field,...: those fields follow GearPort's row (e.g. a moveset rebuild's
                        // WeaponParam.weaponActionCategoryId); every other field stays as the pack has it
                        foreach (string fld in updateFields.Where(u => u.Param == name).Select(u => u.Field))
                            if (!SameValue(have[fld]!.Value, row[fld]!.Value)) { log.Add($"updated {name} {row.ID}.{fld}: {have[fld]!.Value} -> {row[fld]!.Value}"); have[fld]!.Value = row[fld]!.Value; updated++; }
                    }
                    continue;
                }
                if (dst[row.ID] is { } existing)
                {
                    if (existing.Cells.Zip(row.Cells).All(c => Equals(c.First.Value, c.Second.Value))) continue;
                    log.Add($"conflict {name} {row.ID}: the pack has another row there ({(string.IsNullOrEmpty(existing.Name) ? "unnamed: the pack's rows carry no names" : existing.Name)}); GearPort's replaces it");
                    conflicts++;
                    dst.Rows.Remove(existing);
                }
                var copy = Clone(dst, row, row.ID, row.Name ?? "");
                int at = dst.Rows.FindIndex(r => r.ID > row.ID);
                dst.Rows.Insert(at < 0 ? dst.Rows.Count : at, copy);
                added++;
            }
            // --update-fields on rows whose id vanilla also has (Echoes-scheme DS1 weapons 7,xxx,000 sit on vanilla dummy
            // WeaponParam ids): the field follows GearPort's row where GearPort's value is not vanilla's (never reverts a pack edit)
            if (addOnly)
                foreach (string fld in updateFields.Where(u => u.Param == name).Select(u => u.Field))
                    foreach (var row in mine[name].Rows.Where(r => vanilla[name][r.ID] != null))
                        if (dst[row.ID] is { } have && !SameValue(have[fld]!.Value, row[fld]!.Value) && !SameValue(vanilla[name][row.ID]![fld]!.Value, row[fld]!.Value))
                        { log.Add($"updated {name} {row.ID}.{fld}: {have[fld]!.Value} -> {row[fld]!.Value} (vanilla id)"); have[fld]!.Value = row[fld]!.Value; updated++; }
        }
        // icons (2026-11-15, spell-look): every GearPort item whose own icon file GearPort made (out\ds2\pack\...\ic_ITEM.tpf)
        // shows it: iconId = the item id, in add-only mode too. port-ds2-icons sets it in out\ds2\regulation.bnd, but a
        // regulation rebuilt without some rows (the 61 DS3 spells, 2026-11-09) lost it, and the pack kept the templates' icons.
        string myIcons = Path.Combine(outDs2, "pack", "gamedata", "menu", "tex", "icon");
        int iconsSet = 0;
        if (Directory.Exists(myIcons))
            foreach (var row in mine["ItemParam"].Rows.Where(r => vanilla["ItemParam"][r.ID] == null))
                if (target["ItemParam"][row.ID] is { } have && File.Exists(Path.Combine(myIcons, $"ic_{row.ID:D10}.tpf")) && !SameValue(have["iconId"]!.Value, row.ID))
                { log.Add($"icon ItemParam {row.ID}.iconId: {have["iconId"]!.Value} -> {row.ID}"); have["iconId"]!.Value = row.ID; iconsSet++; }
        if (iconsSet > 0) Console.WriteLine($"icons: {iconsSet} item(s) set to their own icon");
        // spell casts (2026-11-16, spell-look SC7): the DS3 casts the moveset rebuild added (out\ds2\movesets\spell-casts.tsv),
        // in add-only mode too
        int castCells = Movesets.Ds2MovesetPorter.ApplySpellCastTable(target, log);
        if (castCells > 0) Console.WriteLine($"spell casts: {castCells} SpellParam cell(s) set");
        // shops: armour at Maughlin the Armourer, weapons and spells at Sweet Shalquoir (Majula, open on a fresh save), at
        // DS2 prices; rows follow each merchant's block like Echoes' --test-shop (copied from a row with no event flag)
        int shopRows = 0;
        if (Program.TestShops)
        {
            var shop = target["ShopLineupParam"];
            var mineItems = mine["ItemParam"].Rows.Where(r => vanilla["ItemParam"][r.ID] == null).ToList();
            foreach (var (templateId, items) in new[] { (76100000, mineItems.Where(r => I(r, "armorParamId") > 0).ToList()),
                                                         (77700400, mineItems.Where(r => I(r, "weaponParamId") > 0 || I(r, "spellParamId") > 0).ToList()) })
            {
                int block = templateId / 100000 * 100000;
                int next = shop.Rows.Where(r => r.ID >= block && r.ID < block + 100000).Max(r => r.ID) + 1;
                foreach (var item in items.OrderBy(r => r.ID))
                {
                    var row = Clone(shop, shop[templateId]!, next, $"[GearPort] {item.Name}");
                    int at = shop.Rows.FindIndex(r => r.ID > next);
                    shop.Rows.Insert(at < 0 ? shop.Rows.Count : at, row);
                    Set(row, "saleItem", item.ID);
                    Set(row, "priceRate", 1);
                    Set(row, "saleFlag", -1);
                    Set(row, "saleEndFlag", -1);
                    Set(row, "unitSales", -1);
                    next++; shopRows++;
                }
            }
        }
        foreach (var f in reg.Files)
        {
            string n = Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'));
            if (ParamNames.Contains(n) || n == "ShopLineupParam") f.Bytes = target[n].Write();
        }
        // spell events
        static BinderFile ScriptOf(BND4 b) => b.Files.First(f => Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')).Equals("SpEffectSpell", StringComparison.OrdinalIgnoreCase));
        var scriptFile = ScriptOf(reg);
        var script = EMEVD.Read(scriptFile.Bytes);
        var vanillaIds = EMEVD.Read(ScriptOf(BND4.Read(Program.Paths["ds2-reg"])).Bytes).Events.Select(e => e.ID).ToHashSet();
        int events = 0;
        foreach (var e in EMEVD.Read(ScriptOf(BND4.Read(Path.Combine(outDs2, "regulation.bnd"))).Bytes).Events.Where(e => !vanillaIds.Contains(e.ID)))
        {
            if (addOnly && script.Events.Any(x => x.ID == e.ID)) continue;
            if (script.Events.RemoveAll(x => x.ID == e.ID) > 0) log.Add($"event {e.ID} replaced");
            script.Events.Add(e);
            events++;
        }
        script.Events.Sort((a, b) => a.ID.CompareTo(b.ID));
        scriptFile.Bytes = script.Write();
        byte[] plainReg = Ds2RegulationCipher.WriteBnd(reg);
        // DS2 copies the decompressed regulation into a fixed buffer: past ~10 MiB the allocation returns null and the game
        // crashes 2 s into the boot (memcpy to 0 at DarkSoulsII.exe+0x1c31725, 2026-10-30: 10,927,160 bytes did not fit,
        // Echoes' own 10,286,204 does). Leave the pack as it is rather than write a regulation the game cannot load.
        long regSize = plainReg.AsSpan(0, 4).SequenceEqual("DCX\0"u8) ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(plainReg.AsSpan(0x1C)) : plainReg.Length;
        if (regSize > Ds2RegulationLimit)
            return Fail($"the merged regulation decompresses to {regSize:N0} bytes; DS2 loads at most about {Ds2RegulationLimit:N0} " +
                        $"(the pack's own is {reg.Files.Sum(f => (long)f.Bytes.Length):N0} in its files): nothing written to the regulation. " +
                        "Merge fewer rows, or raise regulation_heap_mb in the pack's loader.ini (Echoes loader v2.12+).");
        byte[] outReg = Ds2RegulationCipher.Encrypt(plainReg, encrypted);
        File.WriteAllBytes(Pack(RegPath), outReg);
        if (!addOnly)
        {
            Directory.CreateDirectory(backup);
            File.WriteAllText(mergedHash, Hash(Pack(RegPath)));
        }

        // --- text --------------------------------------------------------------------------------------------------------
        var ds3Text = ItemText.FromBinders(Program.Paths["ds3-msg"]);
        var names = new Dictionary<int, string>();
        var descriptions = new Dictionary<int, string>();
        var noMeshDs3 = new HashSet<int>();
        string armorMap = Path.Combine(Program.Paths["out"], "ds3-to-ds2-armor.tsv");
        if (File.Exists(armorMap))
        {
            var am = File.ReadAllLines(armorMap).Select(l => l.Split('\t')).ToList();
            int mc = Array.IndexOf(am[0], "ds3Model"), ic = Array.IndexOf(am[0], "ds3Id");
            foreach (var c in am.Skip(1).Where(c => c.Length > mc && mc >= 0 && c[mc] == "0")) noMeshDs3.Add(int.Parse(c[ic]));
        }
        foreach (var (file, idCol, nameCol, ds3Col, fmg) in new[] { ("weapon-rows.tsv", "ds2Item", "name", "ds3Id", 25), ("armor.tsv", "ds2Item", "name", "ds3Id", 26), ("spells.tsv", "ds2Item", "name", "ds3Id", 24) })
        {
            string path = Path.Combine(outDs2, file);
            if (!File.Exists(path)) continue;
            var lines = File.ReadAllLines(path).Select(l => l.Split('\t')).ToList();
            int C(string c) => Array.IndexOf(lines[0], c);
            int resultCol = C("result");
            foreach (var c in lines.Skip(1).Where(c => c.Length > C(idCol) && int.TryParse(c[C(idCol)], out _)))
            {
                if (resultCol >= 0 && c[resultCol] != "ok") continue;
                int id = int.Parse(c[C(idCol)]);
                names[id] = c[C(nameCol)];
                // spells: the DLC FMGs too, as port-ds2-spells (the 10 DLC spells have their text only there)
                int ds3Id = int.Parse(c[C(ds3Col)]);
                if (ds3Text.GetDs3(fmg, ds3Id) is { Length: > 0 } d) descriptions[id] = d;
                // a DS3 row with model 0 (no mesh in DS3: Man Serpent's Mask) is carried on DS2's bare body; say so (2026-11-16)
                if (file == "armor.tsv" && noMeshDs3.Contains(ds3Id))
                    descriptions[id] = (descriptions.GetValueOrDefault(id, "").TrimEnd() + "\n\nNo model in DS2: has no mesh in DS3").TrimStart('\n');
            }
        }
        foreach (var (fmgName, values) in new[] { ("itemname", names), ("detailedexplanation", descriptions) })
        {
            string rel = $"gamedata/menu/text/english/{fmgName}.fmg";
            string src = File.Exists(Original(rel)) ? Original(rel) : Path.Combine(Program.Paths["data"], "ds2", "menu", "text", "english", fmgName + ".fmg");
            var fmg = FMG.Read(src);
            if (addOnly)
            {
                var have = fmg.Entries.Where(e => !string.IsNullOrEmpty(e.Text)).Select(e => e.ID).ToHashSet();
                foreach (int id in values.Keys.Where(have.Contains).ToList()) values.Remove(id);
            }
            fmg.Entries.RemoveAll(e => values.ContainsKey(e.ID));
            fmg.Entries.AddRange(values.Select(v => new FMG.Entry(v.Key, v.Value)));
            fmg.Entries.Sort((a, b) => a.ID.CompareTo(b.ID));
            Directory.CreateDirectory(Path.GetDirectoryName(Pack(rel))!);
            File.WriteAllBytes(Pack(rel), fmg.Write());
        }

        // --- models and icons: everything under out\ds2\pack; model parts also go to partslq --------------------------
        string packOut = Path.Combine(outDs2, "pack");
        int copied = 0, left = 0, clashes = 0;
        if (Directory.Exists(packOut))
            foreach (string f in Directory.EnumerateFiles(packOut, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(packOut, f).Replace('\\', '/');
                var targets = new List<string> { Pack(rel) };
                if (rel.StartsWith("gamedata/model/parts/", StringComparison.OrdinalIgnoreCase)) targets.Add(Pack("partslq/model_lq/parts/" + rel["gamedata/model/parts/".Length..]));
                foreach (string dst in targets)
                {
                    // already there from an earlier (time-limited) merge (copies keep the source's time, rounded to whole
                    // seconds on some file systems)
                    if (File.Exists(dst) && new FileInfo(dst).Length == new FileInfo(f).Length && File.GetLastWriteTimeUtc(dst) >= File.GetLastWriteTimeUtc(f).AddSeconds(-2)) continue;
                    if (addOnly && File.Exists(dst))
                    {
                        if (new FileInfo(dst).Length != new FileInfo(f).Length) { log.Add($"file kept (the pack has another one): {Path.GetRelativePath(pack, dst)}"); clashes++; }
                        continue;
                    }
                    if (Program.OutOfTime) { left++; continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    File.Copy(f, dst, overwrite: true);
                }
                copied++;
            }
        if (left > 0)
        {
            Console.WriteLine($"regulation and text merged; {left} model files left to copy: run merge-ds2 again");
            return 3;
        }

        log.Insert(0, $"merge-ds2 {DateTime.Now:yyyy-MM-dd HH:mm}: {added} rows, {shopRows} shop rows, {events} spell events, {names.Count} names, {descriptions.Count} descriptions, {copied} model and icon files, {conflicts} conflicts" +
            (addOnly ? $"; add-only: {kept} rows already there kept ({keptDiff} differ from GearPort's, {updated} fields updated), {clashes} files kept" : ""));
        log.AddRange(movesetLog);
        File.AppendAllLines(Path.Combine(backup, "merge.log"), log);
        foreach (string l in log.Take(20)) Console.WriteLine(l);
        return conflicts == 0 ? 0 : 2;
    }

    static bool SameValue(object a, object b) => a is byte[] x && b is byte[] y ? x.AsSpan().SequenceEqual(y) : Equals(a, b);
    static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    static int Fail(string m) { Console.Error.WriteLine(m); return 1; }
}
