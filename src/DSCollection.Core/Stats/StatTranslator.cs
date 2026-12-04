using System.Text;
using DSCollection.Core.Model;

namespace DSCollection.Core.Stats;

// Shared-stat translation for DSCollection. Design and rationale: docs/stat-equivalence.md.
//
// Short version: the master character owns integer POINTS in ten launcher stats. Every point becomes
// exactly one native attribute point in every game (so one launcher level = one soul level everywhere).
// Most launcher stats have a 1:1 "home" stat in each game; the three that a game lacks are split half and
// half ("guest" routes) with fixed fill limits. Every native stat has exactly one home launcher stat, so a
// level bought in any game is credited back to that home stat and re-writes to exactly the same native value.
//
// Nothing here has been checked in play. The routes are a design choice; the class tables and soft caps
// they rest on come from wikis (DSR has no save check at all). See the Warnings this file emits.

/// <summary>The ten launcher stats, in display order.</summary>
public enum LauncherStat { Vgr, End, Vit, Atn, Str, Dex, Adp, Int, Fth, Lck }

/// <summary>The master character's stats: points spent per launcher stat (0-98 each). Immutable.</summary>
public sealed class LauncherPoints : IEquatable<LauncherPoints>
{
    public const int StatCount = 10;

    /// <summary>A native stat can rise from 1 (the lowest class value) to 99, so no stat ever needs more than 98 points.</summary>
    public const int MaxPerStat = 98;

    static readonly string[] ShortNames = ["VGR", "END", "VIT", "ATN", "STR", "DEX", "ADP", "INT", "FTH", "LCK"];

    readonly int[] _points;

    public LauncherPoints(IReadOnlyList<int> points)
    {
        if (points.Count != StatCount) throw new ArgumentException($"expected {StatCount} values, got {points.Count}", nameof(points));
        for (int i = 0; i < StatCount; i++)
            if (points[i] < 0 || points[i] > MaxPerStat)
                throw new ArgumentOutOfRangeException(nameof(points), $"{ShortNames[i]} = {points[i]} is outside 0-{MaxPerStat}");
        _points = points.ToArray();
    }

    public static LauncherPoints Zero { get; } = new(new int[StatCount]);

    public static LauncherPoints Of(params (LauncherStat Stat, int Points)[] entries)
    {
        var p = new int[StatCount];
        foreach (var (s, v) in entries) p[(int)s] += v;
        return new LauncherPoints(p);
    }

    public int this[LauncherStat stat] => _points[(int)stat];
    public IReadOnlyList<int> Values => Array.AsReadOnly(_points);

    /// <summary>P: total points spent.</summary>
    public int Total => _points.Sum();

    /// <summary>Launcher level = 1 + P. Equals DS2 and DS3 soul level for a Deprived start.</summary>
    public int Level => 1 + Total;

    public LauncherPoints With(LauncherStat stat, int points)
    {
        var p = _points.ToArray();
        p[(int)stat] = points;
        return new LauncherPoints(p);
    }

    public static string NameOf(LauncherStat stat) => ShortNames[(int)stat];

    public bool Equals(LauncherPoints? other) => other is not null && _points.AsSpan().SequenceEqual(other._points);
    public override bool Equals(object? obj) => Equals(obj as LauncherPoints);
    public override int GetHashCode()
    {
        var h = new HashCode();
        foreach (var v in _points) h.Add(v);
        return h.ToHashCode();
    }

    public override string ToString()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < StatCount; i++) sb.Append(i == 0 ? "" : " ").Append(ShortNames[i]).Append(' ').Append(_points[i]);
        return sb.Append(" (P ").Append(Total).Append(')').ToString();
    }
}

/// <summary>
/// One game's character as it was when linked to the launcher (normally the unlevelled class row).
/// Stats are in <see cref="StatTranslator.StatNames"/> order. SoulLevel is the SL at those stats; DSR needs it
/// because DSR SL depends on the starting class.
/// </summary>
public sealed record NativeBaseline
{
    public required Game Game { get; init; }
    public required string ClassName { get; init; }
    public required IReadOnlyList<int> Stats { get; init; }
    public required int SoulLevel { get; init; }
}

/// <summary>Native stats for one game, in <see cref="StatTranslator.StatNames"/> order, ready to write.</summary>
public sealed record NativeBuild(Game Game, IReadOnlyList<int> Stats, int SoulLevel, int UnplacedPoints, IReadOnlyList<string> Warnings)
{
    /// <summary>Name/value pairs in the same shape as <see cref="GameCharacter.Stats"/>.</summary>
    public IReadOnlyList<KeyValuePair<string, int>> Named =>
        StatTranslator.StatNames(Game).Select((n, i) => new KeyValuePair<string, int>(n, Stats[i])).ToArray();

    public int this[string stat] => Stats[StatTranslator.IndexOf(Game, stat)];
}

public enum SyncKind
{
    /// <summary>The save holds exactly what the launcher wrote.</summary>
    Unchanged,
    /// <summary>Only increases: each gained point was credited to its home launcher stat.</summary>
    LevelUp,
    /// <summary>Some stat went down (DS2 Soul Vessel, DS3 Rosaria, or an outside edit): the master character was re-solved.</summary>
    Respec,
    /// <summary>The save does not add up; the launcher keeps its old points.</summary>
    Refused,
}

public sealed record SyncResult(SyncKind Kind, LauncherPoints Points, IReadOnlyList<string> Warnings)
{
    public bool Accepted => Kind != SyncKind.Refused;
}

public sealed record RoundTripReport(int Builds, long Checks, int Respecs, IReadOnlyList<string> Failures)
{
    public bool Passed => Failures.Count == 0;
    public override string ToString() =>
        $"{Builds} builds, {Checks} checks, {Respecs} respecs, {Failures.Count} failures" +
        (Failures.Count == 0 ? "" : ":\n  " + string.Join("\n  ", Failures.Take(20)));
}

/// <summary>Pure functions between launcher points and each game's native stats. No I/O, no state.</summary>
public static class StatTranslator
{
    /// <summary>DSR: the Resistance half of launcher VIT/ADP stops at RES 15 (first poison-resistance soft cap), counted on baseline + guest points.</summary>
    public const int DsrResistanceFill = 15;
    /// <summary>DS3: the Endurance half of launcher ADP stops at END 40 (stamina cap), counted on baseline + guest points.</summary>
    public const int Ds3EnduranceFill = 40;
    /// <summary>DS2: the Dexterity half of launcher LCK stops at DEX 40 (first attack-bonus soft cap), counted on baseline + guest points.</summary>
    public const int Ds2DexterityFill = 40;

    public const string DesignWarning =
        "Stats converted by the DSCollection point-budget scheme (docs/stat-equivalence.md): one launcher point = one native point; balance is a design choice, unverified in play.";
    public const string DsrDataWarning =
        "DSR class table and soft caps are wiki values; not verified against a DSR save or params.";

    const int Cap = 99;

    // Native stat names, identical to the save readers' StatNames (DsrSaveReader, Ds2SaveReader, Ds3SaveReader).
    static readonly string[] DsrNames = ["VIT", "ATN", "END", "STR", "DEX", "RES", "INT", "FTH"];
    static readonly string[] Ds2Names = ["VGR", "END", "VIT", "ATN", "STR", "DEX", "ADP", "INT", "FTH"];
    static readonly string[] Ds3Names = ["VGR", "ATN", "END", "VIT", "STR", "DEX", "INT", "FTH", "LCK"];

    // Home launcher stat of each native stat, same order as the names.
    static readonly LauncherStat[] DsrHome =
        [LauncherStat.Vgr, LauncherStat.Atn, LauncherStat.End, LauncherStat.Str, LauncherStat.Dex, LauncherStat.Lck, LauncherStat.Int, LauncherStat.Fth];
    static readonly LauncherStat[] Ds2Home =
        [LauncherStat.Vgr, LauncherStat.End, LauncherStat.Vit, LauncherStat.Atn, LauncherStat.Str, LauncherStat.Dex, LauncherStat.Adp, LauncherStat.Int, LauncherStat.Fth];
    static readonly LauncherStat[] Ds3Home =
        [LauncherStat.Vgr, LauncherStat.Atn, LauncherStat.End, LauncherStat.Vit, LauncherStat.Str, LauncherStat.Dex, LauncherStat.Int, LauncherStat.Fth, LauncherStat.Lck];

    // Where points past 99 go, in order (only matters for very high builds).
    static readonly string[] DsrOverflow = ["END", "VIT", "RES", "STR", "DEX", "ATN", "INT", "FTH"];
    static readonly string[] Ds2Overflow = ["VIT", "VGR", "END", "ADP", "STR", "DEX", "ATN", "INT", "FTH"];
    static readonly string[] Ds3Overflow = ["VIT", "VGR", "END", "LCK", "STR", "DEX", "ATN", "INT", "FTH"];

    public static IReadOnlyList<string> StatNames(Game game) => Names(game);

    static string[] Names(Game game) => game switch
    {
        Game.Dsr => DsrNames,
        Game.Ds2 => Ds2Names,
        Game.Ds3 => Ds3Names,
        _ => throw new ArgumentOutOfRangeException(nameof(game)),
    };

    static LauncherStat[] Homes(Game game) => game switch
    {
        Game.Dsr => DsrHome,
        Game.Ds2 => Ds2Home,
        Game.Ds3 => Ds3Home,
        _ => throw new ArgumentOutOfRangeException(nameof(game)),
    };

    static string[] Overflow(Game game) => game switch
    {
        Game.Dsr => DsrOverflow,
        Game.Ds2 => Ds2Overflow,
        Game.Ds3 => Ds3Overflow,
        _ => throw new ArgumentOutOfRangeException(nameof(game)),
    };

    public static int IndexOf(Game game, string stat)
    {
        int i = Array.IndexOf(Names(game), stat);
        return i >= 0 ? i : throw new ArgumentException($"{game} has no stat '{stat}'", nameof(stat));
    }

    /// <summary>The launcher stat credited when <paramref name="nativeStat"/> is levelled in <paramref name="game"/>.</summary>
    public static LauncherStat HomeOf(Game game, string nativeStat) => Homes(game)[IndexOf(game, nativeStat)];

    /// <summary>Launcher stats that have no 1:1 native stat in <paramref name="game"/> and are split half and half there.</summary>
    public static IReadOnlyList<LauncherStat> GuestStats(Game game) =>
        Enum.GetValues<LauncherStat>().Where(s => !Homes(game).Contains(s)).ToArray();

    // ------------------------------------------------------------------ launcher -> native

    /// <summary>Converts launcher points to one game's native stats and soul level.</summary>
    public static NativeBuild ToNative(Game game, LauncherPoints points, NativeBaseline baseline)
    {
        var warnings = new List<string>();
        CheckBaseline(game, baseline, warnings);
        var n = Route(game, points, baseline, homesOnly: false, withHomes: true);

        // 99 cap: excess pours down the game's overflow chain.
        var names = Names(game);
        int excess = 0;
        for (int i = 0; i < n.Length; i++)
            if (n[i] > Cap) { excess += n[i] - Cap; n[i] = Cap; }
        if (excess > 0)
        {
            int moved = excess;
            foreach (var name in Overflow(game))
            {
                int k = Array.IndexOf(names, name);
                int take = Math.Min(Cap - n[k], excess);
                n[k] += take;
                excess -= take;
                if (excess == 0) break;
            }
            warnings.Add($"{moved - excess} {game} point(s) past 99 moved down the overflow chain ({string.Join(", ", Overflow(game))}).");
            if (excess > 0)
                warnings.Add($"{excess} {(excess == 1 ? "point" : "points")} could not be placed in {Saves.GameNames.Short(game)} (all stats at 99); its soul level is {excess} below the launcher's.");
        }

        AddSoftCapHints(game, points, baseline, n, warnings);
        warnings.Add(DesignWarning);
        if (game == Game.Dsr) warnings.Add(DsrDataWarning);
        return new NativeBuild(game, n, SoulLevel(game, n, baseline), excess, warnings);
    }

    /// <summary>
    /// Baseline + routed points, before the 99 cap. With withHomes false, home stats get no points (used by the
    /// respec solver to find what the guest routes alone contribute).
    /// </summary>
    static int[] Route(Game game, LauncherPoints p, NativeBaseline b, bool homesOnly, bool withHomes)
    {
        var n = b.Stats.ToArray();
        if (withHomes)
        {
            var home = Homes(game);
            for (int i = 0; i < n.Length; i++) n[i] += p[home[i]];
        }
        if (homesOnly) return n;

        switch (game)
        {
            case Game.Dsr:
            {
                // Launcher VIT and ADP: half to END (primary, gets the odd point), half to RES until the fill limit.
                int vit = p[LauncherStat.Vit], adp = p[LauncherStat.Adp];
                int primary = (vit + 1) / 2 + (adp + 1) / 2;
                int secondary = vit / 2 + adp / 2;
                int res = IndexOf(game, "RES"), end = IndexOf(game, "END");
                int toRes = Math.Min(secondary, Math.Max(0, DsrResistanceFill - b.Stats[res]));
                n[res] += toRes;
                n[end] += primary + secondary - toRes;
                break;
            }
            case Game.Ds2:
            {
                // Launcher LCK: half to ADP (primary), half to DEX until the fill limit.
                int lck = p[LauncherStat.Lck];
                int dex = IndexOf(game, "DEX"), adp = IndexOf(game, "ADP");
                int toDex = Math.Min(lck / 2, Math.Max(0, Ds2DexterityFill - b.Stats[dex]));
                n[dex] += toDex;
                n[adp] += lck - toDex;
                break;
            }
            case Game.Ds3:
            {
                // Launcher ADP: half to VIT (primary), half to END until the fill limit.
                int adpPts = p[LauncherStat.Adp];
                int end = IndexOf(game, "END"), vit = IndexOf(game, "VIT");
                int toEnd = Math.Min(adpPts / 2, Math.Max(0, Ds3EnduranceFill - b.Stats[end]));
                n[end] += toEnd;
                n[vit] += adpPts - toEnd;
                break;
            }
        }
        return n;
    }

    static void AddSoftCapHints(Game game, LauncherPoints p, NativeBaseline b, int[] n, List<string> warnings)
    {
        int guestShare(string stat) => Route(game, p, b, false, false)[IndexOf(game, stat)] - b.Stats[IndexOf(game, stat)];
        switch (game)
        {
            case Game.Dsr:
                if (n[IndexOf(game, "END")] > 40 && guestShare("END") > 0)
                    warnings.Add($"DSR END {n[IndexOf(game, "END")]} is past the stamina cap (40); launcher VIT/ADP points there add equip load only.");
                if (n[IndexOf(game, "RES")] > 30)
                    warnings.Add($"DSR RES {n[IndexOf(game, "RES")]} is past its last soft cap (30); launcher LCK points there add little in DSR.");
                break;
            case Game.Ds2:
                if (n[IndexOf(game, "DEX")] > 40 && guestShare("DEX") > 0)
                    warnings.Add($"DS2 DEX {n[IndexOf(game, "DEX")]} is past the attack-bonus soft cap (40) partly from launcher LCK points.");
                break;
            case Game.Ds3:
                if (n[IndexOf(game, "END")] > 40 && guestShare("END") > 0)
                    warnings.Add($"DS3 END {n[IndexOf(game, "END")]} is past the stamina cap (40) partly from launcher ADP points.");
                break;
        }
    }

    // ------------------------------------------------------------------ soul level

    /// <summary>SL of native stats relative to the linked baseline: baseline SL + points above baseline (exact in all three games).</summary>
    public static int SoulLevel(Game game, IReadOnlyList<int> stats, NativeBaseline baseline)
    {
        if (stats.Count != Names(game).Length) throw new ArgumentException($"{game} has {Names(game).Length} stats", nameof(stats));
        int sl = baseline.SoulLevel;
        for (int i = 0; i < stats.Count; i++) sl += stats[i] - baseline.Stats[i];
        return sl;
    }

    /// <summary>
    /// SL from the stats alone. DS2: sum - 53, DS3: sum - 89 (both verified on Michael's saves, class-free).
    /// DSR: start SL + sum - class start sum, so the class is required; returns null without a known class.
    /// </summary>
    public static int? SoulLevelFromStats(Game game, IReadOnlyList<int> stats, string? dsrClass = null)
    {
        if (stats.Count != Names(game).Length) throw new ArgumentException($"{game} has {Names(game).Length} stats", nameof(stats));
        int sum = stats.Sum();
        return game switch
        {
            Game.Ds2 => sum - 53,
            Game.Ds3 => sum - 89,
            Game.Dsr => dsrClass is not null && StatClassTables.Start(Game.Dsr, dsrClass) is { } s ? s.Sl + sum - s.Sum : null,
            _ => throw new ArgumentOutOfRangeException(nameof(game)),
        };
    }

    static void CheckBaseline(Game game, NativeBaseline b, List<string> warnings)
    {
        if (b.Game != game) throw new ArgumentException($"baseline is for {b.Game}, not {game}", nameof(b));
        if (b.Stats.Count != Names(game).Length) throw new ArgumentException($"{game} baseline needs {Names(game).Length} stats", nameof(b));
        foreach (var v in b.Stats)
            if (v < 1 || v > Cap) throw new ArgumentOutOfRangeException(nameof(b), $"baseline stat {v} outside 1-99");
        int? expect = SoulLevelFromStats(game, b.Stats, game == Game.Dsr ? b.ClassName : null);
        if (expect is { } e && e != b.SoulLevel)
            warnings.Add($"{game} baseline SL {b.SoulLevel} does not match its stats (expected {e}); SL is computed relative to the baseline.");
    }

    // ------------------------------------------------------------------ native -> launcher

    /// <summary>
    /// Reads a game's stats back into the launcher after the game exits.
    /// <paramref name="written"/> is what the launcher wrote before launch (null if unknown: then the launcher
    /// compares against what it would write now, and says so). Level-ups credit each gained native point to its
    /// home launcher stat. Decreases (respec) re-solve the home stats, keeping the game's guest points when possible.
    /// Every accepted result is verified: <c>ToNative(game, result) == read</c>.
    /// </summary>
    public static SyncResult ReadBack(Game game, LauncherPoints current, NativeBaseline baseline,
        IReadOnlyList<int>? written, IReadOnlyList<int> read, int readSoulLevel)
    {
        var warnings = new List<string>();
        var names = Names(game);
        if (read.Count != names.Length)
            return Refuse(current, $"{game} save has {read.Count} stats, expected {names.Length}.");
        for (int i = 0; i < read.Count; i++)
            if (read[i] < 1 || read[i] > Cap) return Refuse(current, $"{game} {names[i]} = {read[i]} is outside 1-99.");

        var nowWrite = ToNative(game, current, baseline);
        IReadOnlyList<int> w;
        if (written is null)
        {
            w = nowWrite.Stats;
            warnings.Add($"No record of what was written to the {game} save; compared against what the launcher would write now (save may have changed outside the launcher).");
        }
        else
        {
            if (written.Count != names.Length) return Refuse(current, $"written {game} snapshot has {written.Count} stats.");
            w = written;
            if (!w.SequenceEqual(nowWrite.Stats))
                warnings.Add($"The {game} snapshot differs from what the launcher would write now; the master character changed after the save was written.");
        }

        int expectSl = SoulLevel(game, read, baseline);
        if (readSoulLevel != expectSl)
            return Refuse(current, $"{game} save SL {readSoulLevel} does not add up (baseline SL {baseline.SoulLevel} + points above baseline = {expectSl}): edited save or wrong class.");
        int writtenSl = SoulLevel(game, w, baseline);
        if (readSoulLevel < writtenSl)
            return Refuse(current, $"{game} SL went down ({writtenSl} -> {readSoulLevel}); not a level-up or a respec.");
        for (int i = 0; i < read.Count; i++)
            if (read[i] < baseline.Stats[i])
                return Refuse(current, $"{game} {names[i]} = {read[i]} is below the linked baseline {baseline.Stats[i]}.");

        bool anyDown = false, anyChange = false;
        for (int i = 0; i < read.Count; i++)
        {
            if (read[i] != w[i]) anyChange = true;
            if (read[i] < w[i]) anyDown = true;
        }
        if (!anyChange) return new SyncResult(SyncKind.Unchanged, current, warnings);

        if (!anyDown)
        {
            // Level-up: credit each gained native point to its home launcher stat.
            var p = current.Values.ToArray();
            var home = Homes(game);
            for (int i = 0; i < read.Count; i++) p[(int)home[i]] += read[i] - w[i];
            if (p.Any(v => v > LauncherPoints.MaxPerStat))
                return Refuse(current, $"{game} level-up would push a launcher stat past {LauncherPoints.MaxPerStat} points.");
            var next = new LauncherPoints(p);
            if (!ToNative(game, next, baseline).Stats.SequenceEqual(read))
                return Refuse(current, $"{game} level-up does not re-write to the same stats (translator bug or a stat on the 99 overflow chain); left unchanged.");
            return new SyncResult(SyncKind.LevelUp, next, warnings);
        }

        // Respec (or outside edit that lowered a stat): keep as many of this game's guest points as still fit
        // (largest guest stat gives up one point at a time), and move the rest to home stats.
        var guests = GuestStats(game);
        var trial = current;
        LauncherPoints? solved;
        while ((solved = SolveHomes(game, trial, baseline, read)) is null && guests.Any(g => trial[g] > 0))
        {
            var largest = guests.OrderByDescending(g => trial[g]).First();
            trial = trial.With(largest, trial[largest] - 1);
        }
        if (solved is not null && !trial.Equals(current))
            warnings.Add($"{game} respec left room for fewer guest points: {string.Join(", ", guests.Where(g => trial[g] != current[g]).Select(g => $"launcher {LauncherPoints.NameOf(g)} {current[g]} -> {trial[g]}"))}; those points moved to home stats.");
        if (solved is null || !ToNative(game, solved, baseline).Stats.SequenceEqual(read))
            return Refuse(current, $"{game} respec could not be solved exactly; left unchanged.");
        warnings.Add($"In-game respec in {game} was applied to the master character; the other two games change too. Show the preview before saving.");
        if (game == Game.Dsr) warnings.Add("DSR has no respec: a DSR stat went down, so the save was edited outside the game.");
        return new SyncResult(SyncKind.Respec, solved, warnings);
    }

    /// <summary>Keeps the guest stats of <paramref name="current"/> and solves every home stat so the game shows exactly <paramref name="read"/>; null if impossible.</summary>
    static LauncherPoints? SolveHomes(Game game, LauncherPoints current, NativeBaseline b, IReadOnlyList<int> read)
    {
        var p = current.Values.ToArray();
        var home = Homes(game);
        foreach (var h in home) p[(int)h] = 0;
        var guestOnly = Route(game, new LauncherPoints(p), b, homesOnly: false, withHomes: false);
        for (int i = 0; i < read.Count; i++)
        {
            int v = read[i] - guestOnly[i];
            if (v < 0 || v > LauncherPoints.MaxPerStat) return null;
            p[(int)home[i]] = v;
        }
        return new LauncherPoints(p);
    }

    /// <summary>
    /// First link of an already-levelled character: every point above the class baseline goes to its home stat.
    /// Guest stats of that game start at 0.
    /// </summary>
    public static SyncResult Import(Game game, NativeBaseline baseline, IReadOnlyList<int> read, int readSoulLevel)
    {
        var r = ReadBack(game, LauncherPoints.Zero, baseline, baseline.Stats, read, readSoulLevel);
        return r.Kind == SyncKind.Unchanged ? r with { Kind = SyncKind.LevelUp } : r;
    }

    /// <summary>Reads stats by name from a reader's <see cref="GameCharacter"/>, in <see cref="StatNames"/> order.</summary>
    public static int[] StatsOf(GameCharacter character)
    {
        var names = Names(character.Game);
        var result = new int[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            var hit = character.Stats.Where(kv => kv.Key == names[i]).ToArray();
            if (hit.Length != 1) throw new ArgumentException($"{character.Game} character has {hit.Length} '{names[i]}' entries", nameof(character));
            result[i] = hit[0].Value;
        }
        return result;
    }

    static SyncResult Refuse(LauncherPoints current, string why) => new(SyncKind.Refused, current, [why]);

    // ------------------------------------------------------------------ self-check

    /// <summary>
    /// Checks one launcher build against every rule the design promises, in all three games. Returns the
    /// failures (empty = pass). Uses <paramref name="rng"/> for the random level-up and respec probes.
    /// </summary>
    public static (List<string> Failures, long Checks, int Respecs) CheckRoundTrip(LauncherPoints p, IReadOnlyDictionary<Game, NativeBaseline> baselines, Random rng)
    {
        var fail = new List<string>();
        long checks = 0;
        int respecs = 0;
        void Check(bool ok, string what) { checks++; if (!ok) fail.Add($"{what} | {p}"); }

        var games = baselines.Keys.ToArray();
        var built = games.ToDictionary(g => g, g => ToNative(g, p, baselines[g]));

        foreach (var g in games)
        {
            var b = baselines[g];
            var w = built[g];
            // 1. Budget: every point is one native point; SL = baseline SL + P (minus unplaced).
            Check(w.Stats.Select((v, i) => v >= b.Stats[i] && v <= Cap).All(x => x), $"{g}: native outside [baseline, 99]");
            Check(w.Stats.Sum() - b.Stats.Sum() + w.UnplacedPoints == p.Total, $"{g}: native points != launcher points");
            Check(w.SoulLevel == b.SoulLevel + p.Total - w.UnplacedPoints, $"{g}: SL != baseline SL + P");

            // 2. Stability: syncing an untouched save changes nothing.
            var same = ReadBack(g, p, b, w.Stats, w.Stats, w.SoulLevel);
            Check(same.Kind == SyncKind.Unchanged && same.Points.Equals(p), $"{g}: untouched save drifted");

            // 3. Every single in-game level-up round-trips exactly and never lowers another game.
            for (int i = 0; i < w.Stats.Count; i++)
            {
                if (w.Stats[i] >= Cap) continue;
                var r = w.Stats.ToArray();
                r[i]++;
                VerifyLevelUp(g, p, baselines, built, w.Stats, r, w.SoulLevel + 1, $"{g} {Names(g)[i]}+1", Check);
            }

            // 4. A random multi-stat level-up session.
            {
                var r = w.Stats.ToArray();
                int gained = 0;
                for (int i = 0; i < r.Length; i++)
                {
                    int add = Math.Min(rng.Next(0, 6), Cap - r[i]);
                    r[i] += add;
                    gained += add;
                }
                if (gained > 0) VerifyLevelUp(g, p, baselines, built, w.Stats, r, w.SoulLevel + gained, $"{g} session +{gained}", Check);
            }

            // 5. Respec at the same SL (DS2 Soul Vessel / DS3 Rosaria): must be solved exactly, or refused, never drift.
            if (g != Game.Dsr)
            {
                int spend = w.Stats.Sum() - b.Stats.Sum();
                var r = b.Stats.ToArray();
                int guard = 0;
                while (spend > 0 && guard++ < 100000)
                {
                    int i = rng.Next(r.Length);
                    if (r[i] < Cap) { r[i]++; spend--; }
                }
                if (spend == 0 && !r.SequenceEqual(w.Stats))
                {
                    var rs = ReadBack(g, p, b, w.Stats, r, w.SoulLevel);
                    respecs++;
                    Check(rs.Kind == SyncKind.Respec, $"{g}: respec not accepted ({string.Join("; ", rs.Warnings)})");
                    if (rs.Accepted)
                    {
                        Check(ToNative(g, rs.Points, b).Stats.SequenceEqual(r), $"{g}: respec does not re-write exactly");
                        Check(rs.Points.Total == p.Total - w.UnplacedPoints, $"{g}: respec changed the level");
                        // and a second sync of the same respecced save is a no-op
                        var again = ReadBack(g, rs.Points, b, r, r, w.SoulLevel);
                        Check(again.Kind == SyncKind.Unchanged && again.Points.Equals(rs.Points), $"{g}: respec drifted on re-sync");
                    }
                }
            }

            // 6. Import: a character levelled natively from its class row comes back exactly.
            {
                var r = b.Stats.ToArray();
                int n = rng.Next(0, 120);
                for (int k = 0; k < n; k++) { int i = rng.Next(r.Length); if (r[i] < Cap) r[i]++; }
                var imp = Import(g, b, r, SoulLevel(g, r, b));
                Check(imp.Accepted && ToNative(g, imp.Points, b).Stats.SequenceEqual(r), $"{g}: import does not re-write exactly");
            }
        }

        // 7. Monotone: one more launcher point in any stat never lowers a native stat and adds exactly one point (or one unplaced).
        foreach (var s in Enum.GetValues<LauncherStat>())
        {
            if (p[s] >= LauncherPoints.MaxPerStat) continue;
            var q = p.With(s, p[s] + 1);
            foreach (var g in games)
            {
                var a = built[g];
                var c = ToNative(g, q, baselines[g]);
                Check(c.Stats.Select((v, i) => v >= a.Stats[i]).All(x => x), $"{g}: +1 {LauncherPoints.NameOf(s)} lowered a stat");
                Check(c.Stats.Sum() + c.UnplacedPoints == a.Stats.Sum() + a.UnplacedPoints + 1, $"{g}: +1 {LauncherPoints.NameOf(s)} is not one native point");
            }
        }
        return (fail, checks, respecs);
    }

    static void VerifyLevelUp(Game g, LauncherPoints p, IReadOnlyDictionary<Game, NativeBaseline> baselines,
        Dictionary<Game, NativeBuild> built, IReadOnlyList<int> w, int[] r, int readSl, string label, Action<bool, string> check)
    {
        var b = baselines[g];
        var res = ReadBack(g, p, b, w, r, readSl);
        check(res.Kind == SyncKind.LevelUp, $"{label}: not accepted as level-up ({string.Join("; ", res.Warnings)})");
        if (!res.Accepted) return;
        int gained = r.Sum() - w.Sum();
        check(res.Points.Total == p.Total + gained, $"{label}: launcher gained {res.Points.Total - p.Total}, expected {gained}");
        check(ToNative(g, res.Points, b).Stats.SequenceEqual(r), $"{label}: does not re-write exactly");
        // Writing the result and syncing again without play is a no-op (no drift).
        var again = ReadBack(g, res.Points, b, r, r, readSl);
        check(again.Kind == SyncKind.Unchanged && again.Points.Equals(res.Points), $"{label}: re-sync drifted");
        foreach (var other in baselines.Keys)
        {
            if (other == g) continue;
            var before = built[other];
            var after = ToNative(other, res.Points, baselines[other]);
            check(after.Stats.Select((v, i) => v >= before.Stats[i]).All(x => x), $"{label}: lowered a stat in {other}");
            check(after.Stats.Sum() + after.UnplacedPoints == before.Stats.Sum() + before.UnplacedPoints + gained,
                $"{label}: {other} did not gain exactly {gained} point(s)");
        }
    }

    /// <summary>
    /// Runs <see cref="CheckRoundTrip"/> on <paramref name="builds"/> random characters (random classes in each
    /// game, low/medium/high/near-99 builds), plus multi-game play sequences, and returns the totals.
    /// </summary>
    public static RoundTripReport RunRandomSelfCheck(int builds = 10000, int seed = 1)
    {
        var rng = new Random(seed);
        var failures = new List<string>();
        long checks = 0;
        int respecs = 0;

        // Class tables must agree with each game's SL rule.
        foreach (var g in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
            foreach (var c in StatClassTables.ClassNames(g))
            {
                var b = StatClassTables.Baseline(g, c);
                checks++;
                if (SoulLevelFromStats(g, b.Stats, c) != b.SoulLevel) failures.Add($"class table {g} {c}: SL does not match stats");
            }

        for (int k = 0; k < builds; k++)
        {
            var baselines = RandomBaselines(rng);
            var p = RandomPoints(rng, k);
            var one = CheckRoundTrip(p, baselines, rng);
            failures.AddRange(one.Failures);
            checks += one.Checks;
            respecs += one.Respecs;

            // Multi-game sequence: play a random game, level, read back, repeat. The launcher must always
            // re-write each game exactly as it was read, and never lower any game.
            var cur = p;
            for (int step = 0; step < 6; step++)
            {
                var g = (Game)rng.Next(3);
                var b = baselines[g];
                var w = ToNative(g, cur, b);
                var r = w.Stats.ToArray();
                int gained = 0;
                for (int t = rng.Next(1, 8); t > 0; t--)
                {
                    int i = rng.Next(r.Length);
                    if (r[i] < Cap && cur.Total + gained < 600) { r[i]++; gained++; }
                }
                var res = ReadBack(g, cur, b, w.Stats, r, w.SoulLevel + gained);
                checks++;
                if (gained > 0 && res.Kind != SyncKind.LevelUp) { failures.Add($"sequence {g}: refused ({string.Join("; ", res.Warnings)}) | {cur}"); break; }
                checks++;
                if (!ToNative(g, res.Points, b).Stats.SequenceEqual(r)) { failures.Add($"sequence {g}: drift | {cur}"); break; }
                foreach (var other in baselines.Keys)
                {
                    checks++;
                    var before = ToNative(other, cur, baselines[other]).Stats;
                    var after = ToNative(other, res.Points, baselines[other]).Stats;
                    if (after.Where((v, i) => v < before[i]).Any()) failures.Add($"sequence {g}: lowered {other} | {cur}");
                }
                cur = res.Points;
            }
        }
        return new RoundTripReport(builds, checks, respecs, failures);
    }

    static Dictionary<Game, NativeBaseline> RandomBaselines(Random rng)
    {
        var d = new Dictionary<Game, NativeBaseline>();
        foreach (var g in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
        {
            var names = StatClassTables.ClassNames(g);
            d[g] = StatClassTables.Baseline(g, names[rng.Next(names.Count)]);
        }
        return d;
    }

    static LauncherPoints RandomPoints(Random rng, int k)
    {
        var p = new int[LauncherPoints.StatCount];
        switch (k % 5)
        {
            case 0: for (int i = 0; i < p.Length; i++) p[i] = rng.Next(0, 6); break;              // early game
            case 1: for (int i = 0; i < p.Length; i++) p[i] = rng.Next(0, 31); break;             // mid game
            case 2: for (int i = 0; i < p.Length; i++) p[i] = rng.Next(0, 99); break;             // anything
            case 3: p[rng.Next(p.Length)] = rng.Next(60, 99); p[rng.Next(p.Length)] = rng.Next(60, 99);
                    for (int i = 0; i < p.Length; i++) p[i] = Math.Max(p[i], rng.Next(0, 20)); break; // two maxed stats
            default: for (int i = 0; i < p.Length; i++) p[i] = rng.Next(85, 99); break;           // near all-99 (overflow)
        }
        return new LauncherPoints(p);
    }
}
