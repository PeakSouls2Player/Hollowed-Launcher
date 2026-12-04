using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Saves;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The character each game's save holds (the configured save and slot, as the inventory uses), read off the main
/// thread for the Home and Bosses pages. Read-only, like every reader.
/// </summary>
public sealed class Roster
{
    readonly LauncherSettings _settings;
    readonly Dictionary<Game, LoadedCharacter?> _byGame = new();
    readonly Dictionary<Game, string> _problems = new();

    public Roster(LauncherSettings settings) => _settings = settings;

    /// <summary>
    /// Classic Mode: each game's own save (its Classic characters) is read instead of the Collection's, so every page
    /// shows the per-game characters. Set by LauncherRoot; null reads the Collection's saves.
    /// </summary>
    public Func<Game, string?>? ClassicSaveOf { get; set; }

    /// <summary>Classic Mode's chosen character slot in each game's own save (Character &gt; Equipment's picker); else the first.</summary>
    public Func<Game, int?> ClassicSlotOf { get; set; } = _ => null;

    public bool Classic => ClassicSaveOf != null;

    /// <summary>
    /// The shared character's file (Collection): each game's slot of it is shown wearing its loadout as the launcher holds
    /// it now (SharedLook), not what that game's save last saw. Null shows the saves as they are.
    /// </summary>
    public DSCollection.Launcher.Model.Launch.CharacterStore? Store { get; set; }

    public event Action? Changed;

    public LoadedCharacter? Of(Game game) => _live.GetValueOrDefault(game) ?? _byGame.GetValueOrDefault(game);

    // The running game's character as it is right now (its save + live gear and items), in memory only.
    readonly Dictionary<Game, LoadedCharacter> _live = new();

    /// <summary>
    /// While a game runs: what its character has on and carries right now (InventoryScreen's live view): <see cref="Of"/>
    /// returns it, and the pages that listen to <see cref="LiveChanged"/> follow it at once. Null ends it (the read-back after the game exits is authoritative).
    /// Only the Collection's slot of that game is replaced: the same slot <see cref="Of"/> would read from the save.
    /// </summary>
    public void SetLive(Game game, LoadedCharacter? character)
    {
        if (character == null) { if (!_live.Remove(game)) return; }
        else _live[game] = character;
        LiveChanged?.Invoke();
    }

    /// <summary>
    /// A live character came, changed or went (<see cref="SetLive"/>). Separate from <see cref="Changed"/> (a fresh read of the
    /// saves): only pages that show what the character carries follow it, nothing that records or writes.
    /// </summary>
    public event Action? LiveChanged;

    /// <summary>The game whose live character the roster shows, if any.</summary>
    public IEnumerable<Game> LiveGames => _live.Keys;

    public string? ProblemOf(Game game) => _problems.GetValueOrDefault(game);

    public bool Loaded { get; private set; }

    /// <summary>The Collection's one character: DS3's (the home game). The other saves only supply each world's progress.</summary>
    public LoadedCharacter? Home => Of(Game.Ds3);

    /// <summary>
    /// The soul level the character has in a world: the one figure the header, Journey and every other page show.
    /// Classic Mode, the home game and a game that is running: what that game's own character holds. Otherwise the
    /// shared character's level as that world sees it (its stats carried over, as the Equipment page's "In the other
    /// worlds" and the next Travel write them), not what that world's save last saw. Null with no character to read.
    /// </summary>
    public int? LevelIn(Game game)
    {
        var own = Of(game);
        if (Classic || game == Game.Ds3 || _live.ContainsKey(game)) return own?.Character.SoulLevel;
        if (Home is { } home && DSCollection.Launcher.Model.Stats.StatSheet.From(home).Games.TryGetValue(game, out var there)) return there.SoulLevel;
        return own?.Character.SoulLevel;
    }

    /// <summary>Reads all three games in the background; <see cref="Changed"/> fires on the caller's thread via <paramref name="post"/>.</summary>
    public Task RefreshAsync(Action<Action> post) => RefreshAsync(post, onlyIfChanged: false);

    /// <summary>
    /// <paramref name="onlyIfChanged"/>: when no save the roster reads has changed on disk since the last read (same file,
    /// size and write time, same slots and mode), nothing is read and <see cref="Changed"/> does not fire. Coming back to
    /// the window (every Alt+Tab) asks this way: a full read made every page rebuild, its 3D views included.
    /// </summary>
    public async Task RefreshAsync(Action<Action> post, bool onlyIfChanged)
    {
        var classic = ClassicSaveOf;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var results = await Task.Run<(string stamp, List<(Game Game, (LoadedCharacter? Character, string? Problem) Result)> read)?>(() =>
        {
            PerfProbe.Note("roster task started (queued)", sw.Elapsed.TotalMilliseconds);
            var step = System.Diagnostics.Stopwatch.StartNew();
            string stamp = Stamp(classic);
            PerfProbe.Note("roster stamp", step.Elapsed.TotalMilliseconds);
            if (onlyIfChanged && Loaded && stamp == _stamp) return null;
            DSCollection.Core.Migration.LauncherCharacter? master = null;
            if (classic == null && Store is { } store)
                try { master = store.Load(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { _ = ex; }
            var read = GameInfo.All.Select(g =>
            {
                step.Restart();
                var one = classic != null ? ReadClassic(g.Game, classic) : Read(g.Game, master);
                PerfProbe.Note($"roster read {g.Game}", step.Elapsed.TotalMilliseconds);
                return (g.Game, one);
            }).ToList();
            return (stamp, read);
        });
        if (results is not { } r) { PerfProbe.Note("roster unchanged, not read", sw.Elapsed.TotalMilliseconds); return; }
        PerfProbe.Note("roster read (background)", sw.Elapsed.TotalMilliseconds);
        post(() =>
        {
            _stamp = r.stamp;
            foreach (var (game, (character, problem)) in r.read)
            {
                _byGame[game] = character;
                if (problem != null) _problems[game] = problem; else _problems.Remove(game);
            }
            Loaded = true;
            if (PerfProbe.Enabled && Changed != null)
            {
                var all = System.Diagnostics.Stopwatch.StartNew();
                foreach (var d in Changed.GetInvocationList())
                {
                    var one = System.Diagnostics.Stopwatch.StartNew();
                    ((Action)d)();
                    PerfProbe.Note($"roster.Changed {d.Method.DeclaringType?.Name}.{d.Method.Name}", one.Elapsed.TotalMilliseconds);
                }
                PerfProbe.Note("roster.Changed total (main thread)", all.Elapsed.TotalMilliseconds);
            }
            else Changed?.Invoke();
        });
    }

    string? _stamp;

    /// <summary>What a read depends on: each game's save file as picked now (path, size, write time) and its slot.</summary>
    string Stamp(Func<Game, string?>? classic)
    {
        var sb = new System.Text.StringBuilder(classic != null ? "classic" : "collection");
        // The shared character's file: a read-back after play changes the loadout every page shows.
        if (classic == null && Store is { } store)
            try { var mf = new FileInfo(store.Path); if (mf.Exists) sb.Append("|master:").Append(mf.Length).Append(':').Append(mf.LastWriteTimeUtc.Ticks); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        foreach (var info in GameInfo.All)
        {
            var game = info.Game;
            string? path;
            try { path = classic != null ? classic(game) : SaveLocator.Pick(game, _settings.For(game).SavePath, SaveLocator.Find(game))?.Path; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { path = null; }
            var slot = classic != null ? ClassicSlotOf(game) : _settings.For(game).Slot;
            sb.Append('|').Append(game).Append(':').Append(path).Append(':').Append(slot);
            if (path != null)
                try { var fi = new FileInfo(path); if (fi.Exists) sb.Append(':').Append(fi.Length).Append(':').Append(fi.LastWriteTimeUtc.Ticks); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return sb.ToString();
    }

    (LoadedCharacter?, string?) Read(Game game, DSCollection.Core.Migration.LauncherCharacter? master)
    {
        try
        {
            var save = SaveLocator.Pick(game, _settings.For(game).SavePath, SaveLocator.Find(game));
            if (save == null) return (null, $"No {GameInfo.Of(game).Label} save found");
            var result = new CharacterLoader().Load(game, save.Path);
            if (result.Characters.Count == 0) return (null, result.Errors.FirstOrDefault() ?? "No characters in the save");
            var slot = _settings.For(game).Slot;
            var picked = result.Characters.FirstOrDefault(c => c.Character.Slot == slot) ?? result.Characters[0];
            return (picked with { Character = SharedLook.Wearing(picked.Character, master) }, null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    (LoadedCharacter?, string?) ReadClassic(Game game, Func<Game, string?> saveOf)
    {
        try
        {
            if (saveOf(game) is not { } path) return (null, $"No {GameInfo.Of(game).Label} save of its own found");
            var result = new CharacterLoader().Load(game, path);
            if (result.Characters.Count == 0) return (null, result.Errors.FirstOrDefault() ?? "No characters in the save");
            var slot = ClassicSlotOf(game);
            return (result.Characters.FirstOrDefault(c => c.Character.Slot == slot) ?? result.Characters[0], null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    public static string PlayTime(int? seconds) =>
        seconds is int s ? (s >= 3600 ? $"{s / 3600}h {s % 3600 / 60:00}m" : $"{s / 60}m") : "—";
}

/// <summary>One boss row from data/bosses/&lt;game&gt;.tsv.</summary>
public sealed record BossEntry(string Id, string Name, string Area, bool Dlc, bool Optional);

public static class BossList
{
    static readonly Dictionary<Game, IReadOnlyList<BossEntry>> Cache = new();

    public static IReadOnlyList<BossEntry> For(Game game)
    {
        if (Cache.TryGetValue(game, out var list)) return list;
        string file = game switch { Game.Ds2 => "ds2.tsv", Game.Dsr => "dsr.tsv", _ => "ds3.tsv" };
        var path = DataFiles.FindUp(Path.Combine("data", "bosses", file));
        var rows = new List<BossEntry>();
        if (path != null)
        {
            var lines = File.ReadAllLines(path);
            var header = lines.FirstOrDefault()?.Split('\t') ?? [];
            int Col(string name) => Array.IndexOf(header, name);
            int id = Col("boss_id"), name = Col("name"), area = Col("area"), dlc = Col("dlc"), opt = Col("optional");
            foreach (var line in lines.Skip(1))
            {
                var f = line.Split('\t');
                if (id < 0 || f.Length <= Math.Max(id, name) || f[id].Length == 0) continue;
                string Get(int i) => i >= 0 && i < f.Length ? f[i] : "";
                rows.Add(new BossEntry(f[id], Get(name), Get(area), Get(dlc) is "yes" or "true", Get(opt) is "yes" or "true"));
            }
        }
        return Cache[game] = rows;
    }
}
