using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Core.Difficulty;

/// <summary>
/// The character's cross-game tier on each game's status screen (Michael 2026-11-04): the "Level" label becomes
/// "Level (Tier 3)". Only that one menu text entry changes; the number next to it is still the game's own level.
/// DSR: Menu_general_text 101013 in msg\ENGLISH\menu.msgbnd (both copies of the FMG). DS3: FDP_メニューテキスト 10200
/// in menu_dlc2.msgbnd. DS2 (icons, no words): the Level help title in iconhelp.fmg, see <see cref="Ds2DifficultyWriter.LevelHelp"/>.
/// </summary>
public static partial class StatsLabel
{
    /// <summary>What the label shows: the game's own word for Level plus the tier.</summary>
    public static string Text(string original, int tier) => $"{original} (Tier {TierStyle.Numeral(tier)})";

    [GeneratedRegex(@" \(Tier (?:[IVX]+|[0-9]+)\)$")]
    private static partial Regex Suffix();

    /// <summary>The label without a tier this added (also when the ledger was lost).</summary>
    public static string Strip(string text) => Suffix().Replace(text, "");

    /// <summary>The menu text FMGs that hold the label, by binder entry name.</summary>
    public static bool IsLabelFmg(Game game, string entryName) => game switch
    {
        Game.Dsr => entryName.Contains("Menu_general_text", StringComparison.OrdinalIgnoreCase),
        Game.Ds3 => entryName.Contains("メニューテキスト", StringComparison.Ordinal) || entryName.Contains("Menu_text", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    public static int LabelId(Game game) => game switch { Game.Dsr => 101013, Game.Ds3 => 10200, _ => -1 };

    /// <summary>
    /// Sets (or, with <paramref name="tier"/> null, takes out) the tier on every label entry of <paramref name="bnd"/>.
    /// <paramref name="originalOf"/> gives an entry's original text from its key and current text. Returns the number of
    /// entries changed; <paramref name="record"/> sees every label entry (key, original, written).
    /// </summary>
    public static int Apply(IBinder bnd, Game game, int? tier, Func<string, string, string> originalOf, Action<string, string, string>? record = null)
    {
        int changed = 0, id = LabelId(game);
        foreach (var f in bnd.Files.Where(f => IsLabelFmg(game, DifficultyWriter.EntryName(f.Name))))
        {
            var fmg = FMG.Read(f.Bytes);
            bool dirty = false;
            foreach (var e in fmg.Entries.Where(e => e.ID == id && e.Text != null))
            {
                string key = $"stats:{f.ID}:{DifficultyWriter.EntryName(f.Name)}:{e.ID}";
                string orig = originalOf(key, e.Text);
                string want = tier is int t ? Text(orig, t) : orig;
                record?.Invoke(key, orig, want);
                if (e.Text != want) { e.Text = want; dirty = true; changed++; }
            }
            if (dirty) f.Bytes = fmg.Write();
        }
        return changed;
    }
}

/// <summary>
/// DSR's status-screen label. GearPort's out\dsr has no menu.msgbnd, so this writes one there, made from the install's
/// stock file (a copy is kept in difficulty\dsr-stats-stock\ for when the install's file is the mounted one), and takes it
/// out again for Off. A menu.msgbnd in the mod folder that this did not write is left alone.
/// </summary>
public sealed class DsrStatsLabelWriter(string ledgerDir)
{
    public const string Relative = @"msg\ENGLISH\menu.msgbnd.dcx";

    sealed record State(string Written, int Tier);

    string StatePath => Path.Combine(ledgerDir, "dsr-stats.json");
    string KeptStock => Path.Combine(ledgerDir, "dsr-stats-stock", "menu.msgbnd.dcx");

    static string Native(string rel) => rel.Replace('\\', Path.DirectorySeparatorChar);
    static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    /// <summary>One line for the launch log. The label shows the character's tier for any preset but Off.</summary>
    public string Apply(string? install, string outDir, DifficultyRequest request)
    {
        State? state = File.Exists(StatePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) : null;
        string target = Path.Combine(outDir, Native(Relative));
        bool? ours = !File.Exists(target) ? null : state != null && Sha(File.ReadAllBytes(target)) == state.Written;
        if (request.IsVanilla || request.CharacterTier is not int tier)
        {
            if (ours == true) File.Delete(target);
            if (File.Exists(StatePath)) File.Delete(StatePath);
            return ours == true ? "status screen as shipped (menu text taken out of the mod folder)" : "status screen as shipped";
        }
        tier = Math.Clamp(tier, TierStyle.Min, TierStyle.Max);
        if (ours == false) return $"status screen as shipped: {Path.GetFileName(target)} in the mod folder is not the launcher's";
        if (ours == true && state!.Tier == tier) return $"status screen: Level (Tier {TierStyle.Numeral(tier)}) (already in place)";

        var stock = Stock(install, state);
        if (stock == null) return "status screen as shipped: the stock menu text was not found";
        var bnd = BND3.Read(stock);
        int n = StatsLabel.Apply(bnd, Game.Dsr, tier, (_, text) => StatsLabel.Strip(text));
        if (n == 0) return "status screen as shipped: no Level label in the menu text (not English?)";
        byte[] bytes = bnd.Write();
        Directory.CreateDirectory(ledgerDir);
        File.WriteAllText(StatePath, JsonSerializer.Serialize(new State(Sha(bytes), tier)));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string tmp = target + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, target, overwrite: true);
        return $"status screen: Level (Tier {TierStyle.Numeral(tier)}) ({n} entries)";
    }

    /// <summary>The install's file when it is not one this wrote (kept as the stock copy), otherwise the kept copy.</summary>
    byte[]? Stock(string? install, State? state)
    {
        if (install != null && Path.Combine(install, Native(Relative)) is var live && File.Exists(live))
        {
            var b = File.ReadAllBytes(live);
            if (state == null || Sha(b) != state.Written)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(KeptStock)!);
                if (!File.Exists(KeptStock)) File.WriteAllBytes(KeptStock, b);
                return b;
            }
        }
        return File.Exists(KeptStock) ? File.ReadAllBytes(KeptStock) : null;
    }
}
