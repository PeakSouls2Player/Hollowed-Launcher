using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Per-game backdrop art and music, from %LocalAppData%\DSCollection\themes\&lt;ds3|ds2|dsr&gt;\. Nothing from the games
/// ships with the launcher: the player drops in (or MenuMusicImporter decodes music.wav from their own installs)
///   background.ogv  (Theora video, looped)   or   background.png / .jpg / .webp
///   music.ogg / .mp3 / .wav                  (looped)
/// and themes\common\ui_move.wav, ui_confirm.wav, ui_back.wav, ui_start.wav (MenuSoundImporter decodes DS3's own) and
/// travel.wav to replace the built-in sounds.
/// Missing files fall back to the procedural backdrop and silence.
/// </summary>
public static class ThemeAssets
{
    public static string Root => Path.Combine(LauncherSettings.DefaultDirectory, "themes");

    public static string FolderOf(Game game) => Path.Combine(Root, game switch { Game.Ds2 => "ds2", Game.Dsr => "dsr", _ => "ds3" });

    public static string Common => Path.Combine(Root, "common");

    /// <summary>Creates the folders with a short README, so "Open themes folder" lands somewhere useful.</summary>
    public static void EnsureFolders()
    {
        try
        {
            foreach (var g in new[] { Game.Ds3, Game.Ds2, Game.Dsr }) Directory.CreateDirectory(FolderOf(g));
            Directory.CreateDirectory(Common);
            string readme = Path.Combine(Root, "README.txt");
            if (!File.Exists(readme))
                File.WriteAllText(readme,
                    "DSCollection themes. Per game folder (ds3, ds2, dsr):\r\n" +
                    "  background.ogv (Theora video, loops) or background.png/.jpg/.webp\r\n" +
                    "  music.ogg/.mp3/.wav (loops)\r\n" +
                    "common\\: ui_move.wav, ui_confirm.wav, ui_back.wav, ui_start.wav, travel.wav replace the built-in sounds.\r\n" +
                    "Restart the launcher or switch worlds to pick up changes.\r\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Could not create the themes folder: {ex.Message}");
        }
    }

    static string? First(string dir, params string[] names) =>
        names.Select(n => Path.Combine(dir, n)).FirstOrDefault(File.Exists);

    public static string? VideoPath(Game game) => First(FolderOf(game), "background.ogv");

    public static Texture2D? Image(Game game)
    {
        var path = First(FolderOf(game), "background.png", "background.jpg", "background.jpeg", "background.webp");
        if (path == null) return null;
        var img = Godot.Image.LoadFromFile(path);
        return img == null ? null : ImageTexture.CreateFromImage(img);
    }

    public static readonly string[] KeyArtNames = ["keyart.jpg", "keyart.png", "keyart.webp", "keyart.jpeg"];
    public static readonly string[] BoxArtNames = ["boxart.png", "boxart.jpg", "boxart.jpeg", "boxart.webp"];

    /// <summary>
    /// The world's art (the Simple Home background, the Continue card): the player's chosen wallpaper
    /// (<see cref="ChosenArt"/>), else the official key art (GameArtImporter), else its background still, else null.
    /// </summary>
    public static Texture2D? KeyArt(Game game) =>
        (ChosenArt(game) is { Length: > 0 } chosen ? Cached(First(WallpaperFolder(game), chosen)) : null)
        ?? Cached(First(FolderOf(game), KeyArtNames)) ?? Cached(First(FolderOf(game), "background.png", "background.jpg", "background.jpeg", "background.webp"));

    /// <summary>
    /// <see cref="KeyArt"/> without decoding on the main thread (a 3840 px key art and its mipmaps take ~150 ms): answers at
    /// once from the cache, else decodes on a worker and answers on the main thread with the same cached texture.
    /// Call on the main thread.
    /// </summary>
    public static void KeyArtLater(Game game, Action<Texture2D?> done)
    {
        var candidates = new List<string?>();
        if (ChosenArt(game) is { Length: > 0 } chosen) candidates.Add(First(WallpaperFolder(game), chosen));
        candidates.Add(First(FolderOf(game), KeyArtNames));
        candidates.Add(First(FolderOf(game), "background.png", "background.jpg", "background.jpeg", "background.webp"));
        var paths = candidates.OfType<string>().ToList();
        void Next(int i)
        {
            if (i >= paths.Count) { done(null); return; }
            var path = paths[i];
            DateTime stamp;
            try { stamp = File.GetLastWriteTimeUtc(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Next(i + 1); return; }
            if (Textures.TryGetValue(path, out var hit) && hit.Stamp == stamp) { done(hit.Texture); return; }
            _ = Task.Run(() =>
            {
                var img = LoadSniffed(path);
                if (img == null || img.IsEmpty()) return null;
                img.GenerateMipmaps();
                return img;
            }).ContinueWith(t => Callable.From(() =>
            {
                if (t.Status != TaskStatus.RanToCompletion || t.Result is not { } img) { Next(i + 1); return; }
                // A synchronous KeyArt may have decoded the same version meanwhile: keep one texture.
                if (!(Textures.TryGetValue(path, out var now) && now.Stamp == stamp)) Textures[path] = (stamp, ImageTexture.CreateFromImage(img));
                done(Textures[path].Texture);
            }).CallDeferred());
        }
        Next(0);
    }

    /// <summary>The wallpaper the player chose for a world (a file name in its wallpapers folder), or null for the official art.</summary>
    public static Func<Game, string?> ChosenArt { get; set; } = _ => null;

    /// <summary>A world's own wallpapers: the player's pictures, picked in Settings, Display.</summary>
    public static string WallpaperFolder(Game game) => Path.Combine(FolderOf(game), "wallpapers");

    static readonly string[] PictureExtensions = [".jpg", ".jpeg", ".png", ".webp"];

    /// <summary>The pictures in a world's wallpapers folder, by name.</summary>
    public static IReadOnlyList<string> Wallpapers(Game game)
    {
        try
        {
            var dir = WallpaperFolder(game);
            if (!Directory.Exists(dir)) return [];
            return Directory.EnumerateFiles(dir).Where(f => PictureExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .Select(Path.GetFileName).OfType<string>().Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// Copies a picture the player picked into the world's wallpapers folder (a copy, so moving or deleting the original
    /// later changes nothing) and returns its name there, or null when it is not a picture the launcher can read.
    /// </summary>
    public static string? ImportWallpaper(Game game, string source)
    {
        try
        {
            if (!PictureExtensions.Contains(Path.GetExtension(source).ToLowerInvariant()) || LoadSniffed(source) is not { } img || img.IsEmpty())
                return null;
            var dir = WallpaperFolder(game);
            Directory.CreateDirectory(dir);
            // Already in the folder (picked from there): use it as it is.
            if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(source)), Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase))
                return Path.GetFileName(source);
            string stem = Path.GetFileNameWithoutExtension(source), ext = Path.GetExtension(source).ToLowerInvariant();
            string name = stem + ext;
            for (int n = 2; File.Exists(Path.Combine(dir, name)); n++) name = $"{stem} ({n}){ext}";
            File.Copy(source, Path.Combine(dir, name));
            return name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Could not add the wallpaper {source}: {ex.Message}");
            return null;
        }
    }

    /// <summary>The world's cover (boxart.*), or null.</summary>
    public static Texture2D? BoxArt(Game game) => Cached(First(FolderOf(game), BoxArtNames));

    static readonly Dictionary<string, (DateTime Stamp, Texture2D Texture)> Textures = new();

    // Decoded once per file version: a 3840 px key art takes tens of ms to decode, and the backdrop asks on every world switch.
    static Texture2D? Cached(string? path)
    {
        if (path == null) return null;
        var stamp = File.GetLastWriteTimeUtc(path);
        if (Textures.TryGetValue(path, out var hit) && hit.Stamp == stamp) return hit.Texture;
        var img = LoadSniffed(path);
        if (img == null || img.IsEmpty()) return null;
        img.GenerateMipmaps();
        var tex = ImageTexture.CreateFromImage(img);
        Textures[path] = (stamp, tex);
        return tex;
    }

    // By the bytes, not the name: Steam serves some ".jpg" store art as PNG.
    static Godot.Image? LoadSniffed(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            var img = new Godot.Image();
            var err = bytes switch
            {
                [0x89, 0x50, 0x4E, 0x47, ..] => img.LoadPngFromBuffer(bytes),
                [0xFF, 0xD8, ..] => img.LoadJpgFromBuffer(bytes),
                [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => img.LoadWebpFromBuffer(bytes),
                _ => Error.FileUnrecognized,
            };
            if (err == Error.Ok) return img;
            GD.PushWarning($"Could not read {path}: {err}");
        }
        catch (IOException ex) { GD.PushWarning($"Could not read {path}: {ex.Message}"); }
        return null;
    }

    public static AudioStream? Music(Game game) => Audio(First(FolderOf(game), "music.ogg", "music.mp3", "music.wav"), loop: true);

    public static AudioStream? CommonSound(string name) => Audio(First(Common, name + ".wav", name + ".ogg"), loop: false);

    public static AudioStream? Audio(string? path, bool loop)
    {
        if (path == null) return null;
        try
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".ogg":
                    var ogg = AudioStreamOggVorbis.LoadFromFile(path);
                    if (ogg != null) ogg.Loop = loop;
                    return ogg;
                case ".mp3":
                    return new AudioStreamMP3 { Data = File.ReadAllBytes(path), Loop = loop };
                case ".wav":
                    var wav = AudioStreamWav.LoadFromFile(path);
                    if (wav != null && loop)
                    {
                        wav.LoopMode = AudioStreamWav.LoopModeEnum.Forward;
                        wav.LoopBegin = 0;
                        wav.LoopEnd = (int)(wav.GetLength() * wav.MixRate);
                    }
                    return wav;
            }
        }
        catch (Exception ex)
        {
            GD.PushWarning($"Could not load {path}: {ex.Message}");
        }
        return null;
    }
}
