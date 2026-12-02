using System.Text.Json;
using SoulsFormats;

namespace GearPort;

/// <summary>A game's gameplay params with Smithbox paramdefs applied and Smithbox's community row names.</summary>
public sealed class GameParams
{
    public string Game { get; }
    public Dictionary<string, PARAM> Params { get; } = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Dictionary<int, string>> rowNames = new(StringComparer.OrdinalIgnoreCase);

    GameParams(string game) => Game = game;

    public PARAM this[string name] => Params[name];

    /// <summary>DS3: Data0.bdt (encrypted regulation, vanilla or the Bonfire Collection build: its own rows sit at 40M+/56M+/80M+).</summary>
    public static GameParams LoadDs3(string data0Bdt, string smithboxParamDir) =>
        Load("DS3", SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(data0Bdt).Files, smithboxParamDir);

    /// <summary>DS2 SotFS: a decrypted regulation BND4 (enc_regulation.bnd.dcx after decryption, e.g. Echoes' regulation-loaded.bnd).</summary>
    public static GameParams LoadDs2(string regulationBnd, string smithboxParamDir) =>
        Load("DS2S", BND4.Read(regulationBnd).Files, smithboxParamDir);

    public static GameParams LoadDs2(BND4 regulation, string smithboxParamDir) => Load("DS2S", regulation.Files, smithboxParamDir);

    /// <summary>DS1R: param\GameParam\GameParam.parambnd.dcx.</summary>
    public static GameParams LoadDsr(string gameParamBnd, string smithboxParamDir) =>
        Load("DS1R", BND3.Read(gameParamBnd).Files, smithboxParamDir);

    static GameParams Load(string game, IEnumerable<BinderFile> files, string smithboxParamDir)
    {
        var gp = new GameParams(game);
        var defs = Directory.GetFiles(Path.Combine(smithboxParamDir, game, "Defs"), "*.xml").Select(p => PARAMDEF.XmlDeserialize(p)).ToList();
        foreach (var f in files)
        {
            if (!f.Name.EndsWith(".param", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var p = PARAM.Read(f.Bytes);
                // Smithbox defs carry data version 0, so match on type and row size instead of ApplyParamdefCarefully
                var def = defs.FirstOrDefault(d => d.ParamType == p.ParamType && d.GetRowSize() == p.DetectedSize);
                if (def == null && p.ApplyParamdefCarefully(defs)) gp.Params[Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'))] = p;
                else if (def != null) { p.ApplyParamdef(def); gp.Params[Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'))] = p; }
            }
            catch { /* unreadable or unknown layout: left out */ }
        }
        string names = Path.Combine(smithboxParamDir, game, "Param Row Names", "English");
        if (Directory.Exists(names))
            foreach (string file in Directory.GetFiles(names, "*.json"))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var d = new Dictionary<int, string>();
                foreach (var e in doc.RootElement.GetProperty("Entries").EnumerateArray())
                    if (e.GetProperty("Entries") is { } t && t.GetArrayLength() > 0) d[e.GetProperty("ID").GetInt32()] = t[0].GetString()!.Trim();
                gp.rowNames[Path.GetFileNameWithoutExtension(file)] = d;
            }
        return gp;
    }

    public string RowName(string param, int id) => rowNames.TryGetValue(param, out var n) && n.TryGetValue(id, out var s) ? s : "";
}

public static class Cells
{
    // Row[name] throws on a missing field in some SoulsFormats builds (First, not FirstOrDefault)
    static PARAM.Cell? Cell(PARAM.Row r, string field) => r.Cells.FirstOrDefault(c => c.Def.InternalName == field);
    public static double Get(PARAM.Row r, string field) => Cell(r, field) is { } c ? Convert.ToDouble(c.Value) : 0;
    public static int I(PARAM.Row r, string field) => Cell(r, field) is { } c ? Convert.ToInt32(c.Value) : 0;
    public static bool Has(PARAM.Row r, string field) => Cell(r, field) != null;

    /// <summary>Sets a cell from a double. Every arm is boxed as its own type: without the (object) casts the switch
    /// expression's common type is float, which stored every integer through float (exact only below 2^24, so e.g. an
    /// attackAnim 31011621 became 31011620).</summary>
    public static void Set(PARAM.Row r, string field, double v)
    {
        var c = Cell(r, field) ?? throw new KeyNotFoundException(field);
        c.Value = c.Def.DisplayType switch
        {
            PARAMDEF.DefType.s8 => (object)(sbyte)Math.Clamp(Math.Round(v), sbyte.MinValue, sbyte.MaxValue),
            PARAMDEF.DefType.u8 or PARAMDEF.DefType.dummy8 => (object)(byte)Math.Clamp(Math.Round(v), 0, byte.MaxValue),
            PARAMDEF.DefType.s16 => (object)(short)Math.Clamp(Math.Round(v), short.MinValue, short.MaxValue),
            PARAMDEF.DefType.u16 => (object)(ushort)Math.Clamp(Math.Round(v), 0, ushort.MaxValue),
            PARAMDEF.DefType.s32 => (object)(int)Math.Clamp(Math.Round(v), int.MinValue, int.MaxValue),
            PARAMDEF.DefType.u32 => (object)(uint)Math.Clamp(Math.Round(v), 0, uint.MaxValue),
            PARAMDEF.DefType.f32 or PARAMDEF.DefType.angle32 => (object)(float)v,
            _ => throw new NotSupportedException($"{field}: {c.Def.DisplayType}"),
        };
    }

    /// <summary>A new row with every cell copied from <paramref name="template"/>.</summary>
    public static PARAM.Row Clone(PARAM param, PARAM.Row template, int id, string name)
    {
        var row = new PARAM.Row(id, name, param.AppliedParamdef);
        foreach (var c in row.Cells) c.Value = template[c.Def.InternalName]!.Value;
        return row;
    }
}
