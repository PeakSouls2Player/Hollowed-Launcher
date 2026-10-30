using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using SoulsFormats;

// NpcShops dump <dsr|ds2|ds3> <params file> <paramdef dir or bnd> <smithbox PARAM dir> <out.tsv>
// Writes every ShopLineupParam row: id, Smithbox's row name, each field, and the sold item's own price (DSR/DS3
// EquipParam price: DS3 saleValue / goods shopId, DSR basicPrice; DS2 ItemParam price), used where a row's value is -1.
// DSR: GameParam.parambnd.dcx + the install's paramdef.paramdefbnd.dcx. DS2: the install's enc_regulation.bnd.dcx
// (decrypted in memory; AES-CTR as Echoes of Lordran's Ds2RegulationCipher) + Smithbox's DS2S defs. DS3: Data0.bdt
// + Smithbox's DS3 defs. Read-only. [item text]: the game's item names (DSR item.msgbnd.dcx, DS2 menu	extnglish, DS3
// item_dlc2.msgbnd.dcx) as a last column, for matching rows to the wikis' wares tables; never committed.
if (args.Length < 6 || args[0] != "dump")
{
    Console.Error.WriteLine("usage: NpcShops dump <dsr|ds2|ds3> <params> <paramdefs> <smithbox PARAM dir> <out.tsv>");
    return 1;
}
string game = args[1], source = args[2], defs = args[3], smithbox = args[4], outPath = args[5];
var text = args.Length > 6 ? (game switch { "dsr" => DSCollection.Core.Lore.GameText.ReadDsr(args[6]), "ds2" => DSCollection.Core.Lore.GameText.ReadDs2(args[6]), _ => DSCollection.Core.Lore.GameText.ReadDs3(args[6]) }) : [];
// Keyed by the row's equipType (0 weapon, 1 armor, 2 ring, 3 goods or spell; DS2: 0, by item id) and the id.
var itemNames = new Dictionary<(int, int), string>();
var itemCats = new Dictionary<(int, int), string>();
foreach (var e in text)
    foreach (int id in e.Ids.Append(e.Id))
    {
        var key = (game == "ds2" ? 0 : e.Category switch { DSCollection.Core.Model.ItemCategory.Weapon or DSCollection.Core.Model.ItemCategory.Ammo => 0, DSCollection.Core.Model.ItemCategory.Armor => 1, DSCollection.Core.Model.ItemCategory.Ring => 2, _ => 3 }, id);
        itemNames.TryAdd(key, e.Name);
        itemCats.TryAdd(key, e.Category.ToString());
    }
var inv = CultureInfo.InvariantCulture;

IBinder bnd = game switch
{
    "ds3" => SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(source),
    "ds2" => BND4.Read(Ds2Decrypt(File.ReadAllBytes(source))),
    _ => BND3.Read(source),
};
var defsByType = new Dictionary<string, PARAMDEF>();
if (File.Exists(defs))
    foreach (var f in BND3.Read(defs).Files) { var d = PARAMDEF.Read(f.Bytes); defsByType[d.ParamType] = d; }
else
    foreach (var p in Directory.GetFiles(defs, "*.xml")) { var d = PARAMDEF.XmlDeserialize(p); defsByType[d.ParamType] = d; }

PARAM? Load(string name)
{
    var file = bnd.Files.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')).Equals(name, StringComparison.OrdinalIgnoreCase));
    if (file == null) return null;
    var p = PARAM.Read(file.Bytes);
    if (!defsByType.TryGetValue(p.ParamType, out var def)) { Console.Error.WriteLine($"no def for {p.ParamType}"); return null; }
    if (!p.ApplyParamdefCarefully(def)) p.ApplyParamdef(def);
    return p;
}

string smithGame = game switch { "dsr" => "DS1R", "ds2" => "DS2S", _ => "DS3" };
var names = new Dictionary<int, string>();
string namesPath = Path.Combine(smithbox, smithGame, "Param Row Names", "English", "ShopLineupParam.json");
if (File.Exists(namesPath))
    foreach (var e in JsonDocument.Parse(File.ReadAllText(namesPath)).RootElement.GetProperty("Entries").EnumerateArray())
        names.TryAdd(e.GetProperty("ID").GetInt32(), e.GetProperty("Entries").EnumerateArray().FirstOrDefault().GetString() ?? "");

var shop = Load("ShopLineupParam") ?? throw new InvalidDataException("no ShopLineupParam");
// The sold item's own price, by equipType (DSR/DS3: 0 weapon, 1 protector, 2 accessory, 3 goods, 4 magic) or DS2 item id.
var prices = new Dictionary<(int, int), int>();
if (game == "ds2")
{
    if (Load("ItemParam") is { } items)
        foreach (var r in items.Rows) prices[(0, r.ID)] = Convert.ToInt32(r["price"].Value);
}
else
{
    foreach (var (type, param) in new[] { (0, "EquipParamWeapon"), (1, "EquipParamProtector"), (2, "EquipParamAccessory"), (3, "EquipParamGoods") })
        if (Load(param) is { } p)
            foreach (var r in p.Rows)
            {
                // DS3's shop price: saleValue (weapons, armor, rings), shopId (goods: a price despite its name). DSR: basicPrice.
                string field = game == "ds3" ? (type == 3 ? "shopId" : "saleValue") : "basicPrice";
                if (r.Cells.FirstOrDefault(c => c.Def.InternalName == field) is { } c) prices[(type, r.ID)] = Convert.ToInt32(c.Value);
            }
}

// A trade's cost (DSR/DS3 mtrlId): EquipMtrlSetParam's first material (goods id) and how many.
var mtrl = new Dictionary<int, (int Item, int Count)>();
if (game != "ds2" && Load("EquipMtrlSetParam") is { } sets)
    foreach (var r in sets.Rows) mtrl[r.ID] = (Convert.ToInt32(r["materialId01"].Value), Convert.ToInt32(r["itemNum01"].Value));

using var w = new StreamWriter(outPath);
var fields = shop.AppliedParamdef.Fields.Where(f => !f.InternalType.StartsWith("dummy") && f.DisplayType != PARAMDEF.DefType.dummy8).Select(f => f.InternalName).ToList();
w.WriteLine(string.Join('\t', new[] { "row", "name" }.Concat(fields).Append("item_price").Append("item_name").Append("mtrl_item").Append("mtrl_count").Append("mtrl_name").Append("item_cat")));
foreach (var r in shop.Rows)
{
    var values = fields.Select(f => Convert.ToString(r[f].Value, inv) ?? "");
    var cost = game != "ds2" && Convert.ToInt32(r["mtrlId"].Value) is int m && m > 0 && mtrl.TryGetValue(m, out var c) ? c : (Item: -1, Count: 0);
    int price = -1;
    if (game == "ds2") prices.TryGetValue((0, Convert.ToInt32(r["saleItem"].Value)), out price);
    else prices.TryGetValue((Convert.ToInt32(r["equipType"].Value), Convert.ToInt32(r["equipId"].Value)), out price);
    w.WriteLine(string.Join('\t', new[] { r.ID.ToString(inv), names.GetValueOrDefault(r.ID, "") }.Concat(values).Append(price.ToString(inv)).Append(itemNames.GetValueOrDefault(game == "ds2" ? (0, Convert.ToInt32(r["saleItem"].Value)) : (Convert.ToInt32(r["equipType"].Value), Convert.ToInt32(r["equipId"].Value)), ""))
        .Append(cost.Item.ToString(inv)).Append(cost.Count.ToString(inv)).Append(itemNames.GetValueOrDefault((3, cost.Item), ""))
        .Append(itemCats.GetValueOrDefault(game == "ds2" ? (0, Convert.ToInt32(r["saleItem"].Value)) : (Convert.ToInt32(r["equipType"].Value), Convert.ToInt32(r["equipId"].Value)), ""))));
}
Console.WriteLine($"{game}: {shop.Rows.Count} rows -> {outPath}");
return 0;

// DS2 SotFS enc_regulation.bnd.dcx: 16-byte IV, 16-byte tag, then AES-128-CTR (counter 0x80, IV[0..11], BE u32 from 1).
static byte[] Ds2Decrypt(byte[] file)
{
    var key = Convert.FromHexString("40178130DF0A94543309E171ECBF254C");
    var counter = new byte[16];
    counter[0] = 0x80;
    file.AsSpan(0, 11).CopyTo(counter.AsSpan(1));
    counter[15] = 1;
    using var aes = Aes.Create();
    aes.Key = key;
    var data = file.AsSpan(32);
    var result = new byte[data.Length];
    var keystream = new byte[16];
    for (int offset = 0; offset < data.Length; offset += 16)
    {
        aes.EncryptEcb(counter, keystream, PaddingMode.None);
        int n = Math.Min(16, data.Length - offset);
        for (int i = 0; i < n; i++) result[offset + i] = (byte)(data[offset + i] ^ keystream[i]);
        for (int i = 15; i >= 12 && ++counter[i] == 0; i--) { }
    }
    return result;
}
