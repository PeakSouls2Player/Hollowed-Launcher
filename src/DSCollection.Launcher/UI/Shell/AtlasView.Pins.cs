using DSCollection.Core.Maps;
using DSCollection.Launcher.Model.Map;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The player's pins on the real map: a pin in its kind's colour and mark, faded when done, the chosen one raised with
/// its note beside it. Right-click (or the page's Pin button / the pad's X with the crosshair) asks the page to place
/// one; clicking a pin chooses it.
/// </summary>
public partial class AtlasView
{
    /// <summary>The world's pins on this map (the page sets them; only those with a position are drawn).</summary>
    public IReadOnlyList<MapPin> Pins { get; set; } = [];
    /// <summary>The pin raised with its note, or null.</summary>
    public string? SelectedPin { get; set; }
    /// <summary>Shows the crosshair in the middle of the view (pad placing: the d-pad moves the map under it).</summary>
    public bool Crosshair { get; set; }

    /// <summary>A pin was clicked.</summary>
    public event Action<MapPin>? PinClicked;
    /// <summary>Place a pin here: world position (ground height when known) and the map under it.</summary>
    public event Action<System.Numerics.Vector3, AtlasMap?>? PlaceRequested;

    string? _hoverPin;

    public static Color PinColour(PinKind kind) => kind switch
    {
        PinKind.ComeBack => new Color("e3c06a"),
        PinKind.Item => new Color("7fc7d9"),
        PinKind.Danger => new Color("e0603e"),
        PinKind.Npc => new Color("9fc3a8"),
        PinKind.Secret => new Color("c276d4"),
        _ => new Color("e8dcc4"),
    };

    /// <summary>Where a pin would go for this screen point: the ground under it on the map shown there, or the view's centre.</summary>
    public (System.Numerics.Vector3 Position, AtlasMap? Map) PointAt(Vector2 screen)
    {
        var w = ToPlane(screen);
        var picked = Pick(screen);
        float guessY = picked == null ? Player?.Y ?? 0 : (picked.MinY + picked.MaxY) / 2;
        float guessZ = Tilt ? Relief.NorthOf(w.Y, guessY) : w.Y;
        var map = picked ?? _atlas.MapAt(w.X, Player?.Y ?? 0, guessZ);
        float y = map == null ? Player?.Y ?? 0 : (map.MinY + map.MaxY) / 2, z = Tilt ? Relief.NorthOf(w.Y, y) : w.Y;
        if (map != null)
        {
            try
            {
                var td = MapAtlas.ReadHeights(_dir, map);
                int f = FloorShown(map);
                int px = (int)((w.X - td.MinX) / td.MetresPerPixel);
                if (Tilt)
                {
                    // Tilted: the ground drawn at this spot of the map's picture gives both how far north and how high.
                    float row = (Relief.Up(map.MaxY, map.MaxZ) - w.Y) / td.MetresPerPixel;
                    if (Relief.Locate(td, map.MaxY, px, row, f >= 0 ? map.Floors[f].MaxY + 2 : float.PositiveInfinity) is { } hit)
                    {
                        y = hit.Height;
                        z = td.MaxZ - (hit.Py + 0.5f) * td.MetresPerPixel;
                    }
                }
                else
                {
                    int py = (int)((td.MaxZ - w.Y) / td.MetresPerPixel);
                    if (px >= 0 && py >= 0 && px < td.Width && py < td.Height)
                    {
                        float ceiling = Minimap && Player is { } p ? p.Y + 3 : f >= 0 ? map.Floors[f].MaxY : float.PositiveInfinity;
                        float h = td.SurfaceAt(py * td.Width + px, ceiling);
                        if (!float.IsInfinity(h)) y = h;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { }
        }
        return (new System.Numerics.Vector3(w.X, y, z), map);
    }

    /// <summary>Asks to place a pin at the crosshair (the view's centre).</summary>
    public void PlaceAtCenter()
    {
        var (pos, map) = PointAt(Size / 2);
        PlaceRequested?.Invoke(pos, map);
    }

    /// <summary>Glides to a pin, close enough to read the ground around it.</summary>
    public void FocusPin(MapPin pin)
    {
        if (pin.X is not float x || pin.Z is not float z) return;
        MarkMoved();
        SelectedPin = pin.Id;
        float zoom = Mathf.Max(_targetZoom, 2.2f);
        var target = Flat(x, PinHeight(pin), z);
        _targetZoom = Mathf.Clamp(zoom, MinZoom, MaxZoom);
        if (ReduceMotion || Size.X < 10) { _center = target; _zoom = _targetZoom; }
        else CreateTween().TweenMethod(Callable.From<Vector2>(c => _center = c), _center, target, 0.55f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        _fitted = true;
        if (pin.Map != null && _atlas.Maps.FirstOrDefault(m => m.Id == pin.Map) is { Floors.Count: > 1 } fm && pin.Y is float py && fm.FloorAt(py) is { } floor)
        {
            _floor[fm.Id] = floor.Index;
            FloorChanged?.Invoke();
        }
        QueueRedraw();
    }

    /// <summary>The pin under a screen point (its head or its foot), nearest first.</summary>
    MapPin? PinAt(Vector2 screen)
    {
        MapPin? best = null;
        float bestD = 18 * 18;
        foreach (var pin in VisiblePins())
        {
            var p = PinFoot(pin);
            float d = Mathf.Min((p - screen).LengthSquared(), (p + new Vector2(0, -PinLift) - screen).LengthSquared());
            if (d < bestD) { bestD = d; best = pin; }
        }
        return best;
    }

    const float PinLift = 22;

    /// <summary>A pin's height: its own, else the middle of its map's (old pins have none), else the player's.</summary>
    float PinHeight(MapPin pin) =>
        pin.Y ?? (pin.Map != null && _atlas.Maps.FirstOrDefault(m => m.Id == pin.Map) is { } m ? (m.MinY + m.MaxY) / 2 : Player?.Y ?? 0);

    Vector2 PinFoot(MapPin pin) => ToScreen(pin.X!.Value, PinHeight(pin), pin.Z!.Value);

    IEnumerable<MapPin> VisiblePins()
    {
        foreach (var pin in Pins)
        {
            if (!pin.OnRealMap) continue;
            // Minimap: only pins on the player's level.
            if (Minimap && Player is { } pl && pin.Y is float y && (y > pl.Y + 4 || y < pl.Y - 30)) continue;
            yield return pin;
        }
    }

    /// <summary>Hover over pins (mouse), for their notes.</summary>
    void HoverPins(Vector2 at)
    {
        string? id = PinAt(at)?.Id;
        if (id == _hoverPin) return;
        _hoverPin = id;
        MouseDefaultCursorShape = id != null ? CursorShape.PointingHand : CursorShape.Arrow;
        QueueRedraw();
    }

    /// <summary>Right-click places, a click on a pin chooses it. True when the event was a pin's.</summary>
    bool PinInput(InputEvent e)
    {
        // A / Enter with the map focused: the pin under the crosshair, or a new one there.
        if (e.IsActionPressed("ui_accept") && e is not InputEventMouse) return PinAtCrosshair();
        switch (e)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true } r:
                var (pos, map) = PointAt(r.Position);
                PlaceRequested?.Invoke(pos, map);
                return true;
            case InputEventMouseMotion m when _dragFrom == null:
                HoverPins(m.Position);
                return false;
        }
        return false;
    }

    /// <summary>A left click that did not drag: true when it chose a pin.</summary>
    bool ClickPin(Vector2 at)
    {
        if (PinAt(at) is not { } pin) return false;
        SelectedPin = pin.Id;
        PinClicked?.Invoke(pin);
        QueueRedraw();
        return true;
    }

    void DrawPins()
    {
        var view = new Rect2(Vector2.Zero, Size);
        var font = LauncherTheme.Serif;
        MapPin? raised = null;
        foreach (var pin in VisiblePins().OrderBy(p => p.Id == SelectedPin || p.Id == _hoverPin).ThenBy(p => p.Z))
        {
            var foot = PinFoot(pin);
            if (!view.Grow(30).HasPoint(foot)) continue;
            bool up = pin.Id == SelectedPin || pin.Id == _hoverPin;
            if (up) raised = pin;
            DrawPin(foot, pin.Kind, pin.Done, up);
        }
        if (raised != null)
        {
            var foot = PinFoot(raised);
            string text = raised.Title;
            int size = 17;
            var sz = font.GetStringSize(text, fontSize: size);
            var at = foot + new Vector2(16, -PinLift - 4);
            if (at.X + sz.X + 14 > Size.X) at.X = foot.X - 16 - sz.X - 14;
            var box = new Rect2(at + new Vector2(-8, -sz.Y + 2), sz + new Vector2(16, 10));
            DrawStyleBox(LauncherTheme.Box(new Color(0.05f, 0.045f, 0.04f, 0.92f), new Color(PinColour(raised.Kind), 0.6f), 1, 3, 0), box);
            DrawString(font, at + new Vector2(0, 2), text, fontSize: size, modulate: LauncherTheme.Bone);
        }
        if (Crosshair && !Minimap)
        {
            var c = Size / 2;
            var col = new Color(LauncherTheme.Accent, 0.9f);
            DrawArc(c, 10, 0, Mathf.Tau, 28, col, 1.5f, true);
            foreach (var d in new[] { Vector2.Up, Vector2.Down, Vector2.Left, Vector2.Right })
                DrawLine(c + d * 14, c + d * 24, col, 1.5f, true);
        }
    }

    /// <summary>A map pin: a head over a fine stem, its kind's mark inside, a soft shadow at its foot.</summary>
    void DrawPin(Vector2 foot, PinKind kind, bool done, bool up)
    {
        var colour = PinColour(kind);
        float a = done ? 0.45f : 1f;
        float r = up ? 10 : 8;
        float lift = up ? PinLift + 4 : PinLift;
        var head = foot + new Vector2(0, -lift);
        DrawCircle(foot + new Vector2(0, 1), 3.5f, new Color(0, 0, 0, 0.5f * a));
        DrawLine(foot, head + new Vector2(0, r - 1), new Color(0, 0, 0, 0.7f * a), 3.5f, true);
        DrawLine(foot, head + new Vector2(0, r - 1), new Color(colour, a), 1.6f, true);
        if (up && !ReduceMotion) DrawCircle(head, r + 6 + 2 * Mathf.Sin(_time * 4), new Color(colour, 0.14f));
        DrawCircle(head, r + 1.5f, new Color(0, 0, 0, 0.75f * a));
        DrawCircle(head, r, new Color(colour.Darkened(0.55f), 0.95f * a));
        DrawArc(head, r, 0, Mathf.Tau, 28, new Color(colour, a), 1.6f, true);
        DrawPinMark(head, r * 0.55f, kind, new Color(colour.Lightened(0.25f), a));
        if (done) DrawLine(head + new Vector2(-r, r), head + new Vector2(r, -r), new Color(LauncherTheme.Bone, 0.7f), 1.5f, true);
    }

    /// <summary>The mark inside a pin's head (drawn, so no icon font is needed). Also used by the page's lists.</summary>
    public static void DrawPinMark(CanvasItem c, Vector2 at, float s, PinKind kind, Color col)
    {
        switch (kind)
        {
            case PinKind.ComeBack: // a key
                c.DrawArc(at + new Vector2(-s * 0.45f, 0), s * 0.42f, 0, Mathf.Tau, 16, col, 1.5f, true);
                c.DrawLine(at + new Vector2(-s * 0.03f, 0), at + new Vector2(s, 0), col, 1.5f, true);
                c.DrawLine(at + new Vector2(s * 0.7f, 0), at + new Vector2(s * 0.7f, s * 0.45f), col, 1.5f, true);
                break;
            case PinKind.Item: // a gem
                c.DrawColoredPolygon([at + new Vector2(0, -s), at + new Vector2(s * 0.8f, 0), at + new Vector2(0, s), at + new Vector2(-s * 0.8f, 0)], col);
                break;
            case PinKind.Danger: // crossed blades
                c.DrawLine(at + new Vector2(-s, -s), at + new Vector2(s, s), col, 1.8f, true);
                c.DrawLine(at + new Vector2(s, -s), at + new Vector2(-s, s), col, 1.8f, true);
                break;
            case PinKind.Npc: // a figure
                c.DrawCircle(at + new Vector2(0, -s * 0.45f), s * 0.38f, col);
                c.DrawArc(at + new Vector2(0, s * 0.85f), s * 0.8f, Mathf.Pi * 1.15f, Mathf.Pi * 1.85f, 12, col, 1.8f, true);
                break;
            case PinKind.Secret: // an eye
                c.DrawArc(at + new Vector2(0, s * 0.9f), s * 1.25f, Mathf.Pi * 1.22f, Mathf.Pi * 1.78f, 12, col, 1.4f, true);
                c.DrawArc(at + new Vector2(0, -s * 0.9f), s * 1.25f, Mathf.Pi * 0.22f, Mathf.Pi * 0.78f, 12, col, 1.4f, true);
                c.DrawCircle(at, s * 0.3f, col);
                break;
            default: // lines of writing
                for (int i = -1; i <= 1; i++) c.DrawLine(at + new Vector2(-s * 0.8f, i * s * 0.55f), at + new Vector2(i == 1 ? s * 0.2f : s * 0.8f, i * s * 0.55f), col, 1.4f, true);
                break;
        }
    }

    void DrawPinMark(Vector2 at, float s, PinKind kind, Color col) => DrawPinMark(this, at, s, kind, col);
}
