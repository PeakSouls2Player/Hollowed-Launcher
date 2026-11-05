using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Themes;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The menu-music import as the shell runs it: one background run at a time (at startup and from Settings > Worlds),
/// each world's last status, and <see cref="Changed"/> on the main thread whenever a world's status moves.
/// </summary>
public sealed class MenuMusicImports(MenuMusicImporter importer)
{
    readonly Dictionary<Game, MenuMusicResult> _last = new();
    Task? _running;

    /// <summary>A world's status changed (raised on the main thread).</summary>
    public event Action<MenuMusicResult>? Changed;

    public bool Running => _running is { IsCompleted: false };

    public MenuMusicResult? Last(Game game) => _last.GetValueOrDefault(game);

    /// <summary>Imports every world that has no music yet; nothing when a run is already going or every world has music.</summary>
    public void Start()
    {
        if (Running) return;
        if (MenuMusicImporter.Sources.All(s => MenuMusicImporter.ExistingMusic(MenuMusicImporter.ThemeFolderOf(s.Game)) != null)) return;
        _running = Task.Run(() =>
        {
            foreach (var source in MenuMusicImporter.Sources)
            {
                if (MenuMusicImporter.ExistingMusic(MenuMusicImporter.ThemeFolderOf(source.Game)) == null)
                    Post(new(source.Game, MenuMusicState.Importing, "importing"));
                try { Post(importer.Import(source.Game)); }
                catch (Exception ex) { Post(new(source.Game, MenuMusicState.Failed, ex.Message)); }
            }
        });
    }

    void Post(MenuMusicResult r) => Callable.From(() =>
    {
        _last[r.Game] = r;
        Changed?.Invoke(r);
    }).CallDeferred();

    /// <summary>The short status Settings shows after the world's name.</summary>
    public static string Describe(MenuMusicResult? r, bool hasMusic) => r?.State switch
    {
        MenuMusicState.Importing => "importing music…",
        MenuMusicState.Imported => "music from your game",
        MenuMusicState.NotInstalled => hasMusic ? "music" : "no music (game not found)",
        MenuMusicState.NoSource => hasMusic ? "music" : "no music (menu theme not found)",
        MenuMusicState.NoTool => hasMusic ? "music" : "no music (vgmstream missing)",
        MenuMusicState.Failed => hasMusic ? "music" : "no music (import failed)",
        _ => hasMusic ? "music" : "no music",
    };
}
