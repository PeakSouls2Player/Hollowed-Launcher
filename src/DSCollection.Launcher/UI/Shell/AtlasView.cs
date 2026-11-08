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
    bool _userMoved;     // once the player pans or zooms, layout changes and late saves no longer move the view
    float _time;

    /// <summary>Where the character is: world position, or null when unknown.</summary>
    public System.Numerics.Vector3? Player { get; private set; }
    public string PlayerNote { get; private set; } = "";
    public bool Minimap { get; private set; }
    public bool ReduceMotion { get; set; }
    /// <summary>A note after a map's name ("2 LEFT", the page's checklist), or null for none.</summary>
    public Func<AtlasMap, string?>? LabelNote { get; set; }
    /// <summary>Lit or not for a bonfire id the checklist knows; null draws the plain marker.</summary>
    public Func<int, bool?>? BonfireLit { get; set; }

    /// <summary>Clicking a map file's picture (its id).</summary>
    public event Action<AtlasMap>? MapClicked;

    public AtlasView(string dir, MapAtlas atlas)
    {
        _dir = dir;
        _atlas = atlas;
        ClipContents = true;
        TextureFilter = TextureFilterEnum.LinearWithMipmaps; // smooth both ways: zoomed past the pictures' pixels, and far out
        FocusMode = FocusModeEnum.All;
        MouseFilter = MouseFilterEnum.Stop;
        Resized += () => { if (!_userMoved) _fitted = false; };
    }

    public MapAtlas Atlas => _atlas;

    /// <summary>Sets the player's position (the last rested bonfire, or a live position from the overlay).</summary>
    public void SetPlayer(System.Numerics.Vector3? position, string note)
    {
        if (Player == null && position != null && !_userMoved) _fitted = false; // the save arrived after the first fit
        Player = position;
        PlayerNote = note;
        _minimap = null;
        if (Minimap && position is { } p) CenterOn(p, MinimapFill);
        QueueRedraw();
    }

    public void SetMinimap(bool on)
    {
        Minimap = on && Player != null;
        _minimap = null;
        if (Minimap) CenterOn(Player!.Value, MinimapFill);
        else FitPlayer();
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

    /// <summary>Minimap zoom: the cut-away square fills the view.</summary>
    float MinimapFill => Size.X < 10 ? MinimapZoom : Mathf.Clamp(Mathf.Max(Size.X, Size.Y) / (2 * MinimapSpan), 2f, MaxZoom);

    /// <summary>
    /// The player's map fitted in view: its bonfires and the player with a margin, inside the map's box (a box can be
    /// stretched by stray far-off pieces: Firelink's spans 730 m); the whole world when where they are is not known.
    /// </summary>
    public void FitPlayer()
    {
        if (Player is { } p && _atlas.MapAt(p.X, p.Y, p.Z) is { } m && Size.X > 10)
        {
            var box = new Rect2(m.MinX, m.MaxZ - m.Height * m.MetresPerPixel, m.Width * m.MetresPerPixel, m.Height * m.MetresPerPixel);
            var area = new Rect2(p.X, p.Z, 0, 0);
            foreach (var b in _atlas.Bonfires.Where(b => b.Map == m.Id)) area = area.Expand(new Vector2(b.X, b.Z));
            area = area.Grow(120).Intersection(box);
            if (area.Size.X < 1 || area.Size.Y < 1) area = box;
            float w = area.Size.X, h = area.Size.Y;
            _center = area.GetCenter();
            _targetZoom = _zoom = Mathf.Clamp(Mathf.Min(Size.X / w, Size.Y / h) * 0.85f, 1f / _atlas.World.MetresPerPixel, MaxZoom);
            _fitted = true;
            QueueRedraw();
        }
        else Fit();
    }

    /// <summary>The whole world in view.</summary>
    public void Fit()
    {
        var w = _atlas.World;
        if (Size.X < 10 || Size.Y < 10) return;
        float worldW = w.Width * w.MetresPerPixel, worldH = w.Height * w.MetresPerPixel;
        _center = new Vector2(w.MinX + worldW / 2, w.MaxZ - worldH / 2);
        _targetZoom = _zoom = Mathf.Min(WorldZoom, MaxZoom);
        _fitted = true;
        QueueRedraw();
    }

    /// <summary>The zoom that fits the whole world; wide worlds (Drangleic with its DLC) go below MinZoom.</summary>
    float WorldZoom => Mathf.Min(Size.X / (_atlas.World.Width * _atlas.World.MetresPerPixel), Size.Y / (_atlas.World.Height * _atlas.World.MetresPerPixel)) * 0.95f;

    Vector2 ToScreen(float x, float z) => Size / 2 + new Vector2(x - _center.X, _center.Y - z) * _zoom;

    Vector2 ToWorld(Vector2 screen)
    {
        var d = (screen - Size / 2) / _zoom;
        return new Vector2(_center.X + d.X, _center.Y - d.Y);
    }

    Rect2 ScreenRect(AtlasMap m) =>
        new(ToScreen(m.MinX, m.MaxZ), new Vector2(m.Width, m.Height) * m.MetresPerPixel * _zoom);

    Texture2D? Texture(AtlasMap m) => Texture(m.Image);

    Texture2D? Texture(string file) => Texture(file, out _);

    /// <summary>
    /// A map picture, or null while it loads (<paramref name="pending"/>) or when there is none. Read and decoded off the
    /// main thread: the first draw of the Map page loaded every picture in view on it (130 ms). Godot Images created on
    /// pool threads could crash the launcher natively, so they are made here and only filled there; the textures are
    /// made back here, two a frame (<see cref="TakeArrived"/>).
    /// </summary>
    Texture2D? Texture(string file, out bool pending)
    {
        pending = false;
        if (_textures.TryGetValue(file, out var t)) return t;
        pending = true;
        if (!_loading.Add(file)) return null;
        var path = Path.Combine(_dir, file);
        var img = new Image();
        var copy = new Image();
        Task.Run(() =>
        {
            if (!File.Exists(path) || img.Load(path) != Error.Ok || img.IsEmpty()) return (file, (Image?)null, (Image?)null);
            copy.CopyFrom(img); // picking reads full-size pixels
            img.GenerateMipmaps();
            return (file, (Image?)img, (Image?)copy);
        }).ContinueWith(task => _arrived.Enqueue(task.IsCompletedSuccessfully ? task.Result : (file, null, null)));
        return null;
    }

    readonly HashSet<string> _loading = [];
    readonly System.Collections.Concurrent.ConcurrentQueue<(string File, Image? Shown, Image? Full)> _arrived = new();

    /// <summary>Makes the textures of pictures read since (at most two a frame, so no frame uploads them all).</summary>
    void TakeArrived()
    {
        for (int n = 0; n < 2 && _arrived.TryDequeue(out var a); n++)
        {
            if (a.Full != null) _images[a.File] = a.Full;
            _textures[a.File] = a.Shown == null ? null : ImageTexture.CreateFromImage(a.Shown);
            _loading.Remove(a.File);
        }
    }

    // CPU copies of the map pictures, for picking what lies under the cursor without reading back from the GPU.
    readonly Dictionary<string, Image> _images = new();

    // ---- Floors: maps with stacked ground have one picture per height band (roofs and the storey above cut away).

    readonly Dictionary<string, int> _floor = new();

    /// <summary>Raised when the floor shown for the map in view changes (for the page's level label).</summary>
    public event Action? FloorChanged;

    /// <summary>The map under the middle of the view (the highest one with ground there), when zoomed in on it.</summary>
    public AtlasMap? MapInView => Minimap || _zoom < 1f / _atlas.World.MetresPerPixel * 0.9f ? null : Pick(Size / 2) ?? NearestMap();

    AtlasMap? NearestMap() => _atlas.Maps.OrderBy(m => (ScreenRect(m).GetCenter() - Size / 2).LengthSquared()).FirstOrDefault();

    /// <summary>The floor shown for a map: the chosen one, else the player's when they are on it, else the plain top view (-1).</summary>
    public int FloorShown(AtlasMap m)
    {
        if (m.Floors.Count < 2) return -1;
        if (_floor.TryGetValue(m.Id, out var f)) return f;
        if (Player is { } p && _atlas.MapAt(p.X, p.Y, p.Z)?.Id == m.Id && m.FloorAt(p.Y) is { } pf) return pf.Index;
        return -1;
    }

    /// <summary>Steps the map in view one floor up (+1) or down (-1); above the top floor is the plain top view.</summary>
    public void StepFloor(int delta)
    {
        if (MapInView is not { Floors.Count: > 1 } m) return;
        int f = FloorShown(m);
        int next = f < 0 ? (delta < 0 ? m.Floors.Count - 1 : -1) : f + delta;
        if (next >= m.Floors.Count) next = -1;
        if (next < -1) next = -1;
        _floor[m.Id] = next;
        FloorChanged?.Invoke();
        QueueRedraw();
    }

    /// <summary>"Level 2 of 4" for the map in view, or "" when it has one level.</summary>
    public string FloorLabel()
    {
        if (MapInView is not { Floors.Count: > 1 } m) return "";
        int f = FloorShown(m);
        return f < 0 ? $"{m.Name}: from above ({m.Floors.Count} levels)" : $"{m.Name}: level {f + 1} of {m.Floors.Count}";
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree()) return;
        TakeArrived();
        UpdateCrosshair();
        if (!_fitted && Size.X > 10) { if (Minimap && Player is { } p) CenterOn(p, MinimapFill); else FitPlayer(); }
        _time += (float)delta;
        if (!Mathf.IsEqualApprox(_zoom, _targetZoom))
            _zoom = ReduceMotion ? _targetZoom : Mathf.Lerp(_zoom, _targetZoom, Mathf.Min(1, (float)delta * 12));
        QueueRedraw(); // the player marker pulses
    }

    public override void _GuiInput(InputEvent e)
    {
        if (PinInput(e)) { AcceptEvent(); return; }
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
                    if (_dragFrom is { } from && from.DistanceTo(b.Position) < 4 && !ClickPin(b.Position) && Pick(b.Position) is { } m) MapClicked?.Invoke(m);
                    _dragFrom = null;
                }
                AcceptEvent();
                break;
            case InputEventMouseMotion motion when _dragFrom != null && !Minimap:
                _userMoved = true;
                _center -= new Vector2(motion.Relative.X, -motion.Relative.Y) / _zoom;
                AcceptEvent();
                break;
            case InputEventPanGesture pan:
                _userMoved = true;
                _center += new Vector2(pan.Delta.X, -pan.Delta.Y) * 20 / _zoom;
                AcceptEvent();
                break;
            case InputEventMagnifyGesture mag:
                ZoomAt(mag.Position, mag.Factor);
                AcceptEvent();
                break;
            default:
                if (e is InputEventKey { Pressed: true, Keycode: Key.Equal or Key.KpAdd }) { ZoomAt(Size / 2, 1.5f); AcceptEvent(); }
                else if (e is InputEventKey { Pressed: true, Keycode: Key.Minus or Key.KpSubtract }) { ZoomAt(Size / 2, 1 / 1.5f); AcceptEvent(); }
                else if (e.IsActionPressed("ui_page_up")) { StepFloor(1); AcceptEvent(); }
                else if (e.IsActionPressed("ui_page_down")) { StepFloor(-1); AcceptEvent(); }
                else if (!Minimap && Pan(e) is Vector2 dir) { _userMoved = true; _center += new Vector2(dir.X, -dir.Y) * 120 / _zoom; AcceptEvent(); }
                break;
        }
    }

    static Vector2? Pan(InputEvent e) =>
        e.IsActionPressed("ui_left") ? Vector2.Left : e.IsActionPressed("ui_right") ? Vector2.Right
        : e.IsActionPressed("ui_up") ? Vector2.Up : e.IsActionPressed("ui_down") ? Vector2.Down : null;

    void ZoomAt(Vector2 screen, float factor)
    {
        _userMoved = true;
        float next = Mathf.Clamp(_targetZoom * factor, Mathf.Min(MinZoom, WorldZoom), MaxZoom);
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
            if (Texture(m) is null || !_images.TryGetValue(m.Image, out var img)) continue;
            int px = (int)((w.X - m.MinX) / m.MetresPerPixel), py = (int)((m.MaxZ - w.Y) / m.MetresPerPixel);
            if (px < 0 || py < 0 || px >= m.Width || py >= m.Height) continue;
            if (img.GetPixel(px, py).A > 0.5f) return m;
        }
        return null;
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), new Color(LauncherTheme.Background, 0.55f));
        var view = new Rect2(Vector2.Zero, Size);

        if (Minimap && Player is { } player)
            DrawMinimap(player);
        else if (_zoom < 1f / _atlas.World.MetresPerPixel * 0.9f && (Texture(_atlas.World.Image, out bool worldLoading) is { } || worldLoading))
        {
            // The whole world's picture (none drawn for the moment it is still being read).
            if (Texture(_atlas.World) is { } world) DrawTextureRect(world, ScreenRect(_atlas.World), false);
        }
        else
        {
            // Sharper per-map pictures, low maps first so the higher ones lie on top; the player's own map last, so a
            // low one (the Catacombs under Sen's Fortress and Anor Londo) is not hidden under the ground above it. Maps
            // wholly above the player's, over it, are dimmed so the level they stand on reads first.
            var mine = Player is { } at ? _atlas.MapAt(at.X, at.Y, at.Z) : null;
            var mineRect = mine == null ? new Rect2() : ScreenRect(mine);
            foreach (var m in _atlas.Maps.OrderBy(m => m == mine).ThenBy(m => (m.MinY + m.MaxY) / 2))
            {
                var r = ScreenRect(m);
                int f = FloorShown(m);
                var file = f >= 0 ? m.Floors[f].Image : m.Image;
                bool above = mine != null && m != mine && m.MinY > mine.MaxY && r.Intersects(mineRect);
                if (r.Intersects(view) && (Texture(file, out bool loading) ?? (loading ? null : Texture(m))) is { } t) DrawTextureRect(t, r, false, above ? new Color(1, 1, 1, 0.4f) : Colors.White);
            }
        }

        DrawRect(view, LauncherTheme.Border, filled: false, width: 1);

        // Bonfires.
        float markerScale = Mathf.Clamp(_zoom, 0.6f, 1.6f);
        foreach (var b in _atlas.Bonfires)
        {
            var p = ToScreen(b.X, b.Z);
            if (!view.HasPoint(p)) continue;
            if (Minimap && Player is { } pl && b.Y > pl.Y + 4) continue; // above the ceiling
            // Checklist: a bonfire still to light is an outline; lit (or not known) is the full ember.
            if (BonfireLit?.Invoke(b.Id) == false)
            {
                float r = 4.5f * markerScale;
                Diamond(p, r, new Color(0, 0, 0, 0.55f), new Color(0, 0, 0, 0.6f));
                DrawPolyline([p + new Vector2(0, -r), p + new Vector2(r, 0), p + new Vector2(0, r), p + new Vector2(-r, 0), p + new Vector2(0, -r)], Ember, 1.5f, true);
            }
            else Diamond(p, 4.5f * markerScale, Ember, new Color(0, 0, 0, 0.6f));
        }

        // Map names when zoomed out far enough that they do not crowd the picture: at the map's bonfires (where its
        // ground is, unlike the middle of its box), biggest maps first, skipping any that would overlap one placed.
        if (!Minimap && _zoom < 3f)
        {
            var font = LauncherTheme.Display;
            int size = _zoom < 0.8f ? 11 : 13;
            var placed = new List<Rect2> { ScaleBarRect() };
            foreach (var m in _atlas.Maps.OrderByDescending(m => m.Width * m.Height))
            {
                var c = LabelPoint(m);
                if (!view.HasPoint(c)) continue;
                string text = m.Name.ToUpperInvariant();
                if (LabelNote?.Invoke(m) is { Length: > 0 } note) text += "  ·  " + note;
                var sz = font.GetStringSize(text, fontSize: size);
                var box = new Rect2(c - new Vector2(sz.X / 2, sz.Y * 0.8f), sz).Grow(4);
                if (!view.Encloses(box) || placed.Any(r => r.Intersects(box))) continue;
                placed.Add(box);
                DrawString(font, c + new Vector2(-sz.X / 2 + 1, 1), text, fontSize: size, modulate: new Color(0, 0, 0, 0.8f));
                DrawString(font, c + new Vector2(-sz.X / 2, 0), text, fontSize: size, modulate: new Color(LauncherTheme.Bone, 0.9f));
            }
        }

        DrawPins();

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
                img.GenerateMipmaps();
                _minimap = ImageTexture.CreateFromImage(img);
                _minimapWorld = new Rect2(crop.MinX, crop.MaxZ, crop.Width * crop.MetresPerPixel, crop.Height * crop.MetresPerPixel);
            }
        }
        if (_minimap != null)
            DrawTextureRect(_minimap, new Rect2(ToScreen(_minimapWorld.Position.X, _minimapWorld.Position.Y), _minimapWorld.Size * _zoom), false);
    }

    Rect2 ScaleBarRect() => new(new Vector2(0, Size.Y - 44), new Vector2(200, 44));

    Vector2 LabelPoint(AtlasMap m)
    {
        var fires = _atlas.Bonfires.Where(b => b.Map == m.Id).ToList();
        if (fires.Count == 0) return ScreenRect(m).GetCenter();
        return ToScreen(fires.Average(b => b.X), fires.Average(b => b.Z)) + new Vector2(0, -14);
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
