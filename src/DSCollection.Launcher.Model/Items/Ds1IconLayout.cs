using SoulsFormats;

namespace DSCollection.Launcher.Model.Items;

/// <summary>Where one DS1 item icon sits: a texture of the menu atlases (menu\menu_N.tpf.dcx) and a rectangle in its pixels.</summary>
public readonly record struct AtlasSprite(string Texture, int X, int Y, int Width, int Height);

/// <summary>
/// The files DS1's item icons are cut from, each the first of the menu folders (the mod's DSR menu folder, then the
/// install's) that has it: PTDE's loose menu.drb, DSR's menu.drb.dcx (the DLC icons, and the icons a mod adds for its
/// ported items) and the menu_N.tpf.dcx atlases, one per file name (a mod's menu_5 replaces the install's).
/// </summary>
public sealed record Ds1IconFiles(string Ptde, string? Dlc, IReadOnlyList<string> Atlases)
{
    /// <summary>Every file the icons depend on (for the icon cache's signature).</summary>
    public IEnumerable<string> All => new[] { Ptde }.Concat(Dlc is { } d ? [d] : []).Concat(Atlases);

    /// <summary>The files from <paramref name="menuDirs"/> (first wins), or null without a menu.drb in any of them.</summary>
    public static Ds1IconFiles? Find(IEnumerable<string> menuDirs)
    {
        var dirs = menuDirs.Where(Directory.Exists).ToList();
        string? First(string name) => dirs.Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);
        if (First("menu.drb") is not { } ptde) return null;
        var atlases = new List<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in dirs)
            foreach (var file in Directory.GetFiles(dir, "menu_*.tpf.dcx").Order(StringComparer.OrdinalIgnoreCase))
                if (names.Add(Path.GetFileName(file))) atlases.Add(file);
        return new Ds1IconFiles(ptde, First("menu.drb.dcx"), atlases);
    }
}

/// <summary>
/// DS1's item icons are not files of their own: the menu atlases (DSR's menu\menu_N.tpf.dcx) hold them, and the menu
/// layout names each one EquIcon_NNNN (NNNN = the params' iconId) with its rectangle. The loose menu.drb is PTDE's layout,
/// whose coordinates DSR's doubled atlases scale by 2; it lacks the DLC icons, which come from menu.drb.dcx at the
/// scale that makes an icon both share line up (as Echoes of Lordran's Ds1Source cuts them). A mod's menu.drb.dcx
/// (GearPort's out\dsr\menu) also names the icons of its ported items, on atlases its menu_5 adds. Read-only.
/// </summary>
public sealed class Ds1IconLayout
{
    const int AtlasScale = 2;
    readonly Dictionary<int, AtlasSprite> _sprites = new();

    /// <param name="menuDir">DSR's menu folder (menu.drb, menu.drb.dcx).</param>
    public Ds1IconLayout(string menuDir) : this(Ds1IconFiles.Find([menuDir]) ?? throw new FileNotFoundException("no menu.drb", Path.Combine(menuDir, "menu.drb"))) { }

    public Ds1IconLayout(Ds1IconFiles files)
    {
        var ptde = DRB.Read(files.Ptde, DRB.DRBVersion.DarkSouls);
        Add(ptde, AtlasScale);
        if (files.Dlc is not { } dlcPath) return;
        var dlc = DRB.Read(DCX.Decompress(dlcPath), DRB.DRBVersion.DarkSoulsRemastered);
        if (Sprite(ptde, "EquIcon_0010") is not { } a || Sprite(dlc, "EquIcon_0010") is not { } b || b.TexRightEdge == b.TexLeftEdge) return;
        Add(dlc, AtlasScale * (double)(a.TexRightEdge - a.TexLeftEdge) / (b.TexRightEdge - b.TexLeftEdge));
    }

    void Add(DRB layout, double scale)
    {
        int S(int v) => (int)Math.Round(v * scale);
        foreach (var o in layout.Dlgs.SelectMany(d => d.Dlgos))
        {
            if (!o.Name.StartsWith("EquIcon_", StringComparison.Ordinal) || !int.TryParse(o.Name.AsSpan(8), out int id)) continue;
            if (o.Shape is not DRB.Shape.SpriteBase s || s.TextureIndex < 0 || s.TextureIndex >= layout.Textures.Count) continue;
            _sprites.TryAdd(id, new AtlasSprite(layout.Textures[s.TextureIndex].Name, S(s.TexLeftEdge), S(s.TexTopEdge),
                S(s.TexRightEdge - s.TexLeftEdge), S(s.TexBottomEdge - s.TexTopEdge)));
        }
    }

    static DRB.Shape.SpriteBase? Sprite(DRB layout, string name) =>
        layout.Dlgs.SelectMany(d => d.Dlgos).FirstOrDefault(o => o.Name == name)?.Shape as DRB.Shape.SpriteBase;

    public IReadOnlyDictionary<int, AtlasSprite> Sprites => _sprites;

    public AtlasSprite? Find(int iconId) => _sprites.TryGetValue(iconId, out var s) ? s : null;
}
