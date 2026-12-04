using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.Model.Models;
using DSCollection.Launcher.Model.Pvp;
using DSCollection.Launcher.UI.Render;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Pvp;

/// <summary>
/// The lobby stage: every connected player's character standing side by side in their own gear, the way a shooter's
/// lobby lines up its squad. You are drawn from your own save (face and equipment); everyone else from the look their
/// client sent (<see cref="PlayerLook"/>). Players can wear a phantom glow: their team's aura in the Arena, white
/// summons in Co-op. Groups (teams) stand apart with their name over them; empty seats are a faint ring.
/// Each player's model is built once and kept while their look is unchanged, so a lobby redrawing (a seat filling,
/// someone readying up) does not reload anyone. Keep one instance and call <see cref="Show"/> again; it can be moved
/// from one parent to another between calls.
/// </summary>
public partial class PartyLineup : VBoxContainer
{
    /// <summary>One player on the stage. <see cref="Look"/> null with <see cref="Local"/> draws your own character from the save.</summary>
    public sealed record Seat(string Id, string Name, string Sub, PlayerLook? Look, bool Local, Color? Glow, bool Ready, bool Muted = false)
    {
        public Action? Mute { get; init; }
        /// <summary>Boss Mode: the boss this player fights as (BossRoster id); the stage shows the boss instead of a character.</summary>
        public string? BossId { get; init; }
    }

    /// <summary>A team: its seats (null = open), a title and colour over it, and a "Join" action when you may switch to it.</summary>
    public sealed record Group(string? Title, Color Color, IReadOnlyList<Seat?> Seats)
    {
        public Action? Join { get; init; }
    }

    readonly Roster _roster;
    readonly HBoxContainer _row;
    readonly Dictionary<string, (CharacterView View, string Key)> _views = new();
    readonly Dictionary<string, AuraLight> _lights = new();
    readonly Dictionary<string, Silhouette> _shades = new();
    readonly HashSet<string> _shown = new();

    /// <summary>Height of each figure's stage, in pixels.</summary>
    public float StageHeight { get; set; } = 300;

    /// <summary>The width the line-up may take; seats share it.</summary>
    public float AvailableWidth { get; set; } = 820;

    public PartyLineup(Roster roster)
    {
        _roster = roster;
        _row = new HBoxContainer { Alignment = AlignmentMode.Center, SizeFlagsVertical = SizeFlags.ExpandFill };
        _row.AddThemeConstantOverride("separation", 28);
        AddChild(_row);
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
    }

    public PartyLineup() : this(null!) { }

    /// <summary>Your own seat: your shared character from the save, no phantom glow (you are the host of your world).</summary>
    public Seat You(string sub) => new("local", _roster?.Home?.Character.Name is { Length: > 0 } n ? n : "Ashen One", sub, null, true, null, true);

    // The roster reads the saves on a worker: a line-up drawn before it finished named you "Ashen One" until the page
    // was built again. When the read lands, your own seat takes the character's name (and its model).
    IReadOnlyList<Group>? _groups;

    public override void _EnterTree() { if (_roster != null) _roster.Changed += OnRoster; }
    public override void _ExitTree() { if (_roster != null) _roster.Changed -= OnRoster; }

    void OnRoster() => Callable.From(() =>
    {
        if (!IsInsideTree() || _groups == null || _roster?.Home?.Character.Name is not { Length: > 0 } name) return;
        if (!_groups.Any(g => g.Seats.Any(s => s is { Id: "local", Local: true } && s.Name != name))) return;
        Show(_groups.Select(g => g with { Seats = g.Seats.Select(s => s is { Id: "local", Local: true } ? s with { Name = name } : s).ToList() }).ToList());
    }).CallDeferred();

    /// <summary>Draws the groups. Models of players still here are reused; those who left are let go.</summary>
    public void Show(IReadOnlyList<Group> groups)
    {
        _groups = groups;
        // Keep the live models out of the old layout before it is freed.
        foreach (var (view, _) in _views.Values) view.GetParent()?.RemoveChild(view);
        foreach (var child in _row.GetChildren()) { _row.RemoveChild(child); child.QueueFree(); }
        _lights.Clear();
        _shades.Clear();

        int seats = groups.Sum(g => g.Seats.Count);
        float width = Mathf.Clamp((AvailableWidth - 28 * (groups.Count - 1) - 6 * seats) / Math.Max(1, seats), 88, 180);
        var present = new HashSet<string>();
        foreach (var group in groups)
        {
            var col = Ui.VBox(6);
            if (group.Title != null)
            {
                var head = Ui.HBox(8);
                head.Alignment = AlignmentMode.Center;
                var t = Ui.Label(group.Title, "Caption");
                t.AddThemeColorOverride("font_color", group.Color.Lightened(0.2f));
                head.AddChild(t);
                if (group.Join is { } join)
                {
                    var b = new Button { Text = "Join", ThemeTypeVariation = "NavButton" };
                    b.AddThemeFontSizeOverride("font_size", 12);
                    b.Pressed += join;
                    head.AddChild(b);
                }
                col.AddChild(head);
                col.AddChild(new TeamBar { Color = group.Color, CustomMinimumSize = new Vector2(0, 3) });
            }
            var seatsRow = Ui.HBox(6);
            seatsRow.Alignment = AlignmentMode.Center;
            foreach (var seat in group.Seats)
            {
                seatsRow.AddChild(seat == null ? OpenSeat(group.Color, width) : Pedestal(seat, width));
                if (seat != null) present.Add(seat.Id);
            }
            col.AddChild(seatsRow);
            _row.AddChild(col);
        }
        foreach (var gone in _views.Keys.Where(k => !present.Contains(k)).ToList())
        {
            _views[gone].View.QueueFree();
            _views.Remove(gone);
        }
    }

    /// <summary>Lights a player's plate while they talk.</summary>
    public void SetTalking(string id, bool talking)
    {
        if (_lights.TryGetValue(id, out var light) && IsInstanceValid(light)) light.Talking = talking;
    }

    Control Pedestal(Seat seat, float width)
    {
        var col = Ui.VBox(2);
        col.CustomMinimumSize = new Vector2(width, 0);
        // The model stands over a silhouette in the player's colour, seen only while it loads or when there is no 3D data.
        var stack = new Control { CustomMinimumSize = new Vector2(width, StageHeight) };
        var shade = new Silhouette { Color = seat.Glow ?? LauncherTheme.Accent };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        stack.AddChild(shade);
        var view = ViewFor(seat);
        view.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        stack.AddChild(view);
        _shades[seat.Id] = shade;
        shade.Visible = !_shown.Contains(seat.Id);
        col.AddChild(stack);

        var plate = Ui.HBox(6);
        plate.Alignment = AlignmentMode.Center;
        var light = new AuraLight { Color = seat.Glow ?? LauncherTheme.Accent, CustomMinimumSize = new Vector2(14, 14), SizeFlagsVertical = SizeFlags.ShrinkCenter };
        _lights[seat.Id] = light;
        plate.AddChild(light);
        var name = Ui.Label(seat.Name, "Caption");
        name.SetMeta("keep_caps", true);   // a character's name is shown as it was written
        name.AddThemeFontOverride("font", LauncherTheme.Display);
        name.AddThemeFontSizeOverride("font_size", 14);
        name.AddThemeColorOverride("font_color", seat.Local ? new Color("f4e2b8") : LauncherTheme.Bone);
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        name.CustomMinimumSize = new Vector2(Math.Max(40, width - 44), 0);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        plate.AddChild(name);
        var ready = Ui.Label(seat.Ready ? "✓" : "○", "Caption");
        ready.AddThemeColorOverride("font_color", seat.Ready ? LauncherTheme.Good : LauncherTheme.TextDim);
        ready.AddThemeFontSizeOverride("font_size", 15);
        ready.TooltipText = seat.Ready ? "Ready" : "Not ready";
        plate.AddChild(ready);
        col.AddChild(plate);

        var sub = Ui.Label(seat.Sub, "DimLabel", HorizontalAlignment.Center);
        sub.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        sub.CustomMinimumSize = new Vector2(width, 0);
        sub.TooltipText = seat.Sub;
        col.AddChild(sub);
        // The mute slot is the same height on every seat, so the figures stand in one line.
        var slot = new CenterContainer { CustomMinimumSize = new Vector2(0, 28) };
        if (seat.Mute is { } mute)
        {
            var mb = new Button { Text = seat.Muted ? "Unmute" : "Mute", ThemeTypeVariation = "NavButton" };
            mb.AddThemeFontSizeOverride("font_size", 11);
            mb.TooltipText = seat.Muted ? $"Hear {seat.Name} again" : $"Stop hearing {seat.Name}";
            mb.Pressed += mute;
            slot.AddChild(mb);
        }
        col.AddChild(slot);
        if (seat.Muted) col.Modulate = new Color(1, 1, 1, 0.6f);
        return col;
    }

    Control OpenSeat(Color color, float width)
    {
        var col = Ui.VBox(2);
        col.CustomMinimumSize = new Vector2(width, 0);
        var ring = new OpenRing { Color = color, CustomMinimumSize = new Vector2(width, StageHeight), SizeFlagsVertical = SizeFlags.ExpandFill };
        col.AddChild(ring);
        var l = Ui.Label("Open seat", "ItalicLabel", HorizontalAlignment.Center);
        l.AddThemeColorOverride("font_color", LauncherTheme.TextDim);
        l.AddThemeFontSizeOverride("font_size", 15);
        col.AddChild(l);
        return col;
    }

    /// <summary>The player's stage, reused while their look is the same; a new one starts building otherwise.</summary>
    CharacterView ViewFor(Seat seat)
    {
        string key = seat.BossId is { } bossId ? "boss:" + bossId : (seat.Local && seat.Look == null ? "own:" + _roster?.Home?.Character.GetHashCode() : seat.Look?.Key ?? "none") + "|" + seat.Glow?.ToHtml();
        if (_views.TryGetValue(seat.Id, out var have) && have.Key == key) return have.View;
        if (have.View != null) have.View.QueueFree();
        _shown.Remove(seat.Id);
        var view = new CharacterView { Showcase = true, ShowHint = false };
        _views[seat.Id] = (view, key);
        view.Ready += () =>
        {
            // Many small stages: no "drag to turn" line over each of them.
            foreach (var label in view.GetChildren().OfType<Label>())
                if (label.Text.StartsWith("Drag to turn", StringComparison.Ordinal)) label.Visible = false;
            _ = Build(view, seat);
        };
        return view;
    }

    async Task Build(CharacterView view, Seat seat)
    {
        if (DSCollection.Launcher.Model.Pvp.BossRoster.ById(seat.BossId) is { } boss)
        {
            // Boss Mode: the boss itself, in the Bosses page's pose; no aura (a creature has no phantom shader).
            bool ok = false;
            try { ok = await BossStage.Show(view, boss, () => IsInstanceValid(view), room: 1.3f); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { GD.PushWarning($"Lobby stage: {boss.Name}: {ex.Message}"); }
            if (!IsInstanceValid(view)) return;
            if (!ok) { view.ShowMannequin(""); return; }
            _shown.Add(seat.Id);
            if (_shades.TryGetValue(seat.Id, out var bossShade) && IsInstanceValid(bossShade)) bossShade.Visible = false;
            return;
        }
        view.ShowPending();
        AssembledCharacter? built = null;
        try
        {
            if (seat.Local && seat.Look == null && _roster?.Home is { } home)
                built = await CharacterAssets.AssembleAsync(new LoadoutDraft(home.Character, CharacterAssets.Rules));
            else if (seat.Look is { } l)
                built = await CharacterAssets.AssembleFiguresAsync(DSCollection.Core.Model.Game.Ds3,
                    [new HumanFigure(seat.Name, l.Head, l.Chest, l.Hands, l.Legs, l.Right, l.Left, l.Female) { Look = l.Face }]);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { GD.PushWarning($"Lobby stage: {seat.Name}: {ex.Message}"); }
        if (!IsInstanceValid(view)) return;
        if (built == null || built.Parts.Count == 0)
        {
            // No 3D data (the games' folders not set): the silhouette stands in, without a line of text per seat.
            view.ShowMannequin("");
            return;
        }
        view.ShowFigures(built, "");
        if (seat.Glow is { } glow) view.SetPhantomGlow(glow, glow, true);
        _shown.Add(seat.Id);
        if (_shades.TryGetValue(seat.Id, out var shade) && IsInstanceValid(shade)) shade.Visible = false;
    }

    /// <summary>The thin coloured line under a team's name.</summary>
    sealed partial class TeamBar : Control
    {
        public Color Color;

        public override void _Draw()
        {
            const int steps = 24;
            for (int i = 0; i < steps; i++)
            {
                float a = Mathf.Sin(Mathf.Pi * (i + 0.5f) / steps);
                DrawRect(new Rect2(Size.X * i / steps, 0, Size.X / steps + 1, Size.Y), new Color(Color, 0.7f * a));
            }
        }
    }

    /// <summary>An empty seat: a faint ring on the floor where a player would stand.</summary>
    sealed partial class OpenRing : Control
    {
        public Color Color;

        public override void _Draw()
        {
            var c = new Vector2(Size.X / 2, Size.Y * 0.86f);
            float rx = Math.Min(Size.X * 0.36f, 60), ry = rx * 0.28f;
            var pts = new Vector2[49];
            for (int i = 0; i < pts.Length; i++)
            {
                float a = i * Mathf.Tau / (pts.Length - 1);
                pts[i] = c + new Vector2(Mathf.Cos(a) * rx, Mathf.Sin(a) * ry);
            }
            DrawPolyline(pts, new Color(Color, 0.45f), 1.5f, true);
            // A faint plus over the ring: someone can stand here.
            var m = c - new Vector2(0, Size.Y * 0.36f);
            DrawLine(m - new Vector2(9, 0), m + new Vector2(9, 0), new Color(Color, 0.35f), 1.5f, true);
            DrawLine(m - new Vector2(0, 9), m + new Vector2(0, 9), new Color(Color, 0.35f), 1.5f, true);
        }
    }

    /// <summary>
    /// A hooded figure in the player's colour with a soft aura and a floor ring: what stands on a seat until (or instead
    /// of) the 3D model.
    /// </summary>
    sealed partial class Silhouette : Control
    {
        public Color Color = Colors.White;

        public override void _Ready() => MouseFilter = MouseFilterEnum.Ignore;

        public override void _Draw()
        {
            float h = Size.Y * 0.74f, cx = Size.X / 2, floor = Size.Y * 0.86f;
            float s = h / 10f;
            var fig = new Color(Color.Darkened(0.35f), 0.28f);
            // Aura: soft ellipses around the body.
            DrawSetTransform(new Vector2(cx, floor - h * 0.48f), 0, new Vector2(0.42f, 1f));
            for (int i = 5; i >= 1; i--) DrawCircle(Vector2.Zero, h * (0.42f + i * 0.05f), new Color(Color, 0.035f));
            DrawSetTransform(Vector2.Zero, 0, Vector2.One);
            // Floor ring.
            var ring = new Vector2[41];
            for (int i = 0; i < ring.Length; i++) { float a = i * Mathf.Tau / (ring.Length - 1); ring[i] = new Vector2(cx + Mathf.Cos(a) * s * 3.2f, floor + Mathf.Sin(a) * s * 0.8f); }
            DrawPolyline(ring, new Color(Color, 0.5f), 1.5f, true);
            // Legs, cloak and shoulders, then the hood.
            Vector2 P(float x, float y) => new(cx + x * s, floor - y * s);
            // A cloaked figure: one outline from the hem up over the shoulders, the hood above.
            Vector2[] body = [P(-1.5f, 0.05f), P(-1.0f, 2.2f), P(-1.25f, 4.6f), P(-1.95f, 6.6f), P(-1.2f, 7.5f), P(-0.45f, 7.75f),
                P(0.45f, 7.75f), P(1.2f, 7.5f), P(1.95f, 6.6f), P(1.25f, 4.6f), P(1.0f, 2.2f), P(1.5f, 0.05f)];
            DrawColoredPolygon(body, fig);
            DrawCircle(P(0, 8.6f), s * 0.95f, fig);
            var edge = new Color(Color, 0.6f);
            DrawPolyline([.. body, body[0]], edge, 1.2f, true);
            DrawArc(P(0, 8.6f), s * 0.95f, 0, Mathf.Tau, 28, edge, 1.2f, true);
        }
    }

    /// <summary>The plate's aura dot; it swells and brightens while the player talks.</summary>
    sealed partial class AuraLight : Control
    {
        public Color Color = Colors.White;
        bool _talking;
        float _t;

        public bool Talking { get => _talking; set { _talking = value; QueueRedraw(); } }

        public override void _Process(double delta)
        {
            if (!_talking) return;
            _t += (float)delta;
            QueueRedraw();
        }

        public override void _Draw()
        {
            var c = Size / 2;
            float r = Math.Min(Size.X, Size.Y) / 2;
            float pulse = _talking ? 1.15f + 0.15f * Mathf.Sin(_t * 12) : 1f;
            for (int i = 4; i >= 1; i--) DrawCircle(c, r * (0.55f + i * 0.12f) * pulse, new Color(Color, _talking ? 0.16f : 0.08f));
            DrawCircle(c, r * 0.5f * pulse, _talking ? Color.Lightened(0.4f) : Color);
        }
    }
}
