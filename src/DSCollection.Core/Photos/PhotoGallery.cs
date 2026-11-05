using System.Globalization;
using System.Text.RegularExpressions;
using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Core.Photos;

/// <summary>A shot from photo mode: <c>&lt;root&gt;\ds3\DS3_2026-11-04_18-30-05_Ember.png</c>.</summary>
/// <param name="Filter">The filter it was taken with ("Natural" = none).</param>
public sealed record Photo(string Path, Game Game, DateTime Taken, string Filter, long Bytes)
{
    public string FileName => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// The launcher's photo gallery: the PNGs photo mode saves (native/AutoBoot/src/photo.cpp), one folder per game under
/// <see cref="Root"/>. Thumbnails are cached beside them in .thumbs\ by the launcher.
/// </summary>
public sealed partial class PhotoGallery(string root)
{
    public string Root { get; } = root;

    /// <summary>&lt;launcher folder&gt;\photos (DSC_DATA_DIR moves it with the rest).</summary>
    public static string DefaultRoot => AppDataPaths.Combine("photos");

    public static string FolderOf(Game game) => game switch { Game.Dsr => "dsr", Game.Ds2 => "ds2", _ => "ds3" };

    [GeneratedRegex(@"^(DSR|DS2|DS3)_(\d{4}-\d{2}-\d{2})_(\d{2})-(\d{2})-(\d{2})_([A-Za-z]+)(?:-\d+)?\.png$", RegexOptions.IgnoreCase)]
    private static partial Regex NamePattern();

    /// <summary>Reads a photo's game, time and filter from its file name; the file's own time when the name is not one of ours.</summary>
    public static Photo? Parse(string path, Game folderGame, DateTime fileTime, long bytes)
    {
        if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return null;
        var m = NamePattern().Match(System.IO.Path.GetFileName(path));
        if (!m.Success) return new Photo(path, folderGame, fileTime, "Natural", bytes);
        var game = m.Groups[1].Value.ToUpperInvariant() switch { "DSR" => Game.Dsr, "DS2" => Game.Ds2, _ => Game.Ds3 };
        var stamp = $"{m.Groups[2].Value} {m.Groups[3].Value}:{m.Groups[4].Value}:{m.Groups[5].Value}";
        var taken = DateTime.TryParseExact(stamp, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t) ? t : fileTime;
        return new Photo(path, game, taken, m.Groups[6].Value, bytes);
    }

    /// <summary>Every photo, newest first. A missing folder is an empty gallery.</summary>
    public IReadOnlyList<Photo> List(Game? only = null)
    {
        var photos = new List<Photo>();
        foreach (var game in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
        {
            if (only is Game g && g != game) continue;
            var dir = System.IO.Path.Combine(Root, FolderOf(game));
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*.png"))
            {
                try
                {
                    var info = new FileInfo(file);
                    if (Parse(file, game, info.LastWriteTime, info.Length) is { } photo) photos.Add(photo);
                }
                catch (IOException) { }  // gone while listed
            }
        }
        return [.. photos.OrderByDescending(p => p.Taken).ThenByDescending(p => p.FileName, StringComparer.Ordinal)];
    }

    /// <summary>The cached thumbnail's path for a photo (the launcher writes it the first time it shows the photo).</summary>
    public string ThumbnailPath(Photo photo) =>
        System.IO.Path.Combine(Root, ".thumbs", FolderOf(photo.Game), System.IO.Path.GetFileNameWithoutExtension(photo.Path) + ".jpg");

    /// <summary>Deletes a photo and its thumbnail. Only files inside the gallery are touched.</summary>
    public bool Delete(Photo photo)
    {
        var full = System.IO.Path.GetFullPath(photo.Path);
        var root = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(Root)) + System.IO.Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            File.Delete(full);
            var thumb = ThumbnailPath(photo);
            if (File.Exists(thumb)) File.Delete(thumb);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
