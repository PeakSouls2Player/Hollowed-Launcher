using DSCollection.Core.Maps;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The real map of one world (a <see cref="MapAtlas"/> built from the player's install): pan by dragging, zoom with the
/// wheel from the whole world down to one area, bonfires, map names and "you are here". Minimap mode follows the
/// player close up and cuts away everything above their head (roofs, bridges, the floor above).
/// </summary>
public partial class AtlasView : Control
{
    const float MinZoom = 0.25f, MaxZoom = 12f, MinimapZoom = 5f, MinimapSpan = 90f;
    static readonly Color Ember = new("ffad55");

    readonly string _dir;
    readonly MapAtlas _atlas;
    readonly Dictionary<string, Texture2D?> _textures = new();
    Texture2D? _minimap;
    Rect2 _minimapWorld;
    Vector2 _center;       // world (x, z) at the middle of the view
    float _zoom = 1f;      // screen pixels per metre
    float _targetZoom = 1f;
    Vector2? _dragFrom;
    bool _fitted;
    float _time;

    /// <summary>Where the character is: world position, or null when unknown.</summary>
    public System.Numerics.Vector3? Player { get; private set; }
    public string PlayerNote { get; private set; } = "";
    public bool Minimap { get; private set; }
    public bool ReduceMotion { get; set; }

    /// <summary>Clicking a map file's picture (its id).</summary>
    public event Action<AtlasMap>? MapClicked;

    public AtlasView(string dir, MapAtlas atlas)
    {
        _dir = dir;
        _atlas = atlas;
        ClipContents = true;
        FocusMode = FocusModeEnum.All;
        MouseFilter = MouseFilterEnum.Stop;
    }

    public MapAtlas Atlas => _atlas;

    /// <summary>Sets the player's position (the last rested bonfire, or a live position from the overlay).</summary>
    public void SetPlayer(System.Numerics.Vector3? position, string note)
    {
        Player = position;
        PlayerNote = note;
        _minimap = null;
        if (Minimap && position is { } p) CenterOn(p, MinimapZoom);
        QueueRedraw();
    }

    public void SetMinimap(bool on)
    {
        Minimap = on && Player != null;
        _minimap = null;
        if (Minimap) CenterOn(Player!.Value, MinimapZoom);
        else Fit();
        QueueRedraw();
    }

    public void CenterOn(System.Numerics.Vector3 p, float? zoom = null)
    {
        _center = new Vector2(p.X, p.Z);
        if (zoom is float z) _targetZoom = _zoom = z;
        QueueRedraw();
    }

    /// <summary>Glides to one map file's picture, zoomed to fit it.</summary>
    public void Focus(AtlasMap m)
    {
        if (Size.X < 10) return;
        float w = m.Width * m.MetresPerPixel, h = m.Height * m.MetresPerPixel;
        var target = new Vector2(m.MinX + w / 2, m.MaxZ - h / 2);
        _targetZoom = Mathf.Clamp(Mathf.Min(Size.X / w, Size.Y / h) * 0.9f, MinZoom, MaxZoom);
        if (ReduceMotion) { _center = target; _zoom = _targetZoom; }
        else CreateTween().TweenMethod(Callable.From<Vector2>(c => _center = c), _center, target, 0.6f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        _fitted = true;
    }

    /// <summary>The whole world in view.</summary>
    public void Fit()
    {
        var w = _atlas.World;
        if (Size.X < 10 || Size.Y < 10) return;
        float worldW = w.Width * w.MetresPerPixel, worldH = w.Height * w.MetresPerPixel;
        _center = new Vector2(w.MinX + worldW / 2, w.MaxZ - worldH / 2);
        _targetZoom = _zoom = Mathf.Clamp(Mathf.Min(Size.X / worldW, Size.Y / worldH) * 0.95f, MinZoom, MaxZoom);
        _fitted = true;
        QueueRedraw();
    }

    Vector2 ToScreen(float x, float z) => Size / 2 + new Vector2(x - _center.X, _center.Y - z) * _zoom;

    Vector2 ToWorld(Vector2 screen)
    {
        var d = (screen - Size / 2) / _zoom;
        return new Vector2(_center.X + d.X, _center.Y - d.Y);
    }

    Rect2 ScreenRect(AtlasMap m) =>
        new(ToScreen(m.MinX, m.MaxZ), new Vector2(m.Width, m.Height) * m.MetresPerPixel * _zoom);

    Texture2D? Texture(AtlasMap m)
    {
        if (_textures.TryGetValue(m.Image, out var t)) return t;
        var img = Image.LoadFromFile(Path.Combine(_dir, m.Image));
        t = img == null || img.IsEmpty() ? null : ImageTexture.CreateFromImage(img);
        _textures[m.Image] = t;
        return t;
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree()) return;
        if (!_fitted && Size.X > 10) { if (Minimap && Player is { } p) CenterOn(p, MinimapZoom); else Fit(); }
        _time += (float)delta;
        if (!Mathf.IsEqualApprox(_zoom, _targetZoom))
            _zoom = ReduceMotion ? _targetZoom : Mathf.Lerp(_zoom, _targetZoom, Mathf.Min(1, (float)delta * 12));
        QueueRedraw(); // the player marker pulses
    }

    public override void _GuiInput(InputEvent e)
    {
        switch (e)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown, Pressed: true } wheel:
                ZoomAt(wheel.Position, wheel.ButtonIndex == MouseButton.WheelUp ? 1.25f : 0.8f);
                AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } b:
                if (b.Pressed)
                {
                    GrabFocus();
                    _dragFrom = b.Position;
                    if (b.DoubleClick) ZoomAt(b.Position, 2f);
                }
                else
                {
                    if (_dragFrom is { } from && from.DistanceTo(b.Position) < 4 && Pick(b.Position) is { } m) MapClicked?.Invoke(m);
                    _dragFrom = null;
                }
                AcceptEvent();
                break;
            case InputEventMouseMotion motion when _dragFrom != null && !Minimap:
                _center -= new Vector2(motion.Relative.X, -motion.Relative.Y) / _zoom;
                AcceptEvent();
                break;
            case InputEventPanGesture pan:
                _center += new Vector2(pan.Delta.X, -pan.Delta.Y) * 20 / _zoom;
                AcceptEvent();
                break;
            case InputEventMagnifyGesture mag:
                ZoomAt(mag.Position, mag.Factor);
                AcceptEvent();
                break;
            default:
                if (e.IsActionPressed("ui_page_up") || e is InputEventKey { Pressed: true, Keycode: Key.Equal or Key.KpAdd }) { ZoomAt(Size / 2, 1.5f); AcceptEvent(); }
                else if (e.IsActionPressed("ui_page_down") || e is InputEventKey { Pressed: true, Keycode: Key.Minus or Key.KpSubtract }) { ZoomAt(Size / 2, 1 / 1.5f); AcceptEvent(); }
                else if (!Minimap && Pan(e) is Vector2 dir) { _center += new Vector2(dir.X, -dir.Y) * 120 / _zoom; AcceptEvent(); }
                break;
        }
    }

    static Vector2? Pan(InputEvent e) =>
        e.IsActionPressed("ui_left") ? Vector2.Left : e.IsActionPressed("ui_right") ? Vector2.Right
        : e.IsActionPressed("ui_up") ? Vector2.Up : e.IsActionPressed("ui_down") ? Vector2.Down : null;

    void ZoomAt(Vector2 screen, float factor)
    {
        float next = Mathf.Clamp(_targetZoom * factor, MinZoom, MaxZoom);
        if (!Minimap)
        {
            // Keep the point under the cursor still.
            var before = ToWorld(screen);
            _center = before - (screen - Size / 2) * new Vector2(1, -1) / next;
        }
        _targetZoom = next;
        if (ReduceMotion) _zoom = next;
    }

    /// <summary>The highest map whose picture has ground under the cursor.</summary>
    AtlasMap? Pick(Vector2 screen)
    {
        var w = ToWorld(screen);
        foreach (var m in _atlas.Maps.OrderByDescending(m => m.MaxY))
        {
            if (Texture(m) is not { } t) continue;
            int px = (int)((w.X - m.MinX) / m.MetresPerPixel), py = (int)((m.MaxZ - w.Y) / m.MetresPerPixel);
            if (px < 0 || py < 0 || px >= m.Width || py >= m.Height) continue;
            if (t.GetImage().GetPixel(px, py).A > 0.5f) return m;
        }
        return null;
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), new Color(LauncherTheme.Background, 0.55f));
        var view = new Rect2(Vector2.Zero, Size);

        if (Minimap && Player is { } player)
            DrawMinimap(player);
        else if (_zoom < 1f / _atlas.World.MetresPerPixel * 0.9f && Texture(_atlas.World) is { } world)
            DrawTextureRect(world, ScreenRect(_atlas.World), false);
        else
            // Sharper per-map pictures, low maps first so the higher ones lie on top.
            foreach (var m in _atlas.Maps.OrderBy(m => (m.MinY + m.MaxY) / 2))
            {
                var r = ScreenRect(m);
                if (r.Intersects(view) && Texture(m) is { } t) DrawTextureRect(t, r, false);
            }

        DrawRect(view, LauncherTheme.Border, filled: false, width: 1);

        // Bonfires.
        float markerScale = Mathf.Clamp(_zoom, 0.6f, 1.6f);
        foreach (var b in _atlas.Bonfires)
        {
            var p = ToScreen(b.X, b.Z);
            if (!view.HasPoint(p)) continue;
            if (Minimap && Player is { } pl && b.Y > pl.Y + 4) continue; // above the ceiling
            Diamond(p, 4.5f * markerScale, Ember, new Color(0, 0, 0, 0.6f));
        }

        // Map names when zoomed out far enough that they do not crowd the picture.
        if (!Minimap && _zoom < 3f)
        {
            var font = LauncherTheme.Display;
            int size = _zoom < 0.8f ? 11 : 13;
            foreach (var m in _atlas.Maps)
            {
                var r = ScreenRect(m);
                var c = r.GetCenter();
                if (!view.HasPoint(c)) continue;
                string text = m.Name.ToUpperInvariant();
                float w = font.GetStringSize(text, fontSize: size).X;
                DrawString(font, c + new Vector2(-w / 2 + 1, 1), text, fontSize: size, modulate: new Color(0, 0, 0, 0.8f));
                DrawString(font, c + new Vector2(-w / 2, 0), text, fontSize: size, modulate: new Color(LauncherTheme.Bone, 0.9f));
            }
        }

        // You are here.
        if (Player is { } me)
        {
            var p = ToScreen(me.X, me.Z);
            float pulse = ReduceMotion ? 0.5f : 0.5f + 0.5f * Mathf.Sin(_time * 3f);
            DrawCircle(p, 16 + 6 * pulse, new Color(LauncherTheme.Accent, 0.12f + 0.1f * pulse));
            DrawArc(p, 11, 0, Mathf.Tau, 40, LauncherTheme.Accent, 2, true);
            DrawCircle(p, 5, LauncherTheme.Bone);
        }

        // Scale bar.
        float metres = NiceLength(140 / _zoom);
        var origin = new Vector2(16, Size.Y - 18);
        DrawLine(origin, origin + new Vector2(metres * _zoom, 0), LauncherTheme.Accent, 2);
        DrawString(LauncherTheme.Display, origin + new Vector2(0, -6), metres >= 1000 ? $"{metres / 1000:0.#} KM" : $"{metres:0} M", fontSize: 11, modulate: LauncherTheme.Accent);
    }

    /// <summary>The player's map drawn again with a ceiling just above their head, in a square around them.</summary>
    void DrawMinimap(System.Numerics.Vector3 player)
    {
        if (_minimap == null)
        {
            var map = _atlas.MapAt(player.X, player.Y, player.Z);
            if (map != null)
            {
                var td = MapAtlas.ReadHeights(_dir, map);
                var crop = td.Crop(player.X - MinimapSpan, player.Z - MinimapSpan, player.X + MinimapSpan, player.Z + MinimapSpan);
                var rgba = crop.Render(ceiling: player.Y + 3f, lowest: player.Y - 30, highest: player.Y + 15);
                var img = Image.CreateFromData(crop.Width, crop.Height, false, Image.Format.Rgba8, rgba);
                _minimap = ImageTexture.CreateFromImage(img);
                _minimapWorld = new Rect2(crop.MinX, crop.MaxZ, crop.Width * crop.MetresPerPixel, crop.Height * crop.MetresPerPixel);
            }
        }
        if (_minimap != null)
            DrawTextureRect(_minimap, new Rect2(ToScreen(_minimapWorld.Position.X, _minimapWorld.Position.Y), _minimapWorld.Size * _zoom), false);
    }

    static float NiceLength(float metres)
    {
        float p = Mathf.Pow(10, Mathf.Floor(Mathf.Log(metres) / Mathf.Log(10)));
        foreach (var f in new[] { 1f, 2f, 5f, 10f }) if (f * p >= metres) return f * p;
        return 10 * p;
    }

    void Diamond(Vector2 c, float r, Color fill, Color outline)
    {
        Vector2[] pts = [c + new Vector2(0, -r - 1), c + new Vector2(r + 1, 0), c + new Vector2(0, r + 1), c + new Vector2(-r - 1, 0)];
        DrawColoredPolygon(pts, outline);
        DrawColoredPolygon([c + new Vector2(0, -r), c + new Vector2(r, 0), c + new Vector2(0, r), c + new Vector2(-r, 0)], fill);
    }
}
