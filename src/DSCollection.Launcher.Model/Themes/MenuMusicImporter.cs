using System.Diagnostics;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Themes;

/// <summary>
/// Where each game keeps its title-menu music: a sound bank beside the exe (<see cref="RelativeToExeDir"/>). All three ship
/// it loose in a Steam install (DS3's Data archives hold only fdp_smain.fev/.itl, never the .fsb).
/// <see cref="Subsong"/> is 1-based, as vgmstream's -s takes it; <see cref="StreamName"/> is checked before decoding, so a
/// bank from another game version is left alone instead of giving the wrong track.
/// </summary>
public sealed record MenuMusicSource(Game Game, string RelativeToExeDir, int Subsong, string StreamName);

/// <summary>What an import did for one world. <see cref="Importing"/> is only the shell's status while a run decodes it.</summary>
public enum MenuMusicState { Imported, AlreadyThere, NotInstalled, NoSource, NoTool, Failed, Importing }

public sealed record MenuMusicResult(Game Game, MenuMusicState State, string Message);

/// <summary>
/// Makes each world's Home music from the player's own game: the menu theme decoded by the bundled vgmstream-cli into
/// themes\&lt;dsr|ds2|ds3&gt;\music.wav. A world that already has a music.ogg/.mp3/.wav (the player's own, or an earlier
/// import) is never touched. The decode goes to a temp file in the theme folder and is moved into place only when it
/// is a complete WAV. A game that is not installed, a missing bank or a missing tool is a status, never an exception.
/// Nothing in the game folders is written.
/// </summary>
public sealed class MenuMusicImporter
{
    /// <summary>The verified sources (2026-11-05, decodes byte-identical to the hand-made tracks).</summary>
    public static readonly IReadOnlyList<MenuMusicSource> Sources =
    [
        // Custom Vorbis, 48 kHz stereo, 165.2 s, no loop. FMOD-encrypted; vgmstream knows the key.
        new(Game.Ds3, @"sound\fdp_smain.fsb", 4, "m000000001"),
        // Custom Vorbis, 48 kHz stereo, 229.4 s (11,011,831 samples), no loop.
        new(Game.Ds2, @"sound\frpg2_smain.fsb", 4, "m000000002"),
        // MP3 in FSB4, 300 s.
        new(Game.Dsr, @"sound\frpg_smain.fsb", 2, "config"),
    ];

    public static readonly string[] MusicNames = ["music.ogg", "music.mp3", "music.wav"];

    public static MenuMusicSource SourceOf(Game game) => Sources.First(s => s.Game == game);

    /// <summary>The music file a theme folder already has, or null.</summary>
    public static string? ExistingMusic(string themeFolder) =>
        MusicNames.Select(n => Path.Combine(themeFolder, n)).FirstOrDefault(File.Exists);

    /// <summary>themes\&lt;ds3|ds2|dsr&gt; under the launcher folder (DSC_DATA_DIR when set), as the shell's ThemeAssets reads it.</summary>
    public static string ThemeFolderOf(Game game) =>
        Path.Combine(LauncherSettings.DefaultDirectory, "themes", game switch { Game.Ds2 => "ds2", Game.Dsr => "dsr", _ => "ds3" });

    const string ToolRelative = @"tools\vgmstream\vgmstream-cli.exe";

    /// <summary>
    /// vgmstream-cli: DSC_VGMSTREAM, else tools\vgmstream\ next to the assemblies, the exe or one folder up (a Godot export),
    /// else the repo's vendor copy (dev builds run from the tree).
    /// </summary>
    public static string? FindVgmstream()
    {
        if (Environment.GetEnvironmentVariable("DSC_VGMSTREAM") is { Length: > 0 } env && File.Exists(env)) return env;
        var starts = new List<string> { AppContext.BaseDirectory };
        if (Path.GetDirectoryName(Environment.ProcessPath) is { } exeDir) starts.Add(exeDir);
        foreach (var start in starts.ToList())
            if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(start)) is { } up) starts.Add(up);
        foreach (var start in starts)
        {
            string candidate = Path.Combine(start, ToolRelative);
            if (File.Exists(candidate)) return candidate;
        }
        return DataFiles.FindUp(@"vendor\vgmstream\r2168\vgmstream-cli.exe");
    }

    // One import at a time across the launcher (startup and the Settings button).
    static readonly SemaphoreSlim Gate = new(1, 1);

    readonly Func<Game, string> _exeDirOf;
    readonly Func<Game, string> _themeFolderOf;

    public MenuMusicImporter(Func<Game, string> exeDirOf, Func<Game, string>? themeFolderOf = null)
    {
        _exeDirOf = exeDirOf;
        _themeFolderOf = themeFolderOf ?? ThemeFolderOf;
    }

    public MenuMusicImporter(LauncherSettings settings) : this(settings.ExeDirOf) { }

    /// <summary>The tool; null looks it up (<see cref="FindVgmstream"/>).</summary>
    public string? Vgmstream { get; init; }

    /// <summary>The longest one vgmstream run may take before it is killed.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);

    public Action<string>? Log { get; init; }

    /// <summary>Runs the tool: (exe, arguments, timeout) to (exit code, stdout + stderr); exit -1 on a timeout. Tests replace it.</summary>
    public Func<string, IReadOnlyList<string>, TimeSpan, CancellationToken, (int Exit, string Output)> Run { get; init; } = RunProcess;

    /// <summary>Every world without music, in launcher order.</summary>
    public IReadOnlyList<MenuMusicResult> ImportMissing(CancellationToken ct = default) =>
        Sources.Select(s => Import(s.Game, ct)).ToList();

    public MenuMusicResult Import(Game game, CancellationToken ct = default)
    {
        Gate.Wait(ct);
        try
        {
            var result = ImportLocked(game, ct);
            Log?.Invoke($"{game}: {result.State}, {result.Message}");
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            Log?.Invoke($"{game}: Failed, {ex.Message}");
            return new(game, MenuMusicState.Failed, ex.Message);
        }
        finally
        {
            Gate.Release();
        }
    }

    MenuMusicResult ImportLocked(Game game, CancellationToken ct)
    {
        var source = SourceOf(game);
        string folder = _themeFolderOf(game);
        if (ExistingMusic(folder) is { } existing)
            return new(game, MenuMusicState.AlreadyThere, $"{Path.GetFileName(existing)} is already there");

        string exeDir = _exeDirOf(game);
        if (!Directory.Exists(exeDir)) return new(game, MenuMusicState.NotInstalled, "game not found");

        string bank = Path.Combine(exeDir, source.RelativeToExeDir);
        if (!File.Exists(bank)) return new(game, MenuMusicState.NoSource, $"{source.RelativeToExeDir} not found");

        string? tempWav = null;
        try
        {
            string? tool = Vgmstream ?? FindVgmstream();
            if (tool == null || !File.Exists(tool)) return new(game, MenuMusicState.NoTool, "vgmstream-cli.exe not found");

            string sub = source.Subsong.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var (metaExit, meta) = Run(tool, ["-m", "-s", sub, bank], Timeout, ct);
            string? name = meta.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("stream name:", StringComparison.Ordinal))?["stream name:".Length..].Trim();
            // FSB5 names the stream bare ("m000000001"), FSB4 as a path ("bank/frpg_smain/config.wav").
            if (metaExit != 0 || name == null || Path.GetFileNameWithoutExtension(name.Replace('/', '\\')) != source.StreamName)
                return new(game, MenuMusicState.NoSource, $"stream {source.Subsong} of {Path.GetFileName(bank)} is {name ?? "unreadable"}, not {source.StreamName}");

            Directory.CreateDirectory(folder);
            tempWav = Path.Combine(folder, "music.importing.tmp");
            if (File.Exists(tempWav)) File.Delete(tempWav);
            // -i: the stream once, without vgmstream's default 2 loops + fade (DSR's track is marked as one whole loop).
            var (exit, output) = Run(tool, ["-i", "-s", sub, "-o", tempWav, bank], Timeout, ct);
            if (exit != 0 || !IsWav(tempWav))
                return new(game, MenuMusicState.Failed, exit == -1 ? "vgmstream timed out" : $"vgmstream failed ({exit}): {LastLine(output)}");

            // The player may have dropped their own file in while this ran: theirs wins.
            if (ExistingMusic(folder) is { } dropped)
                return new(game, MenuMusicState.AlreadyThere, $"{Path.GetFileName(dropped)} appeared meanwhile");
            string target = Path.Combine(folder, "music.wav");
            File.Move(tempWav, target, overwrite: false);
            tempWav = null;
            return new(game, MenuMusicState.Imported, $"{source.StreamName} from {source.RelativeToExeDir}, {new FileInfo(target).Length / (1024 * 1024)} MB");
        }
        finally
        {
            if (tempWav != null)
                try { File.Delete(tempWav); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>A RIFF/WAVE file with more than a header.</summary>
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

    internal static (int Exit, string Output) RunProcess(string exe, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new IOException($"could not start {exe}");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        try
        {
            if (!p.WaitForExitAsync(ct).Wait(timeout))
            {
                p.Kill(entireProcessTree: true);
                return (-1, "");
            }
        }
        catch (AggregateException) when (ct.IsCancellationRequested)
        {
            p.Kill(entireProcessTree: true);
            throw new OperationCanceledException(ct);
        }
        return (p.ExitCode, stdout.Result + stderr.Result);
    }
}
