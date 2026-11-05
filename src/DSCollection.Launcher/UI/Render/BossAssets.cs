using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Core.Lore;
using DSCollection.Launcher.Model.Models;
using DSCollection.Launcher.UI.Codex;
using DSCollection.Launcher.UI.Shell;

namespace DSCollection.Launcher.UI.Render;

/// <summary>
/// The Bosses page's 3D models: <see cref="BossModels"/> over the player's own game data (DSR's install, DS2's and
/// DS3's unpacked folders from launcher.json), with each game's NpcParam masks. Built on first use, off the main thread.
/// </summary>
public static class BossAssets
{
    /// <summary>The largest side a boss is scaled to on the stage, so a dragon and a knight both fill the view.</summary>
    public const float StageSize = 2.4f;

    static readonly Lazy<BossModels> Models = new(() => Create(DataFiles.FindUp(Path.Combine("data", "bosses", "models.tsv")),
        DataFiles.FindUp(Path.Combine("data", "ref", "poses", "bosses"))), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The Codex's enemies and NPCs: their own poses (data/ref/poses/codex) first, a boss's for a chr that is both.</summary>
    internal static readonly Lazy<BossModels> CodexChrs = new(() => Create(null, DataFiles.FindUp(Path.Combine("data", "ref", "poses", "codex")),
        DataFiles.FindUp(Path.Combine("data", "ref", "poses", "bosses"))), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The Codex's seated NPCs (data/codex/seats.tsv): their sitting poses (data/ref/poses/seats) first.</summary>
    internal static readonly Lazy<BossModels> SeatedChrs = new(() => Create(null, DataFiles.FindUp(Path.Combine("data", "ref", "poses", "seats")),
        DataFiles.FindUp(Path.Combine("data", "ref", "poses", "codex"))), LazyThreadSafetyMode.ExecutionAndPublication);

    static BossModels Create(string? table, string? poseDir, string? fallbackPoseDir = null)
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
        return new BossModels(dirs, table, g => g == Game.Dsr ? dsrMasks.Value : g == Game.Ds3 ? ds3Masks.Value : null, poseDir, fallbackPoseDir);
    }

    static NpcDisplayMasks? Try(Func<NpcDisplayMasks?> load)
    {
        try { return load(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException) { return null; }
    }

    static readonly Lazy<BossHumans> Humans = new(() => new BossHumans(DataFiles.FindUp(Path.Combine("data", "bosses", "humans.tsv"))));

    /// <summary>The fight's armoured humans (data/bosses/humans.tsv), drawn as players in their gear.</summary>
    public static IReadOnlyList<HumanFigure> HumansOf(Game game, string bossId) => Humans.Value.Of(game, bossId);

    /// <summary>The table row for a boss (its chr models, or a note when there is no creature model).</summary>
    public static BossModelEntry? Entry(Game game, string bossId) => Models.Value.Entry(game, bossId);

    // The last few bosses shown or preloaded (the Codex loads the next page's ahead): a boss is tens of MB.
    static readonly RecentLoads<BossModel> Loaded = new(4);

    /// <summary>A boss scaled to <see cref="StageSize"/>, with its real size. Null when its files are missing.</summary>
    public static Task<BossModel?> LoadAsync(Game game, string bossId) => Loaded.GetOrAdd($"{game}|{bossId}", () => Task.FromResult(Load(game, bossId)));

    /// <summary>
    /// One chr on its own, posed and scaled as a boss is: Boss Mode's fighter when it is not the model the Bosses page
    /// shows for that boss (the Nameless King on foot, c5010, where the Bosses page shows him on his dragon, c5030).
    /// </summary>
    public static Task<BossModel?> LoadChrAsync(Game game, string chr) => Loaded.GetOrAdd($"{game}|chr:{chr}", () => Task.FromResult(LoadChr(game, chr)));

    /// <summary><see cref="LoadChrAsync"/> for one NpcParam row's look (<see cref="ChrForNpc"/>).</summary>
    public static Task<BossModel?> LoadNpcAsync(Game game, string chr, int npcId) =>
        Loaded.GetOrAdd($"{game}|npc:{npcId}:{chr}", () => Task.FromResult(LoadChr(game, ChrForNpc(game, chr, npcId))));

    static readonly Lazy<NpcDisplayMasks?> Ds3Masks = new(() => LauncherSettings.Load().ResolveDs3Regulation() is { } reg
        && DataFiles.FindUp(Path.Combine("data", "ref", "paramdefs", "DS3")) is { } defs ? Try(() => NpcDisplayMasks.FromDs3Regulation(reg, defs)) : null,
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// A chr as one NpcParam row shows it, as a models.tsv entry: "c5110[3,4,6,...]" for Champion Gundyr (511100), who
    /// shares Iudex Gundyr's model without the Pus of Man. The bare chr when the row is unknown (DSR, DS2, no data).
    /// Reads the regulation on first use: call off the main thread.
    /// </summary>
    public static string ChrForNpc(Game game, string chr, int npcId) =>
        game == Game.Ds3 && Ds3Masks.Value?.VisibleForRow(npcId) is { } groups ? $"{chr}[{string.Join(",", groups.OrderBy(g => g))}]" : chr;

    /// <summary>The stage's starting turn (radians) for a chr's pose.</summary>
    public static float PoseViewYaw(Game game, string chr) => Models.Value.PoseViewYaw(game, chr) * MathF.PI / 180f;

    static BossModel? LoadChr(Game game, string chr)
    {
        try { return Models.Value.LoadModels(game, $"{game}_{chr}", [chr])?.ScaledTo(StageSize); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    static BossModel? Load(Game game, string bossId)
    {
        try { return Models.Value.Load(game, bossId)?.ScaledTo(StageSize); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>What the Bosses page says about a boss beside its model.</summary>
/// <param name="Summary">The wiki article's first paragraph (plain text), or empty.</param>
/// <param name="Stats">Infobox rows worth a glance (HP, souls, weaknesses, resistances, drops, location), BBCode.</param>
/// <param name="Soul">The boss soul's own description from the game's text, when one matched.</param>
/// <param name="Credit">The wiki credit line (BBCode) whenever wiki text is shown; the license requires it.</param>
/// <param name="Article">The whole wiki article (BBCode), for the boss's own page.</param>
/// <param name="AllStats">Every infobox row, for the boss's own page.</param>
public sealed record BossInfo(string Summary, IReadOnlyList<(string Label, string Value)> Stats, DSCollection.Core.Lore.LoreEntry? Soul, string Credit,
    string Article = "", IReadOnlyList<(string Label, string Value)>? AllStats = null)
{
    public IReadOnlyList<(string Label, string Value)> AllStats { get; init; } = AllStats ?? Stats;
}

/// <summary>
/// Descriptions and stats for the Bosses page: the Codex's imported wikis (CC BY-SA, credited) and each boss soul's
/// text from the games. Loaded once, off the main thread; nothing ships with the launcher.
/// </summary>
public static class BossInfoAssets
{
    static readonly Lazy<(CodexData Data, LoreCodex Lore)> Loaded = new(Create, LazyThreadSafetyMode.ExecutionAndPublication);
    static readonly string[] Wanted = ["hp", "health", "soul", "weak", "resist", "immun", "drop", "location"];

    static (CodexData, LoreCodex) Create()
    {
        var data = CodexData.Load(LauncherSettings.Load());
        var bosses = new[] { Game.Ds3, Game.Ds2, Game.Dsr }
            .SelectMany(g => BossList.For(g).Select(b => new CodexBoss(g, b.Id, b.Name, b.Area, false)));
        return (data, new LoreCodex(data.GameText, [], bosses));
    }

    /// <summary>A boss's description, stats and soul text. Empty parts when the wiki is not imported or nothing matched.</summary>
    public static Task<BossInfo> LoadAsync(Game game, BossEntry boss) => Task.Run(() =>
    {
        var (data, lore) = Loaded.Value;
        var soul = lore.Bosses.FirstOrDefault(b => b.Boss.Game == game && b.Boss.Id == boss.Id)?.Soul;
        var wiki = data.Wiki;
        if (wiki.FindBoss(boss.Name, game) is not { } page) return new BossInfo("", [], soul, "");
        var doc = wiki.Render(page);
        var stats = doc.Infobox.Where(r => Wanted.Any(w => r.Label.Contains(w, StringComparison.OrdinalIgnoreCase))).Take(10).ToList();
        if (stats.Count == 0) stats = doc.Infobox.Take(6).ToList();
        return new BossInfo(doc.Summary, stats, soul, wiki.CreditOf(page), doc.Bbcode, doc.Infobox);
    });
}
