using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The hubs load from a cache: the first build of a world's hub (map read, textures decoded, meshes built: tens of
/// seconds) is saved as a Godot scene in %LocalAppData%\DSCollection\hubs, and every later start reads that file on a
/// background thread instead (a second or two). The cache is the player's own game data, so it stays on their PC.
/// Bump <see cref="HubCacheVersion"/> whenever the way a hub is built changes. DSC_HUB_CACHE=0 builds without it.
/// </summary>
public partial class BonfireScene
{
    /// <summary>Raise with every change to what <see cref="BuildHub"/> or the map materials produce.</summary>
    const int HubCacheVersion = 2;

    static readonly Dictionary<Game, Task<PackedScene?>> CachedScenes = new();

    static bool CacheOn => System.Environment.GetEnvironmentVariable("DSC_HUB_CACHE") != "0";

    static string? CachePath(Game game) => SpecFor(game) is { } spec
        ? Path.Combine(LauncherSettings.DefaultDirectory, "hubs", $"{game}-{spec.MapId}-{spec.Radius:0}-v{HubCacheVersion}.scn".ToLowerInvariant())
        : null;

    /// <summary>
    /// Starts getting a world's hub ready in the background: its cached scene when there is one, else its map read.
    /// Completes when <see cref="ShowHubAsync"/> can show it without waiting on the disk (false: nothing to show).
    /// </summary>
    public static async Task<bool> Prepare(Game game)
    {
        if (await CachedScene(game) != null) return true;
        return await Load(game) is { Pieces.Count: > 0 };
    }

    /// <summary>The cached hub scene, read on Godot's loader threads (once; later calls share it). Null: not cached.</summary>
    static Task<PackedScene?> CachedScene(Game game)
    {
        if (CachedScenes.TryGetValue(game, out var task)) return task;
        string? path = CacheOn ? CachePath(game) : null;
        task = path == null || !File.Exists(path) ? Task.FromResult<PackedScene?>(null) : LoadThreaded(path);
        return CachedScenes[game] = task;
    }

    static async Task<PackedScene?> LoadThreaded(string path)
    {
        ulong t0 = Time.GetTicksMsec();
        if (ResourceLoader.LoadThreadedRequest(path, "PackedScene", useSubThreads: true, ResourceLoader.CacheMode.Ignore) != Error.Ok) return null;
        var tree = (SceneTree)Engine.GetMainLoop();
        while (true)
        {
            var status = ResourceLoader.LoadThreadedGetStatus(path);
            if (status == ResourceLoader.ThreadLoadStatus.Loaded) break;
            if (status is ResourceLoader.ThreadLoadStatus.Failed or ResourceLoader.ThreadLoadStatus.InvalidResource)
            {
                GD.PushWarning($"Hub cache {Path.GetFileName(path)}: could not be read; building the hub again");
                return null;
            }
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        var scene = ResourceLoader.LoadThreadedGet(path) as PackedScene;
        GD.Print($"Hub cache {Path.GetFileName(path)}: read in {Time.GetTicksMsec() - t0} ms");
        return scene;
    }

    /// <summary>Saves a freshly built hub for the next start.</summary>
    static void SaveCache(Game game, Node3D content)
    {
        if (!CacheOn || CachePath(game) is not { } path) return;
        foreach (var child in content.GetChildren()) child.Owner = content;
        var packed = new PackedScene();
        if (packed.Pack(content) != Error.Ok) return;
        // On the main thread: saving reads each texture back from the GPU, which the Compatibility renderer only does there.
        // A one-time pause of a second or two after the first build of a hub.
        Save();

        void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                // Older versions of this hub's cache are never read again.
                foreach (var old in Directory.GetFiles(Path.GetDirectoryName(path)!, $"{game}-*.scn".ToLowerInvariant()))
                    if (!string.Equals(old, path, StringComparison.OrdinalIgnoreCase)) File.Delete(old);
                // Written beside it and moved in place, so a launcher closed mid-write never leaves half a scene.
                string temp = path[..^4] + ".part.scn";
                ulong t0 = Time.GetTicksMsec();
                var error = ResourceSaver.Save(packed, temp);
                if (error != Error.Ok) { GD.PushWarning($"Hub cache {Path.GetFileName(path)}: not saved ({error})"); return; }
                File.Move(temp, path, overwrite: true);
                GD.Print($"Hub cache {Path.GetFileName(path)}: saved in {Time.GetTicksMsec() - t0} ms ({new FileInfo(path).Length / (1024 * 1024)} MB)");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                GD.PushWarning($"Hub cache {Path.GetFileName(path)}: not saved ({ex.Message})");
            }
        }
    }
}
