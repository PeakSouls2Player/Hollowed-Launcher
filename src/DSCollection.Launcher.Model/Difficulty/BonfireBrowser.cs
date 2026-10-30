using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Saves;
using DSCollection.Launcher.Model.Stats;

namespace DSCollection.Launcher.Model.Difficulty;

/// <summary>The character's tier and where it comes from (launcher level and best weapon across the three saves).</summary>
public sealed record CharacterTierInfo(int? Level, double BestUpgradeShare, int Tier);

/// <summary>One bonfire in the browser: lit in the save or not.</summary>
public sealed record BonfireRow(BonfireTier Bonfire, bool Lit);

/// <summary>One area in the browser, with its own tier, the tier it plays at under the preset, and its bonfires.</summary>
public sealed record AreaRow(Game Game, string Area, int AreaTier, int EffectiveTier, IReadOnlyList<BonfireRow> Bonfires)
{
    /// <summary>The area has bonfires to list (DSR lists only its 21 warp-menu bonfires, so most of its areas have none).</summary>
    public bool BonfiresKnown => Bonfires.Count > 0;
    public int LitCount => Bonfires.Count(b => b.Lit);
}

/// <summary>
/// The Bonfires page's data: every area of the three games with its tier, filterable by tier and game, each with the
/// bonfires the character has lit. UI-free so it can be tested; the page only draws it.
/// </summary>
public sealed class BonfireBrowser
{
    readonly TierTable _table;

    public BonfireBrowser(TierTable? table = null) => _table = table ?? TierTable.Load();

    public bool HasData => _table.Areas.Count > 0;

    /// <summary>
    /// Level from the home character (DS3, falling back to the others); weapon from the best upgraded weapon in any of
    /// the three saves.
    /// </summary>
    public static CharacterTierInfo TierOf(Func<Game, LoadedCharacter?> characters)
    {
        int? level = null;
        foreach (var g in new[] { Game.Ds3, Game.Ds2, Game.Dsr })
            if (characters(g) is { } c && StatSheet.From(c).Level is int l) { level = l; break; }
        double share = new[] { Game.Dsr, Game.Ds2, Game.Ds3 }
            .Select(characters).Where(c => c != null).Select(c => CharacterTier.BestUpgradeShare(c!.Character)).DefaultIfEmpty(0).Max();
        return new CharacterTierInfo(level, share, CharacterTier.Of(level ?? 1, share));
    }

    /// <summary>Areas sorted by effective tier, then game in play order. <paramref name="tiers"/> null = all tiers.</summary>
    public IReadOnlyList<AreaRow> Rows(Func<Game, LoadedCharacter?> characters, int characterTier, DifficultyPreset preset,
        IReadOnlySet<int>? tiers = null, Game? game = null, bool litOnly = false)
    {
        var lit = new Dictionary<Game, HashSet<int>>();
        foreach (var g in new[] { Game.Dsr, Game.Ds2, Game.Ds3 }) lit[g] = characters(g)?.Character.BonfiresLit.ToHashSet() ?? [];
        var rows = new List<AreaRow>();
        foreach (var a in _table.Areas)
        {
            if (game is Game only && a.Game != only) continue;
            int eff = CharacterTier.Effective(a.Tier, characterTier, preset);
            if (tiers != null && !tiers.Contains(eff)) continue;
            var bonfires = _table.Bonfires.Where(b => b.Game == a.Game && b.Area == a.Area).Select(b => new BonfireRow(b, lit[a.Game].Contains(b.Id))).ToList();
            var row = new AreaRow(a.Game, a.Area, a.Tier, eff, bonfires);
            if (litOnly && row.LitCount == 0) continue;
            rows.Add(row);
        }
        return rows.OrderBy(r => r.EffectiveTier).ThenBy(r => r.Game).ToList();
    }
}
