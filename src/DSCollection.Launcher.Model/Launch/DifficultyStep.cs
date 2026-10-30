using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// Before a Collection launch of DSR or DS3: writes the difficulty preset into the game's installed files (enemy scaling
/// in the area SpEffect rows, the "DIFFICULTY LEVEL N ZONE" line under area names), or puts them back for Off and for an
/// online launch's scaling. See <see cref="DifficultyWriter"/>. DS2 has no area rows, so it is skipped (it needs the
/// boot DLL). Classic launches never run it: their files are the stock ones.
/// </summary>
public sealed class DifficultyStep(
    LauncherSettings settings,
    Func<int?> characterTier,
    Func<Game, bool> online,
    DifficultyWriter? writer = null) : IPreLaunchStep
{
    public string Name => "Difficulty";

    public static string LedgerDirectory => Path.Combine(LauncherSettings.DefaultDirectory, "difficulty");

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            if (AreaScalingRules.For(request.Game) == null)
                return StepResult.Done($"{GameInfo.Of(request.Game).Short} has no area rows to scale yet; enemies as shipped");
            var w = writer ?? Default();
            if (w == null) return StepResult.Done("data/difficulty or data/ref/paramdefs not found; game files left as they are");
            bool isOnline = online(request.Game);
            var req = new DifficultyRequest(settings.Difficulty, characterTier(), isOnline);
            var log = w.Apply(request.Game, FilesFor(request.Game, settings), req);
            string head = settings.Difficulty == DifficultyPreset.Off ? "Off"
                : $"{settings.Difficulty}, character tier {req.CharacterTier?.ToString() ?? "unknown"}{(isOnline ? ", online: areas at their own tier" : "")}";
            return StepResult.Done($"{head}: {string.Join("; ", log)}");
        }, cancel);

    static DifficultyWriter? Default()
    {
        var tiers = TierTable.Load();
        string? defs = DataFiles.FindUp(Path.Combine("data", "ref", "paramdefs"));
        return tiers.Areas.Count == 0 || defs == null ? null : new DifficultyWriter(LedgerDirectory, tiers, defs);
    }

    /// <summary>
    /// The files the game actually loads. DSR: the installed GameParam and English item texts (patched in place).
    /// DS3: the regulation and item texts in Mod Engine's override folder (modengine.ini modOverrideDirectory,
    /// Bonfire Collection's "\bonfire"); without Mod Engine, nothing (the stock Game\Data0.bdt is never edited).
    /// </summary>
    public static DifficultyFiles FilesFor(Game game, LauncherSettings settings)
    {
        if (game == Game.Dsr)
        {
            string install = settings.InstallDirOf(game);
            return new DifficultyFiles(
                Path.Combine(install, "param", "GameParam", "GameParam.parambnd.dcx"),
                Path.Combine(install, "msg", "ENGLISH", "item.msgbnd.dcx"));
        }
        string exeDir = settings.ExeDirOf(game);
        if (ModOverrideDirectory(Path.Combine(exeDir, "modengine.ini")) is not { } mod) return new DifficultyFiles(null, null);
        string root = Path.Combine(exeDir, mod);
        return new DifficultyFiles(Path.Combine(root, "Data0.bdt"), Path.Combine(root, "msg", "engus", "item_dlc2.msgbnd.dcx"));
    }

    /// <summary>modOverrideDirectory from a Mod Engine ini when useModOverrideDirectory=1, without quotes or leading slash.</summary>
    public static string? ModOverrideDirectory(string ini)
    {
        if (!File.Exists(ini)) return null;
        string? dir = null;
        bool use = false;
        foreach (var raw in File.ReadLines(ini))
        {
            string line = raw.Split(';')[0].Trim();
            int eq = line.IndexOf('=');
            if (eq < 0) continue;
            string key = line[..eq].Trim(), value = line[(eq + 1)..].Trim().Trim('"');
            if (key.Equals("useModOverrideDirectory", StringComparison.OrdinalIgnoreCase)) use = value == "1";
            else if (key.Equals("modOverrideDirectory", StringComparison.OrdinalIgnoreCase)) dir = value.TrimStart('\\', '/');
        }
        return use && dir is { Length: > 0 } ? dir.Replace('\\', Path.DirectorySeparatorChar) : null;
    }
}
