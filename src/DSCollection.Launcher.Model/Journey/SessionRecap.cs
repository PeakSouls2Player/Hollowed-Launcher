using System.Text.Json;
using System.Text.Json.Serialization;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Journey;

// The welcome-back card: what one trip into a world did, from the save as the launcher wrote it right before the game
// started and the save as the game left it. Kept apart from the journey (which sees every read of the saves) so a
// recap covers exactly one trip, even when the launcher was closed while the game ran.

/// <summary>One trip into a world, as the recap card shows it.</summary>
public sealed record SessionRecap
{
    public required Game Game { get; init; }
    public required string Name { get; init; }
    public required DateTimeOffset Left { get; init; }
    public required DateTimeOffset Returned { get; init; }
    /// <summary>From the save's play time; the time away when the save has none.</summary>
    public long PlaySeconds { get; init; }
    public long Souls { get; init; }
    /// <summary>No soul memory in the save (DSR): souls held plus what the new levels cost.</summary>
    public bool SoulsEstimated { get; init; }
    public int LevelFrom { get; init; }
    public int LevelTo { get; init; }
    public int Deaths { get; init; }
    /// <summary>Lords felled on the trip, by name, in play order.</summary>
    public List<string> Bosses { get; init; } = [];
    /// <summary>Bonfires lit on the trip, by name (unlisted ones are left out; <see cref="BonfiresLit"/> counts them).</summary>
    public List<string> Bonfires { get; init; } = [];
    public int BonfiresLit { get; init; }
    /// <summary>Achievement titles earned on the trip.</summary>
    public List<string> Achievements { get; init; } = [];

    public int Levels => Math.Max(0, LevelTo - LevelFrom);
}

/// <summary>%LocalAppData%\DSCollection\recap.json. Mutable for System.Text.Json; <see cref="SessionRecaps"/> does the work.</summary>
public sealed class RecapFile
{
    public const string FormatName = "dscollection-recap";
    public const int CurrentFormatVersion = 1;

    public string Format { get; set; } = FormatName;
    public int FormatVersion { get; set; } = CurrentFormatVersion;
    /// <summary>Per world: the save as it was when the launcher sent the character there (the trip not yet back).</summary>
    public Dictionary<Game, SaveSnapshot> Away { get; set; } = new();
    /// <summary>Trips back that the player has not dismissed yet, oldest first.</summary>
    public List<SessionRecap> Unseen { get; set; } = [];
}

/// <summary>
/// Takes the save before a trip (<see cref="Leave"/>, from <see cref="RecapBaselineStep"/>) and after it
/// (<see cref="Return"/>, once the game has exited) and turns the difference into a <see cref="SessionRecap"/>. Saves are
/// only read. Thread-safe.
/// </summary>
public sealed class SessionRecaps
{
    /// <summary>The most trips kept unseen (a long run of trips without looking at the launcher keeps the newest).</summary>
    public const int MaxUnseen = 6;

    readonly object _gate = new();
    readonly JourneyAtlas _atlas;
    RecapFile _file;

    public SessionRecaps(string? path = null, JourneyAtlas? atlas = null)
    {
        Path = path ?? System.IO.Path.Combine(LauncherSettings.DefaultDirectory, "recap.json");
        _atlas = atlas ?? JourneyAtlas.Default;
        _file = Load(Path);
    }

    public string Path { get; }
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    static RecapFile Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new RecapFile();
            var f = JsonSerializer.Deserialize<RecapFile>(File.ReadAllText(path), Json);
            // An unreadable or newer file only loses recaps nobody has seen: start again.
            return f is { Format: RecapFile.FormatName } && f.FormatVersion <= RecapFile.CurrentFormatVersion ? f : new RecapFile();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new RecapFile(); }
    }

    void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        string tmp = Path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_file, Json));
        File.Move(tmp, Path, overwrite: true);
    }

    /// <summary>Worlds the character was sent to and has not come back from (as far as the launcher saw).</summary>
    public IReadOnlyList<Game> Away()
    {
        lock (_gate) return _file.Away.Keys.ToList();
    }

    /// <summary>The character sets off for <paramref name="before"/>'s world: this save is what the trip is measured from.</summary>
    public void Leave(GameCharacter before)
    {
        lock (_gate)
        {
            _file.Away[before.Game] = SaveSnapshot.Of(before, Now());
            Save();
        }
    }

    /// <summary>
    /// Back from <paramref name="after"/>'s world: the recap of the trip, kept until <see cref="MarkSeen"/>. Null when the
    /// character was not away there, nothing happened (a launch that never started, a game quit at once), or the save
    /// is not the trip's any more (another character, or an older save restored).
    /// </summary>
    /// <param name="achievements">Achievements earned meanwhile, with when (the journey's timeline); those since leaving are kept.</param>
    public SessionRecap? Return(GameCharacter after, IEnumerable<(DateTimeOffset At, string Title)>? achievements = null)
    {
        lock (_gate)
        {
            if (!_file.Away.Remove(after.Game, out var before)) return null;
            var recap = Diff(before, after, Now(), achievements);
            if (recap != null)
            {
                _file.Unseen.Add(recap);
                if (_file.Unseen.Count > MaxUnseen) _file.Unseen.RemoveRange(0, _file.Unseen.Count - MaxUnseen);
            }
            Save();
            return recap;
        }
    }

    /// <summary>Trips back not dismissed yet, oldest first.</summary>
    public IReadOnlyList<SessionRecap> Unseen()
    {
        lock (_gate) return _file.Unseen.ToList();
    }

    /// <summary>The player closed the card.</summary>
    public void MarkSeen()
    {
        lock (_gate)
        {
            if (_file.Unseen.Count == 0) return;
            _file.Unseen.Clear();
            Save();
        }
    }

    SessionRecap? Diff(SaveSnapshot before, GameCharacter after, DateTimeOffset now, IEnumerable<(DateTimeOffset At, string Title)>? achievements)
    {
        var game = after.Game;
        if (before.Slot != after.Slot || !string.Equals(before.Name, after.Name, StringComparison.Ordinal)) return null;
        // A minute of slack, as in the journey: DS3 keeps play time in ms and the summary rounds.
        if ((after.PlayTimeSeconds ?? 0) + 60 < (before.PlayTimeSeconds ?? 0) || (after.Deaths is int d1 && before.Deaths is int d0 && d1 < d0)) return null;

        long play = after.PlayTimeSeconds is int p1 && before.PlayTimeSeconds is int p0
            ? Math.Max(0, p1 - p0)
            : (long)Math.Max(0, (now - before.At).TotalSeconds);
        int deaths = after.Deaths is int a && before.Deaths is int b ? Math.Max(0, a - b) : 0;
        var bosses = after.BossesDefeated.Where(x => !before.Bosses.Contains(x)).OrderBy(x => _atlas.OrderOfBoss(game, x)).ToList();
        var bonfires = after.BonfiresLit.Where(x => !before.Bonfires.Contains(x)).OrderBy(x => _atlas.OrderOfBonfire(game, x)).ToList();
        bool estimated = after.SoulMemory == null || before.SoulMemory == null;
        long souls = !estimated
            ? Math.Max(0, after.SoulMemory!.Value - before.SoulMemory!.Value)
            : Math.Max(0, after.Souls - before.Souls) + JourneyBook.LevelCost(game, before.SoulLevel, after.SoulLevel);
        var earned = (achievements ?? []).Where(x => x.At >= before.At).Select(x => x.Title).Distinct().ToList();

        bool happened = (after.PlayTimeSeconds is int && play > 0) || deaths > 0 || bosses.Count > 0 || bonfires.Count > 0
            || souls > 0 || after.SoulLevel != before.SoulLevel || earned.Count > 0;
        if (!happened) return null;

        return new SessionRecap
        {
            Game = game, Name = after.Name, Left = before.At, Returned = now, PlaySeconds = play,
            Souls = souls, SoulsEstimated = estimated && souls > 0, LevelFrom = before.SoulLevel, LevelTo = after.SoulLevel, Deaths = deaths,
            Bosses = bosses.Select(x => _atlas.BossName(game, x)).ToList(),
            Bonfires = bonfires.Select(x => _atlas.BonfireName(game, x)).OfType<string>().ToList(),
            BonfiresLit = bonfires.Count,
            Achievements = earned,
        };
    }
}

/// <summary>
/// Pre-launch step, after the save write: reads the save the game is about to start from and keeps it as the trip's
/// starting point for the recap card. Never aborts a launch: the recap is only a record. Classic launches are left out
/// (the player's own characters, not the Collection's).
/// </summary>
public sealed class RecapBaselineStep(SessionRecaps recaps, Func<Game, GameCharacter?> read) : IPreLaunchStep
{
    public string Name => "Recap";

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            try
            {
                if (request.Mode == PlayMode.Classic) return StepResult.Done("Classic: no recap");
                if (read(request.Game) is not { } c) return StepResult.Done("no character to recap");
                recaps.Leave(c);
                return StepResult.Done("trip start recorded");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return StepResult.Done($"not recorded ({ex.Message}); no recap for this trip");
            }
        }, cancel);
}
