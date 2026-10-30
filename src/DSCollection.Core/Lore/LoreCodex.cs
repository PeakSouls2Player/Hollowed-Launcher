using System.Text.RegularExpressions;
using DSCollection.Core.Model;

namespace DSCollection.Core.Lore;

/// <summary>A boss as the codex needs it: who, where, and whether the player has felled them.</summary>
public sealed record CodexBoss(Game Game, string Id, string Name, string Area, bool Felled);

/// <summary>A boss with the soul that carries their lore (null when no soul matched by name).</summary>
public sealed record BossLore(CodexBoss Boss, LoreEntry? Soul);

/// <summary>
/// The lore codex: every item description of the three games, which of them the player has unlocked (the item is
/// or was in a save's inventory, or its boss is felled), and links between the same item across games.
/// </summary>
public sealed partial class LoreCodex
{
    readonly Dictionary<(Game, ItemCategory, int), LoreEntry> _byId = new();
    readonly Dictionary<string, List<LoreEntry>> _byName = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<LoreEntry> _unlocked = new(ReferenceEqualityComparer.Instance);

    public IReadOnlyList<LoreEntry> Entries { get; }
    public IReadOnlyList<BossLore> Bosses { get; }

    public LoreCodex(IEnumerable<LoreEntry> entries, IEnumerable<GameCharacter> characters, IEnumerable<CodexBoss> bosses)
    {
        Entries = entries.ToList();
        foreach (var e in Entries)
        {
            foreach (var id in e.Ids) _byId.TryAdd((e.Game, e.Category, id), e);
            string key = NameKey(e.Name);
            if (!_byName.TryGetValue(key, out var list)) _byName[key] = list = [];
            list.Add(e);
        }

        foreach (var c in characters)
            foreach (var item in c.Inventory)
                if (Lookup(c.Game, item.Category, item.Id) is { } e)
                    _unlocked.Add(e);

        var bossLore = new List<BossLore>();
        foreach (var boss in bosses)
        {
            var soul = SoulOf(boss);
            if (soul != null && boss.Felled) _unlocked.Add(soul);
            bossLore.Add(new BossLore(boss, soul));
        }
        Bosses = bossLore;
    }

    public bool IsUnlocked(LoreEntry e) => _unlocked.Contains(e);

    public int UnlockedCount(Game? game = null) => _unlocked.Count(e => game == null || e.Game == game);

    /// <summary>
    /// The entry for an id from a save. Saves hold upgraded and infused ids (DSR Dagger+5 = 100005, DS3 Heavy
    /// Dagger+3 = 1000103); those fold back to the description's id.
    /// </summary>
    public LoreEntry? Lookup(Game game, ItemCategory category, int id)
    {
        var cat = category == ItemCategory.Ammo ? ItemCategory.Weapon : category;
        if (_byId.TryGetValue((game, cat, id), out var e)) return e;
        if (cat == ItemCategory.Weapon && game != Game.Ds2)
        {
            if (_byId.TryGetValue((game, cat, id - id % 100), out e)) return e;
            if (_byId.TryGetValue((game, cat, id - id % 10000), out e)) return e;
        }
        return null;
    }

    /// <summary>The same item in the other games, matched by name ("Havel's Ring" in DSR and DS3).</summary>
    public IEnumerable<LoreEntry> Counterparts(LoreEntry e) =>
        _byName.GetValueOrDefault(NameKey(e.Name))?.Where(o => o.Game != e.Game) ?? [];

    public IEnumerable<LoreEntry> Search(string query, Game? game = null, ItemCategory? category = null, bool unlockedOnly = false)
    {
        var words = query.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Entries.Where(e => (game == null || e.Game == game) && (category == null || e.Category == category)
                                  && (!unlockedOnly || IsUnlocked(e))
                                  && words.All(w => e.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || e.Text.Contains(w, StringComparison.OrdinalIgnoreCase)))
            // Name matches before text matches.
            .OrderBy(e => words.All(w => e.Name.Contains(w, StringComparison.OrdinalIgnoreCase)) ? 0 : 1);
    }

    /// <summary>
    /// The soul that tells a boss's story: a boss soul whose name holds the boss's name ("Soul of Sister Friede" for
    /// Sister Friede, "Soul of the Last Giant" for The Last Giant). Titles after a comma are ignored on both sides.
    /// </summary>
    LoreEntry? SoulOf(CodexBoss boss)
    {
        string who = NameKey(boss.Name.Split(',')[0]);
        if (who.Length < 3) return null;
        return Entries.Where(e => e.Game == boss.Game && e.IsBossSoul)
            .FirstOrDefault(e => NameKey(e.Name.Split(',')[0]).Contains(who, StringComparison.Ordinal));
    }

    /// <summary>Lowercase, no "the", no punctuation, no "+3": the key two names must share to be the same thing.</summary>
    public static string NameKey(string name)
    {
        string s = name.ToLowerInvariant();
        s = UpgradeSuffix().Replace(s, "");
        s = NonWord().Replace(s, " ");
        s = The().Replace(s, " ");
        return Spaces().Replace(s, " ").Trim();
    }

    [GeneratedRegex(@"\+\d+$")]
    private static partial Regex UpgradeSuffix();

    [GeneratedRegex(@"[^a-z0-9 ]")]
    private static partial Regex NonWord();

    [GeneratedRegex(@"\bthe\b")]
    private static partial Regex The();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
