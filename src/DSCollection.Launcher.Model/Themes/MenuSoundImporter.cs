using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Themes;

/// <summary>
/// One menu sound and where DS3 keeps it: <see cref="Subsong"/> (1-based, as vgmstream's -s takes it) of fdp_main.fsb,
/// which must carry <see cref="StreamName"/> among its names (with fdp_main.fev beside the bank, vgmstream lists a shared
/// stream's names with "; ").
/// <see cref="Name"/> is the theme file it becomes: themes\common\&lt;name&gt;.wav, as the shell's ThemeAssets.CommonSound reads it.
/// </summary>
public sealed record MenuSoundSource(string Name, int Subsong, string StreamName);

/// <summary>What a menu-sound import did. <see cref="Importing"/> is only the shell's status while a run decodes.</summary>
public enum MenuSoundState { Imported, AlreadyThere, NotInstalled, NoSource, NoTool, Failed, Importing }

/// <summary><paramref name="Files"/>: the sounds this run wrote (names without folder).</summary>
public sealed record MenuSoundResult(MenuSoundState State, string Message, IReadOnlyList<string> Files);

/// <summary>
/// Makes the launcher's menu sounds from the player's own DS3: the cursor, decide, cancel and press-start sounds of its
/// menus, decoded by the bundled vgmstream-cli from fdp_main.fsb into themes\common\ui_*.wav. The bank is read from
/// sound\fdp_main.fsb when the install is unpacked, else out of Data1.bdt (into a temp file in themes\common, deleted
/// after). A sound that already has a file (the player's own .wav/.ogg, or an earlier import) is never touched; each
/// decode goes to a temp file and is moved into place only when it is a complete WAV. A missing game, bank or tool is a
/// status, never an exception. Nothing in the game folder is written.
/// </summary>
public sealed class MenuSoundImporter
{
    /// <summary>The bank's path inside Data1 and, for unpacked installs, beside the exe.</summary>
    public const string BankArchivePath = "/sound/fdp_main.fsb";
    public const string BankRelativeToExeDir = @"sound\fdp_main.fsb";

    /// <summary>
    /// The verified sources (2026-11-07, DS3 1.15 fdp_main.fsb, 1237 streams; durations from vgmstream -m).
    /// Checked against the bank's own stream names. DS3 plays one click for both the cursor and cancel (stream 209).
    /// </summary>
    public static readonly IReadOnlyList<MenuSoundSource> Sources =
    [
        // Custom Vorbis 48 kHz mono, 0.683 s, a short click.
        new("ui_move", 209, "CURSOL_MOVE"),
        // 48 kHz mono, 2.202 s: the decide chime with its long tail.
        new("ui_confirm", 210, "CURSOL_OK"),
        // The same stream as ui_move: the bank names it CURSOL_MOVE, and fdp_main.fev (the event file, in Data1 beside the
        // bank) gives it both names, cursol/CURSOL_CANCEL and cursol/CURSOL_MOVE.
        new("ui_back", 209, "CURSOL_MOVE"),
        // 44.1 kHz mono, 1.099 s: "press any button" at the title.
        new("ui_start", 3, "GAMESTART"),
    ];

    /// <summary>The files that count as a sound already being there, as ThemeAssets.CommonSound looks them up.</summary>
    public static string[] FileNames(string name) => [name + ".wav", name + ".ogg"];

    public static string? Existing(string commonFolder, string name) =>
        FileNames(name).Select(n => Path.Combine(commonFolder, n)).FirstOrDefault(File.Exists);

    /// <summary>themes\common under the launcher folder (DSC_DATA_DIR when set), as the shell's ThemeAssets reads it.</summary>
    public static string CommonFolder => Path.Combine(LauncherSettings.DefaultDirectory, "themes", "common");

    /// <summary>Every source sound that has no file yet.</summary>
    public static IReadOnlyList<MenuSoundSource> Missing(string commonFolder) =>
        Sources.Where(s => Existing(commonFolder, s.Name) == null).ToList();

    // One import at a time across the launcher (startup and the Settings button).
    static readonly SemaphoreSlim Gate = new(1, 1);

    readonly Func<string> _ds3ExeDir;
    readonly Func<string> _commonFolder;

    public MenuSoundImporter(Func<string> ds3ExeDir, Func<string>? commonFolder = null)
    {
        _ds3ExeDir = ds3ExeDir;
        _commonFolder = commonFolder ?? (() => CommonFolder);
    }

    public MenuSoundImporter(LauncherSettings settings) : this(() => settings.ExeDirOf(Game.Ds3)) { }

    /// <summary>The tool; null looks it up (<see cref="MenuMusicImporter.FindVgmstream"/>).</summary>
    public string? Vgmstream { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(1);

    public Action<string>? Log { get; init; }

    /// <summary>Runs the tool, as <see cref="MenuMusicImporter.Run"/>. Tests replace it.</summary>
    public Func<string, IReadOnlyList<string>, TimeSpan, CancellationToken, (int Exit, string Output)> Run { get; init; } =
        MenuMusicImporter.RunProcess;

    /// <summary>
    /// Reads the bank out of the Game folder's Data1 into the target file: false when Data1 is not there or does not
    /// hold it. Tests replace it.
    /// </summary>
    public Func<string, string, bool> ExtractFromArchive { get; init; } = (exeDir, target) =>
    {
        var archive = Ds3GameArchive.OpenData1(exeDir);
        if (archive?.Read(BankArchivePath) is not { } bytes) return false;
        File.WriteAllBytes(target, bytes);
        return true;
    };

    public MenuSoundResult Import(CancellationToken ct = default)
    {
        Gate.Wait(ct);
        try
        {
            var result = ImportLocked(ct);
            Log?.Invoke($"{result.State}, {result.Message}");
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            Log?.Invoke($"Failed, {ex.Message}");
            return new(MenuSoundState.Failed, ex.Message, []);
        }
        finally
        {
            Gate.Release();
        }
    }

    MenuSoundResult ImportLocked(CancellationToken ct)
    {
        string folder = _commonFolder();
        var missing = Missing(folder);
        if (missing.Count == 0) return new(MenuSoundState.AlreadyThere, "every menu sound is already there", []);

        string exeDir = _ds3ExeDir();
        if (!Directory.Exists(exeDir)) return new(MenuSoundState.NotInstalled, "DS3 not found", []);

        string? tool = Vgmstream ?? MenuMusicImporter.FindVgmstream();
        if (tool == null || !File.Exists(tool)) return new(MenuSoundState.NoTool, "vgmstream-cli.exe not found", []);

        Directory.CreateDirectory(folder);
        string? tempBank = null;
        var temps = new List<string>();
        try
        {
            string bank = Path.Combine(exeDir, BankRelativeToExeDir);
            string from = BankRelativeToExeDir;
            if (!File.Exists(bank))
            {
                // .fsb: vgmstream picks the format by the extension.
                tempBank = Path.Combine(folder, "fdp_main.importing.fsb");
                if (File.Exists(tempBank)) File.Delete(tempBank);
                if (!ExtractFromArchive(exeDir, tempBank) || !File.Exists(tempBank))
                    return new(MenuSoundState.NoSource, "fdp_main.fsb not found (no Data1 or not in it)", []);
                bank = tempBank;
                from = "Data1.bdt";
            }

            // Every name first: a bank from another version is left alone as a whole, never half imported.
            var namesOf = new Dictionary<int, string[]>();
            foreach (var sub in missing.Select(s => s.Subsong).Distinct())
            {
                var (metaExit, meta) = Run(tool, ["-m", "-s", Arg(sub), bank], Timeout, ct);
                string? line = meta.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("stream name:", StringComparison.Ordinal));
                namesOf[sub] = metaExit != 0 || line == null ? [] : StreamNames(line["stream name:".Length..]);
            }
            foreach (var s in missing)
                if (!namesOf[s.Subsong].Contains(s.StreamName, StringComparer.OrdinalIgnoreCase))
                    return new(MenuSoundState.NoSource,
                        $"stream {s.Subsong} of fdp_main.fsb is {(namesOf[s.Subsong] is { Length: > 0 } n ? string.Join(", ", n) : "unreadable")}, not {s.StreamName}", []);

            var written = new List<string>();
            foreach (var s in missing)
            {
                string temp = Path.Combine(folder, s.Name + ".importing.tmp");
                temps.Add(temp);
                if (File.Exists(temp)) File.Delete(temp);
                // -i: the sound once, never vgmstream's loops + fade.
                var (exit, output) = Run(tool, ["-i", "-s", Arg(s.Subsong), "-o", temp, bank], Timeout, ct);
                if (exit != 0 || !IsWav(temp))
                    return new(written.Count > 0 ? MenuSoundState.Imported : MenuSoundState.Failed,
                        (exit == -1 ? "vgmstream timed out" : $"vgmstream failed ({exit}): {LastLine(output)}") + $" on {s.Name}", written);
                // The player may have dropped their own file in while this ran: theirs wins.
                if (Existing(folder, s.Name) != null) continue;
                File.Move(temp, Path.Combine(folder, s.Name + ".wav"), overwrite: false);
                written.Add(s.Name + ".wav");
            }
            return written.Count == 0
                ? new(MenuSoundState.AlreadyThere, "the sounds appeared meanwhile", [])
                : new(MenuSoundState.Imported, $"{string.Join(", ", written)} from DS3's {from}", written);
        }
        finally
        {
            foreach (var t in temps.Append(tempBank))
                if (t != null)
                    try { if (File.Exists(t)) File.Delete(t); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    static string Arg(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// vgmstream's stream name to bare names: the bank alone gives "CURSOL_MOVE"; with fdp_main.fev beside it (an
    /// unpacked install) "bank/fdp_main/cursol/CURSOL_CANCEL.wav; bank/fdp_main/cursol/CURSOL_MOVE.wav".
    /// </summary>
    public static string[] StreamNames(string text) =>
        text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => Path.GetFileNameWithoutExtension(n.Replace('\\', '/').Split('/')[^1]))
            .ToArray();

    static bool IsWav(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length <= 44) return false;
        Span<byte> head = stackalloc byte[12];
        using var fs = info.OpenRead();
        return fs.Read(head) == 12 && head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("WAVE"u8);
    }

    static string LastLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
}
