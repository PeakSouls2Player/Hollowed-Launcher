using DSCollection.Core.Model;
using DSCollection.Core.Stats;

namespace DSCollection.Core.Planner;

/// <summary>A requirement the plan does not meet in one game: the native stat, what the item needs, what the plan gives.</summary>
public sealed record Shortfall(string Stat, int Needed, int Have);

/// <summary>Attack rating by element (physical, magic, fire, lightning, dark) and in total, at the planned stats.</summary>
public sealed record AttackRating(double[] Parts, int Upgrade)
{
    public int Total => (int)Math.Floor(Parts.Sum());
}

/// <summary>One planned item in one game.</summary>
public sealed record ItemCheck(PlanSlot? Slot, GearItem Item, GearVariant? Variant, IReadOnlyList<Shortfall> Missing, AttackRating? Attack, int? Casts)
{
    /// <summary>The item exists in this game (as its own item, a port, or a counterpart).</summary>
    public bool InGame => Variant is { Available: true };
    public bool Usable => InGame && Missing.Count == 0;
}

public sealed record GameReport(
    Game Game,
    NativeBuild Build,
    long? SoulsNeeded,
    double Weight,
    double MaxLoad,
    RollClass Roll,
    int SlotsAvailable,
    int SlotsUsed,
    (int Agility, int RollFrames)? Ds2Agility,
    IReadOnlyList<ItemCheck> Items,
    IReadOnlyList<string> Notes)
{
    public NativeStats Stats => new(Build.Named);
    public double LoadRatio => MaxLoad <= 0 ? 0 : Weight / MaxLoad;
    public bool AllMet => Items.All(i => !i.InGame || i.Missing.Count == 0) && SlotsUsed <= SlotsAvailable && Roll != RollClass.Overloaded;
}

public sealed record PlanReport(BuildPlan Plan, IReadOnlyDictionary<Game, GameReport> Games, LauncherPoints? Current = null)
{
    /// <summary>Stats the plan lowers below the character's current points: reaching it needs a respec (DS3 Rosaria, DS2 Soul Vessel).</summary>
    public IReadOnlyList<LauncherStat> Lowered => Current == null ? [] :
        Enum.GetValues<LauncherStat>().Where(s => Plan.Points[s] < Current[s]).ToArray();

    public bool AllMet => Games.Values.All(g => g.AllMet);
}

/// <summary>
/// Checks a <see cref="BuildPlan"/> against each game's real requirements: the launcher points go through
/// <see cref="StatTranslator"/> (one point = one native point; docs/stat-equivalence.md), and each planned item is looked
/// up as that game's own item or GearPort's port of it. Pure: no I/O after <see cref="PlannerData"/> is loaded.
/// </summary>
public sealed class BuildPlanner
{
    public static readonly Game[] Games = [Game.Ds3, Game.Ds2, Game.Dsr];

    readonly PlannerData _data;
    readonly IReadOnlyDictionary<Game, NativeBaseline> _baselines;

    /// <param name="baselines">Each game's class row at link time. Default: Deprived in all three, the recommended start.</param>
    public BuildPlanner(PlannerData data, IReadOnlyDictionary<Game, NativeBaseline>? baselines = null)
    {
        _data = data;
        _baselines = baselines ?? Games.ToDictionary(g => g, StatClassTables.Deprived);
    }

    public PlannerData Data => _data;

    public NativeBaseline Baseline(Game game) => _baselines.TryGetValue(game, out var b) ? b : StatClassTables.Deprived(game);

    /// <param name="current">The character's points now, for "souls needed". Null: counted from the class baseline.</param>
    public PlanReport Evaluate(BuildPlan plan, LauncherPoints? current = null)
    {
        var games = new Dictionary<Game, GameReport>();
        foreach (var g in Games) games[g] = EvaluateGame(g, plan, current);
        return new PlanReport(plan, games, current);
    }

    GameReport EvaluateGame(Game game, BuildPlan plan, LauncherPoints? current)
    {
        var baseline = Baseline(game);
        var build = StatTranslator.ToNative(game, plan.Points, baseline);
        var stats = new NativeStats(build.Named);
        var notes = new List<string>();

        int fromSl = current != null ? StatTranslator.ToNative(game, current, baseline).SoulLevel : baseline.SoulLevel;
        long? souls = GameRules.SoulsBetween(game, fromSl, build.SoulLevel, _data);

        var items = new List<ItemCheck>();
        double weight = 0, loadRate = 1;
        foreach (var (slot, pg) in plan.Gear.OrderBy(k => k.Key))
        {
            var item = _data.Item(pg.Ds3Id);
            if (item == null) { notes.Add($"{slot}: item {pg.Ds3Id} is not in the planner data"); continue; }
            if (BuildPlan.IsRing(slot) && slot - PlanSlot.Ring1 >= GameRules.RingSlots(game))
            {
                notes.Add($"{item.Name} is not worn here: this game has {GameRules.RingSlots(game)} ring slots.");
                continue;
            }
            var v = item.In(game);
            bool twoHand = plan.TwoHand && slot == PlanSlot.R1;
            var missing = v is { Available: true } ? Check(game, v.Requirements, stats, twoHand) : [];
            AttackRating? ar = null;
            if (v is { Available: true } && item.IsHand && missing.Count == 0) ar = Attack(game, item, v, pg, stats, twoHand);
            items.Add(new ItemCheck(slot, item, v, missing, ar, null));
            if (v is not { Available: true }) continue;
            if (!BuildPlan.IsRing(slot) || GameRules.RingsCount(game)) weight += v.Weight;
            if (v.LoadRate > 0) loadRate *= v.LoadRate;
        }

        int slotsUsed = 0;
        var catalysts = items.Where(i => i.Slot is PlanSlot s && BuildPlan.IsHand(s) && i.Usable).Select(i => i.Item.Kind).ToHashSet();
        var uncastable = new SortedSet<string>();
        foreach (int id in plan.Spells)
        {
            var item = _data.Item(id);
            if (item == null) continue;
            var v = item.In(game);
            var missing = v is { Available: true } ? Check(game, v.Requirements, stats, false) : [];
            if (v is { Available: true }) slotsUsed += Math.Max(1, v.Slots);
            int? casts = item.Casts?.For(game, stats[StatName(game, "ATN")]);
            items.Add(new ItemCheck(null, item, v, missing, null, casts));
            if (v is { Available: true } && item.School.Length > 0 && !GameRules.CatalystsFor(item.School).Any(catalysts.Contains))
                uncastable.Add(item.School);
        }
        foreach (var school in uncastable)
            notes.Add($"No usable {CatalystName(school)} in hand here, so the {Plural(school)} cannot be cast.");

        double maxLoad = GameRules.EquipLoad(game, stats) * loadRate;
        var roll = GameRules.Roll(game, maxLoad <= 0 ? 0 : weight / maxLoad);
        int slots = GameRules.AttunementSlots(game, stats[StatName(game, "ATN")]);
        var agility = game == Game.Ds2 ? GameRules.Ds2Agility(stats["ADP"], stats["ATN"]) : ((int, int)?)null;
        if (build.UnplacedPoints > 0) notes.Add($"{build.UnplacedPoints} points have nowhere to go (every stat is 99)");
        if (items.Any(i => i.Variant is { Installed: false } && i.Variant.Via != "pending"))
            notes.Add("Some items are GearPort's DSR ports that are built but not installed in the game yet (GearPort install-dsr.cmd).");
        if (items.Any(i => i.Variant?.Via == "pending"))
            notes.Add("Some items are GearPort ports not installed in this game yet; their numbers are the source item's (GearPort copies them).");
        return new GameReport(game, build, souls, Math.Round(weight, 2), Math.Round(maxLoad, 2), roll, slots, slotsUsed, agility, items, notes);
    }

    static string StatName(Game game, string stat) => stat;

    static string CatalystName(string school) => school switch
    {
        "sorcery" => "staff", "miracle" => "talisman or chime", "pyromancy" => "pyromancy flame", _ => "staff or chime",
    };

    static string Plural(string school) => school switch
    {
        "sorcery" => "sorceries", "miracle" => "miracles", "pyromancy" => "pyromancies", _ => "hexes",
    }; // ATN, STR, DEX, INT, FTH are spelled the same in every game

    static List<Shortfall> Check(Game game, IReadOnlyList<int> req, NativeStats stats, bool twoHand)
    {
        var list = new List<Shortfall>();
        for (int i = 0; i < Req.Names.Length && i < req.Count; i++)
        {
            if (req[i] <= 0) continue;
            string stat = Req.Names[i];
            if (!stats.Has(stat)) continue;   // LCK outside DS3
            int have = stats[stat];
            if (i == Req.Str && twoHand) have = (int)Math.Floor(have * 1.5);
            if (have < req[i]) list.Add(new Shortfall(stat, req[i], have));
        }
        return list;
    }

    /// <summary>
    /// Attack rating at the planned stats for DS3 and DSR, from the games' own params: base x reinforce rate, plus for
    /// each element the scaling of every stat that element uses x the CalcCorrectGraph curve. DS3 uses
    /// AttackElementCorrectParam for which stats scale which element; DSR scales physical with STR/DEX and magic with
    /// INT/FTH on the weapon's one curve. DS2 is not modelled (null). Not checked against the in-game menu.
    /// </summary>
    public AttackRating? Attack(Game game, GearItem item, GearVariant v, PlannedGear pg, NativeStats stats, bool twoHand)
    {
        if (game == Game.Ds2) return null;
        int row = game == Game.Ds3 ? v.Id + Math.Clamp(pg.Infusion, 0, 15) * 100 : v.Id;
        var w = _data.Ar(game, row) ?? _data.Ar(game, v.Id);
        if (w == null) return null;
        int level = pg.Upgrade < 0 ? w.MaxLevel : Math.Min(pg.Upgrade, w.MaxLevel);
        var rf = _data.ReinforceRow(game, w.Reinforce + level) ?? _data.ReinforceRow(game, w.Reinforce) ?? new Reinforce([1, 1, 1, 1, 1], [1, 1, 1, 1, 1]);

        double[] statValues =
        [
            twoHand ? Math.Floor(stats["STR"] * 1.5) : stats["STR"], stats["DEX"], stats["INT"], stats["FTH"], stats.Has("LCK") ? stats["LCK"] : 0,
        ];
        string[] elementStats = game == Game.Ds3
            ? _data.Elements(w.ElementCorrect) ?? ["SD", "I", "IF", "F", "IF"]
            : ["SD", "IF", "", "", ""];
        var parts = new double[5];
        for (int e = 0; e < 5; e++)
        {
            double b = w.Atk[e] * rf.Atk[e];
            if (b <= 0) continue;
            var graph = _data.Graph(game, w.Graph[e]) ?? _data.Graph(game, 0);
            double bonus = 0;
            foreach (char c in elementStats[e])
            {
                int s = "SDIFL".IndexOf(c);
                if (s < 0) continue;
                double scale = w.Scale[s] * rf.Scale[s] / 100.0;
                if (scale <= 0 || graph == null) continue;
                bonus += b * scale * graph.At(statValues[s]) / 100.0;
            }
            parts[e] = Math.Floor(b) + Math.Floor(bonus);
        }
        return new AttackRating(parts, level);
    }

    /// <summary>
    /// The fewest extra launcher points that make every planned item usable in <paramref name="games"/>: raises the
    /// home launcher stat of whichever native stat falls short, one point at a time. Two-handing is honoured. Points
    /// already in the plan are never lowered.
    /// </summary>
    public LauncherPoints MeetRequirements(BuildPlan plan, IEnumerable<Game>? games = null)
    {
        var targets = (games ?? Games).ToArray();
        var p = plan.Points;
        for (int guard = 0; guard < 2000; guard++)
        {
            Shortfall? first = null;
            Game where = Game.Ds3;
            var trial = plan.Clone();
            trial.Points = p;
            foreach (var g in targets)
            {
                var report = EvaluateGame(g, trial, null);
                var need = report.Items.Where(i => i.InGame).SelectMany(i => i.Missing).FirstOrDefault();
                if (need != null) { first = need; where = g; break; }
            }
            if (first == null) return p;
            var home = StatTranslator.HomeOf(where, first.Stat);
            if (p[home] >= LauncherPoints.MaxPerStat) return p;
            p = p.With(home, p[home] + 1);
        }
        return p;
    }
}
