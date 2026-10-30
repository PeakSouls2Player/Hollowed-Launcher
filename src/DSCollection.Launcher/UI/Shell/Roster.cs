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

    public event Action? Changed;

    public LoadedCharacter? Of(Game game) => _byGame.GetValueOrDefault(game);

    public string? ProblemOf(Game game) => _problems.GetValueOrDefault(game);

    public bool Loaded { get; private set; }

    /// <summary>The Collection's character: the home game's (DS3), else whichever game has one.</summary>
    public LoadedCharacter? Home => Of(Game.Ds3) ?? Of(Game.Ds2) ?? Of(Game.Dsr);

    /// <summary>Reads all three games in the background; <see cref="Changed"/> fires on the caller's thread via <paramref name="post"/>.</summary>
    public async Task RefreshAsync(Action<Action> post)
    {
        var results = await Task.Run(() => GameInfo.All.Select(g => (g.Game, Read(g.Game))).ToList());
        post(() =>
        {
            foreach (var (game, (character, problem)) in results)
            {
                _byGame[game] = character;
                if (problem != null) _problems[game] = problem; else _problems.Remove(game);
            }
            Loaded = true;
            Changed?.Invoke();
        });
    }

    (LoadedCharacter?, string?) Read(Game game)
    {
        try
        {
            var save = SaveLocator.Pick(game, _settings.For(game).SavePath, SaveLocator.Find(game));
            if (save == null) return (null, $"No {GameInfo.Of(game).Short} save found");
            var result = new CharacterLoader().Load(game, save.Path);
            if (result.Characters.Count == 0) return (null, result.Errors.FirstOrDefault() ?? "No characters in the save");
            var slot = _settings.For(game).Slot;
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
