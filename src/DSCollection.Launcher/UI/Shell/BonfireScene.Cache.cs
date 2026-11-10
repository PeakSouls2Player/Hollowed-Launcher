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
    const int HubCacheVersion = 10;

    /// <summary>
    /// A world's own cache version on top of <see cref="HubCacheVersion"/>, for a change only its hub needs (the others
    /// keep their caches). DS3 1: its baked DOL light takes a tint and a contrast curve.
    /// </summary>
    static int WorldCacheVersion(Game game) => game == Game.Ds3 ? 1 : 0;

    static readonly Dictionary<Game, Task<PackedScene?>> CachedScenes = new();

    static bool CacheOn => System.Environment.GetEnvironmentVariable("DSC_HUB_CACHE") != "0";

    /// <summary>Whether a game is starting or running; a hub's cache is saved only when not. Set by LauncherRoot.</summary>
    public static Func<bool> GameRunning { get; set; } = () => false;

    static string? CachePath(Game game) => SpecFor(game) is { } spec
        ? Path.Combine(LauncherSettings.DefaultDirectory, "hubs", $"{game}-{spec.MapId}-{spec.Radius:0}-v{HubCacheVersion}{(WorldCacheVersion(game) > 0 ? $"-w{WorldCacheVersion(game)}" : "")}.scn".ToLowerInvariant())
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

    /// <summary>
    /// The hub's textures made smaller before it is cached; DS3 Firelink's cache was 2 GB, enough to fill a nearly full
    /// disk and take the launcher down mid-save. The uncompressed ones (normal maps turned into Godot's layout as full
    /// RGBA, decoded cut-outs: 1.2 GB) are block-compressed off the main thread, normal maps to BC5 and the rest to DXT5,
    /// a quarter of the size; one the compressor refuses stays as it was. Then textures with the same pixels (each
    /// model loads its own copy of a shared rock or grass texture) are saved once.
    /// </summary>
    static async Task CompactTextures(Node3D content)
    {
        var slots = new List<(ImageTexture Texture, bool Normal, Action<Texture2D> Set)>();
        foreach (var mi in content.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>())
        {
            if (mi.Mesh is not { } mesh) continue;
            for (int s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                if (mesh.SurfaceGetMaterial(s) is ShaderMaterial sm)
                {
                    foreach (var u in sm.Shader.GetShaderUniformList())
                    {
                        string name = u.AsGodotDictionary()["name"].AsString();
                        if (sm.GetShaderParameter(name).Obj is ImageTexture t)
                            slots.Add((t, name.StartsWith("normal", StringComparison.Ordinal), v => sm.SetShaderParameter(name, v)));
                    }
                }
                else if (mesh.SurfaceGetMaterial(s) is BaseMaterial3D bm)
                {
                    if (bm.AlbedoTexture is ImageTexture a) slots.Add((a, false, v => bm.AlbedoTexture = v));
                    if (bm.NormalTexture is ImageTexture n) slots.Add((n, true, v => bm.NormalTexture = v));
                    if (bm.EmissionTexture is ImageTexture e) slots.Add((e, false, v => bm.EmissionTexture = v));
                }
            }
        }
        ulong t0 = Time.GetTicksMsec();
        var normal = slots.Where(x => x.Normal).Select(x => x.Texture).ToHashSet();
        // Only the editor build carries the S3TC compressor; an exported launcher has none (each call would log an
        // error), so there the textures stay uncompressed and are only de-duplicated.
        bool canCompress = OS.HasFeature("editor");
        // One texture at a time, its image let go before the next is read. 2026-11-10: all of DS3 Firelink's textures read
        // back at once (1300 images, over a gigabyte) with DSR running beside the launcher: Godot's allocator failed
        // ("Parameter mem is null" in Texture2D.GetImage) and the launcher went down with the game still up.
        var first = new Dictionary<(Image.Format, int, int, string), ImageTexture>();
        var owner = new Dictionary<ImageTexture, ImageTexture>();
        int compressed = 0, work = 0, unread = 0;
        foreach (var t in slots.Select(x => x.Texture).Distinct().ToList())
        {
            if (!GodotObject.IsInstanceValid(t)) continue;
            // Read back on the main thread (the Compatibility renderer only reads textures there).
            using var img = t.GetImage();
            if (img == null || img.IsEmpty()) { unread++; continue; }
            // The first texture with each picture stands for all of them (keyed on the pixels as read, before compression).
            var key = await Task.Run(() => (img.GetFormat(), img.GetWidth(), img.GetHeight(), Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(img.GetData()))));
            if (first.TryGetValue(key, out var o)) { owner[t] = o; continue; }
            first[key] = owner[t] = t;
            if (canCompress && !img.IsCompressed() && img.GetFormat() == Image.Format.Rgba8 && img.GetWidth() >= 64 && img.GetHeight() >= 64)
            {
                work++;
                var source = normal.Contains(t) ? Image.CompressSource.Normal : Image.CompressSource.Generic;
                if (await Task.Run(() => img.Compress(Image.CompressMode.S3Tc, source)) == Error.Ok && GodotObject.IsInstanceValid(t))
                {
                    t.SetImage(img);
                    compressed++;
                }
            }
        }
        foreach (var (t, _, set) in slots)
            if (owner.TryGetValue(t, out var o) && o != t) set(o);
        GD.Print($"Hub cache: {compressed} of {work} textures compressed, {owner.Count} kept as {first.Count}{(unread > 0 ? $", {unread} could not be read back (kept as they are)" : "")}, in {Time.GetTicksMsec() - t0} ms");
    }

    /// <summary>Saves a freshly built hub for the next start.</summary>
    static async Task SaveCacheAsync(Game game, Node3D content)
    {
        if (!CacheOn || CachePath(game) is not { } path) return;
        // Not while a game runs: compacting reads every texture back and takes memory the game is using (2026-11-10 the
        // launcher ran out beside DSR on a first start). The built hub is shown at once; its cache waits for the game to close.
        if (GameRunning())
        {
            GD.Print($"Hub cache {Path.GetFileName(path)}: saved once the game is closed");
            while (GameRunning())
            {
                if (!GodotObject.IsInstanceValid(content) || !content.IsInsideTree()) return;
                await content.ToSignal(content.GetTree().CreateTimer(5), SceneTreeTimer.SignalName.Timeout);
            }
            if (!GodotObject.IsInstanceValid(content) || !content.IsInsideTree()) return;
        }
        try { await CompactTextures(content); }
        catch (Exception ex)
        {
            // A cache is only a faster next start: anything going wrong here costs the cache, never the launcher.
            GD.PushWarning($"Hub cache {Path.GetFileName(path)}: not saved, the textures could not be compacted ({ex.Message})");
            return;
        }
        if (!GodotObject.IsInstanceValid(content) || !content.IsInsideTree()) return;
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
