using System.Text.Json;
using System.Text.RegularExpressions;
using DSCollection.Core.Model;

namespace DSCollection.Core.Graphics;

/// <summary>
/// NVIDIA Smooth Motion (driver frame generation, RTX 40/50) for one Collection boot. The game's driver profile gets
/// Smooth Motion on with DX11 allowed just before the game starts, and its previous values back after it exits. The
/// previous values are kept in %LocalAppData%\DSCollection\framegen-restore.json until then, so a launcher that died
/// mid-session puts them back on its next start (<see cref="RestoreLeftovers"/>). Nothing is written to the game folders.
/// Setting ids from Profile Inspector's CustomSettingNames.xml. The driver takes these two settings from an elevated
/// process only (NVAPI -137 otherwise), so the launcher goes through <see cref="FrameGenTask"/> (docs/framegen.md).
/// </summary>
public static class FrameGen
{
    public const uint SmoothMotionEnable = 0xB0D384C0;
    /// <summary>Bit mask: 0x1 DX12, 0x2 DX11, 0x4 Vulkan. The driver's default is 0x7 (all).</summary>
    public const uint SmoothMotionApis = 0xB0CC0875;
    public const uint AllowDx11 = 0x2, AllApis = 0x7;

    /// <summary>The only settings this ever writes, and the most each may hold.</summary>
    static readonly Dictionary<uint, uint> Touched = new() { [SmoothMotionEnable] = 1, [SmoothMotionApis] = AllApis };

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSCollection");

    public static string DefaultRestorePath => Path.Combine(DefaultDirectory, "framegen-restore.json");

    public static readonly Game[] Games = [Game.Dsr, Game.Ds2, Game.Ds3];

    public static string ExeOf(Game game) => game switch
    {
        Game.Dsr => "DarkSoulsRemastered.exe",
        Game.Ds2 => "DarkSoulsII.exe",
        _ => "DarkSoulsIII.exe",
    };

    /// <summary>The profile created for an exe no driver profile lists (deleted again on restore).</summary>
    public static string OwnProfileName(Game game) => $"DSCollection - {ExeOf(game)}";

    static Game? GameOfExe(string? exe) => Games.Cast<Game?>().FirstOrDefault(g => ExeOf(g!.Value).Equals(exe, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether an RTX 40 or 50 series GPU is present (Smooth Motion needs one).</summary>
    public static bool IsSupported() => NvDrs.GpuNames().Any(IsSupportedGpu);

    public static bool IsSupportedGpu(string name) => Regex.IsMatch(name, @"RTX\s*(40|50)\d0", RegexOptions.IgnoreCase);

    /// <summary>Whether the one-time setup (the elevated scheduled task) is in place; without it the launcher boots without frame gen.</summary>
    public static bool IsTaskInstalled() => FrameGenTask.IsInstalled();

    /// <summary>One value as it was before the boot: null when the profile had none of its own (restore deletes it).</summary>
    public sealed record SavedValue(uint Id, uint? Value);

    public sealed record Entry(string Exe, string Profile, bool CreatedProfile, List<SavedValue> Values);

    /// <summary>Puts a boot's values back. <see cref="Message"/> says what <see cref="ApplyForBoot"/> did.</summary>
    public sealed class Token(string? exe, string message, Func<IDrsSession?> open, string restorePath)
    {
        public string Message { get; } = message;
        public bool Applied => exe != null;

        public string Restore()
        {
            if (exe == null) return "nothing to restore";
            using var drs = open();
            if (drs == null) return "no NVIDIA driver; restore left for the next start";
            return RestoreEntries(drs, restorePath, e => e.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>A token that restores whatever the restore file holds for <paramref name="game"/>.</summary>
    public static Token RestoreToken(Game game, Func<IDrsSession?>? open = null, string? restorePath = null) =>
        new(ExeOf(game), "", open ?? NvDrs.Open, restorePath ?? DefaultRestorePath);

    /// <summary>
    /// Turns Smooth Motion on in <paramref name="game"/>'s driver profile when <paramref name="enabled"/>; off leaves the
    /// profile alone. Leftovers from an earlier boot of the same exe are put back first, so the recorded values are the
    /// player's own.
    /// </summary>
    public static Token ApplyForBoot(Game game, bool enabled, Func<IDrsSession?>? open = null, string? restorePath = null)
    {
        open ??= NvDrs.Open;
        restorePath ??= DefaultRestorePath;
        if (!enabled) return new Token(null, "off", open, restorePath);
        using var drs = open();
        if (drs == null) return new Token(null, "no NVIDIA driver; left off", open, restorePath);
        string exe = ExeOf(game);
        RestoreEntries(drs, restorePath, e => e.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase));

        string? profile = drs.FindAppProfile(exe);
        bool created = false;
        if (profile == null)
        {
            profile = OwnProfileName(game);
            if (!drs.CreateAppProfile(profile, exe)) return new Token(null, $"could not create a driver profile for {exe}; left off", open, restorePath);
            created = true;
        }
        var saved = Touched.Keys.Select(id => new SavedValue(id, drs.Get(profile, id) is { UserSet: true } v ? v.Value : null)).ToList();
        // Recorded before anything changes, so a crash between here and Save never loses the player's values.
        var entries = Load(restorePath);
        entries.Add(new Entry(exe, profile, created, saved));
        Store(restorePath, entries);

        uint apis = ((saved[1].Value ?? AllApis) | AllowDx11) & AllApis;
        if (!drs.Set(profile, SmoothMotionEnable, 1) || !drs.Set(profile, SmoothMotionApis, apis) || !drs.Save())
        {
            RestoreEntries(drs, restorePath, e => e.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase));
            return new Token(null, $"the driver refused the Smooth Motion settings for {exe}{Why(drs)}; left off", open, restorePath);
        }
        return new Token(exe, $"on in profile \"{profile}\" (APIs 0x{apis:X})", open, restorePath);
    }

    /// <summary>For launcher startup: puts back every boot's values that were never restored.</summary>
    public static string RestoreLeftovers(Func<IDrsSession?>? open = null, string? restorePath = null)
    {
        restorePath ??= DefaultRestorePath;
        if (Load(restorePath).Count == 0) return "nothing to restore";
        using var drs = (open ?? NvDrs.Open)();
        return drs == null ? "no NVIDIA driver; restore left for the next start" : RestoreEntries(drs, restorePath, _ => true);
    }

    /// <summary>The games the restore file still holds values for (what <see cref="RestoreLeftovers"/> would put back).</summary>
    public static IReadOnlyList<Game> PendingRestores(string? restorePath = null) =>
        Load(restorePath ?? DefaultRestorePath).Select(e => GameOfExe(e.Exe)).OfType<Game>().Distinct().ToList();

    /// <summary>
    /// Whether a restore entry is one <see cref="ApplyForBoot"/> could have written. The file is user-writable and the
    /// restore may run elevated, so nothing outside the three exes' own profiles and the two settings is ever touched.
    /// </summary>
    static bool IsValid(Entry e, IDrsSession drs)
    {
        if (GameOfExe(e.Exe) is not Game game || e.Values == null || e.Values.Count != Touched.Count) return false;
        if (!e.Values.All(v => Touched.TryGetValue(v.Id, out uint max) && (v.Value ?? 0) <= max)) return false;
        if (e.Values.Select(v => v.Id).Distinct().Count() != Touched.Count) return false;
        return e.CreatedProfile ? e.Profile == OwnProfileName(game) : e.Profile == drs.FindAppProfile(e.Exe);
    }

    static string RestoreEntries(IDrsSession drs, string restorePath, Func<Entry, bool> which)
    {
        var entries = Load(restorePath);
        var mine = entries.Where(which).ToList();
        if (mine.Count == 0) return "nothing to restore";
        var log = new List<string>();
        // Newest first, so two leftover entries for one exe end at the oldest (the player's) values.
        foreach (var e in Enumerable.Reverse(mine))
        {
            if (!IsValid(e, drs))
            {
                entries.Remove(e);
                log.Add($"{e.Exe}: restore entry not one this writes; dropped");
                continue;
            }
            bool ok;
            if (e.CreatedProfile) ok = drs.DeleteProfile(e.Profile) || drs.FindAppProfile(e.Exe) == null;
            else ok = e.Values.All(v => v.Value is uint old ? drs.Set(e.Profile, v.Id, old) : drs.Delete(e.Profile, v.Id));
            if (ok) entries.Remove(e);
            log.Add(ok ? $"{e.Exe}: restored" : $"{e.Exe}: restore failed{Why(drs)}, kept for the next start");
        }
        if (!drs.Save()) return $"the driver did not save the restored values{Why(drs)}; kept for the next start";
        Store(restorePath, entries);
        return string.Join("; ", log);
    }

    static string Why(IDrsSession drs) => drs switch
    {
        NvDrs { LastError: -137 } => " (NVAPI_INVALID_USER_PRIVILEGE: Smooth Motion settings need administrator rights)",
        NvDrs { LastError: not 0 } n => $" (NVAPI status {n.LastError})",
        _ => "",
    };

    static List<Entry> Load(string path)
    {
        try
        {
            if (!File.Exists(path) || FrameGenFiles.IsLink(path)) return [];
            return JsonSerializer.Deserialize(File.ReadAllText(path), FrameGenJson.Default.ListEntry) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException) { return []; }
    }

    static void Store(string path, List<Entry> entries)
    {
        if (entries.Count == 0)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        FrameGenFiles.WriteAtomic(path, JsonSerializer.Serialize(entries, FrameGenJson.Default.ListEntry));
    }
}
