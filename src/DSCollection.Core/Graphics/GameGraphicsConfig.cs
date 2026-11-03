using System.Text;
using System.Text.RegularExpressions;
using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Core.Graphics;

/// <summary>What a game's config file says now.</summary>
public sealed record GraphicsState(WindowMode Window, Resolution WindowSize, Resolution FullscreenSize)
{
    public Resolution Size => Window == WindowMode.Fullscreen ? FullscreenSize : WindowSize;
}

/// <summary>
/// The games' own graphics files: DS3 %AppData%\DarkSoulsIII\GraphicsConfig.xml and DS2 SotFS
/// %AppData%\DarkSoulsII\GraphicsConfig_SOFS.xml (UTF-16 XML the games write from their options menus). DSR keeps its
/// options inside DRAKS0005.sl2 (encrypted), so it has no file here: its window is styled after it opens instead
/// (<see cref="BorderlessWindow"/>), and its resolution stays the game's own.
/// <para>
/// Only the values a preset sets are changed, by text replacement in the file's own encoding and layout, so every
/// other option and the file's shape stay byte for byte. Before the first change the file is kept as
/// backups\graphics\&lt;game&gt;\original-&lt;name&gt; (never overwritten), and before every change as a timestamped copy
/// (newest <see cref="KeepBackups"/> kept). <see cref="RestoreOriginal"/> puts the first one back.
/// </para>
/// <para>
/// DS3 knows WINDOW and FULLSCREEN, DS2 FullScreen ON/OFF. Neither has a borderless mode: borderless is written as
/// windowed at the screen's size, and the frame comes off once the window opens.
/// </para>
/// </summary>
public static class GameGraphicsConfig
{
    public const int KeepBackups = 10;

    public static bool HasFile(Game game) => game != Game.Dsr;

    public static string BackupRoot => AppDataPaths.Combine("backups", "graphics");

    /// <summary>The game's config file under <paramref name="roamingAppData"/> (default: this user's), or null for DSR.</summary>
    public static string? PathFor(Game game, string? roamingAppData = null)
    {
        roamingAppData ??= Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return game switch
        {
            Game.Ds3 => Path.Combine(roamingAppData, "DarkSoulsIII", "GraphicsConfig.xml"),
            Game.Ds2 => Path.Combine(roamingAppData, "DarkSoulsII", "GraphicsConfig_SOFS.xml"),
            _ => null,
        };
    }

    const string WinW = "Resolution-WindowScreenWidth", WinH = "Resolution-WindowScreenHeight";
    const string FullW = "Resolution-FullScreenWidth", FullH = "Resolution-FullScreenHeight";

    /// <summary>The file's current window mode and sizes; null when it is missing or unreadable.</summary>
    public static GraphicsState? Read(Game game, string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var (text, _) = Decode(File.ReadAllBytes(path));
            return Parse(game, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static GraphicsState? Parse(Game game, string text)
    {
        bool? full = game switch
        {
            Game.Ds3 => Get(text, "ScreenMode") is { } m ? m.Equals("FULLSCREEN", StringComparison.OrdinalIgnoreCase) : null,
            Game.Ds2 => Get(text, "FullScreen") is { } f ? f.Equals("ON", StringComparison.OrdinalIgnoreCase) : null,
            _ => null,
        };
        if (full == null) return null;
        Resolution Size(string w, string h) =>
            int.TryParse(Get(text, w), out int x) && int.TryParse(Get(text, h), out int y) ? new Resolution(x, y) : default;
        return new GraphicsState(full.Value ? WindowMode.Fullscreen : WindowMode.Windowed, Size(WinW, WinH), Size(FullW, FullH));
    }

    /// <summary>
    /// The changes <paramref name="preset"/> makes to the file's <paramref name="text"/>, and the text after them.
    /// <paramref name="insideLauncher"/>: the game will run inside the launcher's window, which needs it windowed.
    /// <paramref name="screen"/>: the screen's size, for borderless.
    /// </summary>
    internal static (string Text, List<string> Changes) Plan(Game game, string text, GamePreset preset, bool insideLauncher, Resolution? screen)
    {
        var changes = new List<string>();
        var state = Parse(game, text);
        if (state == null) return (text, changes);

        WindowMode? mode = preset.Window;
        if (insideLauncher && (mode ?? state.Window) == WindowMode.Fullscreen) mode = WindowMode.Windowed;
        bool fullscreen = (mode ?? state.Window) == WindowMode.Fullscreen;

        if (mode != null && (mode == WindowMode.Fullscreen) != (state.Window == WindowMode.Fullscreen))
        {
            text = game == Game.Ds3
                ? Set(text, "ScreenMode", fullscreen ? "FULLSCREEN" : "WINDOW")
                : Set(text, "FullScreen", fullscreen ? "ON" : "OFF");
            changes.Add(fullscreen ? "fullscreen" : "windowed");
        }

        Resolution? size = mode == WindowMode.Borderless && !insideLauncher ? screen ?? preset.Size : preset.Size;
        if (size is { } s)
        {
            var (kw, kh) = fullscreen ? (FullW, FullH) : (WinW, WinH);
            if (Get(text, kw) != s.Width.ToString() || Get(text, kh) != s.Height.ToString())
            {
                text = Set(Set(text, kw, s.Width.ToString()), kh, s.Height.ToString());
                changes.Add($"{(fullscreen ? "fullscreen" : "window")} {s}");
            }
        }
        return (text, changes);
    }

    /// <summary>
    /// Writes <paramref name="preset"/> into the game's file (backed up first). Returns a line for the launch log.
    /// A missing file is left missing: the game writes its own on its first start.
    /// </summary>
    public static string Apply(Game game, GamePreset preset, bool insideLauncher, Resolution? screen, string? path = null, string? backupRoot = null)
    {
        path ??= PathFor(game);
        if (path == null) return "options live in the save; nothing to write";
        if (!File.Exists(path)) return $"{Path.GetFileName(path)} not there yet (the game writes it on its first start)";
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            var (text, encoding) = Decode(bytes);
            var (after, changes) = Plan(game, text, preset, insideLauncher, screen);
            if (changes.Count == 0) return "as set";
            if (new FileInfo(path).IsReadOnly) return $"{Path.GetFileName(path)} is read-only; left as it is";
            Backup(game, path, bytes, backupRoot ?? BackupRoot);
            WriteAtomic(path, Encode(after, encoding, bytes));
            return string.Join(", ", changes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"could not write {Path.GetFileName(path)} ({ex.Message}); the game keeps its own settings";
        }
    }

    /// <summary>The game's file as it was before the launcher first changed it, or null when it never did.</summary>
    public static string? OriginalBackup(Game game, string? path = null, string? backupRoot = null)
    {
        path ??= PathFor(game);
        if (path == null) return null;
        string original = Path.Combine(backupRoot ?? BackupRoot, Folder(game), "original-" + Path.GetFileName(path));
        return File.Exists(original) ? original : null;
    }

    /// <summary>Puts the game's file back as it was before the launcher first changed it (the current one is backed up too).</summary>
    public static string RestoreOriginal(Game game, string? path = null, string? backupRoot = null)
    {
        path ??= PathFor(game);
        if (OriginalBackup(game, path, backupRoot) is not { } original || path == null) return "nothing to restore: the launcher never changed it";
        try
        {
            if (File.Exists(path)) Backup(game, path, File.ReadAllBytes(path), backupRoot ?? BackupRoot);
            WriteAtomic(path, File.ReadAllBytes(original));
            return "the game's own settings are back";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"could not restore ({ex.Message})";
        }
    }

    static string Folder(Game game) => game.ToString().ToLowerInvariant();

    static void Backup(Game game, string path, byte[] bytes, string root)
    {
        string dir = Path.Combine(root, Folder(game));
        Directory.CreateDirectory(dir);
        string name = Path.GetFileName(path);
        string original = Path.Combine(dir, "original-" + name);
        if (!File.Exists(original)) File.WriteAllBytes(original, bytes);
        File.WriteAllBytes(Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{name}"), bytes);
        foreach (var old in Directory.GetFiles(dir, "*-" + name)
                     .Where(f => !Path.GetFileName(f).StartsWith("original-", StringComparison.Ordinal))
                     .OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).Skip(KeepBackups))
            File.Delete(old);
    }

    static void WriteAtomic(string path, byte[] bytes)
    {
        string tmp = path + ".dsc-tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
    }

    static string? Get(string text, string key)
    {
        var m = Regex.Match(text, $"<{Regex.Escape(key)}>([^<]*)</{Regex.Escape(key)}>");
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    static string Set(string text, string key, string value)
    {
        string k = Regex.Escape(key);
        return Regex.IsMatch(text, $"<{k}>[^<]*</{k}>")
            ? Regex.Replace(text, $"<{k}>[^<]*</{k}>", $"<{key}>{value}</{key}>")
            : text.Replace("</config>", $"<{key}>{value}</{key}>\r\n</config>");
    }

    /// <summary>The file's text and encoding: UTF-16 LE/BE by BOM (the games write LE with a BOM), else UTF-8.</summary>
    static (string Text, Encoding Encoding) Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return (Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), Encoding.Unicode);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return (Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2), Encoding.BigEndianUnicode);
        // No BOM but every other byte zero: UTF-16 LE without a BOM.
        if (bytes.Length >= 4 && bytes[1] == 0 && bytes[3] == 0) return (Encoding.Unicode.GetString(bytes), Encoding.Unicode);
        int skip = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return (Encoding.UTF8.GetString(bytes, skip, bytes.Length - skip), Encoding.UTF8);
    }

    static byte[] Encode(string text, Encoding encoding, byte[] original)
    {
        var preamble = encoding.GetPreamble();
        bool hadBom = preamble.Length > 0 && original.AsSpan().StartsWith(preamble);
        var body = encoding.GetBytes(text);
        return hadBom ? [.. preamble, .. body] : body;
    }
}
