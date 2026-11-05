using System.Globalization;
using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Core.Difficulty;

/// <summary>
/// The launcher's difficulty presets (docs/research/difficulty-tiers.md). Off is the default: every game keeps its own
/// enemies and the tiers are only shown. Scaled and Hard are single-player only and only ever make an area harder.
/// </summary>
public enum DifficultyPreset { Off, Tiered, Scaled, Hard }

/// <summary>One area of one game and its shared tier (1-10).</summary>
public sealed record AreaTier(Game Game, string Area, int Tier, string LevelRange);

/// <summary>A bonfire and the area it belongs to. DS2: MapObjectBonfireParam id. DS3: BonfireWarpParam row with its lit flag.</summary>
public sealed record BonfireTier(Game Game, int Id, int? LitFlag, string Name, string Area, int Tier);

/// <summary>Tier numerals and colours, shared by the launcher's area browser and the in-game banner line.</summary>
public static class TierStyle
{
    public const int Min = 1, Max = 10;

    static readonly string[] Colours = ["#D9D4C7", "#9CCB7A", "#5FBFAE", "#5E9BD6", "#8A7FE0", "#C276D4", "#E07AA0", "#E8A04F", "#E0603E", "#D4AF37"];

    /// <summary>The tier as shown everywhere (banners, status screen, launcher): a plain number, "7". Michael 2026-11-04:
    /// numbers instead of Roman numerals.</summary>
    public static string Numeral(int tier) => Math.Clamp(tier, Min, Max).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>"#RRGGBB".</summary>
    public static string Colour(int tier) => Colours[Math.Clamp(tier, Min, Max) - 1];

    /// <summary>The second line under an area's name banner, e.g. "DIFFICULTY LEVEL 3 ZONE".</summary>
    public static string BannerLine(int tier) => $"DIFFICULTY LEVEL {Numeral(tier)} ZONE";
}

/// <summary>Character tier from the launcher level and the best weapon, and the effective tier of an area per preset.</summary>
public static class CharacterTier
{
    // Upper launcher level of tiers 1-9; above the last is tier 10.
    static readonly int[] LevelCaps = [15, 25, 35, 45, 55, 65, 80, 100, 125];
    // Upper weapon-upgrade share of tiers 1-8; a fully upgraded weapon is tier 9 (tier 10 needs the level too).
    static readonly double[] UpgradeCaps = [0.20, 0.35, 0.45, 0.55, 0.65, 0.75, 0.85, 0.95];

    public static int FromLevel(int launcherLevel)
    {
        for (int i = 0; i < LevelCaps.Length; i++) if (launcherLevel <= LevelCaps[i]) return i + 1;
        return TierStyle.Max;
    }

    /// <summary><paramref name="share"/> = the best weapon's upgrade divided by its game's maximum (0-1).</summary>
    public static int FromUpgrade(double share)
    {
        for (int i = 0; i < UpgradeCaps.Length; i++) if (share <= UpgradeCaps[i] + 1e-9) return i + 1;
        return 9;
    }

    /// <summary>The higher of the two, so a low-level character with a maxed weapon is not tier 1 (also the PvP bracket).</summary>
    public static int Of(int launcherLevel, double bestUpgradeShare) => Math.Max(FromLevel(launcherLevel), FromUpgrade(bestUpgradeShare));

    /// <summary>
    /// The best weapon's upgrade share in one game's inventory. Regular weapons only: DSR +15, DS2 and DS3 +10. A boss or
    /// dragon weapon (max +5) therefore counts as half upgraded, which under-rates it; good enough until the max per
    /// weapon is read from the params.
    /// </summary>
    public static double BestUpgradeShare(GameCharacter c)
    {
        int max = c.Game == Game.Dsr ? 15 : 10;
        int best = c.Inventory.Where(i => i.Category == ItemCategory.Weapon).Select(i => i.Upgrade).DefaultIfEmpty(0).Max();
        return Math.Clamp(best / (double)max, 0, 1);
    }

    /// <summary>
    /// The tier an area plays at. Off and Tiered keep the area's own tier; Scaled lifts it to one below the character;
    /// Hard to the character's own. Never lower than the area's own tier (Michael, 2026-10-30: harder only).
    /// </summary>
    public static int Effective(int areaTier, int characterTier, DifficultyPreset preset, bool online = false)
    {
        if (online) return areaTier; // scaling is single-player only
        return preset switch
        {
            DifficultyPreset.Scaled => Math.Max(areaTier, characterTier - 1),
            DifficultyPreset.Hard => Math.Max(areaTier, characterTier),
            _ => areaTier,
        };
    }
}

/// <summary>data/difficulty/area-tiers.tsv and bonfires.tsv.</summary>
public sealed class TierTable
{
    public const string AreasRelativePath = "data/difficulty/area-tiers.tsv";
    public const string BonfiresRelativePath = "data/difficulty/bonfires.tsv";

    public IReadOnlyList<AreaTier> Areas { get; }
    public IReadOnlyList<BonfireTier> Bonfires { get; }

    public TierTable(IReadOnlyList<AreaTier> areas, IReadOnlyList<BonfireTier> bonfires) { Areas = areas; Bonfires = bonfires; }

    /// <summary>Loads both tables, found by walking up from the app folder (like data/bosses). Missing files give empty lists.</summary>
    public static TierTable Load(string? areasPath = null, string? bonfiresPath = null)
    {
        areasPath ??= RepoPaths.FindUp(AreasRelativePath, RepoPaths.Kind.File);
        bonfiresPath ??= RepoPaths.FindUp(BonfiresRelativePath, RepoPaths.Kind.File);
        var areas = new List<AreaTier>();
        foreach (var f in Rows(areasPath))
            areas.Add(new AreaTier(ParseGame(f["game"]), f["area"], int.Parse(f["tier"], CultureInfo.InvariantCulture), f["launcher_level_range"]));
        var bonfires = new List<BonfireTier>();
        foreach (var f in Rows(bonfiresPath))
            bonfires.Add(new BonfireTier(ParseGame(f["game"]), int.Parse(f["bonfire"], CultureInfo.InvariantCulture),
                f["lit_flag"] is { Length: > 0 } fl ? int.Parse(fl, CultureInfo.InvariantCulture) : null,
                f["name"], f["area"], int.Parse(f["tier"], CultureInfo.InvariantCulture)));
        return new TierTable(areas, bonfires);
    }

    public int? TierOf(Game game, string area) => Areas.FirstOrDefault(a => a.Game == game && a.Area == area)?.Tier;

    /// <summary>Areas of all three games at the given tiers (all when <paramref name="tiers"/> is null), lowest tier first.</summary>
    public IEnumerable<AreaTier> Filter(IReadOnlySet<int>? tiers = null) =>
        Areas.Where(a => tiers == null || tiers.Contains(a.Tier)).OrderBy(a => a.Tier).ThenBy(a => a.Game);

    static Game ParseGame(string s) => s switch { "DSR" => Game.Dsr, "DS2" => Game.Ds2, "DS3" => Game.Ds3, _ => throw new FormatException($"unknown game {s}") };

    static IEnumerable<Dictionary<string, string>> Rows(string? path)
    {
        if (path == null || !File.Exists(path)) yield break;
        string[]? header = null;
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var cells = line.Split('\t');
            if (header == null) { header = cells; continue; }
            var d = new Dictionary<string, string>();
            for (int i = 0; i < header.Length; i++) d[header[i]] = i < cells.Length ? cells[i] : "";
            yield return d;
        }
    }
}
