using SoulsFormats;

namespace DSCollection.Launcher.Model.Items;

/// <summary>Where one DS1 item icon sits: a texture of the menu atlases (menu\menu_N.tpf.dcx) and a rectangle in its pixels.</summary>
public readonly record struct AtlasSprite(string Texture, int X, int Y, int Width, int Height);

/// <summary>
/// DS1's item icons are not files of their own: the menu atlases (DSR's menu\menu_N.tpf.dcx) hold them, and the menu
/// layout names each one EquIcon_NNNN (NNNN = the params' iconId) with its rectangle. The loose menu.drb is PTDE's layout,
/// whose coordinates DSR's doubled atlases scale by 2; it lacks the DLC icons, which come from menu.drb.dcx at the
/// scale that makes an icon both share line up (as Echoes of Lordran's Ds1Source cuts them). Read-only.
/// </summary>
public sealed class Ds1IconLayout
{
    const int AtlasScale = 2;
    readonly Dictionary<int, AtlasSprite> _sprites = new();

    /// <param name="menuDir">DSR's menu folder (menu.drb, menu.drb.dcx).</param>
    public Ds1IconLayout(string menuDir)
    {
        var ptde = DRB.Read(Path.Combine(menuDir, "menu.drb"), DRB.DRBVersion.DarkSouls);
        Add(ptde, AtlasScale);
        string dlcPath = Path.Combine(menuDir, "menu.drb.dcx");
        if (!File.Exists(dlcPath)) return;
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
