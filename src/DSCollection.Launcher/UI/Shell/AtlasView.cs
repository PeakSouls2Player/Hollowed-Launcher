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
    static readonly string ReliefSuffix = Relief.FileFor("x.png")[1..];
    static readonly Color GhostTint = new(0.5f, 0.46f, 0.42f, 0.24f);

    readonly string _dir;
    readonly MapAtlas _atlas;
    readonly Dictionary<string, Texture2D?> _textures = new();
    Texture2D? _minimap;
    Rect2 _minimapWorld;
    Vector2 _center;       // the middle of the view: world (x, z), or (x, Relief.Up) while the map is tilted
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
    /// <summary>
    /// The 3D look: the map leaned back (<see cref="Relief"/>), its heights standing up, instead of flat from above. The
    /// minimap stays flat. The tilted pictures are drawn from the atlas's stored heights the first time they are shown.
    /// </summary>
    public bool Tilted { get; private set; }
    bool Tilt => Tilted && !Minimap;
    // Tilted, one map stands out and the rest are ghosts behind it (stacked areas would otherwise run into each other):
    // the one last glided to (a click on a ghost glides to it), or the one under the middle of the view once the first
    // one's picture has left it.
    AtlasMap? _focus;
    readonly Dictionary<string, float> _ghost = new(); // 0 = standing out, 1 = a ghost; eased per map
    AtlasMap? _refocus; // glided to before its tilted picture was there: fitted again when it arrives

    /// <summary>The player panned or zoomed: the view is theirs from here.</summary>
    void MarkMoved()
    {
        _userMoved = true;
        _refocus = null;
    }

    /// <summary>Zoomed out so far that the whole world's one picture is shown.</summary>
    bool WorldScale => _zoom < 1f / _atlas.World.MetresPerPixel * 0.9f;

    /// <summary>How much of a ghost a map is right now (0 when nothing is ghosted: flat, the minimap, the whole world).</summary>
    float Ghost(string mapId) => Tilt && !WorldScale ? _ghost.GetValueOrDefault(mapId) : 0;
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

    public void SetTilted(bool on)
    {
        if (on == Tilted) return;
        // Keep the ground in the middle of the view where it is (taken at the middle height of the map there).
        float y = Size.X < 10 ? 0 : (Pick(Size / 2) ?? NearestMap()) is { } m ? (m.MinY + m.MaxY) / 2 : Player?.Y ?? 0;
        float z = Tilt ? Relief.NorthOf(_center.Y, y) : _center.Y;
        Tilted = on;
        _center = Flat(_center.X, y, z);
        // Not moved by hand yet: fitted again for the new look (the map glided to, else the player's or the world).
        if (!_userMoved && _focus != null && Size.X >= 10 && !Minimap) Focus(_focus);
        else if (!_userMoved) _fitted = false;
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
        _center = Flat(p);
        if (zoom is float z) _targetZoom = _zoom = z;
        QueueRedraw();
    }

    /// <summary>Glides to one map file's picture, zoomed to fit it.</summary>
    public void Focus(AtlasMap m)
    {
        if (Size.X < 10) return;
        var mapBox = Box(m);
        if (Tilt)
        {
            // The tilted picture leaves room for the map's whole height range: fit what is drawn in it.
            _refocus = null;
            if (Texture(m) != null && _images.TryGetValue(Shown(m.Image), out var img))
            {
                var used = img.GetUsedRect();
                if (used.Size.X > 0 && used.Size.Y > 0)
                    mapBox = new Rect2(mapBox.Position.X + used.Position.X * m.MetresPerPixel, mapBox.End.Y - used.End.Y * m.MetresPerPixel, used.Size.X * m.MetresPerPixel, used.Size.Y * m.MetresPerPixel);
            }
            else _refocus = m;
        }
        float w = mapBox.Size.X, h = mapBox.Size.Y;
        var target = mapBox.GetCenter();
        _focus = m;
        // Tilted, never so far out that the whole world's picture takes over: the map glided to is the one to stand out.
        _targetZoom = Mathf.Clamp(Mathf.Min(Size.X / w, Size.Y / h) * 0.9f, Tilt ? 1f / _atlas.World.MetresPerPixel : MinZoom, MaxZoom);
        if (ReduceMotion) { _center = target; _zoom = _targetZoom; }
        else CreateTween().TweenMethod(Callable.From<Vector2>(c => _center = c), _center, target, 0.6f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        _fitted = true;
    }

    /// <summary>Zooms about the middle of the view to this many screen pixels per metre.</summary>
    public void SetZoom(float pixelsPerMetre)
    {
        MarkMoved();
        _targetZoom = _zoom = Mathf.Clamp(pixelsPerMetre, Mathf.Min(MinZoom, WorldZoom), MaxZoom);
        QueueRedraw();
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
            _focus = m;
            var box = Box(m);
            var area = new Rect2(Flat(p), Vector2.Zero);
            foreach (var b in _atlas.Bonfires.Where(b => b.Map == m.Id)) area = area.Expand(Flat(b.X, b.Y, b.Z));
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
        _center = Box(w).GetCenter();
        _targetZoom = _zoom = Mathf.Min(WorldZoom, MaxZoom);
        _fitted = true;
        QueueRedraw();
    }

    /// <summary>The zoom that fits the whole world; wide worlds (Drangleic with its DLC) go below MinZoom.</summary>
    float WorldZoom => Mathf.Min(Size.X / Box(_atlas.World).Size.X, Size.Y / Box(_atlas.World).Size.Y) * 0.95f;

    // The view's plane: x to the right and "up the view" (metres). Flat, up is north (z); tilted, north squashed a little
    // and height added (Relief.Up), so the same pan, zoom and fitting work for both.

    Vector2 Flat(float x, float y, float z) => new(x, Tilt ? Relief.Up(y, z) : z);

    Vector2 Flat(System.Numerics.Vector3 p) => Flat(p.X, p.Y, p.Z);

    Vector2 PlaneToScreen(Vector2 p) => Size / 2 + new Vector2(p.X - _center.X, _center.Y - p.Y) * _zoom;

    Vector2 ToScreen(float x, float y, float z) => PlaneToScreen(Flat(x, y, z));

    /// <summary>A screen point on the view's plane (flat: world x, z).</summary>
    Vector2 ToPlane(Vector2 screen)
    {
        var d = (screen - Size / 2) / _zoom;
        return new Vector2(_center.X + d.X, _center.Y - d.Y);
    }

    /// <summary>A map picture's place on the view's plane (position = its west, south corner).</summary>
    Rect2 Box(AtlasMap m)
    {
        float w = m.Width * m.MetresPerPixel;
        if (!Tilt) return new Rect2(m.MinX, m.MaxZ - m.Height * m.MetresPerPixel, w, m.Height * m.MetresPerPixel);
        float h = Relief.Rows(m) * m.MetresPerPixel;
        return new Rect2(m.MinX, Relief.Up(m.MaxY, m.MaxZ) - h, w, h);
    }

    Rect2 ScreenRect(AtlasMap m)
    {
        var box = Box(m);
        return new Rect2(PlaneToScreen(new Vector2(box.Position.X, box.End.Y)), box.Size * _zoom);
    }

    /// <summary>The picture file shown for a map (or one of its floors): the flat one, or its tilted twin.</summary>
    string Shown(string image) => Tilt ? Relief.FileFor(image) : image;

    Texture2D? Texture(AtlasMap m) => Texture(m, -1, out _);

    /// <summary>A map's picture (<paramref name="floor"/> -1: all of it) in the look shown; tilted ones are drawn on first use.</summary>
    Texture2D? Texture(AtlasMap m, int floor, out bool pending)
    {
        string flat = floor >= 0 ? m.Floors[floor].Image : m.Image;
        if (!Tilt) return Texture(flat, out pending);
        return Texture(Relief.FileFor(flat), out pending, () => Relief.Ensure(_dir, _atlas, m, floor));
    }

    /// <summary>
    /// A map picture, or null while it loads (<paramref name="pending"/>) or when there is none. Read and decoded off the
    /// main thread: the first draw of the Map page loaded every picture in view on it (130 ms). Godot Images created on
    /// pool threads could crash the launcher natively, so they are made here and only filled there; the textures are
    /// made back here, two a frame (<see cref="TakeArrived"/>).
    /// </summary>
    Texture2D? Texture(string file, out bool pending, Action? ensure = null)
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
            ensure?.Invoke();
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
            if (_refocus is { } again && Tilt && a.File == Shown(again.Image)) { Focus(again); }
        }
    }

    // CPU copies of the map pictures, for picking what lies under the cursor without reading back from the GPU.
    readonly Dictionary<string, Image> _images = new();

    // ---- Floors: maps with stacked ground have one picture per height band (roofs and the storey above cut away).

    readonly Dictionary<string, int> _floor = new();

    /// <summary>Raised when the floor shown for the map in view changes (for the page's level label).</summary>
    public event Action? FloorChanged;

    /// <summary>The map under the middle of the view (the highest one with ground there), when zoomed in on it.</summary>
    public AtlasMap? MapInView => Minimap || _zoom < 1f / _atlas.World.MetresPerPixel * 0.9f ? null : Tilt && _focus != null ? _focus : Pick(Size / 2) ?? NearestMap();

    /// <summary>True where a map's picture (as shown) has ground at a screen point.</summary>
    bool Covers(AtlasMap m, Vector2 screen)
    {
        if (Texture(m) is null || !_images.TryGetValue(Shown(m.Image), out var img)) return false;
        var w = ToPlane(screen);
        var box = Box(m);
        int px = (int)((w.X - box.Position.X) / m.MetresPerPixel), py = (int)((box.End.Y - w.Y) / m.MetresPerPixel);
        return px >= 0 && py >= 0 && px < img.GetWidth() && py < img.GetHeight() && img.GetPixel(px, py).A > 0.5f;
    }

    /// <summary>Tilted: the map that stands out follows the middle of the view once its own ground has left it.</summary>
    void UpdateFocus(float delta)
    {
        if (!Tilt) return;
        if (WorldScale) return;
        if (_userMoved && (_focus == null || !ScreenRect(_focus).HasPoint(Size / 2)) && Pick(Size / 2) is { } under) _focus = under;
        foreach (var m in _atlas.Maps)
        {
            float want = _focus == null || m == _focus ? 0 : 1, now = _ghost.GetValueOrDefault(m.Id, want);
            _ghost[m.Id] = ReduceMotion ? want : Mathf.MoveToward(now, want, delta * 4);
        }
    }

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
        UpdateFocus((float)delta);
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
                MarkMoved();
                _center -= new Vector2(motion.Relative.X, -motion.Relative.Y) / _zoom;
                AcceptEvent();
                break;
            case InputEventPanGesture pan:
                MarkMoved();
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
                else if (!Minimap && Pan(e) is Vector2 dir) { MarkMoved(); _center += new Vector2(dir.X, -dir.Y) * 120 / _zoom; AcceptEvent(); }
                break;
        }
    }

    static Vector2? Pan(InputEvent e) =>
        e.IsActionPressed("ui_left") ? Vector2.Left : e.IsActionPressed("ui_right") ? Vector2.Right
        : e.IsActionPressed("ui_up") ? Vector2.Up : e.IsActionPressed("ui_down") ? Vector2.Down : null;

    void ZoomAt(Vector2 screen, float factor)
    {
        MarkMoved();
        float next = Mathf.Clamp(_targetZoom * factor, Mathf.Min(MinZoom, WorldZoom), MaxZoom);
        if (!Minimap)
        {
            // Keep the point under the cursor still.
            var before = ToPlane(screen);
            _center = before - (screen - Size / 2) * new Vector2(1, -1) / next;
        }
        _targetZoom = next;
        if (ReduceMotion) _zoom = next;
    }

    /// <summary>The highest map whose picture has ground under the cursor (tilted: the one standing out first).</summary>
    AtlasMap? Pick(Vector2 screen)
    {
        if (Tilt && _focus != null && Covers(_focus, screen)) return _focus;
        foreach (var m in _atlas.Maps.OrderByDescending(m => m.MaxY))
            if (Covers(m, screen)) return m;
        return null;
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), new Color(LauncherTheme.Background, 0.55f));
        var view = new Rect2(Vector2.Zero, Size);

        if (Minimap && Player is { } player)
            DrawMinimap(player);
        else if (_zoom < 1f / _atlas.World.MetresPerPixel * 0.9f && (Texture(_atlas.World, -1, out bool worldLoading) is { } || worldLoading))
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
            // Tilted, the map that stands out comes last instead and the rest are ghosts.
            var top = Tilt ? _focus : mine;
            foreach (var m in _atlas.Maps.OrderBy(m => m == top).ThenBy(m => (m.MinY + m.MaxY) / 2))
            {
                var r = ScreenRect(m);
                int f = FloorShown(m);
                bool above = !Tilt && mine != null && m != mine && m.MinY > mine.MaxY && r.Intersects(mineRect);
                float ghost = Ghost(m.Id);
                var tint = above ? new Color(1, 1, 1, 0.4f) : Colors.White.Lerp(GhostTint, ghost);
                if (r.Intersects(view) && (Texture(m, f, out bool loading) ?? (loading ? null : Texture(m))) is { } t) DrawTextureRect(t, r, false, tint);
            }
        }

        DrawRect(view, LauncherTheme.Border, filled: false, width: 1);

        // The tilted pictures are drawn the first time they are shown (a second or so each, the whole world a few).
        if (Tilt && _loading.Any(f => f.EndsWith(ReliefSuffix, StringComparison.Ordinal)))
        {
            const string note = "RAISING THE MAP";
            var noteSize = LauncherTheme.Display.GetStringSize(note, fontSize: 12);
            DrawString(LauncherTheme.Display, new Vector2(Size.X - noteSize.X - 16, Size.Y - 14), note, fontSize: 12, modulate: new Color(LauncherTheme.Accent, 0.55f + 0.3f * Mathf.Sin(_time * 3f)));
        }

        // Bonfires.
        float markerScale = Mathf.Clamp(_zoom, 0.6f, 1.6f);
        foreach (var b in _atlas.Bonfires)
        {
            var p = ToScreen(b.X, b.Y, b.Z);
            if (!view.HasPoint(p)) continue;
            if (Minimap && Player is { } pl && b.Y > pl.Y + 4) continue; // above the ceiling
            float fade = 1 - 0.65f * Ghost(b.Map); // a ghost map's bonfires are ghosts too
            // Checklist: a bonfire still to light is an outline; lit (or not known) is the full ember.
            if (BonfireLit?.Invoke(b.Id) == false)
            {
                float r = 4.5f * markerScale;
                Diamond(p, r, new Color(0, 0, 0, 0.55f * fade), new Color(0, 0, 0, 0.6f * fade));
                DrawPolyline([p + new Vector2(0, -r), p + new Vector2(r, 0), p + new Vector2(0, r), p + new Vector2(-r, 0), p + new Vector2(0, -r)], new Color(Ember, fade), 1.5f, true);
            }
            else Diamond(p, 4.5f * markerScale, new Color(Ember, fade), new Color(0, 0, 0, 0.6f * fade));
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
                float fade = 1 - 0.45f * Ghost(m.Id);
                DrawString(font, c + new Vector2(-sz.X / 2 + 1, 1), text, fontSize: size, modulate: new Color(0, 0, 0, 0.8f * fade));
                DrawString(font, c + new Vector2(-sz.X / 2, 0), text, fontSize: size, modulate: new Color(LauncherTheme.Bone, 0.9f * fade));
            }
        }

        DrawPins();

        // You are here.
        if (Player is { } me)
        {
            var p = ToScreen(me.X, me.Y, me.Z);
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
            DrawTextureRect(_minimap, new Rect2(ToScreen(_minimapWorld.Position.X, 0, _minimapWorld.Position.Y), _minimapWorld.Size * _zoom), false);
    }

    Rect2 ScaleBarRect() => new(new Vector2(0, Size.Y - 44), new Vector2(200, 44));

    Vector2 LabelPoint(AtlasMap m)
    {
        var fires = _atlas.Bonfires.Where(b => b.Map == m.Id).ToList();
        if (fires.Count == 0) return ScreenRect(m).GetCenter();
        return ToScreen(fires.Average(b => b.X), fires.Average(b => b.Y), fires.Average(b => b.Z)) + new Vector2(0, -14);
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
