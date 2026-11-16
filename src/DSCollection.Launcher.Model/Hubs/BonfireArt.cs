using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Hubs;

/// <summary>
/// The pictures shipped with the launcher, one per bonfire of data/difficulty/bonfires.tsv: data/bonfire-art/&lt;game&gt;/&lt;bonfire&gt;.jpg
/// (DS3: BonfireWarpParam row, DS2: MapObjectBonfireParam id, DSR: entity id). They need no unpacked game files and no
/// network, so every bonfire has a picture; data/bonfire-art/CREDITS.md says where each came from.
/// </summary>
public static class BonfireArt
{
    static readonly Lazy<string?> Root = new(() => DataFiles.FindUp(Path.Combine("data", "bonfire-art")));

    /// <summary>The pictures' folder (data\bonfire-art), or null when the launcher has none.</summary>
    public static string? RootDirectory => Root.Value;

    /// <summary>The shipped picture of a bonfire, or null when there is none.</summary>
    public static string? PathOf(Game game, int bonfire) => PathOf(Root.Value, game, bonfire);

    public static string? PathOf(string? root, Game game, int bonfire)
    {
        if (root == null) return null;
        string path = Path.Combine(root, Folder(game), $"{bonfire}.jpg");
        return File.Exists(path) ? path : null;
    }

    public static string Folder(Game game) => game switch { Game.Dsr => "dsr", Game.Ds2 => "ds2", _ => "ds3" };
}
