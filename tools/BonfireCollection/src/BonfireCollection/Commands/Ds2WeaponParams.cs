using Lordran.Tools.Formats;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-weapon-params: every DS2 weapon and shield as a DS3 EquipParamWeapon row in our regulation (run after ds3-params
/// and before ds3-travel; ds3-travel and reg-finalize keep the rows). Per DS2 WeaponParam row whose model ds2-weapons
/// converted (Rules\ds2-weapon-models.tsv):
/// - the template = the DS3 weapon of the same class (Rules\ds2-weapon-types.tsv, by DS2 weaponTypeId): moveset
///   (wepmotionCategory), hitboxes, guard values, upgrade path, sounds and icon come from it;
/// - DS2's own: model (DS3 model id from the models table), weight, durability, stat requirements, name;
/// - row id = 400000000 + DS2 weapon id / 100... kept unique: 40000000 + index * 10000 (weapons), 56000000 + index *
///   10000 (shields), base +0 like DS3 base weapons (infusions/upgrades come from the template's reinforce type);
/// - names into item_dlc1/item_dlc2 FMG 11 (武器名), id = row id; DS2 rows without a name are skipped.
/// Writes Rules\ds2-weapon-rows.tsv (ds2 id, ds3 row, name) for the shop step. Check: every template row exists.
/// </summary>
public static class Ds2WeaponParams
{
    public static int Run(string[] args)
    {
        var ds2 = ParamStore.LoadDs2(ExtractDs2.DefaultGame, Ds2Collision.DefaultData);
        var wp2 = ds2.Params["WeaponParam"];
        var models = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-weapon-models.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'))
            .ToDictionary(c => (c[0], int.Parse(c[1])), c => (Kind: c[0], Ds3: int.Parse(c[2])));   // weapons and shields number their models separately
        var types = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-weapon-types.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'))
            .Select(c => (From: int.Parse(c[0]), To: int.Parse(c[1]), Template: int.Parse(c[2]))).ToList();
        var behaviours = LoadBehaviours();

        string regPath = Path.Combine(Program.BuildDir, "Data0.bdt");
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regPath);
        var file = reg.Files.First(f => f.Name.Contains("EquipParamWeapon"));
        var def = PARAMDEF.XmlDeserialize(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\EquipParamWeapon.xml");
        var p = PARAM.Read(file.Bytes); p.ApplyParamdef(def);
        p.Rows.RemoveAll(r => r.ID >= 40000000 && r.ID < 60000000 && r.ID % 10000 == 0 && r.ID / 10000000 is 4 or 5);   // rerunnable
        var problems = new List<string>();
        var names = new Dictionary<int, string>();
        var rowsOut = new List<string> { "# ds2Weapon\tds3Row\tkind\tname" };
        int wi = 0, si = 0;
        foreach (var r2 in wp2.Rows.OrderBy(r => r.ID))
        {
            int model = Convert.ToInt32(r2["weaponModelId"]!.Value), type = Convert.ToInt32(r2["weaponTypeId"]!.Value);
            // DS2 shield classes (WeaponTypeParam 410-469, 580-589) load sd_ models, the rest wp_
            string kind = type is >= 410 and <= 469 or >= 580 and <= 589 ? "shield" : "weapon";
            if (!models.TryGetValue((kind, model), out var m)) continue;
            string name = ds2.RowName("WeaponParam", r2.ID);
            if (!PlayerItem(name)) continue;
            var t = types.FirstOrDefault(x => type >= x.From && type <= x.To);
            if (t.Template == 0) { problems.Add($"{name} ({r2.ID}): no template for DS2 type {type}"); continue; }
            var template = p.Rows.FirstOrDefault(x => x.ID == t.Template);
            if (template == null) { problems.Add($"{name}: template row {t.Template} missing"); continue; }
            int id = m.Kind == "shield" ? 56000000 + si++ * 10000 : 40000000 + wi++ * 10000;
            if (p.Rows.Any(x => x.ID == id)) continue;
            var row = new PARAM.Row(id, name, def);
            foreach (var cell in row.Cells) cell.Value = template[cell.Def.InternalName]!.Value;
            // 2026-12-01 rule (Michael): a behaviour template (Rules\ds2-weapon-behaviour.tsv) changes only what the weapon
            // does (moveset, art, behaviour variation, parry); the numbers stay the class template's and DS2's own
            var bt = behaviours.FirstOrDefault(x => type >= x.From && type <= x.To);
            if (bt.Template != 0 && p.Rows.FirstOrDefault(x => x.ID == bt.Template) is { } bRow)
                foreach (var f in BehaviourFields) row[f]!.Value = bRow[f]!.Value;
            // 2026-12-02 (anim survey step 4): a DS2 melee weapon whose type casts (Blue Flame, Mace of the Insolent,
            // Pilgrim's Spontoon) casts the same school(s) in DS3. 2026-12-03 (visualpass batch I): only on a DS3 casting
            // category (Ds3CastCategories: the behaviour template above gives it), where R2 / L2 cast; a class without
            // one (Sorcerer's Twinblade) keeps its template's flags and gets a can't-carry line (GearPort ds3-tags.tsv)
            if (kind == "weapon" && !Catalyst(type) && Ds3CastCategories.Contains(Convert.ToInt32(row["spAtkCategory"]!.Value)))
                SetCastFlags(row, ds2.Params["WeaponTypeParam"][type]);
            row["equipModelId"]!.Value = (short)m.Ds3;
            row["weight"]!.Value = Convert.ToSingle(r2["weight"]!.Value);
            short dura = (short)Math.Clamp(Convert.ToSingle(r2["durability"]!.Value), 1, short.MaxValue);
            row["durability"]!.Value = dura;
            // 2026-12-03 (Sorcerer's Twinblade showed 100/55): the maximum is DS2's too; it stayed the class template's
            row["durailityMax"]!.Value = dura;
            row["properStrength"]!.Value = (byte)Math.Min(255, Convert.ToInt32(r2["requiredStrength"]!.Value));
            row["properAgility"]!.Value = (byte)Math.Min(255, Convert.ToInt32(r2["requiredDexterity"]!.Value));
            row["properMagic"]!.Value = (byte)Math.Min(255, Convert.ToInt32(r2["requiredIntelligence"]!.Value));
            row["properFaith"]!.Value = (byte)Math.Min(255, Convert.ToInt32(r2["requiredFaith"]!.Value));
            // DS2's own base damage: WeaponReinforceParam minimumPhysical = the attack rating at +0 (Bandit's Knife 65).
            // Elemental minimums count only where their rate is on (magicRate etc. 100: Moonlight Greatsword magic 152,
            // Sorcerer's Twinblade magic 67 + dark 67); with the rate 0 they are the infusion bases and stay out. Physical
            // is taken as before. Until 2026-11-17 only physical was taken, so Sorcerer's Twinblade (physical 0: DS2 deals
            // its damage as magic and dark) showed 0 for every DS3 attack value. Catalysts (staves, chimes, flames) keep
            // the template's elements. Scaling stays the template's.
            if (ds2.Params["WeaponReinforceParam"][Convert.ToInt32(r2["weaponReinforceId"]!.Value)] is { } wr)
            {
                short Min(string f) => (short)Math.Clamp(Convert.ToSingle(wr["minimum" + f]!.Value), 0, short.MaxValue);
                row["atkBasePhysics"]!.Value = Min("Physical");
                if (!Catalyst(type))
                    foreach (var (ds2Element, ds3Field) in new[] { ("Magic", "atkBaseMagic"), ("Fire", "atkBaseFire"), ("Thunder", "atkBaseThunder"), ("Dark", "atkBaseDark") })
                        row[ds3Field]!.Value = Convert.ToSingle(wr[ds2Element.ToLowerInvariant() + "Rate"]!.Value) > 0 ? Min(ds2Element) : (short)0;
            }
            p.Rows.Add(row);
            names[id] = name;
            rowsOut.Add($"{r2.ID}\t{id}\t{m.Kind}\t{name}");
        }
        p.Rows.Sort((a, b) => a.ID.CompareTo(b.ID));
        file.Bytes = p.Write();
        SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(regPath, reg);

        WriteNames(names, 11);
        File.WriteAllLines(@"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-weapon-rows.tsv", rowsOut);
        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-weapon-rows.tsv"), rowsOut);
        Console.WriteLine($"DS2 weapons in EquipParamWeapon: {wi} weapons, {si} shields (+ names in item FMG 11) -> {regPath}");
        foreach (var x in problems.Take(15)) Console.WriteLine("  " + x);
        if (problems.Count > 15) Console.WriteLine($"  ... {problems.Count} problems");
        return 0;
    }

    /// <summary>DS2 WeaponTypeParam allow flag -> DS3 EquipParamWeapon cast flag (hexes have no DS3 school).</summary>
    static readonly (string Ds2, string Ds3)[] CastFlags = [("allowMagic", "enableMagic"), ("allowMiracle", "enableMiracle"), ("allowPyromancy", "enablePyromancy")];

    /// <summary>Sets <paramref name="row"/>'s DS3 cast flags to the DS2 type's allow flags (behaviour only: what the
    /// weapon does). Returns "field a->b" notes for the cells that changed.</summary>
    public static List<string> SetCastFlags(PARAM.Row row, PARAM.Row? ds2Type)
    {
        var notes = new List<string>();
        if (ds2Type == null) return notes;
        foreach (var (from, to) in CastFlags)
        {
            byte want = Convert.ToInt32(ds2Type[from]!.Value) != 0 ? (byte)1 : (byte)0;
            if (Convert.ToInt32(row[to]!.Value) == want) continue;
            notes.Add($"{to} {row[to]!.Value}->{want}");
            row[to]!.Value = want;
        }
        return notes;
    }

    /// <summary>
    /// DS3's casting categories: the spAtkCategory values c0000.hks lists for melee weapons whose R2 (right hand) / L2
    /// (left hand) is a spell cast (a000_040000 -> 040300 / a000_042000 -> 042300, FP used) instead of the heavy attack.
    /// Read from the hks constant pool (2026-12-03; the list appears 5 times in action\script\c0000.hks): Golden Ritual
    /// Spear 178, Cleric's Candlestick 207, Immolation Tinder 217, Heysel Pick 220, (DS3 miracle hybrid 12070000) 234,
    /// Demon's Scar 257. The cast flags (enableMagic / enableMiracle / enablePyromancy) only pick the school; without one
    /// of these categories the weapon never casts (visualpass batch I: Pilgrim's Spontoon, a Golden Ritual Spear clone
    /// with enableMagic but spAtkCategory 0, swung its R2). Categories are hard-coded in the hks: no new one can cast.
    /// </summary>
    public static readonly HashSet<int> Ds3CastCategories = [178, 207, 217, 220, 234, 257];

    /// <summary>Rules\ds2-weapon-behaviour.tsv: DS2 type range -> DS3 behaviour template row (first match wins).</summary>
    static List<(int From, int To, int Template)> LoadBehaviours()
    {
        string behaviourPath = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-weapon-behaviour.tsv");
        return File.Exists(behaviourPath)
            ? File.ReadLines(behaviourPath).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'))
                .Select(c => (From: int.Parse(c[0]), To: int.Parse(c[1]), Template: int.Parse(c[2]))).ToList()
            : new List<(int From, int To, int Template)>();
    }

    /// <summary>
    /// ds2-weapon-casting [--apply] (2026-12-02, anim survey step 4; 2026-12-03 visualpass batch I): the casting of
    /// Ds2WeaponParams on the DS2 weapon rows ALREADY in the build's Data0.bdt (BC_BUILD_DIR overrides the build folder),
    /// every row of each family (the base row and its infusions, id .. id+9999), without rebuilding them: for installs over
    /// a build whose later steps (icons, infusions, movesets) must stay. Per DS2 melee weapon whose type allows a school:
    /// when its behaviour template (Rules\ds2-weapon-behaviour.tsv) is a DS3 casting category (<see cref="Ds3CastCategories"/>),
    /// the template's BehaviourFields (the vanilla hybrid's casting set: moveset, art, behaviour variation) and the DS2
    /// type's cast flags (the school); otherwise nothing (listed: no DS3 casting class, a can't-carry line instead).
    /// Rows from Rules\ds2-weapon-rows.tsv; DS2 types from the vanilla game. Idempotent. Without --apply it only lists the
    /// cells it would change; every changed cell is printed ("row field old->new").
    /// </summary>
    public static int RunCasting(string[] args)
    {
        bool apply = args.Contains("--apply");
        var ds2 = ParamStore.LoadDs2(ExtractDs2.DefaultGame, Ds2Collision.DefaultData);
        var wp2 = ds2.Params["WeaponParam"]; var wt2 = ds2.Params["WeaponTypeParam"];
        var behaviours = LoadBehaviours();
        string regPath = Path.Combine(Program.BuildDir, "Data0.bdt");
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regPath);
        var file = reg.Files.First(f => f.Name.Contains("EquipParamWeapon"));
        var def = PARAMDEF.XmlDeserialize(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\EquipParamWeapon.xml");
        var p = PARAM.Read(file.Bytes); p.ApplyParamdef(def);
        int families = 0, cells = 0;
        foreach (var c in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-weapon-rows.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')))
        {
            if (c.Length < 4 || c[2] != "weapon" || !int.TryParse(c[0], out int ds2Id) || !int.TryParse(c[1], out int ds3Id)) continue;
            if (wp2[ds2Id] is not { } w2) continue;
            int type = Convert.ToInt32(w2["weaponTypeId"]!.Value);
            if (Catalyst(type) || wt2[type] is not { } t) continue;
            var schools = CastFlags.Where(f => Convert.ToInt32(t[f.Ds2]!.Value) != 0).Select(f => f.Ds3).ToList();
            if (schools.Count == 0) continue;
            var fam = p.Rows.Where(r => r.ID >= ds3Id && r.ID < ds3Id + 10000).ToList();
            var bt = behaviours.FirstOrDefault(x => type >= x.From && type <= x.To);
            var bRow = bt.Template != 0 ? p.Rows.FirstOrDefault(x => x.ID == bt.Template) : null;
            int bSp = bRow != null ? Convert.ToInt32(bRow["spAtkCategory"]!.Value) : -1;
            if (bRow == null || !Ds3CastCategories.Contains(bSp))
            {
                Console.WriteLine($"{c[3]}\tDS2 {ds2Id} type {type} ({string.Join("+", schools)})\tDS3 {ds3Id} ({fam.Count} rows, spAtk {Convert.ToInt32(fam.FirstOrDefault()?["spAtkCategory"]!.Value ?? -1)})\t"
                    + "no DS3 casting class: unchanged (can't-carry line: GearPort Rules\\ds3-tags.tsv)");
                continue;
            }
            var notes = new List<string>();
            foreach (var r in fam)
            {
                foreach (var f in BehaviourFields)
                    if (!Equals(r[f]!.Value, bRow[f]!.Value)) { notes.Add($"{r.ID} {f} {r[f]!.Value}->{bRow[f]!.Value}"); r[f]!.Value = bRow[f]!.Value; }
                notes.AddRange(SetCastFlags(r, t).Select(n => $"{r.ID} {n}"));
            }
            Console.WriteLine($"{c[3]}\tDS2 {ds2Id} type {type} ({string.Join("+", schools)})\tDS3 {ds3Id} ({fam.Count} rows)\tcasting set of {bt.Template} (spAtk {bSp})\t{notes.Count} cells");
            foreach (var n in notes) Console.WriteLine("  " + n);
            if (notes.Count == 0) continue;
            families++; cells += notes.Count;
        }
        Console.WriteLine($"{families} families, {cells} cells {(apply ? "changed" : "would change")} in {regPath}");
        if (apply && cells > 0)
        {
            file.Bytes = p.Write();
            SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(regPath, reg);
        }
        return 0;
    }

    /// <summary>
    /// ds2-weapon-durability [--apply] (2026-12-03): durailityMax = durability on every DS2 row already in the build
    /// (40,000,000-59,999,999, weapons, shields and infusions). Ds2WeaponParams set durability to DS2's own value but left
    /// the maximum at the class template's, so the menu showed e.g. Sorcerer's Twinblade 100/55 (current above maximum);
    /// every vanilla row has the two equal. BC_BUILD_DIR overrides the build folder; idempotent; without --apply it lists.
    /// </summary>
    public static int RunDurability(string[] args)
    {
        bool apply = args.Contains("--apply");
        string regPath = Path.Combine(Program.BuildDir, "Data0.bdt");
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regPath);
        var file = reg.Files.First(f => f.Name.Contains("EquipParamWeapon"));
        var def = PARAMDEF.XmlDeserialize(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\EquipParamWeapon.xml");
        var p = PARAM.Read(file.Bytes); p.ApplyParamdef(def);
        int rows = 0;
        foreach (var r in p.Rows.Where(r => r.ID >= 40000000 && r.ID < 60000000))
        {
            var cur = r["durability"]!.Value; var max = r["durailityMax"]!.Value;
            if (Equals(cur, max)) continue;
            Console.WriteLine($"{r.ID}\tdurailityMax {max}->{cur}");
            r["durailityMax"]!.Value = cur; rows++;
        }
        Console.WriteLine($"{rows} rows {(apply ? "changed" : "would change")} in {regPath}");
        if (apply && rows > 0)
        {
            file.Bytes = p.Write();
            SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(regPath, reg);
        }
        return 0;
    }
    /// <summary>DS3 EquipParamWeapon fields a behaviour template gives (2026-12-01 rule): what the weapon does, no numbers.</summary>
    static readonly string[] BehaviourFields =
        ["wepmotionCategory", "guardmotionCategory", "spAtkCategory", "swordArtsParamId", "behaviorVariationId",
         "wepmotionOneHandId", "wepmotionBothHandId", "enableParry", "enableGuard"];

    /// <summary>DS2 catalyst classes (WeaponTypeParam): pyromancy flames 10-11, staves 330-349 and 730-739, chimes 350-359
    /// and 650-659. Their elemental minimums are spell buffs, not melee damage.</summary>
    static bool Catalyst(int type) => type is >= 10 and <= 11 or >= 330 and <= 359 or >= 650 and <= 659 or >= 730 and <= 739;

    /// <summary>A DS2 row a player can own: Smithbox names NPC-only copies "NPC: �", the phantom ones "Ghost Phantom �",
    /// and DS2 keeps test rows ("Weapon Color Check", "Landing Check", "[�]", dummies).</summary>
    public static bool PlayerItem(string? name) => !string.IsNullOrWhiteSpace(name) && !name.StartsWith("NPC", StringComparison.OrdinalIgnoreCase)
        && !name.StartsWith("Ghost Phantom", StringComparison.OrdinalIgnoreCase) && !name.StartsWith('[') && !name.Contains("Check", StringComparison.OrdinalIgnoreCase)
        && !name.Contains("Dummy", StringComparison.OrdinalIgnoreCase) && !name.Contains("Test", StringComparison.OrdinalIgnoreCase);

    /// <summary>Item names into item_dlc1/item_dlc2 FMG <paramref name="fmgId"/> (11 weapons, 12 armour), id = row id;
    /// builds on our msg\engus copies when an earlier step wrote them.</summary>
    public static void WriteNames(Dictionary<int, string> names, int fmgId)
    {
        string msgOut = Path.Combine(Program.BuildDir, "msg", "engus"); Directory.CreateDirectory(msgOut);
        foreach (string bnd in new[] { "item_dlc1.msgbnd.dcx", "item_dlc2.msgbnd.dcx" })
        {
            string src = File.Exists(Path.Combine(msgOut, bnd)) ? Path.Combine(msgOut, bnd) : Path.Combine(Program.DataDir, "msg", "engus", bnd);
            var b = BND4.Read(src);
            foreach (var f in b.Files.Where(x => x.ID == fmgId))
            {
                var fmg = FMG.Read(f.Bytes);
                foreach (var (id, text) in names) { fmg.Entries.RemoveAll(e => e.ID == id); fmg.Entries.Add(new FMG.Entry(id, text)); }
                fmg.Entries.Sort((a, c) => a.ID.CompareTo(c.ID));
                f.Bytes = fmg.Write();
            }
            b.Write(Path.Combine(msgOut, bnd), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
        }
    }
}