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

    /// <summary>
    /// Lower case, letters, digits and single spaces: "Lautrec's Comrade, Warrior" = "lautrecs comrade warrior". "&amp;"
    /// reads "and" and DSR's shortened "Ctlyst." "catalyst", so the wiki's "Red &amp; White Round Shield" and "Tin
    /// Crystallization Catalyst" meet the game's own names.
    /// </summary>
    public static string Key(string title)
    {
        var chars = title.ToLowerInvariant().Replace("&", " and ").Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray();
        return string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w == "ctlyst" ? "catalyst" : w));
    }
}

/// <summary>
/// An NPC's gear from CharaInitParam (the row a map's enemy entry points at): DS3's regulation or DSR's GameParam.
/// Ids are the game's own item rows: weapons without their upgrade level, -1 slots as null. With the face rows the
/// NPC's own look comes too: DS3's FaceParam, DSR's FaceGenParam (hair style and colours), and their sex.
/// </summary>
public sealed class CharaInitGear
{
    readonly Dictionary<int, PARAM.Row> _rows;
    readonly Dictionary<int, PARAM.Row> _faces;
    readonly bool _dsr;

    CharaInitGear(PARAM param, PARAM? faces, bool dsr)
    {
        _rows = param.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First());
        _faces = faces?.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First()) ?? [];
        _dsr = dsr;
    }

    /// <summary>The row's gear and look, or null when the row is missing.</summary>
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
        int Int(string field) => r.Cells.FirstOrDefault(c => c.Def.InternalName.Equals(field, StringComparison.OrdinalIgnoreCase)) is { } c ? Convert.ToInt32(c.Value) : -1;
        // npcPlayerSex (DSR) / NpcPlayerSex (DS3): 0 a woman, 1 a man.
        bool female = Int("npcPlayerSex") == 0;
        // DSR's paramdef spells the chest slot equip_Armer: read as equip_Armor, every DSR NPC stood bare-chested.
        return new HumanFigure(name, Cell("equip_Helm", false), Cell("equip_Armor", false) ?? Cell("equip_Armer", false), Cell("equip_Gaunt", false), Cell("equip_Leg", false),
            Cell("equip_Wep_Right", true), Cell("equip_Wep_Left", true), female) { Look = LookOf(Int("npcPlayerFaceGenId"), female) };
    }

    Appearance? LookOf(int face, bool female)
    {
        if (!_faces.TryGetValue(face, out var f)) return female ? Appearance.Default with { Female = true, Beard = 0 } : null;
        if (!_dsr) return Appearance.FromFaceParam(f, female);
        // DSR: FaceGen shapes the head at run time, which this does not; the stock head of their sex with their own
        // hair style (HR_M_0004 for hairStyle 4) and colours.
        int Int(string field) => f[field] is { } c ? Convert.ToInt32(c.Value) : 0;
        Rgb Colour(string prefix) => new((byte)Int(prefix + "_R"), (byte)Int(prefix + "_G"), (byte)Int(prefix + "_B"));
        string sex = female ? "F" : "M";
        return Appearance.Default with
        {
            HairColor = Colour("hairColor"), EyeLColor = Colour("eyeColor"), EyeRColor = Colour("eyeColor"), BrowColor = Colour("hairColor"),
            Female = female, Parts = [$"FC_{sex}_9000", $"HR_{sex}_{Int("hairStyle"):D4}"],
        };
    }

    /// <summary>DS3: CharaInitParam and FaceParam from a regulation (Data0.bdt), laid out by data/ref/paramdefs/DS3.</summary>
    public static CharaInitGear? FromDs3Regulation(string regulation, string paramdefDir)
    {
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regulation);
        PARAM? Read(string name)
        {
            var file = reg.Files.FirstOrDefault(f => f.Name.EndsWith(name + ".param", StringComparison.OrdinalIgnoreCase));
            string def = Path.Combine(paramdefDir, name + ".xml");
            if (file == null || !File.Exists(def)) return null;
            var p = PARAM.Read(file.Bytes);
            p.ApplyParamdef(PARAMDEF.XmlDeserialize(def));
            return p;
        }
        return Read("CharaInitParam") is { } init ? new CharaInitGear(init, Read("FaceParam"), dsr: false) : null;
    }

    /// <summary>DSR: CharaInitParam and FaceGenParam from the install (param\GameParam\GameParam.parambnd.dcx, paramdef\paramdef.paramdefbnd.dcx).</summary>
    public static CharaInitGear? FromDsrInstall(string gameParam, string paramdefBnd)
    {
        if (!File.Exists(gameParam) || !File.Exists(paramdefBnd)) return null;
        var defs = BND3.Read(paramdefBnd).Files.Select(f => PARAMDEF.Read(f.Bytes)).ToList();
        var files = BND3.Read(gameParam).Files;
        PARAM? Read(string name, string type)
        {
            var def = defs.FirstOrDefault(d => d.ParamType == type);
            var file = files.FirstOrDefault(f => f.Name.EndsWith(name + ".param", StringComparison.OrdinalIgnoreCase));
            if (def == null || file == null) return null;
            var p = PARAM.Read(file.Bytes);
            p.ApplyParamdef(def);
            return p;
        }
        var faces = files.FirstOrDefault(f => f.Name.EndsWith("FaceGenParam.param", StringComparison.OrdinalIgnoreCase)) is { } ff
            ? Read("FaceGenParam", PARAM.Read(ff.Bytes).ParamType) : null;
        return Read("CharaInitParam", "CHARACTER_INIT_PARAM") is { } init ? new CharaInitGear(init, faces, dsr: true) : null;
    }
}
