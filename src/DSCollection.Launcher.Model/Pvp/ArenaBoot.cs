using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Pvp;

/// <summary>
/// How one player's DS3 starts for a match: the arena's package on top of the Collection packages (me3), a per-match
/// copy of the save that the game reaches only through dscboot's [save] redirect (required = 1: no redirect, no game),
/// and a raw warp to the team's spawn entity. Proven by hand on 11-05 (scratch\pvp\arena-boot: WARP ok 3001990, live
/// saves untouched). The real save folder only ever gets a placeholder named <see cref="Savefile"/> (me3 and dsc want
/// the save they are told to use to exist there), which the game never writes and the loader removes afterwards.
/// </summary>
public sealed record ArenaBootPlan(
    string MatchDir, string SaveCopy, string Savefile, string ArenaPackage, AutoBootSettings Boot)
{
    /// <summary>me3 options for this match: the arena package last (it wins its map files) and the match's save name.</summary>
    public Me3Options Me3(Me3Options baseOptions) =>
        baseOptions with { Savefile = Savefile, ExtraPackages = [.. baseOptions.ExtraPackages, ArenaPackage] };
}

public static class ArenaBoot
{
    /// <summary>The save name DS3 is told to use in a match. Never the Collection's own (BonfireCollection.sl2) or Classic's.</summary>
    public const string Savefile = "DSCArena.sl2";

    /// <summary>Where BonfireArena's packages are built on Michael's PC (one folder per arena, named by arenas.json "package").</summary>
    public const string DefaultPackageRoot = @"C:\Modding\BonfireCollection\data\arena-build";

    /// <summary>The arena's package folder under one of <paramref name="roots"/>, or null when none has it.</summary>
    public static string? PackageFor(Arena arena, IEnumerable<string> roots) =>
        roots.Select(r => Path.Combine(r, arena.Package)).FirstOrDefault(Directory.Exists);

    /// <summary>
    /// The boot for <paramref name="plan"/>: a match folder under <paramref name="matchesRoot"/> holding the save copy,
    /// and dscboot settings that warp to the plan's spawn and redirect every access to <see cref="Savefile"/> to the copy.
    /// Pure: nothing is written.
    /// </summary>
    public static ArenaBootPlan Plan(MatchPlan plan, string matchesRoot, string arenaPackage)
    {
        if (plan.Spawn.Entity <= 0) throw new ArgumentException($"Arena {plan.Arena.Id} has no spawn entity.", nameof(plan));
        string dir = Path.Combine(matchesRoot, Safe(plan.MatchId));
        string copy = Path.Combine(dir, Savefile);
        // Boss Mode: dscboot takes control of the boss named in the ticket BossMatchCharacter writes beside the matches.
        string ini = SaveIni(copy) + (plan.Loadout.IsBoss ? BossIni(Path.Combine(matchesRoot, BossMatchCharacter.TicketName)) : "");
        var boot = BonfireBoot.Raw(AutoBootSettings.DefaultFor(Game.Ds3) with { OfflineConfirmed = true }, plan.Spawn.Entity)
            with { ExtraIni = ini };
        return new ArenaBootPlan(dir, copy, Savefile, arenaPackage, boot);
    }

    /// <summary>The [save] section: redirect the match save name to the copy, and refuse to run without the redirect.</summary>
    public static string SaveIni(string copy) => $"[save]\nredirect={copy}\nmatch={Savefile}\nrequired=1\n";

    /// <summary>The [boss] section: possession on, from this match's ticket (dscboot reads it only with enabled=1).</summary>
    public static string BossIni(string ticket) => $"[boss]\nenabled=1\nticket={ticket}\n";

    /// <summary>
    /// Puts the character in place: the copy is made from <paramref name="sourceSave"/> (the shared save, read only), and
    /// a placeholder named <see cref="Savefile"/> is put in <paramref name="saveFolder"/> if none is there. Returns the
    /// placeholder's path when this call created it, for <see cref="CleanUp"/>.
    /// </summary>
    public static string? PrepareSave(ArenaBootPlan boot, string sourceSave, string saveFolder)
    {
        if (!File.Exists(sourceSave)) throw new FileNotFoundException("The save to copy for the match is missing.", sourceSave);
        Directory.CreateDirectory(boot.MatchDir);
        File.Copy(sourceSave, boot.SaveCopy, overwrite: true);
        string placeholder = Path.Combine(saveFolder, boot.Savefile);
        if (File.Exists(placeholder)) return null;
        File.Copy(sourceSave, placeholder);
        return placeholder;
    }

    /// <summary>After the match: the placeholder this loader created goes to <paramref name="trash"/> (never deleted outright).</summary>
    public static void CleanUp(string? placeholder, string trash)
    {
        if (placeholder is null || !File.Exists(placeholder)) return;
        Directory.CreateDirectory(trash);
        File.Move(placeholder, Path.Combine(trash, $"{Path.GetFileNameWithoutExtension(placeholder)}-{DateTime.UtcNow:yyyyMMddTHHmmss}.sl2"));
    }

    static string Safe(string id) => new string(id.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray()) is { Length: > 0 } s ? s : "match";
}
