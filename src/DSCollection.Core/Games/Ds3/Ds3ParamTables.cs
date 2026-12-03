using SoulsFormats;

namespace DSCollection.Core.Games.Ds3;

/// <summary>
/// Durability and sort ids by param row, read from a DS3 regulation (Data0.bdt) with the DS3 paramdefs: EquipParamWeapon /
/// EquipParamProtector "durability" (the value an unworn item holds in its gaitem; "durabilityMax" when durability is 0) and
/// the sortId of weapons, armour, goods and rings.
/// <para>run 22 (2026-11-15, Michael: "what is the icon that's over every item"): the DS3 writer was given no durability
/// table by the launcher's save write, so every weapon and armour piece it added got durability 1 (FallbackDurability) and DS3
/// drew its "about to break" crack over each of them in the inventory. <see cref="Default"/> is now what the writer uses
/// when its options carry no table: the Collection's DS3 build (Bonfire Collection's Data0.bdt, which holds the ported rows),
/// else the installed game's Data0.bdt.</para>
/// </summary>
public sealed class Ds3ParamTables
{
    public required IReadOnlyDictionary<int, int> Durability { get; init; }
    public required IReadOnlyDictionary<int, int> SortIds { get; init; }

    /// <summary>The regulations tried by <see cref="Default"/>, in order.</summary>
    /// <summary>The Collection's DS3 build on the dev PC.</summary>
    public const string DevRegulation = @"C:\Modding\BonfireCollection\data\ds3-build\Data0.bdt";

    public static string[] DefaultRegulations =>
    [
        // The shipped packages' regulation (the last package that has one wins, as in me3's load order).
        .. (IEnumerable<string>?)Launch.BundledMods.Ds3Packages?.Reverse().Select(p => Path.Combine(p, "Data0.bdt")) ?? [],
        DevRegulation,
        @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS III\Game\Data0.bdt",
    ];

    static readonly Lazy<Ds3ParamTables?> _default = new(() =>
    {
        string? defs = FindUp(Path.Combine("data", "ref", "paramdefs", "DS3"), "EquipParamWeapon.xml");
        foreach (var reg in DefaultRegulations)
            if (Load(reg, defs) is { } t) return t;
        return null;
    });

    /// <summary>The tables of the first <see cref="DefaultRegulations"/> entry that reads, or null (read once per process).</summary>
    public static Ds3ParamTables? Default => _default.Value;

    /// <summary>Reads the tables, or null when the regulation or the paramdefs are missing or unreadable.</summary>
    public static Ds3ParamTables? Load(string? regulation, string? paramdefDir)
    {
        if (regulation == null || paramdefDir == null || !File.Exists(regulation)) return null;
        try
        {
            var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regulation);
            PARAM? Read(string name)
            {
                var file = reg.Files.FirstOrDefault(f => f.Name.EndsWith("\\" + name + ".param", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith("/" + name + ".param", StringComparison.OrdinalIgnoreCase));
                string def = Path.Combine(paramdefDir, name + ".xml");
                if (file == null || !File.Exists(def)) return null;
                var p = PARAM.Read(file.Bytes);
                p.ApplyParamdef(PARAMDEF.XmlDeserialize(def));
                return p;
            }
            static PARAM.Cell? Field(PARAM.Row r, string name) => r.Cells.FirstOrDefault(c => c.Def.InternalName == name);
            var dur = new Dictionary<int, int>(); var sort = new Dictionary<int, int>();
            void Take(PARAM? p, bool durability)
            {
                if (p == null) return;
                foreach (var r in p.Rows)
                {
                    if (Field(r, "sortId") is { } sc) sort.TryAdd(r.ID, Convert.ToInt32(sc.Value));
                    if (!durability) continue;
                    int d = Field(r, "durability") is { } dc ? Convert.ToInt32(dc.Value) : 0;
                    if (d <= 0 && Field(r, "durabilityMax") is { } mc) d = Convert.ToInt32(mc.Value);
                    if (d > 0) dur.TryAdd(r.ID, d);
                }
            }
            Take(Read("EquipParamWeapon"), true);
            Take(Read("EquipParamProtector"), true);
            Take(Read("EquipParamGoods"), false);
            Take(Read("EquipParamAccessory"), false);
            return dur.Count == 0 && sort.Count == 0 ? null : new Ds3ParamTables { Durability = dur, SortIds = sort };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException or FormatException or OverflowException or InvalidCastException)
        { return null; }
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
