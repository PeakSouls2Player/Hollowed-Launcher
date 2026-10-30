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

    public static string LedgerDirectory => DifficultyWriter.DefaultLedgerDirectory;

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

    public static DifficultyFiles FilesFor(Game game, LauncherSettings settings) => DifficultyFiles.ForInstall(game, settings.InstallDirOf(game));
}
