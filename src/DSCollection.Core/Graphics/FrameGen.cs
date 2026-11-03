using System.Text.Json;
using System.Text.RegularExpressions;
using DSCollection.Core.Model;

namespace DSCollection.Core.Graphics;

/// <summary>Smooth Motion in a game's driver profile, as <see cref="FrameGen.ReadState"/> reads it from the saved database.</summary>
public enum SmoothMotionState { Unknown, Off, On }

/// <summary><see cref="FrameGen.ReadState"/>'s answer: the state, and the profile, setting and value it came from.</summary>
public sealed record FrameGenState(SmoothMotionState State, string? Profile, uint? SettingId, uint? Value, string Detail)
{
    /// <summary>For the Settings page: "On in NVIDIA App", "Off" or "Unknown".</summary>
    public string Label => State switch
    {
        SmoothMotionState.On => "On in NVIDIA App",
        SmoothMotionState.Off => "Off",
        _ => "Unknown",
    };
}

/// <summary>
/// NVIDIA Smooth Motion (driver frame generation, RTX 40/50) for one Collection boot. The game's driver profile gets
/// Smooth Motion on just before the game starts, and its previous values back after it exits. The previous values are
/// kept in %LocalAppData%\DSCollection\framegen-restore.json until then, so a launcher that died mid-session puts them
/// back on its next start (<see cref="RestoreLeftovers"/>). Nothing is written to the game folders. Which setting turns
/// it on depends on the driver, so <see cref="Candidates"/> are tried in order and the first the driver takes is kept.
/// The driver takes these settings from an elevated process only (NVAPI -137 otherwise), so the launcher goes through
/// <see cref="FrameGenTask"/> (docs/framegen.md).
/// </summary>
public static class FrameGen
{
    /// <summary>Smooth Motion enable on driver 617: NVIDIA App writes 2 (user-set) when it turns it on. Hidden from NVAPI's
    /// EnumSettings and GetSetting; <see cref="DrsDatabase"/> reads it.</summary>
    public const uint SmoothMotion = 0x0005F543;
    /// <summary>Profile Inspector's "Smooth Motion - Enable" (CustomSettingNames.xml). Gone on driver 617 (SetSetting -160).</summary>
    public const uint SmoothMotionEnable = 0xB0D384C0;
    /// <summary>Bit mask: 0x1 DX12, 0x2 DX11, 0x4 Vulkan. The driver's default is 0x7 (all). Goes with <see cref="SmoothMotionEnable"/>.</summary>
    public const uint SmoothMotionApis = 0xB0CC0875;
    public const uint AllowDx11 = 0x2, AllApis = 0x7;

    /// <summary>What every failed apply says, and what the Settings page shows when the launcher can't turn it on.</summary>
    public const string UnavailableHint = "turn on Smooth Motion for this game in NVIDIA App";
    public const string Unavailable = "unavailable: " + UnavailableHint;

    /// <summary>One setting a candidate writes: <see cref="Value"/>, or with <see cref="Merge"/> the profile's value
    /// (<see cref="Max"/> when it has none) with <see cref="Value"/>'s bits added. <see cref="Max"/> also bounds what a
    /// restore may write back.</summary>
    public sealed record SettingWrite(uint Id, uint Value, uint Max, bool Merge = false);

    /// <summary>One way to turn Smooth Motion on: its writes, the first of them being the enable itself.</summary>
    public sealed record EnableCandidate(string Name, SettingWrite[] Writes)
    {
        public uint EnableId => Writes[0].Id;
    }

    /// <summary>Tried in order on apply; the first one the driver takes is used and recorded for the restore.</summary>
    public static readonly EnableCandidate[] Candidates =
    [
        new("0x5F543=2", [new(SmoothMotion, 2, 0xF)]),
        new("legacy 0xB0D384C0=1", [new(SmoothMotionEnable, 1, 1), new(SmoothMotionApis, AllowDx11, AllApis, Merge: true)]),
    ];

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

    /// <summary>Whether an apply message says no candidate worked (the player has to use NVIDIA App).</summary>
    public static bool IsUnavailable(string? message) => message?.StartsWith(Unavailable, StringComparison.Ordinal) == true;

    /// <summary>
    /// Read-only: whether Smooth Motion is on in <paramref name="game"/>'s driver profile, from the saved driver database
    /// (NVAPI does not show 0x5F543). Needs no elevation. Unknown without an NVIDIA driver or a readable database.
    /// </summary>
    public static FrameGenState ReadState(Game game, Func<IDrsSession?>? open = null, Func<byte[]?>? readDb = null)
    {
        string exe = ExeOf(game);
        string? profile;
        using (var drs = (open ?? NvDrs.Open)())
        {
            if (drs == null) return new FrameGenState(SmoothMotionState.Unknown, null, null, null, "no NVIDIA driver");
            profile = drs.FindAppProfile(exe);
        }
        if (profile == null) return new FrameGenState(SmoothMotionState.Off, null, null, null, $"{exe} has no driver profile");
        return StateOf(profile, (readDb ?? (() => DrsDatabase.ReadCurrent()))());
    }

    /// <summary>
    /// The state of <paramref name="profile"/> in a database: the first candidate the database knows at all decides, so a
    /// stale legacy value never counts on a driver that has 0x5F543.
    /// </summary>
    public static FrameGenState StateOf(string profile, byte[]? db)
    {
        if (db == null) return new FrameGenState(SmoothMotionState.Unknown, profile, null, null, "the driver database could not be read");
        foreach (var c in Candidates)
        {
            if (DrsDatabase.Find(db, profile, c.EnableId) is { } r)
                return new FrameGenState(r.Value != 0 ? SmoothMotionState.On : SmoothMotionState.Off, profile, r.Id, r.Value,
                    $"0x{r.Id:X} = {r.Value}{(r.UserSet ? "" : " (driver default)")}");
            if (DrsDatabase.Records(db, c.EnableId).Any())
                return new FrameGenState(SmoothMotionState.Off, profile, c.EnableId, null, $"0x{c.EnableId:X} not set");
        }
        return new FrameGenState(SmoothMotionState.Off, profile, null, null, "no Smooth Motion setting in the database");
    }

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
    /// player's own. Each of <see cref="Candidates"/> is recorded, written and saved in turn; one the driver refuses is
    /// undone before the next is tried. When none is taken the profile is as it was and the message is
    /// <see cref="Unavailable"/>.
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
        var refused = new List<string>();
        foreach (var c in Candidates)
        {
            var saved = c.Writes.Select(w => new SavedValue(w.Id, drs.Get(profile, w.Id) is { UserSet: true } v ? v.Value : null)).ToList();
            // Recorded before anything changes, so a crash between here and Save never loses the player's values.
            var entry = new Entry(exe, profile, created, saved);
            var entries = Load(restorePath);
            entries.Add(entry);
            Store(restorePath, entries);

            var values = c.Writes.Zip(saved, (w, s) => (w.Id, Value: w.Merge ? ((s.Value ?? w.Max) | w.Value) & w.Max : w.Value)).ToList();
            if (values.All(v => drs.Set(profile, v.Id, v.Value)) && drs.Save())
                return new Token(exe, $"on in profile \"{profile}\" ({string.Join(", ", values.Select(v => $"0x{v.Id:X}={v.Value}"))})", open, restorePath);

            refused.Add($"{c.Name}{Why(drs)}");
            // Undo just what this candidate wrote; the profile stays for the next one.
            foreach (var s in saved) _ = s.Value is uint old ? drs.Set(profile, s.Id, old) : drs.Delete(profile, s.Id);
            entries = Load(restorePath);
            entries.RemoveAll(e => e.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase) && e.Values.Select(v => v.Id).SequenceEqual(saved.Select(v => v.Id)));
            Store(restorePath, entries);
        }
        if (created) drs.DeleteProfile(profile);
        drs.Save();
        return new Token(null, $"{Unavailable} (the driver refused {string.Join("; ", refused)})", open, restorePath);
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
    /// restore may run elevated, so nothing outside the three exes' own profiles and exactly one candidate's settings,
    /// each within its range, is ever touched.
    /// </summary>
    static bool IsValid(Entry e, IDrsSession drs)
    {
        if (GameOfExe(e.Exe) is not Game game || e.Values == null) return false;
        var writes = Candidates.FirstOrDefault(c => c.Writes.Length == e.Values.Count
            && c.Writes.All(w => e.Values.Count(v => v.Id == w.Id) == 1))?.Writes;
        if (writes == null || !e.Values.All(v => (v.Value ?? 0) <= writes.First(w => w.Id == v.Id).Max)) return false;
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
        NvDrs { LastError: -160 } => " (NVAPI_SETTING_NOT_FOUND)",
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
