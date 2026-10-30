using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Items;
using DSCollection.Launcher.UI.Render;
using Godot;
using SoulsFormats;

namespace DSCollection.Launcher.UI.Inventory;

/// <summary>
/// The inventory's game data, loaded once in the background: the DS3 item catalog (numbers and texts) and the game's
/// own item icons (menu\knowledge\menu_knowledge_NNNNN.tpf.dcx in the unpacked data). Items without a game icon fall
/// back to the 3D-rendered icon from <see cref="ItemIcons"/>.
/// </summary>
public static class InventoryData
{
    static Task<Ds3ItemCatalog?> _catalog = Task.FromResult<Ds3ItemCatalog?>(null);
    static readonly List<string> IconDirs = [];
    static readonly Dictionary<int, Texture2D?> Icons = new();
    static readonly Dictionary<int, List<Action<Texture2D>>> Waiting = new();
    static bool _configured;

    public static string? Problem { get; private set; }

    public static Task<Ds3ItemCatalog?> Catalog => _catalog;

    /// <summary>The catalog if it has finished loading, else null (callers refresh on <see cref="Loaded"/>).</summary>
    public static Ds3ItemCatalog? Ready => _catalog.IsCompletedSuccessfully ? _catalog.Result : null;

    public static event Action? Loaded;

    public static void Configure(LauncherSettings settings)
    {
        if (_configured) return;
        _configured = true;
        var dirs = settings.ResolveDs3DataDirs()
            .Concat(LauncherSettings.DefaultDs3DataDirs)
            .Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        IconDirs.AddRange(dirs.Select(d => Path.Combine(d, "menu", "knowledge")).Where(Directory.Exists));
        var regulation = settings.ResolveDs3Regulation();
        var msg = dirs.Select(d => Path.Combine(d, "msg", "engus", "item_dlc2.msgbnd.dcx")).FirstOrDefault(File.Exists);
        if (regulation == null)
        {
            Problem = "No DS3 regulation (Data0.bdt) found, so item numbers are not shown.";
            return;
        }
        _catalog = Task.Run<Ds3ItemCatalog?>(() =>
        {
            try { return new Ds3ItemCatalog(regulation, msg); }
            catch (Exception ex)
            {
                Problem = $"Could not read item data: {ex.Message}";
                return null;
            }
        });
        _catalog.ContinueWith(_ => Callable.From(() => Loaded?.Invoke()).CallDeferred());
    }

    /// <summary>
    /// Calls <paramref name="done"/> on the main thread with the item's icon: the game's own when there is one,
    /// otherwise the 3D-rendered one. May call back more than once (a better icon replacing a fallback).
    /// </summary>
    public static void Icon(Game game, InventoryItem item, Action<Texture2D> done)
    {
        int iconId = game == Game.Ds3 ? Ready?.IconId(item.Category, item.Id) ?? -1 : -1;
        if (iconId <= 0 || IconDirs.Count == 0)
        {
            ItemIcons.Instance?.Request(game, item, done);
            return;
        }
        if (Icons.TryGetValue(iconId, out var cached))
        {
            if (cached != null) done(cached);
            else ItemIcons.Instance?.Request(game, item, done);
            return;
        }
        if (Waiting.TryGetValue(iconId, out var list))
        {
            list.Add(done);
            return;
        }
        Waiting[iconId] = [done];
        Task.Run(() => LoadIcon(iconId)).ContinueWith(t => Callable.From(() =>
        {
            Texture2D? tex = t.IsCompletedSuccessfully && t.Result is { } img ? ImageTexture.CreateFromImage(img) : null;
            Icons[iconId] = tex;
            var callbacks = Waiting[iconId];
            Waiting.Remove(iconId);
            foreach (var cb in callbacks)
                if (tex != null) cb(tex);
                else ItemIcons.Instance?.Request(game, item, cb);
        }).CallDeferred());
    }

    static Image? LoadIcon(int iconId)
    {
        foreach (var dir in IconDirs)
        {
            string path = Path.Combine(dir, $"menu_knowledge_{iconId:D5}.tpf.dcx");
            if (!File.Exists(path)) continue;
            var tex = TPF.Read(path).Textures.FirstOrDefault();
            if (tex == null) continue;
            var img = new Image();
            if (img.LoadDdsFromBuffer(Render.PartMeshes.FitMips(tex.Bytes)) != Error.Ok) continue;
            if (img.IsCompressed()) img.Decompress();
            return img;
        }
        return null;
    }
}
