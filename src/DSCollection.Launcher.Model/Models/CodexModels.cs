using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Models;

/// <summary>How a Codex model stands: caught mid-attack (enemies) or at rest (NPCs).</summary>
public enum CodexPose { Action, Idle }

/// <summary>
/// One row of data/codex/models.tsv: the model shown on a wiki page about an enemy or NPC. <paramref name="Chr"/> is a
/// creature model (cXXXX), or null for an armoured human drawn in the gear of CharaInitParam row <paramref name="CharaInit"/>.
/// </summary>
public sealed record CodexModelEntry(Game Game, string Title, string? Chr, CodexPose Pose, int? CharaInit, string Note);

/// <summary>
/// data/codex/models.tsv: which model each enemy or NPC page of the Codex's wiki shows (game, title, chr, pose,
/// chara_init, note). Titles are matched without case, punctuation or the game suffix.
/// </summary>
public sealed class CodexModels
{
    readonly Dictionary<(Game, string), CodexModelEntry> _rows = new();

    public CodexModels(string? tablePath)
    {
        if (tablePath == null || !File.Exists(tablePath)) return;
        foreach (var line in File.ReadLines(tablePath).Skip(1))
        {
            var f = line.Split('\t');
            if (f.Length < 5 || f[0].StartsWith('#')) continue;
            Game? game = f[0] switch { "dsr" => Game.Dsr, "ds2" => Game.Ds2, "ds3" => Game.Ds3, _ => null };
            if (game == null) continue;
            string chr = f[2].Trim();
            var entry = new CodexModelEntry(game.Value, f[1].Trim(), chr.StartsWith('c') ? chr : null,
                f[3].Trim() == "idle" ? CodexPose.Idle : CodexPose.Action,
                int.TryParse(f[4].Trim(), out int init) ? init : null, f.Length > 5 ? f[5].Trim() : "");
            if (entry.Chr == null && entry.CharaInit == null) continue;
            _rows.TryAdd((game.Value, Key(entry.Title)), entry);
        }
    }

    public int Count => _rows.Count;

    public IEnumerable<CodexModelEntry> All => _rows.Values;

    /// <summary>The page's model: in its own game, or in any game when the page names none (DS3 first).</summary>
    public CodexModelEntry? Find(string title, Game? game)
    {
        string key = Key(title);
        foreach (var g in game is { } only ? [only] : new[] { Game.Ds3, Game.Ds2, Game.Dsr })
            if (_rows.TryGetValue((g, key), out var e)) return e;
        return null;
    }

    /// <summary>Lower case, letters, digits and single spaces: "Lautrec's Comrade, Warrior" = "lautrecs comrade warrior".</summary>
    public static string Key(string title)
    {
        var chars = title.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray();
        return string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}

/// <summary>
/// An NPC's gear from CharaInitParam (the row a map's enemy entry points at): DS3's regulation or DSR's GameParam.
/// Ids are the game's own item rows: weapons without their upgrade level, -1 slots as null.
/// </summary>
public sealed class CharaInitGear
{
    readonly Dictionary<int, PARAM.Row> _rows;

    CharaInitGear(PARAM param) => _rows = param.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First());

    /// <summary>The row's gear, or null when the row is missing.</summary>
    public HumanFigure? Figure(int row, string name)
    {
        if (!_rows.TryGetValue(row, out var r)) return null;
        int? Cell(string field, bool weapon)
        {
            var cell = r.Cells.FirstOrDefault(c => c.Def.InternalName == field);
            if (cell == null) return null;
            int v = Convert.ToInt32(cell.Value);
            if (v <= 0) return null;
            // Weapon rows carry their upgrade in the last two digits (DSR also its infusion in the hundreds).
            return weapon ? v - v % 100 : v;
        }
        // DSR's paramdef spells the chest slot equip_Armer: read as equip_Armor, every DSR NPC stood bare-chested.
        return new HumanFigure(name, Cell("equip_Helm", false), Cell("equip_Armor", false) ?? Cell("equip_Armer", false), Cell("equip_Gaunt", false), Cell("equip_Leg", false),
            Cell("equip_Wep_Right", true), Cell("equip_Wep_Left", true));
    }

    /// <summary>DS3: CharaInitParam from a regulation (Data0.bdt), laid out by data/ref/paramdefs/DS3/CharaInitParam.xml.</summary>
    public static CharaInitGear? FromDs3Regulation(string regulation, string paramdefDir)
    {
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regulation);
        var file = reg.Files.FirstOrDefault(f => f.Name.EndsWith("CharaInitParam.param", StringComparison.OrdinalIgnoreCase));
        string def = Path.Combine(paramdefDir, "CharaInitParam.xml");
        if (file == null || !File.Exists(def)) return null;
        var p = PARAM.Read(file.Bytes);
        p.ApplyParamdef(PARAMDEF.XmlDeserialize(def));
        return new CharaInitGear(p);
    }

    /// <summary>DSR: CharaInitParam from the install (param\GameParam\GameParam.parambnd.dcx, paramdef\paramdef.paramdefbnd.dcx).</summary>
    public static CharaInitGear? FromDsrInstall(string gameParam, string paramdefBnd)
    {
        if (!File.Exists(gameParam) || !File.Exists(paramdefBnd)) return null;
        var def = BND3.Read(paramdefBnd).Files.Select(f => PARAMDEF.Read(f.Bytes)).FirstOrDefault(d => d.ParamType == "CHARACTER_INIT_PARAM");
        var file = BND3.Read(gameParam).Files.FirstOrDefault(f => f.Name.EndsWith("CharaInitParam.param", StringComparison.OrdinalIgnoreCase));
        if (def == null || file == null) return null;
        var p = PARAM.Read(file.Bytes);
        p.ApplyParamdef(def);
        return new CharaInitGear(p);
    }
}
