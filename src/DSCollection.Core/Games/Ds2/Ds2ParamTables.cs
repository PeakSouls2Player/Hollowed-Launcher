using SoulsFormats;

namespace DSCollection.Core.Games.Ds2;

/// <summary>
/// Durability by ItemParam id (the id an inventory record stores), read from an unencrypted DS2 regulation (the Collection's
/// pack, enc_regulation.bnd.dcx: AES-CWC encrypted, see <see cref="Plain"/>; a plain DCX'd or bare BND4 reads too) with data/ref/paramdefs/DS2S: ItemParam links each item to its WeaponParam /
/// ArmorParam / RingParam row, whose f32 "durability" is the full value.
/// <para>run 22 (2026-11-15): the DS2 writer gave a weapon, armour piece or ring that no slot of the file held a placeholder
/// 30 (more than some items' maximum, far less than others'). <see cref="Default"/> is what it uses now when its options carry
/// no table: the Collection's DS2 pack (vanilla DS2 + the ported rows).</para>
/// </summary>
public sealed class Ds2ParamTables
{
    public required IReadOnlyDictionary<int, float> Durability { get; init; }

    /// <summary>
    /// Each weapon's and armour piece's own part model number by ItemParam id: WeaponParam.weaponModelId (wp_/sd_XXXX_m),
    /// ArmorParam.modelId (hd_/bd_/am_/lg_XXXX_m), shields told by weaponCategory 3 (their numbers are shared with weapons), with the armour slot from the ArmorParam row's last digit. The regulation's
    /// own rows, so the Collection's ports (DS1 gear: Eastern Leggings 24028103 is lg_4028, Dragon Greatsword 7354000 is
    /// wp_6354; DS3 gear: Storyteller's Staff 9145000 is wp_7945) carry the models the game loads.
    /// </summary>
    public IReadOnlyDictionary<int, Ds2ItemModel> Models { get; init; } = new Dictionary<int, Ds2ItemModel>();

    /// <summary>The regulations tried by <see cref="Default"/>, in order.</summary>
    public static string[] DefaultRegulations =>
    [
        // The shipped pack (mods\ds2\pack) when there is one: a player's PC has no C:\Modding.
        .. Launch.BundledMods.Ds2Pack is { } shipped ? [Path.Combine(shipped, "title", "enc_regulation.bnd.dcx")] : Array.Empty<string>(),
        DevRegulation,
    ];

    /// <summary>The Collection's DS2 pack on the dev PC.</summary>
    public const string DevRegulation = @"C:\Modding\Ds2Collection\pack\title\enc_regulation.bnd.dcx";

    static readonly Lazy<Ds2ParamTables?> _default = new(() =>
    {
        string? defs = FindUp(Path.Combine("data", "ref", "paramdefs", "DS2S"), "ITEM_PARAM.xml");
        foreach (var reg in DefaultRegulations)
            if (Load(reg, defs) is { } t) return t;
        return null;
    });

    /// <summary>The table of the first <see cref="DefaultRegulations"/> entry that reads, or null (read once per process).</summary>
    public static Ds2ParamTables? Default => _default.Value;

    /// <summary>Reads the table, or null when the regulation or the paramdefs are missing or unreadable.</summary>
    public static Ds2ParamTables? Load(string? regulation, string? paramdefDir) => Load(regulation, paramdefDir, out _);

    /// <summary><see cref="Load(string?, string?)"/>, saying why it read nothing.</summary>
    public static Ds2ParamTables? Load(string? regulation, string? paramdefDir, out string? why)
    {
        why = null;
        if (regulation == null || !File.Exists(regulation)) { why = $"no regulation {regulation}"; return null; }
        if (paramdefDir == null || !Directory.Exists(paramdefDir)) { why = $"no paramdefs {paramdefDir}"; return null; }
        try
        {
            var defs = Directory.GetFiles(paramdefDir, "*.xml").Select(p => PARAMDEF.XmlDeserialize(p)).ToDictionary(d => d.ParamType, d => d);
            var reg = BND4.Read(Plain(File.ReadAllBytes(regulation)));
            var miss = new List<string>();
            Dictionary<int, PARAM.Row> Rows(string name)
            {
                var into = new Dictionary<int, PARAM.Row>();
                var file = reg.Files.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')).Equals(name, StringComparison.OrdinalIgnoreCase));
                if (file == null) return into;
                var p = PARAM.Read(file.Bytes);
                if (!defs.TryGetValue(p.ParamType, out var def)) { miss.Add($"{name}: type {p.ParamType} has no paramdef ({string.Join(",", defs.Keys)})"); return into; }
                if (!p.ApplyParamdefCarefully(def)) { miss.Add($"{name}: {p.ParamType} paramdef does not fit (row size {p.DetectedSize})"); return into; }
                foreach (var row in p.Rows) into.TryAdd(row.ID, row);
                return into;
            }
            static double Num(PARAM.Row row, string field) =>
                row.Cells.FirstOrDefault(c => c.Def.InternalName == field)?.Value is { } v ? Convert.ToDouble(v) : -1;
            var items = Rows("ItemParam");
            var links = new[] { ("weaponParamId", Rows("WeaponParam")), ("armorParamId", Rows("ArmorParam")), ("ringParamId", Rows("RingParam")) };
            var dur = new Dictionary<int, float>();
            foreach (var (id, item) in items)
                foreach (var (field, rows) in links)
                    if ((int)Num(item, field) is int link and >= 0 && rows.TryGetValue(link, out var target) && Num(target, "durability") is var d and > 0 and < 10000)
                    { dur[id] = (float)d; break; }
            var models = new Dictionary<int, Ds2ItemModel>();
            var weapons = links[0].Item2;
            var armor = links[1].Item2;
            foreach (var (id, item) in items)
            {
                if ((int)Num(item, "weaponParamId") is int w and >= 0 && weapons.TryGetValue(w, out var weapon) && (int)Num(weapon, "weaponModelId") is var wm and > 0)
                    models[id] = new Ds2ItemModel(wm, (int)Num(weapon, "weaponCategory") == 3 ? Ds2ItemModel.Shield : Ds2ItemModel.Held);
                else if ((int)Num(item, "armorParamId") is int a and >= 0 && armor.TryGetValue(a, out var piece) && (int)Num(piece, "modelId") is var am and > 0)
                    models[id] = new Ds2ItemModel(am, Ds2ItemModel.SlotOfArmorRow(a));
            }
            if (dur.Count == 0) { why = $"no durability read: {items.Count} ItemParam rows, {string.Join(", ", links.Select(l => $"{l.Item1} {l.Item2.Count}"))}; {string.Join("; ", miss)}"; return null; }
            return new Ds2ParamTables { Durability = dur, Models = models };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException or FormatException or OverflowException or InvalidCastException or NotSupportedException or ArgumentException or KeyNotFoundException)
        { why = $"{ex.GetType().Name}: {ex.Message}"; return null; }
    }

    /// <summary>
    /// A regulation's DCX'd BND4: as is when it already starts "DCX" / "BND4", else DS2 SOTFS's enc_regulation layout (16-byte
    /// IV, 16-byte tag, then AES-128 counter-mode ciphertext; counter block = 0x80, IV bytes 0..10, 32-bit big-endian counter
    /// from 1). Same cipher as data/items/standard/tools/Ds2RegulationCipher.cs (key from Smithbox's Keys.DS2_REGULATION_KEY);
    /// decrypt only, the tag is not checked.
    /// </summary>
    public static byte[] Plain(byte[] file)
    {
        if (file.AsSpan().StartsWith("DCX\0"u8) || file.AsSpan().StartsWith("BND4"u8)) return file;
        var key = Convert.FromHexString("40178130DF0A94543309E171ECBF254C");
        var counter = new byte[16];
        counter[0] = 0x80;
        file.AsSpan(0, 11).CopyTo(counter.AsSpan(1));
        counter[15] = 1;
        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = key;
        var data = file.AsSpan(32);
        var result = new byte[data.Length];
        var keystream = new byte[16];
        for (int offset = 0; offset < data.Length; offset += 16)
        {
            aes.EncryptEcb(counter, keystream, System.Security.Cryptography.PaddingMode.None);
            int n = Math.Min(16, data.Length - offset);
            for (int i = 0; i < n; i++) result[offset + i] = (byte)(data[offset + i] ^ keystream[i]);
            for (int i = 15; i >= 12 && ++counter[i] == 0; i--) { }
        }
        return result;
    }

    // the first data\ref\paramdefs\<game> upwards that holds the defs needed (a build output may carry a partial copy)
    static string? FindUp(string relative, string mustHold)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
            {
                var p = Path.Combine(d.FullName, relative);
                if (File.Exists(Path.Combine(p, mustHold))) return p;
            }
        return null;
    }
}

/// <summary>
/// A DS2 item's own part: its model number and armour slot ("head", "chest", "hands", "legs"), <see cref="Held"/> for weapons
/// (and shields where the source does not tell them apart), <see cref="Shield"/> for shields.
/// </summary>
public readonly record struct Ds2ItemModel(int Model, string Slot)
{
    public const string Held = "-";
    public const string Shield = "shield";

    /// <summary>A weapon or shield (parts\weapon, parts\shield), not armour.</summary>
    public bool IsHeld => Slot is Held or Shield;

    /// <summary>An ArmorParam row's slot by its last digit (0 head, 1 chest, 2 hands, else legs), as data/codex/ds2-item-models.tsv has it.</summary>
    public static string SlotOfArmorRow(int row) => (row % 10) switch { 0 => "head", 1 => "chest", 2 => "hands", _ => "legs" };
}
