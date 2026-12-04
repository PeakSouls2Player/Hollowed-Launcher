using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Launch.Classic;

/// <summary>Where a Classic side's first copy of a file comes from, the first time the game is played Classic.</summary>
public enum ClassicSeed
{
    /// <summary>Classic has no such file (a mod loader such as dinput8.dll).</summary>
    Absent,
    /// <summary>Classic starts with a copy of the file as it is now (the game's save: the player's own characters stay on both sides).</summary>
    CopyOfLive,
    /// <summary>Classic starts with the first of <see cref="ClassicEntry.SeedFrom"/> that exists (the stock copy of a file a mod edited in place).</summary>
    FromFile,
}

/// <summary>
/// One file that differs between the Collection and Classic: a mod file in the game folder or the game's save.
/// <paramref name="Id"/> names its stored copies (e.g. "game/dinput8.dll", "save/DS2SOFS0000.sl2").
/// </summary>
public sealed record ClassicEntry(string Id, string LivePath, ClassicSeed Seed, IReadOnlyList<string>? SeedFrom = null);

/// <summary>One switched file as recorded in the state: its SHA-256 on each side, null when that side has no such file.</summary>
public sealed record SwitchedFile
{
    public string Id { get; init; } = "";
    public string LivePath { get; init; } = "";
    public string? CollectionSha256 { get; init; }
    public string? ClassicSha256 { get; init; }
}

public enum SwitchPhase
{
    Stable,
    /// <summary>Was putting the Classic files in place. Recovery switches back to the Collection.</summary>
    ToClassic,
    /// <summary>Was putting the Collection's files back. Recovery finishes it.</summary>
    ToCollection,
}

/// <summary>profiles\&lt;game&gt;\state.json: which side is in place and both sides' hashes, written before every change.</summary>
public sealed record ProfileState
{
    public const string FormatName = "dscollection-profile-switch";
    public string Format { get; init; } = FormatName;
    public int FormatVersion { get; init; } = 1;
    public Game Game { get; init; }
    public PlayMode Active { get; init; }
    public SwitchPhase Phase { get; init; }
    public List<SwitchedFile> Files { get; init; } = [];
    public DateTime UpdatedUtc { get; init; }
}

public sealed record SwitchResult(bool Ok, string Message, IReadOnlyList<string> Log)
{
    public static SwitchResult Fail(string message, IReadOnlyList<string> log) => new(false, message, log);
}

/// <summary>
/// Keeps Classic play and the Collection apart on the same PC. Each game has two sides. The Collection's side is what
/// is normally in place: its mod files in the game folder and the save the save sync writes. The Classic side is kept
/// in %LocalAppData%\DSCollection\profiles\&lt;game&gt;\classic\. A Classic launch parks the Collection's files in
/// profiles\&lt;game&gt;\collection\ and puts the Classic ones in place; after the game exits they are swapped back. The
/// rest of the launcher (save sync, roster, read-back) therefore always sees the Collection's files.
///
/// Safety:
/// <list type="bullet">
/// <item>Nothing moves while the game runs.</item>
/// <item>Every file in place is copied to its side (and the copy checked) before anything is put over it. Copies, not
/// moves, so a failure leaves the original where it was.</item>
/// <item>state.json is written with both sides' SHA-256 before each change. After a crash, <see cref="Recover"/> decides
/// per file from its hash: a file that is not the Collection's recorded one is Classic progress and is kept on the
/// Classic side before the Collection's copy goes back. Real play is never written over.</item>
/// <item>The first Classic launch starts the Classic save as a copy of the current one (both sides keep the player's
/// existing characters) and keeps a stamped copy in profiles\&lt;game&gt;\first-split\.</item>
/// </list>
/// </summary>
public sealed class ProfileSwitch
{
    readonly string _root;
    readonly Func<Game, bool> _isRunning;
    readonly Func<DateTime> _utcNow;

    public ProfileSwitch(string? root = null, Func<Game, bool>? isRunning = null, Func<DateTime>? utcNow = null)
    {
        _root = root ?? DefaultRoot;
        _isRunning = isRunning ?? DefaultIsRunning;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public static string DefaultRoot => Path.Combine(LauncherSettings.DefaultDirectory, "profiles");

    public string Root => _root;

    static bool DefaultIsRunning(Game game)
    {
        var ps = System.Diagnostics.Process.GetProcessesByName(GameProcesses.ProcessName(game));
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }

    string GameDir(Game game) => Path.Combine(_root, GameInfo.Of(game).Short.ToLowerInvariant());
    string StatePath(Game game) => Path.Combine(GameDir(game), "state.json");
    string Stored(Game game, PlayMode side, string id) =>
        Path.Combine(GameDir(game), side == PlayMode.Classic ? "classic" : "collection", id.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The recorded state, or null when this game was never switched.</summary>
    public ProfileState? State(Game game)
    {
        string p = StatePath(game);
        if (!File.Exists(p)) return null;
        var s = JsonSerializer.Deserialize<ProfileState>(File.ReadAllText(p), Json);
        if (s == null || s.Format != ProfileState.FormatName || s.Game != game) throw new InvalidDataException($"{p} is not a profile switch state");
        return s;
    }

    /// <summary>Which side is in place now (Collection when never switched).</summary>
    public PlayMode Active(Game game) => State(game) switch
    {
        null => PlayMode.Collection,
        { Phase: SwitchPhase.Stable } s => s.Active,
        _ => PlayMode.Classic, // cut short: not all of the Collection's files are in place
    };

    /// <summary>True when the Collection's files are not all in place (Classic active, or a switch was cut short).</summary>
    public bool NeedsSwitchBack(Game game) => State(game) is { } s && (s.Active != PlayMode.Collection || s.Phase != SwitchPhase.Stable);

    /// <summary>
    /// Where the Classic side's copy of a file is now: the live file while Classic is in place, else the stored copy.
    /// Null when Classic has none yet (never played Classic: it would start as a copy of the live file). For listing the
    /// Classic characters: <c>ClassicPath(game, ClassicFiles.SaveId(game))</c>.
    /// </summary>
    public string? ClassicPath(Game game, string id)
    {
        var s = State(game);
        var f = s?.Files.FirstOrDefault(x => x.Id == id);
        if (s != null && f != null && s.Active == PlayMode.Classic && s.Phase == SwitchPhase.Stable)
            return File.Exists(f.LivePath) ? f.LivePath : null;
        string stored = Stored(game, PlayMode.Classic, id);
        return File.Exists(stored) ? stored : null;
    }

    /// <summary>
    /// Puts the Classic side in place for <paramref name="entries"/>. A switch left unfinished is recovered first. Any
    /// failure puts the Collection's files back and says so.
    /// </summary>
    public SwitchResult ToClassic(Game game, IReadOnlyList<ClassicEntry> entries)
    {
        var log = new List<string>();
        if (_isRunning(game)) return SwitchResult.Fail($"{GameInfo.Of(game).Label} is running: close it first", log);
        var state = State(game);
        if (state is { Active: PlayMode.Classic, Phase: SwitchPhase.Stable })
            return new SwitchResult(true, "Classic files already in place", log);
        if (state != null && state.Phase != SwitchPhase.Stable)
        {
            var rec = ToCollectionCore(game, state, log);
            if (!rec.Ok) return rec;
        }

        // Plan: both sides' hashes, and where a first Classic copy comes from.
        var files = new List<SwitchedFile>();
        var seeds = new Dictionary<string, string>();
        foreach (var e in entries)
        {
            string? liveSha = Sha(e.LivePath);
            string stored = Stored(game, PlayMode.Classic, e.Id);
            string? classicSha;
            if (File.Exists(stored)) classicSha = Sha(stored);
            else
            {
                switch (e.Seed)
                {
                    case ClassicSeed.Absent:
                        classicSha = null;
                        break;
                    case ClassicSeed.CopyOfLive:
                        classicSha = liveSha;
                        if (liveSha != null) seeds[e.Id] = e.LivePath;
                        break;
                    default:
                        string? from = e.SeedFrom?.FirstOrDefault(File.Exists);
                        if (from == null && liveSha == null) { classicSha = null; break; }
                        if (from == null)
                            return SwitchResult.Fail($"no stock copy of {e.LivePath} for Classic (looked for {string.Join(", ", e.SeedFrom ?? [])}). " +
                                "Put the unmodded file at one of those paths, or play Classic after verifying the game's files in Steam " +
                                "and re-applying the Collection's patch.", log);
                        classicSha = Sha(from);
                        seeds[e.Id] = from;
                        break;
                }
            }
            if (liveSha == null && classicSha == null) continue; // neither side has it
            files.Add(new SwitchedFile { Id = e.Id, LivePath = e.LivePath, CollectionSha256 = liveSha, ClassicSha256 = classicSha });
        }

        bool stateWritten = false;
        try
        {
            // 1. The Collection's copies and the first Classic copies, each checked, before anything in place changes.
            foreach (var f in files)
            {
                string coll = Stored(game, PlayMode.Collection, f.Id);
                if (f.CollectionSha256 == null) DeleteIfExists(coll);
                else CopyChecked(f.LivePath, coll, f.CollectionSha256);
                if (seeds.TryGetValue(f.Id, out var from))
                {
                    CopyChecked(from, Stored(game, PlayMode.Classic, f.Id), f.ClassicSha256!);
                    log.Add($"{f.Id}: Classic starts from {from}");
                    if (from == f.LivePath)
                    {
                        string split = Path.Combine(GameDir(game), "first-split", $"{_utcNow():yyyyMMdd-HHmmss}_{Path.GetFileName(f.LivePath)}");
                        CopyChecked(from, split, f.ClassicSha256!);
                    }
                }
            }
            SaveState(new ProfileState { Game = game, Active = PlayMode.Classic, Phase = SwitchPhase.ToClassic, Files = files, UpdatedUtc = _utcNow() });
            stateWritten = true;

            // 2. Classic in place.
            foreach (var f in files)
            {
                if (f.ClassicSha256 == f.CollectionSha256) continue;
                PutInPlace(Stored(game, PlayMode.Classic, f.Id), f.LivePath, f.ClassicSha256);
                log.Add($"{f.Id}: {(f.ClassicSha256 == null ? "parked" : "Classic copy in place")}");
            }
            SaveState(new ProfileState { Game = game, Active = PlayMode.Classic, Phase = SwitchPhase.Stable, Files = files, UpdatedUtc = _utcNow() });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            log.Add($"switch to Classic failed: {ex.Message}");
            // Only a state this call wrote describes what is in place; an older one has stale Collection hashes.
            if (stateWritten && State(game) is { } partial)
            {
                var back = ToCollectionCore(game, partial, log);
                return SwitchResult.Fail($"could not put the Classic files in place ({ex.Message}); " +
                    (back.Ok ? "the Collection's files are back" : "and putting the Collection's back also failed: " + back.Message), log);
            }
            return SwitchResult.Fail($"could not prepare the Classic files ({ex.Message}); nothing in place was changed", log);
        }
        return new SwitchResult(true, files.Count == 0 ? "nothing differs from the Collection" : $"Classic files in place ({files.Count})", log);
    }

    /// <summary>
    /// Puts the Collection's files back (after a Classic session, or to finish a switch cut short). Each file in place that
    /// is not the Collection's recorded one is kept on the Classic side first. Refused while the game runs.
    /// </summary>
    public SwitchResult ToCollection(Game game)
    {
        var log = new List<string>();
        var state = State(game);
        if (state == null || state is { Active: PlayMode.Collection, Phase: SwitchPhase.Stable })
            return new SwitchResult(true, "Collection files in place", log);
        if (_isRunning(game)) return SwitchResult.Fail($"{GameInfo.Of(game).Label} is still running in Classic: close it first", log);
        return ToCollectionCore(game, state, log);
    }

    /// <summary><see cref="ToCollection"/> for each game that needs it and is not running (launcher start-up).</summary>
    public IReadOnlyList<string> Recover(IEnumerable<Game> games)
    {
        var lines = new List<string>();
        foreach (var g in games)
        {
            try
            {
                if (!NeedsSwitchBack(g)) continue;
                if (_isRunning(g)) { lines.Add($"{GameInfo.Of(g).Label}: Classic is still running; its files go back after it exits"); continue; }
                var r = ToCollection(g);
                lines.Add($"{GameInfo.Of(g).Label}: {r.Message}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                lines.Add($"{GameInfo.Of(g).Label}: {ex.Message}");
            }
        }
        return lines;
    }

    SwitchResult ToCollectionCore(Game game, ProfileState state, List<string> log)
    {
        try
        {
            SaveState(state with { Active = PlayMode.Collection, Phase = SwitchPhase.ToCollection, UpdatedUtc = _utcNow() });
            foreach (var f in state.Files)
            {
                string? live = Sha(f.LivePath);
                if (live == f.CollectionSha256) continue;
                // Whatever is in place is Classic's (its progress, or the copy put there): keep it first.
                string classic = Stored(game, PlayMode.Classic, f.Id);
                if (live != null && f.ClassicSha256 == null && f.CollectionSha256 != null)
                {
                    // Classic had no such file (a mod loader), yet one is there: put in while Classic was in place, e.g. a
                    // mod reinstalled. Not Classic's: keep it aside so Classic never starts with a mod.
                    string aside = Path.Combine(GameDir(game), "found-during-classic", $"{_utcNow():yyyyMMdd-HHmmss}_{Path.GetFileName(f.LivePath)}");
                    CopyChecked(f.LivePath, aside, live);
                    log.Add($"{f.Id}: a new {Path.GetFileName(f.LivePath)} appeared during Classic; kept at {aside}");
                }
                else if (live == null)
                {
                    // Gone from its place during Classic. Never delete data: an earlier Classic copy stays where it is.
                    if (File.Exists(classic)) log.Add($"{f.Id}: missing in place; the earlier Classic copy is kept");
                }
                else CopyChecked(f.LivePath, classic, live);
                PutInPlace(Stored(game, PlayMode.Collection, f.Id), f.LivePath, f.CollectionSha256);
                log.Add($"{f.Id}: Collection's back{(live != null && live != f.ClassicSha256 ? " (Classic progress kept)" : "")}");
            }
            var files = state.Files.Select(f => f with { ClassicSha256 = File.Exists(Stored(game, PlayMode.Classic, f.Id)) ? Sha(Stored(game, PlayMode.Classic, f.Id)) : null }).ToList();
            SaveState(new ProfileState { Game = game, Active = PlayMode.Collection, Phase = SwitchPhase.Stable, Files = files, UpdatedUtc = _utcNow() });
            return new SwitchResult(true, "Collection files back in place", log);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            log.Add($"switch back failed: {ex.Message}");
            return SwitchResult.Fail($"could not put the Collection's files back ({ex.Message}); state.json keeps both sides' hashes and the next start tries again", log);
        }
    }

    // ---------------------------------------------------------------- files

    /// <summary>Copies <paramref name="from"/> to <paramref name="to"/> (temp file + move) and checks the copy's hash.</summary>
    static void CopyChecked(string from, string to, string sha)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        string tmp = to + ".dsc-copy";
        File.Copy(from, tmp, overwrite: true);
        if (Sha(tmp) != sha) { File.Delete(tmp); throw new IOException($"copy of {from} does not match (the file changed while it was copied?)"); }
        File.Move(tmp, to, overwrite: true);
    }

    /// <summary>Makes <paramref name="live"/> the stored copy (or removes it when <paramref name="sha"/> is null) and checks it.</summary>
    static void PutInPlace(string stored, string live, string? sha)
    {
        if (sha == null) { DeleteIfExists(live); return; }
        if (!File.Exists(stored)) throw new InvalidDataException($"{stored} is missing");
        if (Sha(stored) != sha) throw new InvalidDataException($"{stored} is not the recorded copy");
        Directory.CreateDirectory(Path.GetDirectoryName(live)!);
        string tmp = live + ".dsc-switching";
        File.Copy(stored, tmp, overwrite: true);
        File.Move(tmp, live, overwrite: true);
        if (Sha(live) != sha) throw new IOException($"{live} does not read back as the copy put there");
    }

    static void DeleteIfExists(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    public static string? Sha(string path)
    {
        if (!File.Exists(path)) return null;
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(s));
    }

    void SaveState(ProfileState state)
    {
        string p = StatePath(state.Game);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p + ".tmp", JsonSerializer.Serialize(state, Json));
        File.Move(p + ".tmp", p, overwrite: true);
    }

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };
}
