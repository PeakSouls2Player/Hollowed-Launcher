using System.Globalization;
using System.Text.Json;
using DSCollection.Core.Common;
using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Core.Difficulty;

/// <summary>
/// The per-game facts the difficulty writer needs. DSR and DS3 already scale each area through NpcParam spEffect slots
/// pointing at one "area" SpEffect row (maxHpRate, *AttackPowerRate, *DiffenceRate); the Kiln row is the game's top
/// (docs/research/difficulty-tiers.md). DS2 has no such rows, so it has no rules here.
/// </summary>
public sealed record AreaScalingRules(Game Game, IReadOnlyList<int> AreaRows, int KilnRow, IReadOnlyList<string> Fields)
{
    static readonly string[] CommonFields =
    [
        "maxHpRate",
        "physicsAttackPowerRate", "magicAttackPowerRate", "fireAttackPowerRate", "thunderAttackPowerRate",
        "physicsDiffenceRate", "magicDiffenceRate", "fireDiffenceRate", "thunderDiffenceRate",
        "staminaAttackRate",
    ];

    /// <summary>
    /// SpEffect 7001-7015 ("Area Scaling - Undead Asylum" ... "Kiln of the First Flame / DLC"; 7001 is rate 1.0).
    /// 7100 is the Black Phantom row, not an area.
    /// </summary>
    public static AreaScalingRules Dsr { get; } = new(Game.Dsr, Enumerable.Range(7001, 15).ToArray(), 7015, CommonFields);

    /// <summary>
    /// "Level Scaling - &lt;area&gt;" rows 7000 (Cemetery of Ash, rate 1.0) to 7170 (Ringed City). 7300 is the Black
    /// Phantom row and 7400+ the NG+ rows: left alone.
    /// </summary>
    public static AreaScalingRules Ds3 { get; } = new(Game.Ds3,
        [7000, 7010, 7020, 7030, 7040, 7045, 7060, 7070, 7080, 7090, 7092, 7093, 7095, 7120, 7130, 7135, 7140, 7150, 7160, 7170], 7140,
        [.. CommonFields, "darkAttackPowerRate", "darkDiffenceRate"]);

    public static AreaScalingRules? For(Game game) => game switch { Game.Dsr => Dsr, Game.Ds3 => Ds3, _ => null };

    /// <summary>Tier of an area row from its HP rate: 1 + round(7·ln(rate)/ln(Kiln rate)), so 1.0 is tier 1 and the Kiln tier 8.</summary>
    public static int RowTier(double hpRate, double kilnHpRate) =>
        hpRate <= 1 || kilnHpRate <= 1 ? 1 : Math.Clamp(1 + (int)Math.Round(7 * Math.Log(hpRate) / Math.Log(kilnHpRate), MidpointRounding.AwayFromZero), TierStyle.Min, TierStyle.Max);

    /// <summary>
    /// Multiplier that takes a field from <paramref name="fromTier"/> to <paramref name="toTier"/>, following the game's own
    /// curve for that field: seven tiers multiply it by its Kiln value. Never below 1 (harder only).
    /// </summary>
    public static double Factor(double kilnValue, int fromTier, int toTier) =>
        toTier <= fromTier || kilnValue <= 1 ? 1 : Math.Pow(kilnValue, (toTier - fromTier) / 7.0);
}

/// <summary>What one launch wants: the preset, the character's tier (null when unknown), and whether it goes online.</summary>
public sealed record DifficultyRequest(DifficultyPreset Preset, int? CharacterTier, bool Online)
{
    public static DifficultyRequest Vanilla { get; } = new(DifficultyPreset.Off, null, false);

    /// <summary>Scaling and banners are both off: every managed value goes back to what it was.</summary>
    public bool IsVanilla => Preset == DifficultyPreset.Off;

    public int Effective(int areaTier) => CharacterTier is int c ? Difficulty.CharacterTier.Effective(areaTier, c, Preset, Online) : areaTier;
}

/// <summary>
/// The files one game's difficulty writer edits: the mod's SOURCE files, never the vanilla install (the launcher mounts the
/// mod for the session only; Launcher.Model DifficultyStep.FilesFrom). A null or missing file is skipped.
/// </summary>
/// <param name="MenuMsgbnd">DS3: the menu text binder with the status screen's Level label (<see cref="StatsLabel"/>).</param>
public sealed record DifficultyFiles(string? GameParam, string? Msgbnd, string? MenuMsgbnd = null);

/// <summary>
/// Writes Scaled/Hard enemy scaling and the "DIFFICULTY LEVEL N ZONE" banner line into DSR's and DS3's installed game
/// files before a launch, and puts them back for Off. Michael approved this on 2026-10-30 ("Yes, with backups").
/// <list type="bullet">
/// <item>Layered, never a whole-file restore: other tools (GearPort, the item standard, spells) write the same files, so
/// only the area SpEffect rows' rate fields and the place-name FMG entries are touched, and everything else is
/// written back as read.</item>
/// <item>A ledger (difficulty\&lt;game&gt;.json) holds each touched value's original and what was written. A value that
/// is no longer what was written was changed by someone else (a reinstall) and becomes the new original.</item>
/// <item>The first write of a file copies it to &lt;file&gt;.before-difficulty once.</item>
/// <item>Harder only: a row is only ever raised to the effective tier, never lowered.</item>
/// </list>
/// </summary>
public sealed class DifficultyWriter
{
    public const string BackupSuffix = ".before-difficulty";
    const string BannerMarker = "\nDIFFICULTY LEVEL ";
    const string TaggedMarker = "\n<font color=\"#";

    readonly string _ledgerDir;
    readonly TierTable _tiers;
    readonly string _paramdefPath;

    /// <summary>Wrap the banner line in a Scaleform &lt;font color&gt; tag. Unverified in game, so off by default.</summary>
    public bool ColourTags { get; init; }

    /// <summary>The launcher's data folder's difficulty\ (AppDataPaths.Difficulty), shared by the launcher and dsc.</summary>
    public static string DefaultLedgerDirectory => Common.AppDataPaths.Difficulty;

    /// <param name="ledgerDir">Where the per-game ledgers live (<see cref="DefaultLedgerDirectory"/>: the launcher's data folder's difficulty\).</param>
    /// <param name="paramdefDir">data/ref/paramdefs (with DS1R/SpEffect.xml and DS3/SpEffectParam.xml).</param>
    public DifficultyWriter(string ledgerDir, TierTable tiers, string paramdefDir)
    {
        _ledgerDir = ledgerDir;
        _tiers = tiers;
        _paramdefPath = paramdefDir;
    }

    string LedgerPath(Game game) => Path.Combine(_ledgerDir, game.ToString().ToLowerInvariant() + ".json");

    /// <summary>Brings one game's files to what <paramref name="request"/> wants. Returns one line per file for the launch log.</summary>
    public IReadOnlyList<string> Apply(Game game, DifficultyFiles files, DifficultyRequest request)
    {
        var rules = AreaScalingRules.For(game) ?? throw new NotSupportedException($"{game} has no area scaling rows");
        var ledger = Ledger.Load(LedgerPath(game));
        if (request.IsVanilla && ledger.Entries.Count == 0) return ["nothing of the launcher's in the game files"];
        var log = new List<string>();
        if (files.GameParam is { } gp)
            log.Add(File.Exists(gp) ? ApplyParams(game, rules, gp, request, ledger) : $"no {Path.GetFileName(gp)}, scaling skipped");
        if (files.Msgbnd is { } mb)
            log.Add(File.Exists(mb) ? ApplyBanners(game, mb, request, ledger) : $"no {Path.GetFileName(mb)}, banner skipped");
        if (files.MenuMsgbnd is { } menu && game == Game.Ds3)
            log.Add(File.Exists(menu) ? ApplyStatsLabel(game, menu, request, ledger) : $"no {Path.GetFileName(menu)}, status screen skipped");
        ledger.Save(LedgerPath(game));
        return log;
    }

    // ---------------------------------------------------------------- enemy scaling

    string ApplyParams(Game game, AreaScalingRules rules, string path, DifficultyRequest request, Ledger ledger)
    {
        IBinder bnd = game == Game.Ds3 ? SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(path) : BND3.Read(path);
        var file = bnd.Files.FirstOrDefault(f => EntryName(f.Name).Equals("SpEffectParam.param", StringComparison.OrdinalIgnoreCase))
                   ?? throw new InvalidDataException($"{Path.GetFileName(path)} has no SpEffectParam");
        var param = PARAM.Read(file.Bytes);
        param.ApplyParamdef(PARAMDEF.XmlDeserialize(Path.Combine(_paramdefPath, game == Game.Ds3 ? "DS3" : "DS1R", game == Game.Ds3 ? "SpEffectParam.xml" : "SpEffect.xml")));
        var rows = param.Rows.Where(r => rules.AreaRows.Contains(r.ID)).ToDictionary(r => r.ID);
        if (!rows.TryGetValue(rules.KilnRow, out var kiln)) throw new InvalidDataException($"SpEffect {rules.KilnRow} (Kiln) is missing");

        // Originals first: the Kiln row itself is raised at tiers above 8, and every factor comes from its original values.
        var originals = new Dictionary<(int Row, string Field), float>();
        foreach (var (id, row) in rows)
            foreach (var field in rules.Fields)
                if (row[field] is { } cell)
                    originals[(id, field)] = ledger.OriginalFloat(Key(id, field), (float)cell.Value);

        double kilnHp = originals[(rules.KilnRow, "maxHpRate")];
        int changed = 0, raised = 0;
        foreach (var (id, row) in rows)
        {
            int rowTier = AreaScalingRules.RowTier(originals[(id, "maxHpRate")], kilnHp);
            int target = request.IsVanilla ? rowTier : Math.Max(rowTier, request.Effective(rowTier));
            if (target > rowTier) raised++;
            foreach (var field in rules.Fields)
            {
                if (row[field] is not { } cell) continue;
                float orig = originals[(id, field)];
                float want = (float)(orig * AreaScalingRules.Factor(originals.GetValueOrDefault((rules.KilnRow, field), 1f), rowTier, target));
                if ((float)cell.Value != want) { cell.Value = want; changed++; }
                ledger.Record(Key(id, field), orig.ToString("R", CultureInfo.InvariantCulture), want.ToString("R", CultureInfo.InvariantCulture), want != orig);
            }
        }
        string what = request.IsVanilla ? "vanilla" : raised == 0 ? $"no area below the effective tier" : $"{raised} of {rows.Count} area rows raised";
        if (changed == 0) return $"{Path.GetFileName(path)}: enemy scaling {what} (already in place)";

        // Only the area rows' data goes back into the file as it was read: SoulsFormats' full rewrite of a DS3 param is
        // not byte for byte (it adds empty row names), and nothing but these rows should change.
        file.Bytes = ParamRows.Splice(file.Bytes, param.Write(), rows.Keys, param.DetectedSize);
        Save(path, bnd, game);
        return $"{Path.GetFileName(path)}: enemy scaling {what} ({changed} values written)";
    }

    static string Key(int row, string field) => $"param:SpEffect:{row}:{field}";

    // ---------------------------------------------------------------- banner line

    /// <summary>A binder entry's file name. Entry names are Windows paths, also when read on Linux (tests).</summary>
    public static string EntryName(string name) => name[(name.LastIndexOfAny(['\\', '/']) + 1)..];

    static bool IsPlaceNameFmg(string name)
    {
        string n = EntryName(name);
        return n.StartsWith("地名", StringComparison.Ordinal) || n.Contains("Place_name", StringComparison.OrdinalIgnoreCase) || n.Contains("PlaceName", StringComparison.OrdinalIgnoreCase);
    }

    string ApplyBanners(Game game, string path, DifficultyRequest request, Ledger ledger)
    {
        IBinder bnd = game == Game.Ds3 ? BND4.Read(path) : BND3.Read(path);
        int changed = 0, lines = 0;
        foreach (var f in bnd.Files.Where(f => IsPlaceNameFmg(f.Name)))
        {
            var fmg = FMG.Read(f.Bytes);
            bool dirty = false;
            foreach (var e in fmg.Entries)
            {
                if (e.Text == null) continue;
                string key = $"fmg:{EntryName(f.Name)}:{e.ID}";
                string orig = ledger.OriginalText(key, e.Text, StripBanner);
                string want = orig;
                if (!request.IsVanilla && AreaOf(game, orig) is int areaTier)
                {
                    int t = request.Effective(areaTier);
                    string line = TierStyle.BannerLine(t);
                    want = orig + "\n" + (ColourTags ? $"<font color=\"{TierStyle.Colour(t)}\">{line}</font>" : line);
                    lines++;
                }
                if (e.Text != want) { e.Text = want; dirty = true; changed++; }
                ledger.Record(key, orig, want, want != orig);
            }
            if (dirty) f.Bytes = fmg.Write();
        }
        string what = request.IsVanilla ? "area names as shipped" : $"{lines} area names with a tier line";
        if (changed == 0) return $"{Path.GetFileName(path)}: {what} (already in place)";
        Save(path, bnd, game, regulation: false);
        return $"{Path.GetFileName(path)}: {what} ({changed} entries written)";
    }

    // ---------------------------------------------------------------- status screen

    string ApplyStatsLabel(Game game, string path, DifficultyRequest request, Ledger ledger)
    {
        var bnd = BND4.Read(path);
        int? tier = request.IsVanilla || request.CharacterTier is not int c ? null : Math.Clamp(c, TierStyle.Min, TierStyle.Max);
        int changed = StatsLabel.Apply(bnd, game, tier, (key, text) => ledger.OriginalText(key, text, StatsLabel.Strip),
            (key, orig, want) => ledger.Record(key, orig, want, want != orig));
        string what = tier is int t ? $"status screen Level (Tier {TierStyle.Numeral(t)})" : "status screen as shipped";
        if (changed == 0) return $"{Path.GetFileName(path)}: {what} (already in place)";
        Save(path, bnd, game, regulation: false);
        return $"{Path.GetFileName(path)}: {what}";
    }

    /// <summary>The text without a tier line this writer added (also when the ledger was lost).</summary>
    public static string StripBanner(string text)
    {
        int inline = text.IndexOf(Ds2DifficultyWriter.InlineSeparator + "DIFFICULTY LEVEL ", StringComparison.Ordinal);
        if (inline >= 0) text = text[..inline];
        int i = text.IndexOf(BannerMarker, StringComparison.Ordinal);
        int tagged = text.IndexOf(TaggedMarker, StringComparison.Ordinal);
        if (tagged >= 0 && (i < 0 || tagged < i)) i = tagged;
        return i < 0 ? text : text[..i];
    }

    int? AreaOf(Game game, string placeName) => AreaTier(_tiers, game, placeName);

    /// <summary>The tier of the area a place name (as the game shows it) belongs to, or null.</summary>
    public static int? AreaTier(TierTable tiers, Game game, string placeName)
    {
        string n = Normalize(placeName);
        if (n.Length == 0) return null;
        if (Aliases.TryGetValue(n, out var alias)) n = alias;
        return tiers.Areas.FirstOrDefault(a => a.Game == game && Normalize(a.Area) == n)?.Tier;
    }

    static readonly Dictionary<string, string> Aliases = new()
    {
        ["northern undead asylum"] = "undead asylum",
        ["kiln of flame"] = "painted world of ariandel", // the DLC1 arena (Sister Friede's last phase)
        // DS2 sub-areas and arenas (mapname.fmg) that belong to an area of area-tiers.tsv.
        ["lords private chamber"] = "brightstone cove tseldora",
        ["cathedral of blue"] = "heides tower of flame",
        ["shrine of winter"] = "shaded woods",
        ["kings passage"] = "drangleic castle",
        ["undead purgatory"] = "huntsmans copse",
        ["memory of the old iron king"] = "brume tower",
        ["sunken throne"] = "dragons sanctum",
        ["the old chaos"] = "frozen eleum loyce",
        ["old chaos"] = "frozen eleum loyce",
    };

    /// <summary>Lower case, no leading "the", letters, digits and spaces only ("The Duke's Archives" = "Duke's Archives").</summary>
    public static string Normalize(string s)
    {
        var chars = s.Trim().ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray();
        string n = string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return n.StartsWith("the ") ? n[4..] : n;
    }

    // ---------------------------------------------------------------- files

    static void Save(string path, IBinder bnd, Game game, bool regulation = true)
    {
        string backup = path + BackupSuffix;
        if (!File.Exists(backup)) File.Copy(path, backup);
        string tmp = path + ".dsc-tmp";
        if (game == Game.Ds3 && regulation) SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(tmp, (BND4)bnd);
        else File.WriteAllBytes(tmp, bnd switch { BND3 b3 => b3.Write(), BND4 b4 => b4.Write(), _ => throw new NotSupportedException() });
        // Written over the file's own contents instead of moved in: the launcher mounts mod files into the game folder as
        // hard links (and Mod Engine's folder as a junction), and a replaced file would no longer be the one linked.
        byte[] bytes = File.ReadAllBytes(tmp);
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read))
        {
            fs.SetLength(0);
            fs.Write(bytes);
        }
        File.Delete(tmp);
    }

    /// <summary>Original and written value of every managed cell, by key. Values are invariant strings.</summary>
    sealed class Ledger
    {
        public Dictionary<string, Entry> Entries { get; set; } = new();

        public sealed record Entry(string Original, string Written);

        static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

        public static Ledger Load(string path)
        {
            if (!File.Exists(path)) return new Ledger();
            return JsonSerializer.Deserialize<Ledger>(File.ReadAllText(path), Json) ?? new Ledger();
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, path, overwrite: true);
        }

        public float OriginalFloat(string key, float current) =>
            Entries.TryGetValue(key, out var e) && float.Parse(e.Written, CultureInfo.InvariantCulture) == current
                ? float.Parse(e.Original, CultureInfo.InvariantCulture)
                : current; // never written, or changed by someone else since: what is there now is the original

        public string OriginalText(string key, string current, Func<string, string> clean) =>
            Entries.TryGetValue(key, out var e) && e.Written == current ? e.Original : clean(current);

        public void Record(string key, string original, string written, bool keep)
        {
            if (keep) Entries[key] = new Entry(original, written);
            else Entries.Remove(key);
        }
    }
}

/// <summary>Copies whole rows' data from one PARAM's bytes into another's with the same rows (row headers read by hand).</summary>
static class ParamRows
{
    public static byte[] Splice(byte[] into, byte[] from, IEnumerable<int> ids, long rowSize)
    {
        if (rowSize <= 0) throw new InvalidDataException("unknown param row size");
        var target = DataOffsets(into);
        var source = DataOffsets(from);
        var result = (byte[])into.Clone();
        foreach (int id in ids)
        {
            long dst = target[id], src = source[id];
            if (dst + rowSize > into.Length || src + rowSize > from.Length) throw new InvalidDataException($"row {id} runs past the end of the param");
            Array.Copy(from, src, result, dst, rowSize);
        }
        return result;
    }

    /// <summary>Row id to data offset. Little-endian PARAMs (DSR, DS3) with named rows.</summary>
    static Dictionary<int, long> DataOffsets(byte[] b)
    {
        if (b[0x2C] != 0) throw new InvalidDataException("big-endian params are not supported");
        byte f2d = b[0x2D];
        bool flag01 = (f2d & 0x01) != 0, intOffset = (f2d & 0x02) != 0, longOffset = (f2d & 0x04) != 0;
        int rowCount = BitConverter.ToUInt16(b, 0x0A);
        int start = flag01 && intOffset || longOffset ? 0x40 : 0x30;
        int stride = longOffset ? 24 : 12;
        var d = new Dictionary<int, long>(rowCount);
        for (int i = 0; i < rowCount; i++)
        {
            int at = start + i * stride;
            int id = BitConverter.ToInt32(b, at);
            long offset = longOffset ? BitConverter.ToInt64(b, at + 8) : BitConverter.ToUInt32(b, at + 4);
            d.TryAdd(id, offset);
        }
        return d;
    }
}
