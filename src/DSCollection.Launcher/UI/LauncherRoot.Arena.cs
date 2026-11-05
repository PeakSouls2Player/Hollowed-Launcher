using System.Diagnostics;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.Model.Pvp;

namespace DSCollection.Launcher.UI;

/// <summary>
/// PvP matches into the game: the arena loader (<see cref="ArenaMatchLoader"/>) with this launcher's DS3 boot. A match
/// plays a per-match copy of the Collection save that DS3 reaches only through dscboot's [save] redirect, with the arena
/// package on top of the Collection packages; none of the launcher's own launch steps (save write, mounts) run for it.
/// </summary>
public partial class LauncherRoot
{
    /// <summary>The PvP page's loader: paths are read at each match, so a save picked later counts.</summary>
    IMatchLoader ArenaLoader(GameBooter booter) => new PerMatch(() =>
    {
        string data = LauncherSettings.DefaultDirectory;
        string matches = Path.Combine(data, "pvp", "matches");
        string save = ClassicFiles.CollectionSaveOf(Game.Ds3, _settings) ?? "";
        var paths = new ArenaLoaderPaths(
            [Path.Combine(data, "pvp", "arenas"), ArenaBoot.DefaultPackageRoot], matches,
            save, Path.GetDirectoryName(save) ?? "", Path.Combine(data, "pvp", "trash"));
        ArenaMatchLoader? loader = null;
        loader = new ArenaMatchLoader(paths, [new BossMatchCharacter(matches)], (boot, ct) => StartArenaAsync(booter, boot, () => loader?.Finish(), ct));
        return loader;
    });

    async Task StartArenaAsync(GameBooter booter, ArenaBootPlan boot, Action finished, CancellationToken ct)
    {
        // One Dark Souls game at a time, always.
        if (RunningGame() is { } running)
            throw new MatchLoadException(MatchLoadStep.Starting, $"{GameInfo.Of(running).Name} is already running: close it to play the match.");
        string data = LauncherSettings.DefaultDirectory;
        // The profile and me3's log go in the match's own folder: the Collection's own profile is never touched.
        var me3 = new Me3Launch(new ModSources(_settings.ModSourceRoots(), data), boot.Me3(_settings.Me3Options()), boot.MatchDir);
        if (me3.Problem() is { } problem) { finished(); throw new MatchLoadException(MatchLoadStep.Starting, problem); }
        var result = await booter.BootAsync(Game.Ds3, () => me3.Start(), boot.Boot, ct);
        if (result.Outcome == BootOutcome.ServerBlockFailed || result.CrashCode != null || result.StarterExited)
        {
            finished();
            throw new MatchLoadException(MatchLoadStep.Starting, $"Dark Souls III didn't reach the arena. {result.Detail}");
        }
        // The save placeholder goes once the game is gone.
        _ = Task.Run(async () =>
        {
            while (RunningGame() == Game.Ds3) await Task.Delay(2000);
            finished();
            // The match's game is gone: the lobby gathers again.
            _pvpPage?.MatchOver();
        });
    }

    /// <summary>A fresh <see cref="ArenaMatchLoader"/> for every match.</summary>
    sealed class PerMatch(Func<ArenaMatchLoader> make) : IMatchLoader
    {
        public Task RunAsync(MatchPlan plan, IProgress<MatchLoadStep> progress, CancellationToken ct) => make().RunAsync(plan, progress, ct);
    }
}
