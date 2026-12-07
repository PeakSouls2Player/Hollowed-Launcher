using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// cast-hybrids (anim survey step 4, 2026-12-02): melee weapons that cast spells in their source game keep casting in the
/// target game. Behaviour only (BehaviourFields rule): a weapon's numbers never change, only what it does.
/// <list type="bullet">
/// <item>Source school: DS3 EquipParamWeapon enableMagic / enableMiracle / enablePyromancy on a weapon that is not a
/// catalyst (weaponCategory 8) or shield (12); DS2 WeaponTypeParam allowMagic / allowMiracle / allowPyromancy of a type that
/// is not a catalyst, shield or bow class (hexes have no school in DS1 / DS3 and are left out).</item>
/// <item>DSR target (--game dsr, rows from out\dsr\weapons.tsv and ds2-weapons.tsv): the four cast flags (enableMagic
/// sorcery, enableSorcery pyromancy, enableMiracle + enableVowMagic miracles) come from the school's vanilla catalyst
/// (Sorcerer's Catalyst 1300000, Pyromancy Flame 1330000, Talisman 1360000), on every row of the family.</item>
/// <item>DS2 target (--game ds2, rows from out\ds3-to-ds2-weapons.tsv): DS2 casts with a hybrid through its weapon type
/// (WeaponTypeParam allow flag) and the strong-attack slots of its moveset (WeaponActionCategoryParam: R2 / 2H R2 / left
/// R2 hold the school's cast attacks, as Blue Flame 1280 and Mace of the Insolent 2470 do). The type: a vanilla type of
/// the same class that already casts that school (Blue Flame's 145 for straight swords), else a copy of the weapon's type
/// with the allow flag on the first free id of its block of ten. The moveset: a copy of the weapon's own moveset (WAC id
/// = DS2 item id / 1000) with the strong slots set to the school's cast attacks; a moveset that already casts stays.</item>
/// </list>
/// Usage: cast-hybrids --game dsr [--dsr DIR] [--apply 1] | --game ds2 --pack PACK --stage DIR [--apply 1]
/// (dsr: DIR defaults to out\dsr, its GameParam is rewritten in place (all-dsr runs this after port-dsr-ds2-weapons);
/// ds2: PACK's title\enc_regulation.bnd.dcx is read and the result written to DIR\title\enc_regulation.bnd.dcx (DIR may be
/// PACK itself for an install; the Collection pack is built add-only, so this runs after merge-ds2). Without --apply 1
/// nothing is written. Idempotent: a weapon that already casts its school is left as it is.
/// </summary>
public static class HybridCasting
{
    public enum School { Sorcery, Miracle, Pyromancy }

    /// <summary>Schools a DS3 weapon casts (not catalysts, shields, bows or ammunition).</summary>
    public static List<School> Ds3Schools(PARAM.Row r)
    {
        var l = new List<School>();
        if (I(r, "weaponCategory") is 8 or 10 or 11 or 12 or 13 or 14) return l;
        if (I(r, "enableMagic") != 0) l.Add(School.Sorcery);
        if (I(r, "enableMiracle") != 0) l.Add(School.Miracle);
        if (I(r, "enablePyromancy") != 0) l.Add(School.Pyromancy);
        return l;
    }

    /// <summary>DS2 catalyst, shield and ranged types (WeaponTypeParam ids): never treated as hybrids.</summary>
    public static bool Ds2NotMelee(int type) => type is >= 0 and <= 19 or >= 330 and <= 359 or >= 360 and <= 409 or >= 410 and <= 469
        or >= 580 and <= 589 or >= 650 and <= 659 or >= 660 and <= 669 or >= 730 and <= 739;

    /// <summary>Schools a DS2 weapon type casts, when it is a melee type.</summary>
    public static List<School> Ds2Schools(PARAM.Row type)
    {
        var l = new List<School>();
        if (Ds2NotMelee(type.ID)) return l;
        if (I(type, "allowMagic") != 0) l.Add(School.Sorcery);
        if (I(type, "allowMiracle") != 0) l.Add(School.Miracle);
        if (I(type, "allowPyromancy") != 0) l.Add(School.Pyromancy);
        return l;
    }

    // ---------------------------------------------------------------- DSR

    /// <summary>DSR EquipParamWeapon cast flags and the vanilla catalyst each school takes them from.</summary>
    public static readonly string[] DsrCastFlags = ["enableMagic", "enableSorcery", "enableMiracle", "enableVowMagic"];
    public static int DsrCatalyst(School s) => s switch { School.Sorcery => 1300000, School.Pyromancy => 1330000, _ => 1360000 };

    /// <summary>Sets the cast flags of every row of the family <paramref name="baseId"/>..+999 to the OR of the schools'
    /// catalysts' flags. Returns notes for changed cells.</summary>
    public static List<string> ApplyDsr(PARAM weapons, int baseId, IReadOnlyCollection<School> schools)
    {
        var notes = new List<string>();
        if (schools.Count == 0) return notes;
        var want = DsrCastFlags.ToDictionary(f => f, f => schools.Any(s => weapons[DsrCatalyst(s)] is { } c && I(c, f) != 0) ? 1 : 0);
        foreach (var r in weapons.Rows.Where(x => x.ID >= baseId && x.ID < baseId + 1000))
            foreach (var (f, v) in want)
                if (Has(r, f) && I(r, f) != v) { notes.Add($"{r.ID} {f} {I(r, f)}->{v}"); Set(r, f, v); }
        return notes;
    }

    // ---------------------------------------------------------------- DS2

    /// <summary>DS2 cast attacks (WeaponAttackMotionParam / PlayerDamageParam) per school: 1H strong 1st, 2nd, 2H strong
    /// 1st, 2nd (Staff / Chime / Pyromancy Flame "Strong" rows; Blue Flame and Mace of the Insolent use the first two).</summary>
    public static (int S1, int S2, int T1, int T2) Ds2CastAttacks(School s) => s switch
    {
        School.Sorcery => (20000200, 20000300, 20001300, 20001400),
        School.Miracle => (20002800, 20002900, 20003900, 20004000),
        _ => (20016000, 20016100, 20017100, 20017200),
    };

    static string Ds2AllowField(School s) => s switch { School.Sorcery => "allowMagic", School.Miracle => "allowMiracle", _ => "allowPyromancy" };

    /// <summary>The WAC slots Blue Flame (1280) and Mace of the Insolent (2470) change against their class: one-hand
    /// strong slots take S1/S2, two-hand strong slots T1/T2.</summary>
    static readonly (string Field, bool TwoHand, bool Second)[] StrongSlots =
    [
        ("atkIdSingle1HandStrong1st", false, false), ("atkIdSingle1HandStrong2nd", false, true),
        ("atkIdSingle2HandStrong1st", true, false), ("atkIdSingle2HandStrong2nd", true, true),
        ("atkIdDual1HandStrong1st", false, false), ("atkIdDual1HandStrong2nd", false, true),
        ("atkIdDual2HandStrong1st", false, false), ("atkIdDual2HandStrong2nd", false, true),
        ("atkIdLeft1HandStrong1st", false, false), ("atkIdLeft1HandStrong2nd", false, true),
    ];

    static bool WacCasts(PARAM.Row wac, School s)
    {
        var a = Ds2CastAttacks(s);
        return StrongSlots.All(t => I(wac, t.Field) == (t.TwoHand ? (t.Second ? a.T2 : a.T1) : (t.Second ? a.S2 : a.S1)));
    }

    /// <summary>Gives DS2 weapon row <paramref name="w"/> a type and moveset that cast <paramref name="s"/>. New
    /// WeaponTypeParam / WeaponActionCategoryParam rows are added to <paramref name="ds2"/>'s params. Returns notes.</summary>
    public static List<string> ApplyDs2(GameParams ds2, PARAM.Row w, School s, string name)
    {
        var notes = new List<string>();
        var types = ds2["WeaponTypeParam"]; var wacs = ds2["WeaponActionCategoryParam"];
        int typeId = I(w, "weaponTypeId");
        var type = types[typeId] ?? throw new InvalidDataException($"{name}: WeaponTypeParam {typeId} missing");
        string allow = Ds2AllowField(s);
        if (I(type, allow) == 0)
        {
            int cls = I(type, "weaponType");
            // a vanilla type of the same class that casts exactly this school (Blue Flame 145: straight sword + sorcery)
            var same = types.Rows.FirstOrDefault(t => !Ds2NotMelee(t.ID) && I(t, "weaponType") == cls && Ds2Schools(t) is { Count: 1 } sc && sc[0] == s);
            if (same != null) { Set(w, "weaponTypeId", same.ID); notes.Add($"{w.ID} weaponTypeId {typeId}->{same.ID} ({ds2.RowName("WeaponTypeParam", same.ID)})"); }
            else
            {
                int nid = Enumerable.Range(typeId / 10 * 10, 10).FirstOrDefault(i => types[i] == null, -1);
                if (nid < 0) throw new InvalidDataException($"{name}: no free WeaponTypeParam id in {typeId / 10 * 10}..{typeId / 10 * 10 + 9}");
                var nt = Clone(types, type, nid, $"{ds2.RowName("WeaponTypeParam", typeId)} + {s} (GearPort hybrid: {name})");
                Set(nt, allow, 1);
                Set(nt, "shootCategory", 6);   // the casting types 145, 201 and 620 all have 6; their classes 141, 204, 100 have 0
                types.Rows.Add(nt); types.Rows.Sort((a, b) => a.ID.CompareTo(b.ID));
                Set(w, "weaponTypeId", nid);
                notes.Add($"{w.ID} weaponTypeId {typeId}->{nid} (new: copy of {typeId} with {allow}, shootCategory 6)");
            }
        }
        int wacId = I(w, "weaponActionCategoryId");
        var wac = wacs[wacId] ?? throw new InvalidDataException($"{name}: WeaponActionCategoryParam {wacId} missing");
        if (!WacCasts(wac, s))
        {
            int nid = w.ID / 1000;
            var nw = wacs[nid];
            if (nw == null)
            {
                nw = Clone(wacs, wac, nid, $"{name} (GearPort hybrid: {s} on the strong slots of {wacId})");
                wacs.Rows.Add(nw); wacs.Rows.Sort((a, b) => a.ID.CompareTo(b.ID));
            }
            else if (nid != wacId) throw new InvalidDataException($"{name}: WeaponActionCategoryParam {nid} exists and is not this weapon's");
            var a = Ds2CastAttacks(s);
            foreach (var (f, two, second) in StrongSlots) Set(nw, f, two ? (second ? a.T2 : a.T1) : (second ? a.S2 : a.S1));
            if (nid != wacId) { Set(w, "weaponActionCategoryId", nid); notes.Add($"{w.ID} weaponActionCategoryId {wacId}->{nid} (copy, strong slots = {s} casts {a.S1}/{a.S2}, 2H {a.T1}/{a.T2})"); }
            else notes.Add($"{w.ID} moveset {nid}: strong slots = {s} casts");
        }
        return notes;
    }

    // ---------------------------------------------------------------- command

    public static int Run(string[] args)
    {
        string game = Program.Paths.GetValueOrDefault("game", "");
        bool apply = Program.Paths.GetValueOrDefault("apply", "0") == "1";
        if (game == "dsr") return Dsr(Program.Paths.GetValueOrDefault("dsr", DsrWeapons.OutDsr()), apply);
        return Common(game, apply);
    }

    /// <summary>The DSR step on GearPort DSR output folder <paramref name="dir"/> (all-dsr: out\dsr, apply).</summary>
    public static int Dsr(string dir, bool apply) => Common("dsr", apply, dir);

    static int Common(string game, bool apply, string dir = "")
    {
        string smith = Program.Paths["smithbox"];
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], smith);
        var ds2src = GameParams.LoadDs2(Program.Paths["ds2-reg"], smith);
        var src3 = ds3["EquipParamWeapon"];
        if (game == "dsr")
        {
            string paramPath = Path.Combine(dir, "param", "GameParam", "GameParam.parambnd.dcx");
            var gp = GameParams.LoadDsr(paramPath, smith);
            var w = gp["EquipParamWeapon"];
            int changed = 0;
            void One(string name, int dsrId, List<School> schools, string from)
            {
                if (schools.Count == 0 || w[dsrId] == null) return;
                var n = ApplyDsr(w, dsrId, schools);
                Console.WriteLine($"{name}\t{dsrId}\t{from}\t{string.Join("+", schools)}\t{(n.Count == 0 ? "already casts" : $"{n.Count} cells: " + string.Join("; ", n.Take(4)) + (n.Count > 4 ? " ..." : ""))}");
                if (n.Count > 0) changed++;
            }
            foreach (var c in Tsv(Path.Combine(dir, "weapons.tsv"), out var h))
                if (int.TryParse(c[h["ds3Id"]], out int s3) && int.TryParse(c[h["dsrId"]], out int d) && src3[s3] is { } r) One(c[h["name"]], d, Ds3Schools(r), $"DS3 {s3}");
            var items2 = ds2src["ItemParam"]; var wp2 = ds2src["WeaponParam"]; var wt2 = ds2src["WeaponTypeParam"];
            foreach (var c in Tsv(Path.Combine(dir, "ds2-weapons.tsv"), out var h))
                if (int.TryParse(c[h["ds2Item"]], out int s2) && int.TryParse(c[h["dsrId"]], out int d) && items2[s2] is { } it && wp2[I(it, "weaponParamId")] is { } wr && wt2[I(wr, "weaponTypeId")] is { } t)
                    One(c[h["name"]], d, Ds2Schools(t), $"DS2 {s2} type {t.ID}");
            Console.WriteLine($"{changed} DSR weapon families {(apply ? "changed" : "would change")} in {paramPath}");
            if (apply && changed > 0)
            {
                var bnd = BND3.Read(paramPath);
                foreach (var f in bnd.Files) if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) == "EquipParamWeapon") f.Bytes = w.Write();
                AtomicFile.Save(paramPath, t => bnd.Write(t));
            }
            return 0;
        }
        if (game == "ds2")
        {
            string pack = Program.Paths.GetValueOrDefault("pack", ""), stage = Program.Paths.GetValueOrDefault("stage", "");
            if (pack == "" || stage == "") { Console.Error.WriteLine("cast-hybrids --game ds2 needs --pack PACK --stage DIR"); return 1; }
            string regPath = Path.Combine(pack, "title", "enc_regulation.bnd.dcx"), outPath = Path.Combine(stage, "title", "enc_regulation.bnd.dcx");
            byte[] enc = File.ReadAllBytes(regPath);
            var reg = BND4.Read(Lordran.Tools.Formats.Ds2RegulationCipher.Decrypt(enc));
            var ds2 = GameParams.LoadDs2(reg, smith);
            var items = ds2["ItemParam"]; var wp = ds2["WeaponParam"];
            int changed = 0;
            foreach (var c in Tsv(Path.Combine(Program.Paths["out"], "ds3-to-ds2-weapons.tsv"), out var h))
            {
                if (!int.TryParse(c[h["ds3Id"]], out int s3) || !int.TryParse(c[h["ds2Item"]], out int d2) || src3[s3] is not { } r) continue;
                var schools = Ds3Schools(r);
                if (schools.Count == 0 || items[d2] is not { } it || wp[I(it, "weaponParamId")] is not { } w) continue;
                if (schools.Count > 1) Console.WriteLine($"{c[h["name"]]}: {string.Join("+", schools)}; DS2 gives a hybrid one school, {schools[0]} taken");
                var n = ApplyDs2(ds2, w, schools[0], c[h["name"]]);
                Console.WriteLine($"{c[h["name"]]}\t{d2}\tDS3 {s3}\t{schools[0]}\t{(n.Count == 0 ? "already casts" : string.Join("; ", n))}");
                if (n.Count > 0) changed++;
            }
            Console.WriteLine($"{changed} DS2 weapons {(apply ? "changed" : "would change")}: {regPath} -> {outPath}");
            if (apply && changed > 0)
            {
                foreach (var f in reg.Files)
                    if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) is var n2 && n2 is "WeaponParam" or "WeaponTypeParam" or "WeaponActionCategoryParam") f.Bytes = ds2[n2].Write();
                byte[] plain = Lordran.Tools.Formats.Ds2RegulationCipher.WriteBnd(reg);
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                AtomicFile.WriteAllBytes(outPath, Lordran.Tools.Formats.Ds2RegulationCipher.Encrypt(plain, enc));
                byte[] raw = DCX.Decompress(plain).ToArray();
                Console.WriteLine($"regulation {raw.Length:N0} bytes decompressed (vanilla cap 10,485,728; Echoes loader 14 MiB) -> {outPath}");
            }
            return 0;
        }
        Console.Error.WriteLine("cast-hybrids --game dsr|ds2"); return 1;
    }

    static IEnumerable<string[]> Tsv(string path, out Dictionary<string, int> header)
    {
        var lines = File.ReadAllLines(path);
        var hd = lines[0].Split('\t').Select((n, i) => (n, i)).ToDictionary(t => t.n, t => t.i);
        header = hd;
        return lines.Skip(1).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => c.Length >= hd.Count - 2).ToList();
    }
}
