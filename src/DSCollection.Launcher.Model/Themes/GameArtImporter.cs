using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Themes;

/// <summary>One picture a world can fetch: where it goes in the theme folder and the official Steam store URL it comes from.</summary>
public sealed record GameArtSource(Game Game, string FileName, string Url, int MinBytes);

public enum GameArtState { Downloaded, AlreadyThere, Failed }

public sealed record GameArtResult(Game Game, string FileName, GameArtState State, string Message);

/// <summary>
/// Fetches each world's official art from the Steam store into themes\&lt;ds3|ds2|dsr&gt;\ the first time it is needed:
/// keyart.jpg (the Simple Home background and the Continue card's picture) and boxart.jpg (the cover beside Home's world list). Nothing ships with the
/// launcher; a file already there (the player's own, or an earlier download) is never replaced. A download goes to a temp
/// file and is moved into place only when it is a whole JPEG or PNG. No network or a changed URL is a status, never an exception.
/// </summary>
public sealed class GameArtImporter
{
    const string Cdn = "https://cdn.cloudflare.steamstatic.com/steam/apps/";

    /// <summary>
    /// The chosen art (picked 2026-11-08 from every Steam asset of the three games; full survey in the UI/UX thread):
    /// DS3 and DS2 use their library hero art (1920x620, no logo, the figure to the right so Home's list sits over open sky);
    /// DSR's hero is a thin crop of its store page art, so DSR uses that (1438x810, served as PNG): the knight stands at
    /// the bonfire in the gap between list and card. Covers are the library capsules (600x900). No larger official art
    /// exists on Steam (the _2x heroes are 404).
    /// </summary>
    public static readonly IReadOnlyList<GameArtSource> Sources =
    [
        new(Game.Ds3, "keyart.jpg", Cdn + "374320/library_hero.jpg", 100_000),
        new(Game.Ds2, "keyart.jpg", Cdn + "335300/library_hero.jpg", 100_000),
        new(Game.Dsr, "keyart.jpg", Cdn + "570940/page_bg_raw.jpg", 200_000),
        new(Game.Ds3, "boxart.jpg", Cdn + "374320/library_600x900_2x.jpg", 50_000),
        new(Game.Ds2, "boxart.jpg", Cdn + "335300/library_600x900_2x.jpg", 50_000),
        new(Game.Dsr, "boxart.jpg", Cdn + "570940/library_600x900_2x.jpg", 50_000),
    ];

    /// <summary>Names a world's key art or cover may already have (the player's own count).</summary>
    public static string[] NamesFor(string fileName) => Path.GetFileNameWithoutExtension(fileName) is var stem
        ? [stem + ".jpg", stem + ".jpeg", stem + ".png", stem + ".webp"]
        : [];

    public static bool Has(GameArtSource s) =>
        NamesFor(s.FileName).Any(n => File.Exists(Path.Combine(MenuMusicImporter.ThemeFolderOf(s.Game), n)));

    public Action<string>? Log { get; init; }

    readonly HttpClient _http;

    public GameArtImporter(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        if (http == null) _http.DefaultRequestHeaders.UserAgent.ParseAdd("DSCollection-Launcher");
    }

    /// <summary>Fetches every missing picture whose file name passes <paramref name="want"/>.</summary>
    public async Task<IReadOnlyList<GameArtResult>> ImportMissingAsync(Func<GameArtSource, bool> want, CancellationToken cancel = default)
    {
        var results = new List<GameArtResult>();
        foreach (var s in Sources.Where(want))
            results.Add(await ImportAsync(s, cancel).ConfigureAwait(false));
        return results;
    }

    public async Task<GameArtResult> ImportAsync(GameArtSource s, CancellationToken cancel = default)
    {
        if (Has(s)) return new(s.Game, s.FileName, GameArtState.AlreadyThere, "kept");
        string folder = MenuMusicImporter.ThemeFolderOf(s.Game);
        string temp = Path.Combine(folder, s.FileName + ".part");
        try
        {
            Directory.CreateDirectory(folder);
            var bytes = await _http.GetByteArrayAsync(s.Url, cancel).ConfigureAwait(false);
            // A whole JPEG (SOI ... EOI) or PNG (signature ... IEND), not an error page. Steam serves some ".jpg" store art
            // as PNG; the file keeps the name the source gives it and the launcher reads it by its bytes.
            bool jpeg = bytes.Length >= s.MinBytes && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[^2] == 0xFF && bytes[^1] == 0xD9;
            bool png = bytes.Length >= s.MinBytes && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
                && bytes.AsSpan(bytes.Length - 8, 4).SequenceEqual("IEND"u8);
            if (!jpeg && !png) return Fail(s, $"not a whole JPEG or PNG ({bytes.Length} bytes)");
            await File.WriteAllBytesAsync(temp, bytes, cancel).ConfigureAwait(false);
            if (Has(s)) { File.Delete(temp); return new(s.Game, s.FileName, GameArtState.AlreadyThere, "kept"); }
            File.Move(temp, Path.Combine(folder, s.FileName));
            Log?.Invoke($"{s.Game} {s.FileName}: {bytes.Length / 1024} KB from {s.Url}");
            return new(s.Game, s.FileName, GameArtState.Downloaded, s.Url);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
            return Fail(s, ex.Message);
        }
    }

    GameArtResult Fail(GameArtSource s, string why)
    {
        Log?.Invoke($"{s.Game} {s.FileName}: {why}");
        return new(s.Game, s.FileName, GameArtState.Failed, why);
    }
}
