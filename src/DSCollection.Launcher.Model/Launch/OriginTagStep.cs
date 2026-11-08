using DSCollection.Core.Lore;
using DSCollection.Core.Launch;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// Before a Collection launch: every item's info screen says which game the item is from ("From DS1", "From DS2",
/// "From DS3"; <see cref="OriginTags"/>). Written into the mod's source item text (GearPort's DSR out folder, the DS3 me3
/// package's item_dlc2.msgbnd, the DS2 pack's detailedexplanation.fmg) before the mount, so a GearPort or Bonfire rebuild
/// gets its tags back at the next launch. Never the vanilla install; never fails a launch.
/// </summary>
public sealed class OriginTagStep(LauncherSettings settings, Func<Game, string?>? itemText = null, ItemCatalog? catalog = null) : IPreLaunchStep
{
    public string Name => "Item origin";

    public Task<StepResult> RunAsync(LaunchRequest request, CancellationToken cancel) =>
        Task.Run(() =>
        {
            try
            {
                string? path = itemText != null ? itemText(request.Game) : FileOf(settings, request.Game);
                if (path == null) return StepResult.Done("no item text to tag");
                return StepResult.Done(OriginTagFiles.Apply(request.Game, path, catalog ?? ItemCatalog.Default));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            { return StepResult.Done($"item info as shipped ({ex.Message})"); }
        }, cancel);

    /// <summary>The item text file the Collection serves for <paramref name="game"/>, from the mod sources.</summary>
    public static string? FileOf(LauncherSettings settings, Game game)
    {
        var sources = new ModSources(settings.ModSourceRoots(), LauncherSettings.DefaultDirectory);
        return game == Game.Ds2
            ? Path.Combine(sources.Roots.Ds2Pack, OriginTagFiles.Ds2Relative.Replace('\\', Path.DirectorySeparatorChar))
            : DifficultyStep.FilesFrom(sources, game).Msgbnd;
    }
}
