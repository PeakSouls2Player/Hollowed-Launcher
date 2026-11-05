namespace DSCollection.Launcher.Model.Pvp;

/// <summary>Why a match could not load, in words for the loading screen.</summary>
public sealed class MatchLoadException(MatchLoadStep step, string message) : Exception(message)
{
    public MatchLoadStep Step { get; } = step;
}

/// <summary>Where the arena loader finds and puts things on this PC.</summary>
public sealed record ArenaLoaderPaths(
    IReadOnlyList<string> PackageRoots, string MatchesRoot, string SourceSave, string SaveFolder, string Trash);

/// <summary>
/// The match loader on top of <see cref="ArenaBoot"/>: Mounting finds the arena's package and plans the boot, Character
/// copies the shared save for the match (never the live one) and lets the matching <see cref="IMatchCharacter"/> add its
/// part (Boss Mode's ticket), Starting hands the plan to <c>start</c> (the launcher's me3 + dscboot boot), Joining
/// needs <c>join</c> for everyone but the host, and Entering is dscboot's warp to the team's spawn, already in the plan.
/// Call <see cref="Finish"/> when the match ends: it moves the save placeholder this loader made to the trash.
/// </summary>
public sealed class ArenaMatchLoader(
    ArenaLoaderPaths paths,
    IEnumerable<IMatchCharacter> characters,
    Func<ArenaBootPlan, CancellationToken, Task> start,
    Func<MatchPlan, CancellationToken, Task>? join = null) : IMatchLoader
{
    readonly IReadOnlyList<IMatchCharacter> _characters = [.. characters];
    string? _placeholder;

    /// <summary>The boot of the match running now (or last run), for the launcher's own bookkeeping.</summary>
    public ArenaBootPlan? Current { get; private set; }

    public async Task RunAsync(MatchPlan plan, IProgress<MatchLoadStep> progress, CancellationToken ct)
    {
        progress.Report(MatchLoadStep.Mounting);
        string package = ArenaBoot.PackageFor(plan.Arena, paths.PackageRoots)
            ?? throw new MatchLoadException(MatchLoadStep.Mounting, $"{plan.Arena.Title} isn't built on this PC yet.");
        var boot = ArenaBoot.Plan(plan, paths.MatchesRoot, package);
        Current = boot;

        progress.Report(MatchLoadStep.Character);
        if (plan.Loadout.Preset is not null && !plan.Loadout.IsBoss)
            throw new MatchLoadException(MatchLoadStep.Character, "Preset classes can't load into a match yet: pick your own character.");
        try { _placeholder ??= ArenaBoot.PrepareSave(boot, paths.SourceSave, paths.SaveFolder); }
        catch (FileNotFoundException) { throw new MatchLoadException(MatchLoadStep.Character, "Your Dark Souls III save wasn't found."); }
        foreach (var character in _characters.Where(c => c.Handles(plan.Loadout))) await character.PrepareAsync(plan, ct);

        progress.Report(MatchLoadStep.Starting);
        await start(boot, ct);

        if (!plan.IsHost)
        {
            progress.Report(MatchLoadStep.Joining);
            if (join is null) throw new MatchLoadException(MatchLoadStep.Joining, "Joining another player's world isn't built yet.");
            await join(plan, ct);
        }

        progress.Report(MatchLoadStep.Entering);
        progress.Report(MatchLoadStep.Done);
    }

    /// <summary>After the match: the save placeholder goes to the trash (never deleted outright).</summary>
    public void Finish()
    {
        ArenaBoot.CleanUp(_placeholder, paths.Trash);
        _placeholder = null;
    }
}
