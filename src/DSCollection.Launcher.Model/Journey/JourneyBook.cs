using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Journey;

/// <summary>How a read of a save is counted.</summary>
public enum ObserveMode
{
    /// <summary>A read after play (launcher start, back from a game): everything that changed was played.</summary>
    Play,
    /// <summary>A read right after the launcher wrote the save: souls and levels changed by the sync are not earnings.
    /// Play time, deaths, lords and bonfires still count (the writers leave them as they are).</summary>
    AfterSync,
}

/// <summary>One world's figures for the Overview.</summary>
public sealed record WorldTotals(Game Game, long PlaySeconds, int Deaths, long SoulsEarned, bool SoulsEstimated, int BossesFelled,
    int BossesTotal, int BonfiresLit, int Sessions, int HighestSoulLevel, int HighestNewGamePlus, DateTimeOffset? LastPlayed);

/// <summary>How far through a world the character is (<see cref="JourneyBook.Completion"/>).</summary>
public sealed record WorldCompletion(Game Game, double Share, int BossesFelled, int BossesTotal, int BonfiresLit, int BonfiresTotal, int SteamEarned, int SteamTracked);

public sealed record AreaDeaths(Game Game, string Area, int Deaths);

/// <summary>Play time on one day (local), per world, from the sessions that ended that day.</summary>
public sealed record PlayDay(DateOnly Day, IReadOnlyDictionary<Game, long> Seconds)
{
    public long Total => Seconds.Values.Sum();
}

public sealed record BossDeaths(Game Game, string BossId, string Name, string Area, int Deaths, bool Flawless);

/// <summary>
/// The journey: keeps <see cref="JourneyJournal"/> up to date from reads of the saves and answers the Journey page's
/// questions (totals, deaths by area, the hardest lords, the timeline, achievements). Saves are only read, never written.
/// </summary>
/// <remarks>
/// Deaths by area are attributed per session: a session's deaths go to the area of the lord felled in it (the last one
/// in play order), otherwise to the area the character was pushing into when the session began (the latest bonfire lit
/// or lord felled), otherwise to the first bonfire lit in the session. A save only keeps a death total, so this is the
/// closest the launcher can get without the in-game overlay reporting each death.
/// </remarks>
public sealed class JourneyBook
{
    readonly object _gate = new();
    readonly JourneyAtlas _atlas;
    readonly Achievements _achievements;

    readonly SteamAchievements _steam;

    public JourneyBook(string? path = null, JourneyAtlas? atlas = null, Achievements? achievements = null, SteamAchievements? steam = null)
    {
        Path = path ?? System.IO.Path.Combine(LauncherSettings.DefaultDirectory, "journey.json");
        _atlas = atlas ?? JourneyAtlas.Default;
        _achievements = achievements ?? Achievements.Default;
        _steam = steam ?? SteamAchievements.Default;
        Journal = LoadOrNew(Path, out var problem);
        LoadProblem = problem;
    }

    public string Path { get; }
    public JourneyJournal Journal { get; private set; }
    public JourneyAtlas Atlas => _atlas;
    public Achievements AchievementList => _achievements;
    /// <summary>Why journey.json could not be read (it was kept aside and a new journal started), or null.</summary>
    public string? LoadProblem { get; }
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;

    /// <summary>Fires after an observation changed the journal (on the observing thread).</summary>
    public event Action? Changed;

    /// <summary>The new timeline entries of each observation that added any (on the observing thread), e.g. for an
    /// "achievement earned" toast.</summary>
    public event Action<IReadOnlyList<JourneyEvent>>? Recorded;

    static JourneyJournal LoadOrNew(string path, out string? problem)
    {
        problem = null;
        if (!File.Exists(path)) return new JourneyJournal();
        try { return JourneyJournal.FromJson(File.ReadAllText(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            problem = ex.Message;
            try { File.Copy(path, path + $".unreadable-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: false); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return new JourneyJournal();
        }
    }

    public void Save()
    {
        lock (_gate)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            string tmp = Path + ".tmp";
            File.WriteAllText(tmp, Journal.ToJson());
            File.Move(tmp, Path, overwrite: true);
        }
    }

    // ------------------------------------------------------------------ recording

    /// <summary>
    /// Compares a fresh read of a world's character with the last one and records what happened. Returns the new timeline
    /// events (empty when nothing changed). Thread-safe; call <see cref="Save"/> afterwards.
    /// </summary>
    public IReadOnlyList<JourneyEvent> Observe(GameCharacter c, ObserveMode mode = ObserveMode.Play)
    {
        var added = new List<JourneyEvent>();
        lock (_gate)
        {
            var now = Now();
            var j = Journal;
            j.Started ??= now;
            var w = j.World(c.Game);
            string realm = Realm(c.Game);
            void Add(JourneyEventKind kind, string text, string? r = null, long? value = null) =>
                added.Add(new JourneyEvent { At = now, Kind = kind, Game = c.Game, Text = text, Ref = r, Value = value });

            var last = w.Last;
            if (last == null)
            {
                CarryIn(w, c, now);
                Add(JourneyEventKind.Began, $"First recorded in {realm}: soul level {c.SoulLevel}, {Plural(c.BossesDefeated.Count, "lord")} felled, {Plural(c.Deaths ?? 0, "death")}, {Clock(c.PlayTimeSeconds ?? 0)} played.");
            }
            else if (!SameRun(last, c, out var why))
            {
                // Another character, or the save went back in time (a backup restored): nothing to count, start again from here.
                Add(JourneyEventKind.Restored, why);
                foreach (var b in c.BossesDefeated) if (!w.BossesFelled.Contains(b)) w.BossesFelled.Add(b);
                foreach (var f in c.BonfiresLit) if (!w.BonfiresLit.Contains(f)) w.BonfiresLit.Add(f);
                w.HighestSoulLevel = Math.Max(w.HighestSoulLevel, c.SoulLevel);
            }
            else
            {
                Count(w, last, c, mode, now, Add);
            }
            w.Last = SaveSnapshot.Of(c, now);

            foreach (var a in _achievements.Evaluate(j, _atlas))
            {
                if (a.Unlocked || a.Goal <= 0 || a.Progress < a.Goal) continue;
                j.Unlocked[a.Def.Id] = now;
                added.Add(new JourneyEvent { At = now, Kind = JourneyEventKind.Achievement, Game = c.Game, Text = $"Achievement: {a.Def.Title}. {a.Def.Description}", Ref = a.Def.Id });
            }

            // The game's own Steam achievements: stamped the first time a read shows them, so an item later used up keeps it.
            var steamEarned = _steam.Evaluate(c.Game, SteamFacts.Of(c, w), _atlas, j.Unlocked)
                .Where(s => s.Status == SteamStatus.Earned && s.EarnedAt == null).ToList();
            foreach (var s in steamEarned) j.Unlocked[s.Def.Key] = now;
            if (last == null && steamEarned.Count > 0)
                Add(JourneyEventKind.Began, $"{Plural(steamEarned.Count, "Steam achievement")} already earned in {realm}, read from the save.");
            else
                foreach (var s in steamEarned)
                    added.Add(new JourneyEvent { At = now, Kind = JourneyEventKind.Achievement, Game = c.Game, Text = $"Steam achievement: {s.Def.Title}. {s.Def.Description}", Ref = s.Def.Key });
            j.Events.AddRange(added);
        }
        if (added.Count > 0)
        {
            Changed?.Invoke();
            Recorded?.Invoke(added);
        }
        return added;
    }

    void CarryIn(WorldJourney w, GameCharacter c, DateTimeOffset now)
    {
        // The save's history before the journal began: totals count, but no area, date or session can be named for it.
        w.FirstSeen = now;
        w.PlaySeconds += c.PlayTimeSeconds ?? 0;
        if (c.Deaths is int d && d > 0) { w.Deaths += d; Bump(w.DeathsByArea, "", d); }
        if (c.SoulMemory is long sm) w.SoulsEarned += sm;
        w.HighestSoulLevel = Math.Max(w.HighestSoulLevel, c.SoulLevel);
        w.HighestNewGamePlus = Math.Max(w.HighestNewGamePlus, c.NewGamePlus ?? 0);
        foreach (var b in c.BossesDefeated) if (!w.BossesFelled.Contains(b)) w.BossesFelled.Add(b);
        foreach (var f in c.BonfiresLit) if (!w.BonfiresLit.Contains(f)) w.BonfiresLit.Add(f);
        w.Frontier = Furthest(c.Game, c.BossesDefeated, c.BonfiresLit) ?? w.Frontier;
    }

    void Count(WorldJourney w, SaveSnapshot last, GameCharacter c, ObserveMode mode, DateTimeOffset now, Action<JourneyEventKind, string, string?, long?> add)
    {
        var game = c.Game;
        int dPlay = Math.Max(0, (c.PlayTimeSeconds ?? 0) - (last.PlayTimeSeconds ?? 0));
        int dDeaths = c.Deaths is int d1 && last.Deaths is int d0 ? Math.Max(0, d1 - d0) : 0;
        var newBosses = c.BossesDefeated.Where(b => !last.Bosses.Contains(b)).OrderBy(b => _atlas.OrderOfBoss(game, b)).ToList();
        var newBonfires = c.BonfiresLit.Where(f => !last.Bonfires.Contains(f)).OrderBy(f => _atlas.OrderOfBonfire(game, f)).ToList();
        if (dPlay == 0)
        {
            // Lords or bonfires that appear without any play time were already there: a newer reader (or data file) can see
            // them now. They join the totals but are not this session's kills.
            foreach (var b in newBosses) if (!w.BossesFelled.Contains(b)) w.BossesFelled.Add(b);
            foreach (var f in newBonfires) if (!w.BonfiresLit.Contains(f)) w.BonfiresLit.Add(f);
            newBosses.Clear();
            newBonfires.Clear();
        }

        // Souls: soul memory is every soul ever gained (DS2, DS3). Without it (DSR), souls held plus what the new levels cost.
        long souls = 0;
        if (mode == ObserveMode.Play)
        {
            if (c.SoulMemory is long sm1 && last.SoulMemory is long sm0) souls = Math.Max(0, sm1 - sm0);
            else
            {
                souls = Math.Max(0, c.Souls - last.Souls) + LevelCost(game, last.SoulLevel, c.SoulLevel);
                if (souls > 0) w.SoulsEstimated = true;
            }
        }

        bool played = dPlay > 0 || dDeaths > 0 || newBosses.Count > 0 || newBonfires.Count > 0 || souls > 0;
        if (played)
        {
            w.LastPlayed = now;
            if (dPlay > 0 || dDeaths > 0) w.Sessions++;
            w.PlaySeconds += dPlay;
            w.Deaths += dDeaths;
            w.SoulsEarned += souls;

            string? area = newBosses.Count > 0 ? _atlas.AreaOfBoss(game, newBosses[^1]) : null;
            area ??= w.Frontier;
            area ??= newBonfires.Select(f => _atlas.AreaOfBonfire(game, f)).FirstOrDefault(a => a != null);
            if (dDeaths > 0) Bump(w.DeathsByArea, area ?? "", dDeaths);

            var parts = new List<string> { Clock(dPlay) };
            if (dDeaths > 0) parts.Add(Plural(dDeaths, "death"));
            if (newBosses.Count > 0) parts.Add($"{Plural(newBosses.Count, "lord")} felled");
            if (newBonfires.Count > 0) parts.Add($"{Plural(newBonfires.Count, "bonfire")} lit");
            if (souls > 0) parts.Add($"{souls:N0} souls{(w.SoulsEstimated && c.SoulMemory == null ? " (estimated)" : "")}");
            if (dPlay > 0 || dDeaths > 0)
                add(JourneyEventKind.Session, $"A session in {Realm(game)}{(area is { Length: > 0 } ? $", around {area}" : "")}: {string.Join(", ", parts)}.", area, dPlay);

            foreach (var f in newBonfires.Where(f => !w.BonfiresLit.Contains(f))) w.BonfiresLit.Add(f);
            if (newBonfires.Count is > 0 and <= 3)
                foreach (var f in newBonfires) add(JourneyEventKind.Bonfire, $"Bonfire lit: {_atlas.BonfireName(game, f) ?? "an unlisted bonfire"}.", _atlas.AreaOfBonfire(game, f), f);
            else if (newBonfires.Count > 3)
                add(JourneyEventKind.Bonfire, $"{newBonfires.Count} bonfires lit, from {_atlas.BonfireName(game, newBonfires[0]) ?? $"#{newBonfires[0]}"} to {_atlas.BonfireName(game, newBonfires[^1]) ?? $"#{newBonfires[^1]}"}.", null, newBonfires.Count);

            foreach (var b in newBosses)
            {
                bool first = !w.BossesFelled.Contains(b);
                if (first) w.BossesFelled.Add(b);
                string bossArea = _atlas.AreaOfBoss(game, b) ?? "";
                int before = w.DeathsByArea.GetValueOrDefault(bossArea);
                if (!w.DeathsBeforeKill.ContainsKey(b)) w.DeathsBeforeKill[b] = before;
                bool clean = dDeaths == 0;
                if (clean && !w.FlawlessKills.Contains(b)) w.FlawlessKills.Add(b);
                string how = clean ? "without a death that session" : $"after {Plural(before, "death")} in {bossArea}";
                add(JourneyEventKind.Boss, $"{(first ? "Felled" : "Felled again")}: {_atlas.BossName(game, b)}, {how}.", b, before);
            }
            w.Frontier = Furthest(game, newBosses, newBonfires) ?? w.Frontier;
        }

        if (c.SoulLevel > w.HighestSoulLevel && mode == ObserveMode.Play)
        {
            add(JourneyEventKind.Level, $"Reached soul level {c.SoulLevel} in {Realm(game)}.", null, c.SoulLevel);
        }
        w.HighestSoulLevel = Math.Max(w.HighestSoulLevel, c.SoulLevel);
        if ((c.NewGamePlus ?? 0) > w.HighestNewGamePlus)
        {
            w.HighestNewGamePlus = c.NewGamePlus!.Value;
            add(JourneyEventKind.NewGamePlus, $"Began NG+{w.HighestNewGamePlus} in {Realm(game)}.", null, w.HighestNewGamePlus);
        }
    }

    /// <summary>The area of the furthest point among the given bosses (preferred) and bonfires, in play order.</summary>
    string? Furthest(Game game, IEnumerable<string> bosses, IEnumerable<int> bonfires) =>
        bosses.OrderBy(b => _atlas.OrderOfBoss(game, b)).Select(b => _atlas.AreaOfBoss(game, b)).LastOrDefault(a => a != null)
        ?? bonfires.OrderBy(f => _atlas.OrderOfBonfire(game, f)).Select(f => _atlas.AreaOfBonfire(game, f)).LastOrDefault(a => a != null);

    static bool SameRun(SaveSnapshot last, GameCharacter c, out string why)
    {
        string realm = Realm(c.Game);
        if (last.Slot != c.Slot || !string.Equals(last.Name, c.Name, StringComparison.Ordinal))
        { why = $"{realm} now holds {c.Name} (was {last.Name}): the journey carries on from this character, without counting the difference."; return false; }
        // A minute of slack: DS3 keeps play time in ms and the summary rounds.
        if ((c.PlayTimeSeconds ?? 0) + 60 < (last.PlayTimeSeconds ?? 0) || (c.Deaths is int d && last.Deaths is int d0 && d < d0))
        { why = $"The {realm} save went back to an earlier point (a backup restored?): the journey keeps what it counted and carries on from here."; return false; }
        why = "";
        return true;
    }

    /// <summary>Souls spent going from soul level <paramref name="from"/> to <paramref name="to"/>. DSR only (the others have soul
    /// memory); the community formula for levels 12 and up, with the low levels rounded to it. An estimate.</summary>
    public static long LevelCost(Game game, int from, int to)
    {
        if (game != Game.Dsr || to <= from) return 0;
        long sum = 0;
        for (int x = from + 1; x <= to; x++) sum += Math.Max(673, (long)Math.Round(0.02 * x * x * x + 3.06 * x * x + 105.6 * x - 895));
        return sum;
    }

    static void Bump(Dictionary<string, int> d, string key, int by) => d[key] = d.GetValueOrDefault(key) + by;

    // ------------------------------------------------------------------ questions

    public WorldTotals Totals(Game game)
    {
        lock (_gate)
        {
            var w = Journal.Worlds.GetValueOrDefault(game) ?? new WorldJourney();
            return new WorldTotals(game, w.PlaySeconds, w.Deaths, w.SoulsEarned, w.SoulsEstimated, w.BossesFelled.Count, _atlas.Bosses(game).Count,
                w.BonfiresLit.Count, w.Sessions, w.HighestSoulLevel, w.HighestNewGamePlus, w.LastPlayed);
        }
    }

    public WorldTotals Trilogy()
    {
        var all = new[] { Game.Ds3, Game.Ds2, Game.Dsr }.Select(Totals).ToList();
        return new WorldTotals(Game.Ds3, all.Sum(t => t.PlaySeconds), all.Sum(t => t.Deaths), all.Sum(t => t.SoulsEarned), all.Any(t => t.SoulsEstimated),
            all.Sum(t => t.BossesFelled), all.Sum(t => t.BossesTotal), all.Sum(t => t.BonfiresLit), all.Sum(t => t.Sessions),
            all.Max(t => t.HighestSoulLevel), all.Max(t => t.HighestNewGamePlus), all.Max(t => t.LastPlayed));
    }

    /// <summary>Deaths per area, most first. Deaths from before the journal are left out (they have no area).</summary>
    public IReadOnlyList<AreaDeaths> DeathsByArea(Game? game = null)
    {
        lock (_gate)
            return Journal.Worlds.Where(kv => game == null || kv.Key == game)
                .SelectMany(kv => kv.Value.DeathsByArea.Where(a => a.Key.Length > 0).Select(a => new AreaDeaths(kv.Key, a.Key, a.Value)))
                .OrderByDescending(a => a.Deaths).ThenBy(a => a.Area).ToList();
    }

    /// <summary>Deaths from before the journal began (no area known).</summary>
    public int CarriedDeaths(Game? game = null)
    {
        lock (_gate) return Journal.Worlds.Where(kv => game == null || kv.Key == game).Sum(kv => kv.Value.DeathsByArea.GetValueOrDefault(""));
    }

    /// <summary>Lords felled while the journal was running, with the deaths in their area before the kill, hardest first.</summary>
    public IReadOnlyList<BossDeaths> HardestBosses(Game? game = null)
    {
        lock (_gate)
            return Journal.Worlds.Where(kv => game == null || kv.Key == game)
                .SelectMany(kv => kv.Value.DeathsBeforeKill.Select(b => new BossDeaths(kv.Key, b.Key, _atlas.BossName(kv.Key, b.Key),
                    _atlas.AreaOfBoss(kv.Key, b.Key) ?? "", b.Value, kv.Value.FlawlessKills.Contains(b.Key))))
                .OrderByDescending(b => b.Deaths).ThenBy(b => b.Name).ToList();
    }

    /// <summary>The timeline, newest first.</summary>
    public IReadOnlyList<JourneyEvent> Timeline(Game? game = null, IReadOnlySet<JourneyEventKind>? kinds = null)
    {
        lock (_gate)
            return Journal.Events.Where(e => (game == null || e.Game == game) && (kinds == null || kinds.Contains(e.Kind)))
                .Reverse().ToList();
    }

    public IReadOnlyList<AchievementState> AchievementStates()
    {
        lock (_gate) return _achievements.Evaluate(Journal, _atlas);
    }

    public SteamAchievements SteamList => _steam;

    /// <summary>A game's Steam achievements, measured against <paramref name="live"/> (the character shown now) and the journal.</summary>
    public IReadOnlyList<SteamAchievementState> SteamStates(Game game, GameCharacter? live)
    {
        lock (_gate) return _steam.Evaluate(game, SteamFacts.Of(live, Journal.Worlds.GetValueOrDefault(game)), _atlas, Journal.Unlocked);
    }

    /// <summary>
    /// How much of a world is done: lords felled (half), bonfires lit (a quarter) and the Steam achievements the save
    /// can show (a quarter), each as a share; lords and bonfires come from <see cref="Progress.WorldProgress"/>, and a
    /// part with nothing to count is left out so the others weigh more.
    /// </summary>
    public WorldCompletion Completion(Game game, GameCharacter? live, Progress.WorldProgress progress)
    {
        var steam = SteamStates(game, live).Where(s => s.Def.Tracked && s.Def.Rule != "all").ToList();
        int earned = steam.Count(s => s.Status == SteamStatus.Earned);
        double sum = 0, weight = 0;
        void Part(double w, int have, int of) { if (of <= 0) return; sum += w * have / of; weight += w; }
        Part(0.5, progress.BossesFelled, progress.Bosses);
        Part(0.25, progress.BonfiresLit, progress.Bonfires);
        Part(0.25, earned, steam.Count);
        return new WorldCompletion(game, weight > 0 ? sum / weight : 0, progress.BossesFelled, progress.Bosses, progress.BonfiresLit, progress.Bonfires, earned, steam.Count);
    }

    /// <summary>Unearned achievements with some progress, closest to done first.</summary>
    public IReadOnlyList<AchievementState> ClosestAchievements(int count) =>
        AchievementStates().Where(a => !a.Unlocked && a.Goal > 0 && a.Progress > 0)
            .OrderByDescending(a => a.Fraction).ThenBy(a => a.Goal - a.Progress).Take(count).ToList();

    /// <summary>The last <paramref name="days"/> days ending <paramref name="today"/> (default: today), oldest first, with each
    /// world's play time. A session counts on the day it was recorded (when the launcher read the save after it).</summary>
    public IReadOnlyList<PlayDay> PlayByDay(int days, DateOnly? today = null)
    {
        var end = today ?? DateOnly.FromDateTime(Now().LocalDateTime);
        var start = end.AddDays(1 - days);
        var map = new Dictionary<DateOnly, Dictionary<Game, long>>();
        lock (_gate)
            foreach (var e in Journal.Events)
            {
                if (e.Kind != JourneyEventKind.Session || e.Game is not { } g || e.Value is not long v || v <= 0) continue;
                var d = DateOnly.FromDateTime(e.At.LocalDateTime);
                if (d < start || d > end) continue;
                var day = map.TryGetValue(d, out var x) ? x : map[d] = new();
                day[g] = day.GetValueOrDefault(g) + v;
            }
        return Enumerable.Range(0, days).Select(i => start.AddDays(i))
            .Select(d => new PlayDay(d, map.TryGetValue(d, out var x) ? x : new Dictionary<Game, long>())).ToList();
    }

    // ------------------------------------------------------------------ text

    public static string Realm(Game game) => game switch { Game.Dsr => "Lordran", Game.Ds2 => "Drangleic", _ => "Lothric" };

    public static string Clock(long seconds) =>
        seconds >= 3600 ? $"{seconds / 3600}h {seconds % 3600 / 60:00}m" : seconds >= 60 ? $"{seconds / 60}m" : $"{seconds}s";

    static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n:N0} {word}s";
}
