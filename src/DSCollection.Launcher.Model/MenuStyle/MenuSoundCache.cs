using System.Globalization;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Themes;
using SoulsFormats;

namespace DSCollection.Launcher.Model.MenuStyle;

/// <summary>One menu sound of a game: the cache file it becomes and where the game's bank keeps it.</summary>
public sealed record GameMenuSound(string File, int Subsong, string StreamName);

/// <summary>
/// Each game's own menu sounds (cursor, decide, cancel) for what dscboot draws over the games' menus (the inventory
/// search page): decoded by the bundled vgmstream-cli from the player's install into the menu style cache folder of the
/// game (<see cref="MenuStyleCache"/>) as snd_move.wav, snd_decide.wav and snd_back.wav. Nothing of the games is kept in
/// the repository: only which stream of which bank each sound is.
///
/// DSR: sound\frpg_main.fsb, loose in the install. DS2: sound\frpg2_main.bnd of an unpacked data folder (the bank is
/// inside; the install keeps it packed). DS3: sound\fdp_main.fsb of an unpacked data folder.
/// A stream is taken only when the bank names it as expected, so a bank of another version is left alone. A sound that
/// is already there is kept. A missing game, bank or tool is a note, never an exception.
/// </summary>
public static class MenuSoundCache
{
    /// <summary>Verified 2026-11-15 on DSR 1.03.1 frpg_main.fsb (279 streams).</summary>
    public static readonly IReadOnlyList<GameMenuSound> Dsr =
    [
        new("snd_move.wav", 68, "CURSOL_MOVE"), new("snd_decide.wav", 69, "CURSOL_OK"), new("snd_back.wav", 67, "CURSOL_CANCEL"),
    ];

    /// <summary>Verified 2026-11-15 on DS2 SotFS frpg2_main.fsb (212 streams; "cansel" is the game's own spelling).</summary>
    public static readonly IReadOnlyList<GameMenuSound> Ds2 =
    [
        new("snd_move.wav", 201, "Cursol00"), new("snd_decide.wav", 207, "decide00"), new("snd_back.wav", 206, "cansel00"),
    ];

    /// <summary>As <see cref="MenuSoundImporter.Sources"/> (DS3 1.15 fdp_main.fsb): one click for the cursor and cancel.</summary>
    public static readonly IReadOnlyList<GameMenuSound> Ds3 =
    [
        new("snd_move.wav", 209, "CURSOL_MOVE"), new("snd_decide.wav", 210, "CURSOL_OK"), new("snd_back.wav", 209, "CURSOL_MOVE"),
    ];

    public static IReadOnlyList<GameMenuSound> SoundsOf(Game game) => game switch { Game.Dsr => Dsr, Game.Ds2 => Ds2, _ => Ds3 };

    /// <summary>Runs the tool, as <see cref="MenuMusicImporter.Run"/>.</summary>
    public delegate (int Exit, string Output) Runner(string exe, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct);

    /// <summary>Builds all three games' sounds into the menu style cache; what could not be taken goes into notes.</summary>
    public static void BuildAll(LauncherSettings settings, string root, List<string>? notes = null, string? vgmstream = null, Runner? run = null)
    {
        string? tool = vgmstream ?? MenuMusicImporter.FindVgmstream();
        foreach (var game in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
        {
            var gameNotes = new List<string>();
            try
            {
                string? bank = game switch
                {
                    Game.Dsr => Path.Combine(settings.InstallDirOf(Game.Dsr), "sound", "frpg_main.fsb"),
                    Game.Ds2 => settings.ResolveDs2DataDirs().Select(d => Path.Combine(d, "sound", "frpg2_main.bnd")).FirstOrDefault(File.Exists),
                    _ => settings.ResolveDs3DataDirs().Select(d => Path.Combine(d, "sound", "fdp_main.fsb")).FirstOrDefault(File.Exists),
                };
                Build(game, bank, MenuStyleCache.DirectoryFor(root, game), tool, gameNotes, run);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
            { gameNotes.Add("sounds: " + ex.Message); }
            notes?.AddRange(gameNotes.Select(n => $"{GameInfo.Of(game).Short}: {n}"));
        }
    }

    /// <summary>
    /// Decodes a game's sounds from its bank (an .fsb, or a binder holding one) into outDir. True when every sound is there
    /// afterwards.
    /// </summary>
    public static bool Build(Game game, string? bank, string outDir, string? tool, List<string>? notes = null, Runner? run = null,
        CancellationToken ct = default)
    {
        var sounds = SoundsOf(game);
        var missing = sounds.Where(s => !File.Exists(Path.Combine(outDir, s.File))).ToList();
        if (missing.Count == 0) return true;
        if (bank == null || !File.Exists(bank)) { notes?.Add("sounds: the menu sound bank was not found"); return false; }
        if (tool == null || !File.Exists(tool)) { notes?.Add("sounds: vgmstream-cli.exe not found"); return false; }
        run ??= MenuMusicImporter.RunProcess;
        Directory.CreateDirectory(outDir);
        var temps = new List<string>();
        try
        {
            string fsb = bank;
            if (!bank.EndsWith(".fsb", StringComparison.OrdinalIgnoreCase))
            {
                // A binder (DS2): its one .fsb goes to a temp file, named .fsb since vgmstream picks the format by it.
                byte[] bytes = File.ReadAllBytes(bank);
                if (DCX.Is(bytes)) bytes = DCX.Decompress(bytes).ToArray();
                var inner = (BND4.Is(bytes) ? BND4.Read(bytes).Files : BND3.Is(bytes) ? BND3.Read(bytes).Files : [])
                    .FirstOrDefault(f => f.Name.EndsWith(".fsb", StringComparison.OrdinalIgnoreCase));
                if (inner == null) { notes?.Add($"sounds: no .fsb in {Path.GetFileName(bank)}"); return false; }
                fsb = Path.Combine(outDir, "snd.importing.fsb");
                temps.Add(fsb);
                File.WriteAllBytes(fsb, inner.Bytes.ToArray());
            }
            var timeout = TimeSpan.FromMinutes(1);
            // Every name first: a bank of another version is left alone as a whole.
            foreach (var s in missing)
            {
                var (exit, meta) = run(tool, ["-m", "-s", s.Subsong.ToString(CultureInfo.InvariantCulture), fsb], timeout, ct);
                string? line = meta.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("stream name:", StringComparison.Ordinal));
                var names = exit != 0 || line == null ? [] : MenuSoundImporter.StreamNames(line["stream name:".Length..]);
                if (!names.Contains(s.StreamName, StringComparer.OrdinalIgnoreCase))
                {
                    notes?.Add($"sounds: stream {s.Subsong} of {Path.GetFileName(bank)} is {(names.Length > 0 ? string.Join(", ", names) : "unreadable")}, not {s.StreamName}");
                    return false;
                }
            }
            foreach (var s in missing)
            {
                string temp = Path.Combine(outDir, s.File + ".importing.tmp");
                temps.Add(temp);
                if (File.Exists(temp)) File.Delete(temp);
                // -i: the sound once, never vgmstream's loops and fade.
                var (exit, output) = run(tool, ["-i", "-s", s.Subsong.ToString(CultureInfo.InvariantCulture), "-o", temp, fsb], timeout, ct);
                if (exit != 0 || !IsWav(temp))
                {
                    notes?.Add($"sounds: vgmstream failed on {s.File} ({exit})");
                    return false;
                }
                File.Move(temp, Path.Combine(outDir, s.File), overwrite: true);
            }
            return true;
        }
        finally
        {
            foreach (var t in temps)
                try { if (File.Exists(t)) File.Delete(t); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    static bool IsWav(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length <= 44) return false;
        Span<byte> head = stackalloc byte[12];
        using var fs = info.OpenRead();
        return fs.Read(head) == 12 && head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("WAVE"u8);
    }
}
