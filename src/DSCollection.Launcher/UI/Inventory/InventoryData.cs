using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Items;
using DSCollection.Launcher.UI.Render;
using Godot;
using SoulsFormats;

namespace DSCollection.Launcher.UI.Inventory;

/// <summary>
/// The inventory's game data, loaded once in the background, per game: the item catalog (numbers and texts) and the
/// game's own item icons. DS3: Data0.bdt and menu\knowledge\menu_knowledge_NNNNN.tpf.dcx in the unpacked data. DS1:
/// DSR's GameParam and item texts (<see cref="Ds1ItemCatalog"/>); its icons are cut out of the menu atlases (the mod's
/// menu folder first: ported items' icons) once per change of those files (<see cref="Ds1IconLayout"/>,
/// <see cref="IconCacheMarker"/>) into %LocalAppData%\DSCollection\icons\dsr-v1. DS2: the mods' regulation and the
/// unpacked menu texts (<see cref="Ds2ItemCatalog"/>); its icons are menu\tex\icon\ic_NNNNNNNNNN.tpf. Items without a
/// game icon fall back to the 3D-rendered icon from <see cref="ItemIcons"/>. Never writes to an install.
/// </summary>
public static class InventoryData
{
    static Task<Ds3ItemCatalog?> _catalog = Task.FromResult<Ds3ItemCatalog?>(null);
    static Task<Ds1ItemCatalog?> _ds1 = Task.FromResult<Ds1ItemCatalog?>(null);
    static Task<Ds2ItemCatalog?> _ds2 = Task.FromResult<Ds2ItemCatalog?>(null);
    static readonly System.Collections.Concurrent.ConcurrentDictionary<Game, string> Problems = new();
    static readonly List<string> IconDirs = [], Ds2IconDirs = [];
    static IReadOnlyList<string> _ds1MenuDirs = [];
    static Task<bool>? _ds1Icons;
    static readonly Dictionary<(Game, int), Texture2D?> Icons = new();
    static readonly Dictionary<(Game, int), List<Action<Texture2D>>> Waiting = new();
    static bool _configured;

    static readonly string Ds1IconCache = Path.Combine(LauncherSettings.DefaultDirectory, "icons", "dsr-v1");

    /// <summary>Why DS3's item data could not be read (the Equipment tab shows it).</summary>
    public static string? Problem => Problems.GetValueOrDefault(Game.Ds3);

    /// <summary>Why a game's item data could not be read, or null.</summary>
    public static string? ProblemOf(Game game) => Problems.GetValueOrDefault(game);

    /// <summary>A one-time background job's progress ("Extracting DS1 icons…"), or null when nothing runs.</summary>
    public static string? Status { get; private set; }

    public static Task<Ds3ItemCatalog?> Catalog => _catalog;

    /// <summary>The DS3 catalog if it has finished loading, else null (callers refresh on <see cref="Loaded"/>).</summary>
    public static Ds3ItemCatalog? Ready => _catalog.IsCompletedSuccessfully ? _catalog.Result : null;

    /// <summary>A game's catalog if it has finished loading, else null.</summary>
    public static IItemCatalog? ReadyFor(Game game) => game switch
    {
        Game.Dsr => _ds1.IsCompletedSuccessfully ? _ds1.Result : null,
        Game.Ds2 => _ds2.IsCompletedSuccessfully ? _ds2.Result : null,
        _ => Ready,
    };

    /// <summary>True while a game's catalog is still being read.</summary>
    public static bool Loading(Game game) => !(game switch { Game.Dsr => _ds1, Game.Ds2 => (Task)_ds2, _ => _catalog }).IsCompleted;

    public static ItemDetails? Details(Game game, InventoryItem item) => ReadyFor(game)?.Details(item);

    /// <summary>Fires on the main thread when a catalog finishes loading.</summary>
    public static event Action? Loaded;

    /// <summary>Fires on the main thread when <see cref="Status"/> changes.</summary>
    public static event Action? StatusChanged;

    static void Raise() => Callable.From(() => Loaded?.Invoke()).CallDeferred();

    static Task<T?> Load<T>(Game game, Func<T> read) where T : class
    {
        var task = Task.Run<T?>(() =>
        {
            try { return read(); }
            catch (Exception ex)
            {
                Problems[game] = $"Could not read item data: {ex.Message}";
                return null;
            }
        });
        task.ContinueWith(_ => Raise());
        return task;
    }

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
        if (regulation == null) Problems[Game.Ds3] = "No DS3 regulation (Data0.bdt) found, so item numbers are not shown.";
        else _catalog = Load(Game.Ds3, () => new Ds3ItemCatalog(regulation, msg));

        var ds1 = settings.ResolveDs1ItemSources();
        _ds1MenuDirs = ds1.MenuDirs;
        if (ds1.GameParams.Count == 0 || ds1.ParamdefBnd == null) Problems[Game.Dsr] = "No DS1 GameParam or paramdefs found in the install, so DS1 item numbers are not shown.";
        else _ds1 = Load(Game.Dsr, () => new Ds1ItemCatalog(ds1.GameParams, ds1.ParamdefBnd, ds1.Msgbnds));

        var ds2 = settings.ResolveDs2ItemSources();
        Ds2IconDirs.AddRange(ds2.IconDirs);
        var defs = DataFiles.FindUp(Path.Combine("data", "ref", "paramdefs", "DS2S"));
        if (ds2.Regulations.Count == 0 || defs == null) Problems[Game.Ds2] = "No unencrypted DS2 regulation found (Echoes of Lordran or GearPort), so DS2 item numbers are not shown.";
        else _ds2 = Load(Game.Ds2, () => new Ds2ItemCatalog(ds2.Regulations, defs, ds2.TextDirs));
    }

    /// <summary>
    /// Calls <paramref name="done"/> on the main thread with the item's icon: the game's own when there is one,
    /// otherwise the 3D-rendered one. May call back more than once (a better icon replacing a fallback).
    /// </summary>
    public static void Icon(Game game, InventoryItem item, Action<Texture2D> done)
    {
        int iconId = ReadyFor(game)?.IconId(item.Category, item.Id) ?? -1;
        bool source = game switch { Game.Dsr => _ds1MenuDirs.Count > 0, Game.Ds2 => Ds2IconDirs.Count > 0, _ => IconDirs.Count > 0 };
        if (iconId <= 0 || !source)
        {
            ItemIcons.Instance?.Request(game, item, done);
            return;
        }
        var key = (game, iconId);
        if (Icons.TryGetValue(key, out var cached))
        {
            if (cached != null) done(cached);
            else ItemIcons.Instance?.Request(game, item, done);
            return;
        }
        if (Waiting.TryGetValue(key, out var list))
        {
            list.Add(done);
            return;
        }
        Waiting[key] = [done];
        Task<Image?> load = game switch
        {
            Game.Dsr => LoadDs1Icon(iconId),
            Game.Ds2 => Task.Run(() => LoadTpf(Ds2IconDirs.Select(d => Path.Combine(d, $"ic_{iconId:D10}.tpf")))),
            _ => Task.Run(() => LoadTpf(IconDirs.Select(d => Path.Combine(d, $"menu_knowledge_{iconId:D5}.tpf.dcx")))),
        };
        load.ContinueWith(t => Callable.From(() =>
        {
            Texture2D? tex = t.IsCompletedSuccessfully && t.Result is { } img ? ImageTexture.CreateFromImage(img) : null;
            if (tex != null) tex.ResourceName = $"game:{iconId}";   // where the picture came from (DSC_ICON_AUDIT)
            Icons[key] = tex;
            var callbacks = Waiting[key];
            Waiting.Remove(key);
            foreach (var cb in callbacks)
                if (tex != null) cb(tex);
                else ItemIcons.Instance?.Request(game, item, cb);
        }).CallDeferred());
    }

    /// <summary>The first texture of the first of <paramref name="paths"/> that exists.</summary>
    static Image? LoadTpf(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (!File.Exists(path)) continue;
            var tex = TPF.Read(path).Textures.FirstOrDefault();
            if (tex != null && Dds(tex.Bytes) is { } img) return img;
        }
        return null;
    }

    static Image? Dds(byte[] bytes)
    {
        var img = new Image();
        var fitted = PartMeshes.FitMips(bytes);
        if (img.LoadDdsFromBuffer(fitted) != Error.Ok || img.GetWidth() == 0)
        {
            // Some DDS files end a few bytes short of the mip chain Godot computes; padded, they read.
            var padded = new byte[fitted.Length + 64];
            fitted.CopyTo(padded, 0);
            img = new Image();
            if (img.LoadDdsFromBuffer(padded) != Error.Ok || img.GetWidth() == 0) return DdsFallback.Decode(bytes);
        }
        if (img.IsCompressed()) img.Decompress();
        img.ClearMipmaps();
        return img;
    }

    static async Task<Image?> LoadDs1Icon(int iconId)
    {
        string file = Path.Combine(Ds1IconCache, $"EquIcon_{iconId:D4}.png");
        // Always once per run: the cache may predate the menu files it was cut from (a mod's ported icons added since).
        _ds1Icons ??= Task.Run(BuildDs1Icons);
        await _ds1Icons;
        return await Task.Run(() => File.Exists(file) ? Image.LoadFromFile(file) is { } img && !img.IsEmpty() ? img : null : null);
    }

    /// <summary>
    /// Every DS1 item icon cut out of DSR's menu atlases (the mod's menu folder first, then the install's) into the icon
    /// cache, one atlas decoded at a time, then a "done" marker holding the source files' signature. Later runs only read
    /// the PNGs while the signature still matches; a changed, added or removed source file rebuilds the whole cache.
    /// </summary>
    static bool BuildDs1Icons()
    {
        if (Ds1IconFiles.Find(_ds1MenuDirs) is not { } files) return false;
        string marker = Path.Combine(Ds1IconCache, "done");
        string signature = IconCacheMarker.Signature(files.All);
        if (IconCacheMarker.IsCurrent(marker, signature)) return true;
        try
        {
            var layout = new Ds1IconLayout(files);
            Directory.CreateDirectory(Ds1IconCache);
            File.Delete(marker);
            foreach (var old in Directory.GetFiles(Ds1IconCache, "EquIcon_*.png")) File.Delete(old);
            var atlases = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
            foreach (string tpf in files.Atlases)
                foreach (var t in TPF.Read(tpf).Textures)
                    atlases.TryAdd(t.Name, t);
            var groups = layout.Sprites.GroupBy(kv => kv.Value.Texture).ToList();
            for (int i = 0; i < groups.Count; i++)
            {
                SetStatus($"Extracting DS1 item icons from the game's menus ({i + 1}/{groups.Count})…");
                if (!atlases.TryGetValue(groups[i].Key, out var atlas) || Dds(atlas.Bytes) is not { } image) continue;
                foreach (var (id, s) in groups[i])
                {
                    var rect = new Rect2I(s.X, s.Y, s.Width, s.Height).Intersection(new Rect2I(0, 0, image.GetWidth(), image.GetHeight()));
                    if (rect.Size.X <= 0 || rect.Size.Y <= 0) continue;
                    image.GetRegion(rect).SavePng(Path.Combine(Ds1IconCache, $"EquIcon_{id:D4}.png"));
                }
            }
            IconCacheMarker.Write(marker, signature, $"{layout.Sprites.Count} icons from {string.Join(", ", _ds1MenuDirs)}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            GD.PushWarning($"DS1 icons: {ex.Message}");
            return false;
        }
        finally { SetStatus(null); }
    }

    static void SetStatus(string? status)
    {
        Status = status;
        Callable.From(() => StatusChanged?.Invoke()).CallDeferred();
    }
}
