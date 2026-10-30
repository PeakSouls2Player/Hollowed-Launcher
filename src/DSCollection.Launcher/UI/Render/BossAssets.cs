using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.UI.Render;

/// <summary>
/// The Bosses page's 3D models: <see cref="BossModels"/> over the player's own game data (DSR's install, DS2's and
/// DS3's unpacked folders from launcher.json), with each game's NpcParam masks. Built on first use, off the main thread.
/// </summary>
public static class BossAssets
{
    /// <summary>The largest side a boss is scaled to on the stage, so a dragon and a knight both fill the view.</summary>
    public const float StageSize = 2.4f;

    static readonly Lazy<BossModels> Models = new(Create, LazyThreadSafetyMode.ExecutionAndPublication);

    static BossModels Create()
    {
        var settings = LauncherSettings.Load();
        // DS3: each unpacked folder's chr\, then the DLC bosses unpacked beside it (data\ds3-dlc\chr, from DLC1/DLC2).
        var ds3 = settings.ResolveDs3DataDirs();
        var ds3Chr = ds3.Select(d => Path.Combine(d, "chr"))
            .Concat(ds3.Select(d => Path.GetDirectoryName(d.TrimEnd('\\', '/')) is { } parent ? Path.Combine(parent, "ds3-dlc", "chr") : null).OfType<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists).ToList();
        var dirs = new Dictionary<Game, IReadOnlyList<string>>
        {
            [Game.Dsr] = [Path.Combine(settings.InstallDirOf(Game.Dsr), "chr")],
            [Game.Ds2] = settings.ResolveDs2ModelDirs().Select(d => Path.Combine(d, "chr")).ToList(),
            [Game.Ds3] = ds3Chr,
        };
        string install = settings.InstallDirOf(Game.Dsr);
        var dsrMasks = new Lazy<NpcDisplayMasks?>(() => Try(() => NpcDisplayMasks.FromDsrInstall(
            Path.Combine(install, "param", "GameParam", "GameParam.parambnd.dcx"), Path.Combine(install, "paramdef", "paramdef.paramdefbnd.dcx"))));
        var ds3Masks = new Lazy<NpcDisplayMasks?>(() => settings.ResolveDs3Regulation() is { } reg
            && DataFiles.FindUp(Path.Combine("data", "ref", "paramdefs", "DS3")) is { } defs
            ? Try(() => NpcDisplayMasks.FromDs3Regulation(reg, defs)) : null);
        return new BossModels(dirs, DataFiles.FindUp(Path.Combine("data", "bosses", "models.tsv")),
            g => g == Game.Dsr ? dsrMasks.Value : g == Game.Ds3 ? ds3Masks.Value : null);
    }

    static NpcDisplayMasks? Try(Func<NpcDisplayMasks?> load)
    {
        try { return load(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException) { return null; }
    }

    /// <summary>The table row for a boss (its chr models, or a note when there is no creature model).</summary>
    public static BossModelEntry? Entry(Game game, string bossId) => Models.Value.Entry(game, bossId);

    /// <summary>A boss scaled to <see cref="StageSize"/>, with its real size. Null when its files are missing.</summary>
    public static Task<BossModel?> LoadAsync(Game game, string bossId) => Task.Run(() =>
    {
        try { return Models.Value.Load(game, bossId)?.ScaledTo(StageSize); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    });
}
