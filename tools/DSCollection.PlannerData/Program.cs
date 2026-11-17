using System.Globalization;
using System.Text;
using System.Text.Json;
using SoulsFormats;

// Build planner data generator. Reads each game's params as installed for the Collection and GearPort's cross-game
// tables, and writes data/planner/*.tsv (see data/planner/README.md for every column). Read-only on all inputs.
//
//   dotnet run --project tools/DSCollection.PlannerData -- \
//     --ds3 C:\Modding\GearPort\out\ds3\Data0.bdt          (or BonfireCollection\data\ds3-build\Data0.bdt)
//     --ds2 C:\Modding\GearPort\out\ds2\regulation.bnd      (decrypted regulation of the DS2 pack)
//     --dsr C:\Modding\GearPort\out\dsr\param\GameParam\GameParam.parambnd.dcx   (GearPort's DSR build)
//     [--dsr-installed "...\DARK SOULS REMASTERED\param\GameParam\GameParam.parambnd.dcx"]
//     --gearport C:\Modding\GearPort\out
//     [--out data/planner]
//
// The key of every gear row is the DS3 item row, because the one shared character lives in DS3. For each DS3 item the
// generator finds the item that DS2 and DSR get (the game's own item when it has one, else GearPort's port) and reads
// that item's real requirements and weight from that game's params.

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var opt = new Dictionary<string, string>();
for (int i = 0; i + 1 < args.Length; i += 2) opt[args[i].TrimStart('-')] = args[i + 1];
string Need(string k) => opt.TryGetValue(k, out var v) ? v : throw new ArgumentException($"--{k} is required");

string repo = opt.GetValueOrDefault("repo") ?? FindRepo();
string outDir = opt.GetValueOrDefault("out") ?? Path.Combine(repo, "data", "planner");
string gp = Need("gearport");
string defs = Path.Combine(repo, "data", "ref", "paramdefs");
string names = Path.Combine(repo, "data", "ref", "rownames");

var ds3 = Params.Load(SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(Need("ds3")).Files, Path.Combine(defs, "DS3"));
var ds2 = Params.Load(BND4.Read(Need("ds2")).Files, Path.Combine(defs, "DS2S"));
var dsr = Params.Load(BND3.Read(Need("dsr")).Files, Path.Combine(defs, "DS1R"));
// --dsr is what DSR runs once GearPort's port is installed (GearPort out\dsr\param); --dsr-installed, when given, is the
// game's current file, so rows that only GearPort's build has can say "not installed yet".
var dsrInstalled = opt.GetValueOrDefault("dsr-installed") is { } inst ? Params.Load(BND3.Read(inst).Files, Path.Combine(defs, "DS1R")) : null;
Console.WriteLine($"DS3 {ds3.Count} params, DS2 {ds2.Count}, DSR {dsr.Count}");

var ds3Names = new Dictionary<string, Dictionary<int, string>>
{
    ["weapon"] = RowNames(Path.Combine(names, "DS3", "Param Row Names", "English", "EquipParamWeapon.json")),
    ["armor"] = RowNames(Path.Combine(names, "DS3", "Param Row Names", "English", "EquipParamProtector.json")),
    ["ring"] = RowNames(Path.Combine(names, "DS3", "Param Row Names", "English", "EquipParamAccessory.json")),
    ["spell"] = RowNames(Path.Combine(names, "DS3", "Param Row Names", "English", "Magic.json")),
};
var ds2ItemNames = RowNames(Path.Combine(names, "DS2S", "Param Row Names", "English", "ItemParam.json"));

// ---- Cross-game maps (DS3 row -> DS2 ItemParam id / DSR row), each with how it was found ----
var toDs2 = new Dictionary<(string Kind, int Ds3), (int Id, string Via)>();
var toDsr = new Dictionary<(string Kind, int Ds3), (int Id, string Via)>();
var extraNames = new Dictionary<int, string>();

foreach (var r in Tsv(Path.Combine(gp, "ds3-to-ds2-weapons.tsv")))
{
    int ds3Id = Int(r, "ds3Id");
    string how = r.GetValueOrDefault("how", "");
    if (how.StartsWith("skip")) continue;
    if (how.StartsWith("same")) toDs2[("weapon", ds3Id)] = (Int(r, "templateItem"), "native");
    else toDs2[("weapon", ds3Id)] = (Int(r, "ds2Item"), "port");
}
foreach (var r in Tsv(Path.Combine(gp, "ds3-to-ds2-armor.tsv")))
    toDs2[("armor", Int(r, "ds3Id"))] = (Int(r, "ds2Item"), r.GetValueOrDefault("result") == "shared" ? "native" : "port");
foreach (var r in Tsv(Path.Combine(gp, "dsr", "weapons.tsv")))
    if (Int(r, "dsrId") > 0) toDsr[("weapon", Int(r, "ds3Id"))] = (Int(r, "dsrId"), r.GetValueOrDefault("result") == "same" ? "native" : "port");
foreach (var r in Tsv(Path.Combine(gp, "dsr", "armor.tsv")))
    if (Int(r, "dsrId") > 0) toDsr[("armor", Int(r, "ds3Id"))] = (Int(r, "dsrId"), r.GetValueOrDefault("result") == "same" ? "native" : "port");

// Bonfire Collection's DS2 rows inside DS3 (40M+ weapons, 80M+ armor) are DS2 items: they go back to themselves in
// DS2, and to DSR through GearPort's DS2 -> DSR ports.
var dsrFromDs2 = new Dictionary<int, (int Id, string Via)>();
foreach (var r in Tsv(Path.Combine(gp, "dsr", "ds2-weapons.tsv")).Concat(Tsv(Path.Combine(gp, "dsr", "ds2-armor.tsv"))))
    if (Int(r, "dsrId") > 0) dsrFromDs2[Int(r, "ds2Item")] = (Int(r, "dsrId"), "port");
// DS2 items that DS1 also has (Echoes' "shared" rows) are DSR's own item.
var ds1FromDs2 = new Dictionary<int, int>();
foreach (var r in Tsv(Path.Combine(repo, "data", "ref", "ds1-to-ds2-item-map.tsv")))
    if (r.GetValueOrDefault("result") == "shared" && Int(r, "ds2_item_id") > 0) ds1FromDs2.TryAdd(Int(r, "ds2_item_id"), Int(r, "ds1_id"));
foreach (var (k, v) in ds1FromDs2) dsrFromDs2.TryAdd(k, (v, "native"));
var bonfireRows = new HashSet<int>();
foreach (var c in Lines(Path.Combine(repo, "data", "ref", "ds2-weapon-rows.tsv")))
    if (c.Length >= 4 && int.TryParse(c[0], out int ds2W) && int.TryParse(c[1], out int row))
    {
        bonfireRows.Add(row);
        toDs2.TryAdd(("weapon", row), (ds2W, "native"));
        if (dsrFromDs2.TryGetValue(ds2W, out var d)) toDsr.TryAdd(("weapon", row), d);
        extraNames.TryAdd(row, c[3]);
    }
// Bonfire moved its DS2 armor rows from 80M+ to 120M+ (GearPort fix-bonfire-armor-ids, 2026-10-30): pass Bonfire's own
// Rules\ds2-armor-rows.tsv with --ds2-armor-rows until data/ref has the new ids.
foreach (var c in Lines(opt.GetValueOrDefault("ds2-armor-rows") ?? Path.Combine(repo, "data", "ref", "ds2-armor-rows.tsv")))
    if (c.Length >= 4 && int.TryParse(c[0], out int ds2A) && int.TryParse(c[1], out int row) && ds2A >= 1_000_000)
    {
        bonfireRows.Add(row);
        int item = ds2A + 10_000_000;   // DS2 armor item = ArmorParam row + 10,000,000
        toDs2.TryAdd(("armor", row), (item, "native"));
        if (dsrFromDs2.TryGetValue(item, out var d)) toDsr.TryAdd(("armor", row), d);
        extraNames.TryAdd(row, c[3]);
    }

// GearPort's DS1 rows inside DS3 (60M+) are DSR items: back to themselves in DSR, and to DS2 through Echoes' map.
var ds2FromDs1 = new Dictionary<(string, int), int>();
foreach (var r in Tsv(Path.Combine(repo, "data", "ref", "ds1-to-ds2-item-map.tsv")))
    if (Int(r, "ds2_item_id") > 0)
        ds2FromDs1[(r.GetValueOrDefault("ds1_param", "").Contains("Protector") ? "armor" : "weapon", Int(r, "ds1_id"))] = Int(r, "ds2_item_id");
foreach (var (file, kind) in new[] { ("ds1-to-ds3-weapons.tsv", "weapon"), ("ds1-to-ds3-armor.tsv", "armor") })
    foreach (var r in Tsv(Path.Combine(gp, "ds3", file)))
    {
        if (r.GetValueOrDefault("result") is not ("new" or "shared")) continue;
        int ds1 = Int(r, "ds1Id"), row = Int(r, "ds3Id");
        if (row <= 0) continue;
        toDsr.TryAdd((kind, row), (ds1, "native"));
        if (ds2FromDs1.TryGetValue((kind, ds1), out int d2)) toDs2.TryAdd((kind, row), (d2, "echoes"));
        extraNames.TryAdd(row, r.GetValueOrDefault("name", ""));
    }

// Spells: the unified spell table first (spells/spell-standard.tsv), then GearPort's spell ports.
var spellCasts = new Dictionary<int, string[]>();
var spellSchool = new Dictionary<int, string>();
string? spellStd = opt.GetValueOrDefault("spells") ?? FirstFile(Path.Combine(gp, "ds2", "spell-standard.tsv"), Path.Combine(repo, "data", "items", "standard", "spell-standard.tsv"));
if (spellStd != null)
    foreach (var r in Tsv(spellStd))
    {
        int ds3Id = Int(r, "ds3");
        if (ds3Id <= 0) continue;
        if (Int(r, "ds2") > 0) toDs2[("spell", ds3Id)] = (Int(r, "ds2"), "native");
        if (Int(r, "dsr") > 0) toDsr[("spell", ds3Id)] = (Int(r, "dsr"), "native");
        if (r.GetValueOrDefault("school") is { Length: > 0 } school) spellSchool[ds3Id] = school;
        spellCasts[ds3Id] = [r.GetValueOrDefault("casts", ""), r.GetValueOrDefault("ds2ds3_atn10", ""), r.GetValueOrDefault("ds2ds3_atn30", ""), r.GetValueOrDefault("ds2ds3_atn99", "")];
    }
foreach (var r in Tsv(Path.Combine(gp, "ds2", "spells.tsv")))
    if (Int(r, "ds2Item") > 0) toDs2.TryAdd(("spell", Int(r, "ds3Id")), (Int(r, "ds2Item"), "port"));
foreach (var r in Tsv(Path.Combine(gp, "dsr", "spells.tsv")))
    if (Int(r, "dsrId") > 0) toDsr.TryAdd(("spell", Int(r, "ds3Id")), (Int(r, "dsrId"), "port"));

// Rings: the cross-game item standard (items/item-standard.tsv) groups counterpart rings under one std_id.
string? itemStd = opt.GetValueOrDefault("items") ?? FirstFile(Path.Combine(repo, "data", "items", "standard", "item-standard.tsv"));
if (itemStd != null)
{
    var rows = Tsv(itemStd).Where(r => r.GetValueOrDefault("category") == "ring" && r.GetValueOrDefault("direction") == "both").ToList();
    foreach (var g in rows.GroupBy(r => r["std_id"]))
    {
        var d3 = g.FirstOrDefault(r => r["game"] == "ds3");
        if (d3 == null) continue;
        int ring = Int(d3, "native_id");
        if (g.FirstOrDefault(r => r["game"] == "ds2") is { } d2) toDs2[("ring", ring)] = (Int(d2, "native_id"), d2["rule"] == "same" ? "native" : "counterpart");
        if (g.FirstOrDefault(r => r["game"] == "ds1") is { } d1) toDsr[("ring", ring)] = (Int(d1, "native_id"), d1["rule"] == "same" ? "native" : "counterpart");
    }
}
// Ring tiers (Havel's Ring+1..+3) share their base ring's counterpart: the row ids are base + tier.
foreach (var map in new[] { toDs2, toDsr })
    foreach (var (id, _) in ds3.Rows("EquipParamAccessory"))
        for (int t = 1; t <= 3 && !map.ContainsKey(("ring", id)); t++)
            if (map.TryGetValue(("ring", id - t), out var b) && ds3Names["ring"].GetValueOrDefault(id, "").StartsWith(ds3Names["ring"].GetValueOrDefault(id - t, "?") + "+")) map[("ring", id)] = (b.Id, b.Via == "native" ? "native" : "counterpart");
Console.WriteLine($"maps: DS2 {toDs2.Count}, DSR {toDsr.Count}");

// ---- Per-game readers ----
var ds2Items = ds2.Rows("ItemParam");
var ds2Weapons = ds2.Rows("WeaponParam");
var ds2Armor = ds2.Rows("ArmorParam");
var ds2Rings = ds2.Rows("RingParam");
var ds2Spells = ds2.Rows("SpellParam");

PARAM.Row? Ds2Linked(int item, string field, Dictionary<int, PARAM.Row> table)
{
    if (!ds2Items.TryGetValue(item, out var it)) return table.GetValueOrDefault(item);
    int link = (int)P.Get(it, field);
    return link > 0 && table.TryGetValue(link, out var row) ? row : table.GetValueOrDefault(item);
}

// Returns requirements (STR, DEX, INT, FTH, LCK), weight and slots of a DS2 item; null when the regulation lacks it.
(int[] Req, double Weight, int Slots)? Ds2Stats(string kind, int item)
{
    switch (kind)
    {
        case "weapon":
            if (Ds2Linked(item, "weaponParamId", ds2Weapons) is not { } w) return null;
            return ([(int)P.Get(w, "requiredStrength"), (int)P.Get(w, "requiredDexterity"), (int)P.Get(w, "requiredIntelligence"), (int)P.Get(w, "requiredFaith"), 0], P.Get(w, "weight"), 0);
        case "armor":
            if (Ds2Linked(item, "armorParamId", ds2Armor) is not { } a) return null;
            return ([(int)P.Get(a, "prerequisiteStrength"), (int)P.Get(a, "prerequisiteDexterity"), (int)P.Get(a, "prerequisiteIntelligence"), (int)P.Get(a, "prerequisiteFaith"), 0], P.Get(a, "weight"), 0);
        case "ring":
            if (Ds2Linked(item, "ringParamId", ds2Rings) is not { } rg) return null;
            return ([0, 0, 0, 0, 0], P.Get(rg, "weight"), 0);
        case "spell":
            if (Ds2Linked(item, "spellParamId", ds2Spells) is not { } s) return null;
            return ([0, 0, (int)P.Get(s, "intelligence"), (int)P.Get(s, "faith"), 0], 0, Math.Max(1, (int)P.Get(s, "equipSlotNum")));
    }
    return null;
}

var dsrWeapons = dsr.Rows("EquipParamWeapon");
var dsrArmor = dsr.Rows("EquipParamProtector");
var dsrRings = dsr.Rows("EquipParamAccessory");
var dsrMagic = dsr.Rows("Magic");
var dsrSpEffect = dsr.Rows("SpEffectParam");
var installedRows = dsrInstalled == null ? null : new Dictionary<string, Dictionary<int, PARAM.Row>>
{
    ["weapon"] = dsrInstalled.Rows("EquipParamWeapon"), ["armor"] = dsrInstalled.Rows("EquipParamProtector"),
    ["ring"] = dsrInstalled.Rows("EquipParamAccessory"), ["spell"] = dsrInstalled.Rows("Magic"),
};

(int[] Req, double Weight, int Slots, double Poise, double Load)? DsrStats(string kind, int id)
{
    switch (kind)
    {
        case "weapon":
            if (!dsrWeapons.TryGetValue(id, out var w)) return null;
            return ([(int)P.Get(w, "properStrength"), (int)P.Get(w, "properAgility"), (int)P.Get(w, "properMagic"), (int)P.Get(w, "properFaith"), 0], P.Get(w, "weight"), 0, 0, 0);
        case "armor":
            if (!dsrArmor.TryGetValue(id, out var a)) return null;
            return ([0, 0, 0, 0, 0], P.Get(a, "weight"), 0, P.Get(a, "saDurability"), 0);
        case "ring":
            if (!dsrRings.TryGetValue(id, out var rg)) return null;
            double load = dsrSpEffect.TryGetValue((int)P.Get(rg, "refId"), out var se) ? P.Get(se, "equipWeightChangeRate") : 0;
            return ([0, 0, 0, 0, 0], P.Get(rg, "weight"), 0, 0, load);
        case "spell":
            if (!dsrMagic.TryGetValue(id, out var m)) return null;
            return ([0, 0, (int)P.Get(m, "requirementIntellect"), (int)P.Get(m, "requirementFaith"), 0], 0, Math.Max(1, (int)P.Get(m, "slotLength")), 0, 0);
    }
    return null;
}

var ds3Weapons = ds3.Rows("EquipParamWeapon");
var ds3Armor = ds3.Rows("EquipParamProtector");
var ds3Rings = ds3.Rows("EquipParamAccessory");
var ds3Magic = ds3.Rows("Magic");
var ds3SpEffect = ds3.Rows("SpEffectParam");
var ds3Goods = ds3.Rows("EquipParamGoods");

// ---- gear.tsv ----
var sb = new StringBuilder();
sb.AppendLine("# DSCollection build planner gear table. GENERATED by tools/DSCollection.PlannerData from the installed params; columns in README.md.");
sb.AppendLine("# Requirements are STR/DEX/INT/FTH/LCK. dsr_installed 0 = only GearPort's DSR build has the row. via: native = the game's own item, port = GearPort's converted item, counterpart = item-standard ring, echoes = Echoes of Lordran's DS1 port, pending = GearPort port not installed yet (source item's numbers shown), missing = mapped but not in that game's params.");
sb.AppendLine(string.Join('\t', "ds3_id", "name", "kind", "slot",
    "ds3_req", "ds3_weight", "ds3_poise", "ds3_slots", "ds3_load",
    "ds2_id", "ds2_via", "ds2_req", "ds2_weight", "ds2_slots",
    "dsr_id", "dsr_via", "dsr_req", "dsr_weight", "dsr_poise", "dsr_slots", "dsr_load",
    "casts", "casts_atn10", "casts_atn30", "casts_atn99", "school", "icon", "dsr_installed"));

string Req(int[] r) => string.Join('/', r);
string Num(double v) => Math.Round(v, 3).ToString(CultureInfo.InvariantCulture);
int rowsOut = 0;

void Emit(string kind, string slot, int id, string name, int[] req, double weight, double poise, int slots, double load, int icon, string school = "")
{
    var cells = new List<string> { id.ToString(), name, kind, slot, Req(req), Num(weight), Num(poise), slots.ToString(), Num(load) };
    string mapKind = kind is "head" or "chest" or "hands" or "legs" ? "armor" : kind is "ring" or "spell" ? kind : "weapon";

    if (toDs2.TryGetValue((mapKind, id), out var d2) && Ds2Stats(mapKind, d2.Id) is { } s2)
        cells.AddRange([d2.Id.ToString(), d2.Via, Req(s2.Req), Num(s2.Weight), s2.Slots.ToString()]);
    else if (toDs2.TryGetValue((mapKind, id), out d2))
        cells.AddRange([d2.Id.ToString(), "missing", "", "", ""]);
    else cells.AddRange(["", "none", "", "", ""]);

    if (toDsr.TryGetValue((mapKind, id), out var d1) && DsrStats(mapKind, d1.Id) is { } s1)
        cells.AddRange([d1.Id.ToString(), d1.Via, Req(s1.Req), Num(s1.Weight), Num(s1.Poise), s1.Slots.ToString(), Num(s1.Load)]);
    else if (toDsr.TryGetValue((mapKind, id), out d1))
    {
        // GearPort's DSR port is not installed yet. Its rows copy the source item's requirements and weight
        // (GearPort DsrWeapons.cs, DsrFromDs2.cs), so show those: DS2's for Bonfire's DS2 rows, else DS3's.
        bool fromDs2 = bonfireRows.Contains(id);
        var src = fromDs2 && toDs2.TryGetValue((mapKind, id), out var s) && Ds2Stats(mapKind, s.Id) is { } st ? (st.Req, st.Weight, st.Slots) : (req, weight, slots);
        cells.AddRange([d1.Id.ToString(), "pending", Req(src.Item1), Num(src.Item2), "", src.Item3.ToString(), ""]);
    }
    else cells.AddRange(["", "none", "", "", "", "", ""]);

    var casts = kind == "spell" && spellCasts.TryGetValue(id, out var c) ? c : ["", "", "", ""];
    cells.AddRange(casts);
    bool installed = installedRows == null || !toDsr.TryGetValue((mapKind, id), out var di) || installedRows[mapKind].ContainsKey(di.Id);
    cells.AddRange([school, icon.ToString(), installed ? "1" : "0"]);
    sb.AppendLine(string.Join('\t', cells.Select(x => x.Replace('\t', ' '))));
    rowsOut++;
}

string? Ds3Name(string table, int id) =>
    ds3Names[table].GetValueOrDefault(id) is { Length: > 0 } n ? n : extraNames.GetValueOrDefault(id) is { Length: > 0 } e ? e : null;

foreach (var (id, w) in ds3Weapons.OrderBy(k => k.Key))
{
    if (id % 10000 != 0 || id < 1_000_000) continue;              // base rows only (infusions are +100s, fists < 1M)
    int cat = (int)P.Get(w, "weaponCategory");
    if (cat == 13) continue;                                       // ammo
    if (Ds3Name("weapon", id) is not { } name || name.StartsWith('[')) continue;
    string kind = P.Get(w, "enableMagic") != 0 ? "staff" : P.Get(w, "enableMiracle") != 0 ? "talisman" : P.Get(w, "enablePyromancy") != 0 ? "flame"
        : cat == 12 ? "shield" : cat is 10 or 11 ? "bow" : "weapon";
    Emit(kind, "hand", id, name,
        [(int)P.Get(w, "properStrength"), (int)P.Get(w, "properAgility"), (int)P.Get(w, "properMagic"), (int)P.Get(w, "properFaith"), (int)P.Get(w, "properLuck")],
        P.Get(w, "weight"), 0, 0, 0, (int)P.Get(w, "iconId"));
}
foreach (var (id, a) in ds3Armor.OrderBy(k => k.Key))
{
    if (id < 1_000_000) continue;                                 // DS1 leftovers and naked rows
    if (Ds3Name("armor", id) is not { } name || name.StartsWith('[')) continue;
    // A row with no equip flag (Man Serpent's Mask 59500000: no mesh, never set up) takes its protectorCategory (0 head .. 3 legs);
    // it fell through to "legs" before (2026-11-16).
    string slot = P.Get(a, "headEquip") != 0 ? "head" : P.Get(a, "bodyEquip") != 0 ? "chest" : P.Get(a, "armEquip") != 0 ? "hands"
        : P.Get(a, "legEquip") != 0 ? "legs" : ((int)P.Get(a, "protectorCategory")) switch { 0 => "head", 1 => "chest", 2 => "hands", _ => "legs" };
    Emit(slot, slot, id, name, [0, 0, 0, 0, 0], P.Get(a, "weight"), Math.Round((1 - P.Get(a, "toughnessDamageCutRate")) * 100, 1), 0, 0, (int)P.Get(a, "iconIdM"));
}
foreach (var (id, r) in ds3Rings.OrderBy(k => k.Key))
{
    if (Ds3Name("ring", id) is not { } name || name.StartsWith('[')) continue;
    double load = ds3SpEffect.TryGetValue((int)P.Get(r, "refId"), out var se) ? P.Get(se, "equipWeightChangeRate") : 0;
    Emit("ring", "ring", id, name, [0, 0, 0, 0, 0], P.Get(r, "weight"), 0, 0, load, (int)P.Get(r, "iconId"));
}
foreach (var (id, m) in ds3Magic.OrderBy(k => k.Key))
{
    if (Ds3Name("spell", id) is not { } name || name.StartsWith('[')) continue;
    Emit("spell", "spell", id, name, [0, 0, (int)P.Get(m, "requirementIntellect"), (int)P.Get(m, "requirementFaith"), (int)P.Get(m, "requirementLuck")],
        0, 0, Math.Max(1, (int)P.Get(m, "slotLength")), 0, ds3Goods.TryGetValue(id, out var gd) ? (int)P.Get(gd, "iconId") : -1,
        spellSchool.GetValueOrDefault(id) ?? SchoolOf((int)P.Get(m, "ezStateBehaviorType")));
}
Directory.CreateDirectory(outDir);
File.WriteAllText(Path.Combine(outDir, "gear.tsv"), sb.ToString());
Console.WriteLine($"gear.tsv: {rowsOut} rows");

// ---- weapons-ar.tsv: what attack rating needs, for DS3 (every infusion row) and DSR ----
var ar = new StringBuilder();
ar.AppendLine("# Attack-rating inputs. GENERATED. atk = base physical/magic/fire/lightning/dark; scale = STR/DEX/INT/FTH/LCK correction;");
ar.AppendLine("# graph = CalcCorrectGraph row per element (DSR: one row for all); reinforce = ReinforceParamWeapon base row; elem = DS3 AttackElementCorrectParam row.");
ar.AppendLine(string.Join('\t', "game", "row", "atk", "scale", "graph", "reinforce", "max_level", "elem"));
var ds3Reinf = ds3.Rows("ReinforceParamWeapon");
var dsrReinf = dsr.Rows("ReinforceParamWeapon");
int MaxLevel(Dictionary<int, PARAM.Row> reinf, int baseId) { int l = 0; while (l < 15 && reinf.ContainsKey(baseId + l + 1)) l++; return l; }
foreach (var (id, w) in ds3Weapons.OrderBy(k => k.Key))
{
    if (id < 1_000_000 || P.Get(w, "weaponCategory") == 13) continue;
    int rt = (int)P.Get(w, "reinforceTypeId");
    ar.AppendLine(string.Join('\t', "ds3", id,
        string.Join('/', Num(P.Get(w, "atkBasePhysics")), Num(P.Get(w, "atkBaseMagic")), Num(P.Get(w, "atkBaseFire")), Num(P.Get(w, "atkBaseThunder")), Num(P.Get(w, "atkBaseDark"))),
        string.Join('/', Num(P.Get(w, "correctStrength")), Num(P.Get(w, "correctAgility")), Num(P.Get(w, "corretMagic")), Num(P.Get(w, "corretFaith")), Num(P.Get(w, "correctLuck"))),
        string.Join('/', (int)P.Get(w, "correctType"), (int)P.Get(w, "correctType_Magic"), (int)P.Get(w, "correctType_Fire"), (int)P.Get(w, "correctType_Thunder"), (int)P.Get(w, "correctType_Dark")),
        rt, MaxLevel(ds3Reinf, rt), (int)P.Get(w, "attackElementCorrectId")));
}
foreach (var (id, w) in dsrWeapons.OrderBy(k => k.Key))
{
    if (P.Get(w, "weaponCategory") is 13 or 14) continue;
    int rt = (int)P.Get(w, "reinforceTypeId");
    int g = (int)P.Get(w, "correctType");
    ar.AppendLine(string.Join('\t', "dsr", id,
        string.Join('/', Num(P.Get(w, "attackBasePhysics")), Num(P.Get(w, "attackBaseMagic")), Num(P.Get(w, "attackBaseFire")), Num(P.Get(w, "attackBaseThunder")), "0"),
        string.Join('/', Num(P.Get(w, "correctStrength")), Num(P.Get(w, "correctAgility")), Num(P.Get(w, "correctMagic")), Num(P.Get(w, "correctFaith")), "0"),
        string.Join('/', g, g, g, g, g), rt, MaxLevel(dsrReinf, rt), 0));
}
File.WriteAllText(Path.Combine(outDir, "weapons-ar.tsv"), ar.ToString());

// ---- reinforce.tsv ----
var rf = new StringBuilder();
rf.AppendLine("# ReinforceParamWeapon rows (base row + level). GENERATED. atk = physical/magic/fire/lightning/dark rate; scale = STR/DEX/INT/FTH/LCK rate.");
rf.AppendLine(string.Join('\t', "game", "row", "atk", "scale"));
foreach (var (game, table) in new[] { ("ds3", ds3Reinf), ("dsr", dsrReinf) })
    foreach (var (id, r) in table.OrderBy(k => k.Key))
        rf.AppendLine(string.Join('\t', game, id,
            string.Join('/', Num(P.Get(r, "physicsAtkRate")), Num(P.Get(r, "magicAtkRate")), Num(P.Get(r, "fireAtkRate")), Num(P.Get(r, "thunderAtkRate")), Num(game == "ds3" ? P.Get(r, "darkAtkRate") : 1)),
            string.Join('/', Num(P.Get(r, "correctStrengthRate")), Num(P.Get(r, "correctAgilityRate")), Num(P.Get(r, "correctMagicRate")), Num(P.Get(r, "correctFaithRate")), Num(game == "ds3" ? P.Get(r, "correctLuckRate") : 1))));
File.WriteAllText(Path.Combine(outDir, "reinforce.tsv"), rf.ToString());

// ---- graphs.tsv ----
var gr = new StringBuilder();
gr.AppendLine("# CalcCorrectGraph rows. GENERATED. stat = stageMaxVal0-4, grow = stageMaxGrowVal0-4, adj = adjPt_maxGrowVal0-4.");
gr.AppendLine(string.Join('\t', "game", "row", "stat", "grow", "adj"));
foreach (var (game, pr) in new[] { ("ds3", ds3), ("dsr", dsr) })
    foreach (var (id, r) in pr.Rows("CalcCorrectGraph").OrderBy(k => k.Key))
        gr.AppendLine(string.Join('\t', game, id,
            string.Join('/', Enumerable.Range(0, 5).Select(i => Num(P.Get(r, $"stageMaxVal{i}")))),
            string.Join('/', Enumerable.Range(0, 5).Select(i => Num(P.Get(r, $"stageMaxGrowVal{i}")))),
            string.Join('/', Enumerable.Range(0, 5).Select(i => Num(P.Get(r, $"adjPt_maxGrowVal{i}"))))));
File.WriteAllText(Path.Combine(outDir, "graphs.tsv"), gr.ToString());

// ---- element-correct.tsv (DS3) ----
var ec = new StringBuilder();
ec.AppendLine("# DS3 AttackElementCorrectParam. GENERATED. Per element, which stats scale it: letters S D I F L.");
ec.AppendLine(string.Join('\t', "row", "physical", "magic", "fire", "lightning", "dark"));
foreach (var (id, r) in ds3.Rows("AttackElementCorrectParam").OrderBy(k => k.Key))
{
    string Flags(string el) => string.Concat(new[] { ("S", "Strength"), ("D", "Dexterity"), ("I", "Magic"), ("F", "Faith"), ("L", "Luck") }
        .Where(s => P.Get(r, $"is{s.Item2}Correct_by{el}") != 0).Select(s => s.Item1));
    ec.AppendLine(string.Join('\t', id, Flags("Physics"), Flags("Magic"), Flags("Fire"), Flags("Thunder"), Flags("Dark")));
}
File.WriteAllText(Path.Combine(outDir, "element-correct.tsv"), ec.ToString());

// ---- ds2-level-souls.tsv ----
var ls = new StringBuilder();
ls.AppendLine("# DS2 PlayerLevelUpSoulsParam. GENERATED. souls = cost of the level-up FROM this soul level to the next.");
ls.AppendLine("level\tsouls");
foreach (var (id, r) in ds2.Rows("PlayerLevelUpSoulsParam").OrderBy(k => k.Key))
    if (id < 900) ls.AppendLine($"{(int)P.Get(r, "soulLevelThreshold")}\t{(long)P.Get(r, "necessarySouls")}");
File.WriteAllText(Path.Combine(outDir, "ds2-level-souls.tsv"), ls.ToString());

Console.WriteLine($"wrote {outDir}");
return 0;

// ---- helpers ----
static string FindRepo()
{
    for (var d = new DirectoryInfo(Directory.GetCurrentDirectory()); d != null; d = d.Parent)
        if (File.Exists(Path.Combine(d.FullName, "DSCollection.slnx"))) return d.FullName;
    throw new DirectoryNotFoundException("run inside the DSCollection repo or pass --repo");
}

// DS3 Magic.ezStateBehaviorType, checked against the spell table's schools for the spells both have.
static string SchoolOf(int behavior) => behavior switch { 0 => "sorcery", 1 => "miracle", 2 => "pyromancy", _ => "" };

static string? FirstFile(params string[] paths) => paths.FirstOrDefault(File.Exists);

static IEnumerable<string[]> Lines(string path)
{
    if (!File.Exists(path)) yield break;
    foreach (var l in File.ReadLines(path))
        if (l.Length > 0 && l[0] != '#') yield return l.Split('\t');
}

static List<Dictionary<string, string>> Tsv(string path)
{
    var list = new List<Dictionary<string, string>>();
    if (!File.Exists(path)) { Console.WriteLine($"  (missing {path})"); return list; }
    string[]? header = null;
    foreach (var c in Lines(path))
    {
        if (header == null) { header = c; continue; }
        var row = new Dictionary<string, string>();
        for (int i = 0; i < header.Length && i < c.Length; i++) row[header[i]] = c[i];
        list.Add(row);
    }
    return list;
}

static int Int(Dictionary<string, string> r, string k) => r.TryGetValue(k, out var v) && int.TryParse(v, out int n) ? n : 0;

static Dictionary<int, string> RowNames(string path)
{
    var d = new Dictionary<int, string>();
    if (!File.Exists(path)) return d;
    using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
    foreach (var e in doc.RootElement.GetProperty("Entries").EnumerateArray())
        if (e.TryGetProperty("Entries", out var n) && n.GetArrayLength() > 0 && n[0].GetString() is { Length: > 0 } s)
            d.TryAdd(e.GetProperty("ID").GetInt32(), s.Trim());
    return d;
}

/// <summary>One game's params by file name, with the repo's paramdefs applied (matched on type and row size).</summary>
sealed class Params
{
    readonly Dictionary<string, PARAM> _p = new(StringComparer.OrdinalIgnoreCase);
    public int Count => _p.Count;

    public static Params Load(IEnumerable<BinderFile> files, string defDir)
    {
        var defs = Directory.GetFiles(defDir, "*.xml").Select(f => PARAMDEF.XmlDeserialize(f)).ToList();
        var ps = new Params();
        foreach (var f in files)
        {
            if (!f.Name.EndsWith(".param", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var p = PARAM.Read(f.Bytes);
                var def = defs.FirstOrDefault(d => d.ParamType == p.ParamType && d.GetRowSize() == p.DetectedSize);
                if (def == null) continue;
                p.ApplyParamdef(def);
                ps._p[Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'))] = p;
            }
            catch (Exception) { /* a layout we have no def for */ }
        }
        return ps;
    }

    public Dictionary<int, PARAM.Row> Rows(string name)
    {
        var d = new Dictionary<int, PARAM.Row>();
        if (!_p.TryGetValue(name, out var p)) { Console.WriteLine($"  (no {name})"); return d; }
        foreach (var r in p.Rows) d.TryAdd(r.ID, r);
        return d;
    }
}

static class P
{
    public static double Get(PARAM.Row r, string field) =>
        r.Cells.FirstOrDefault(c => c.Def.InternalName == field)?.Value is { } v && v is not byte[] ? Convert.ToDouble(v) : 0;
}
