using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;
using DSCollection.Launcher.Model.Stats;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Planner;

/// <summary>
/// Character > Respec: move the shared character's launcher points between the ten stats. The total stays fixed (so does
/// the soul level in every world); a point taken from one stat waits in the pool until it is placed in another. Right: one
/// card per world with its own stats before and after, through StatTranslator (docs/stat-equivalence.md), so DS2's ADP and
/// DS3's LCK show where they land in the games that lack them. Apply saves character.json (RespecService); each world is
/// written with the new stats on its next Travel.
/// </summary>
public partial class RespecPage : Control, IPadPage, IPadHints, IPadActions
{
    static readonly Game[] Worlds = [Game.Ds3, Game.Ds2, Game.Dsr];

    readonly RespecService? _service;
    LauncherCharacter? _master;
    LauncherPoints _from = LauncherPoints.Zero, _to = LauncherPoints.Zero;
    string? _blocked;
    bool _statusSet;   // the status line shows an apply result, not the hint

    readonly Dictionary<LauncherStat, Label> _values = new();
    readonly Dictionary<LauncherStat, Label> _nows = new();
    readonly List<Button> _steps = [];
    Label _who = null!, _pool = null!, _status = null!;
    Button _apply = null!, _reset = null!;
    HBoxContainer _worlds = null!;
    Control _body = null!;
    Label _missing = null!;

    public RespecPage(RespecService? service) => _service = service;

    public RespecPage() : this(null) { }

    public Control? PadFocus => _steps.FirstOrDefault(b => !b.Disabled) ?? _reset;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var col = Ui.VBox(14);
        var margin = Ui.Margin(col, 96, 36, 96, 28);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);

        var head = Ui.HBox(28);
        var titles = Ui.VBox(0);
        titles.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        titles.AddChild(Ui.Label("REDISTRIBUTE YOUR POINTS", "Caption"));
        titles.AddChild(Ui.Label("Respec", "TitleLabel"));
        _who = Wrap("", "ItalicLabel");
        titles.AddChild(_who);
        head.AddChild(titles);
        head.AddChild(Actions());
        col.AddChild(head);
        col.AddChild(Ui.Rule(1400));

        _missing = Wrap("", "HeaderMedium");
        _missing.Visible = false;
        col.AddChild(_missing);

        var body = Ui.HBox(22);
        body.SizeFlagsVertical = SizeFlags.ExpandFill;
        _body = body;
        col.AddChild(body);
        body.AddChild(StatsColumn());
        var scroll = new ScrollContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        var right = Ui.VBox(12);
        right.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _worlds = Ui.HBox(14);
        _worlds.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        right.AddChild(_worlds);
        right.AddChild(Wrap("Each point is one level in every world, so every soul level stays where it is. A world gets the new stats " +
                            "the next time you travel there; until then its save keeps the old ones. The launcher backs up each save before it writes it.", "DimLabel"));
        scroll.AddChild(right);
        body.AddChild(scroll);

        // The master changes behind this page (a read-back after play, a restore point): read it again whenever it is shown.
        VisibilityChanged += () => { if (IsVisibleInTree()) Reload(); };
        // Built hidden (the launcher's pages start hidden): its first showing reads it.
        if (IsVisibleInTree()) Reload();
        WireFocus();
    }

    /// <summary>The pad's spatial focus jumps from a row's − to the header buttons; walk the grid of −/+ explicitly.</summary>
    void WireFocus()
    {
        int rows = _steps.Count / 2;
        for (int r = 0; r < rows; r++)
        {
            Button minus = _steps[2 * r], plus = _steps[2 * r + 1];
            minus.FocusNeighborRight = minus.GetPathTo(plus);
            minus.FocusNeighborLeft = minus.GetPathTo(minus);
            plus.FocusNeighborLeft = plus.GetPathTo(minus);
            plus.FocusNeighborRight = plus.GetPathTo(_reset);
            foreach (int c in new[] { 0, 1 })
            {
                var b = _steps[2 * r + c];
                b.FocusNeighborTop = b.GetPathTo(r > 0 ? _steps[2 * (r - 1) + c] : _reset);
                b.FocusNeighborBottom = b.GetPathTo(r < rows - 1 ? _steps[2 * (r + 1) + c] : b);
            }
        }
        _reset.FocusNeighborBottom = _reset.GetPathTo(_steps[0]);
        _apply.FocusNeighborBottom = _apply.GetPathTo(_steps[1]);
    }

    Control StatsColumn()
    {
        var card = new PanelContainer { ThemeTypeVariation = "Card", CustomMinimumSize = new Vector2(380, 0) };
        var v = Ui.VBox(6);
        card.AddChild(v);
        v.AddChild(Ui.Label("LAUNCHER STATS", "Caption"));
        _pool = Ui.Label("", "HeaderSmall");
        v.AddChild(_pool);
        foreach (var stat in Enum.GetValues<LauncherStat>())
        {
            var s = stat;
            var row = Ui.HBox(8);
            var name = Ui.Label(LauncherPoints.NameOf(s), "ValueLabel");
            name.CustomMinimumSize = new Vector2(56, 0);
            name.TooltipText = RoutesOf(s);
            name.MouseFilter = MouseFilterEnum.Pass;
            row.AddChild(name);
            var now = Ui.Label("", "DimLabel");
            _nows[s] = now;
            row.AddChild(now);
            row.AddChild(Ui.Spacer());
            row.AddChild(StepButton("−", () => Step(s, -1), "Take a point out (Shift: 5)"));
            var value = Ui.Label("0", "ValueLabel", HorizontalAlignment.Center);
            value.CustomMinimumSize = new Vector2(44, 0);
            _values[s] = value;
            row.AddChild(value);
            row.AddChild(StepButton("+", () => Step(s, +1), "Place a point from the pool (Shift: 5)"));
            v.AddChild(row);
        }
        v.AddChild(Wrap("Points spent per stat. Hover a stat to see what it becomes in each world.", "DimLabel"));
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        card.RemoveChild(v);
        v.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(v);
        card.AddChild(scroll);
        return card;
    }

    /// <summary>Header right: Reset and Apply, with the hint or the result under them.</summary>
    Control Actions()
    {
        var v = Ui.VBox(6);
        v.CustomMinimumSize = new Vector2(440, 0);
        var row = Ui.HBox(8);
        row.Alignment = BoxContainer.AlignmentMode.End;
        _reset = new Button { Text = "Reset", MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "Put every point back where it is now" };
        _reset.Pressed += () => { _to = _from; _statusSet = false; Rebuild(); };
        row.AddChild(_reset);
        _apply = new Button { Text = "Apply respec", ThemeTypeVariation = "PrimaryButton", MouseDefaultCursorShape = CursorShape.PointingHand,
            TooltipText = "Save these points to your character. Every world gets them on its next Travel." };
        _apply.Pressed += Apply;
        row.AddChild(_apply);
        v.AddChild(row);
        _status = Wrap("", "BodyLabel");
        _status.HorizontalAlignment = HorizontalAlignment.Right;
        v.AddChild(_status);
        return v;
    }

    Button StepButton(string text, Action act, string tip)
    {
        var b = new Button { Text = text, CustomMinimumSize = new Vector2(34, 30), MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = tip };
        b.Pressed += act;
        _steps.Add(b);
        return b;
    }

    // ---------------------------------------------------------------- actions

    void Reload()
    {
        if (_service == null) return;
        var diagSw = System.Diagnostics.Stopwatch.StartNew(); // DIAGNOSTIC
        var state = _service.Load();
        PerfProbe.Note("diag respec Load", diagSw.Elapsed.TotalMilliseconds); // DIAGNOSTIC
        bool same = _master != null && state.Master != null && state.Master.Revision == _master.Revision && state.Master.LauncherPoints.Equals(_from);
        _master = state.Master;
        _blocked = state.Blocked;
        _missing.Text = state.Missing ?? "";
        _missing.Visible = state.Missing != null;
        _body.Visible = state.Master != null;
        if (_master != null)
        {
            _from = _master.LauncherPoints;
            if (!same) _to = _from;   // keep a respec in progress while the character has not changed
        }
        Rebuild();
    }

    void Step(LauncherStat stat, int delta)
    {
        if (_master == null) return;
        if (Input.IsKeyPressed(Key.Shift)) delta *= 5;
        int pool = _from.Total - _to.Total;
        if (delta > 0) delta = Math.Min(delta, pool);
        int v = Math.Clamp(_to[stat] + delta, 0, LauncherPoints.MaxPerStat);
        if (v == _to[stat]) return;
        _to = _to.With(stat, v);
        _statusSet = false;
        Rebuild();
    }

    void Apply()
    {
        if (_service == null || _master == null) return;
        var (ok, message) = _service.Apply(_from, _master.Revision, _to);
        Reload();
        _statusSet = true;
        _status.Text = message;
        _status.AddThemeColorOverride("font_color", ok ? LauncherTheme.Accent : LauncherTheme.Danger);
    }

    // ---------------------------------------------------------------- view

    void Rebuild()
    {
        if (_worlds == null) return;
        foreach (var child in _worlds.GetChildren()) child.QueueFree();
        if (_master == null)
        {
            _who.Text = "";
            _apply.Disabled = _reset.Disabled = true;
            // Nothing to respec: no dead buttons beside the note.
            _apply.Visible = _reset.Visible = false;
            return;
        }
        _apply.Visible = _reset.Visible = true;
        int pool = _from.Total - _to.Total;
        _who.Text = $"{_master.Name}: level {_from.Level}, {_from.Total} launcher points to spread over ten stats.";
        foreach (var (s, label) in _values)
        {
            int p = _to[s], now = _from[s];
            label.Text = p.ToString();
            label.AddThemeColorOverride("font_color", p > now ? LauncherTheme.Accent : p < now ? LauncherTheme.Danger : LauncherTheme.Text);
            _nows[s].Text = p != now ? $"was {now}" : "";
        }
        _pool.Text = pool > 0 ? $"{pool} point{(pool == 1 ? "" : "s")} to place" : $"Level {_to.Level}: every point placed";
        _pool.AddThemeColorOverride("font_color", pool > 0 ? LauncherTheme.Accent : LauncherTheme.Text);

        var plan = Respec.Preview(_master, _to);
        foreach (var g in plan.Games) _worlds.AddChild(WorldCard(g));

        _apply.Disabled = !plan.Changed || !plan.Ok || _blocked != null;
        _reset.Disabled = !plan.Changed;
        if (!_statusSet)
        {
            string hint = _blocked
                ?? (pool > 0 ? $"Place the last {pool} point{(pool == 1 ? "" : "s")} to apply." : null)
                ?? plan.Problems.FirstOrDefault()
                ?? (plan.Changed ? $"Ready: {Respec.Describe(plan.From, plan.To)}." : "Take points out of a stat with −, then place them with +.");
            _status.Text = hint;
            _status.AddThemeColorOverride("font_color", _blocked != null || plan.Problems.Count > 0 && pool == 0 ? LauncherTheme.Danger : LauncherTheme.TextDim);
        }
    }

    Control WorldCard(RespecGame r)
    {
        var style = WorldStyle.For(r.Game);
        var card = new PanelContainer { ThemeTypeVariation = "Card", SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(250, 0) };
        var v = Ui.VBox(4);
        card.AddChild(v);
        v.AddChild(Ui.Label(style.Title, "Caption"));
        v.AddChild(Ui.Label(style.Realm, "HeaderMedium"));
        int sl0 = r.Before.SoulLevel, sl1 = r.After.SoulLevel;
        var sl = Ui.Label(sl0 == sl1 ? $"SOUL LEVEL {sl1}" : $"SOUL LEVEL {sl0} → {sl1}", "Caption");
        if (sl0 != sl1) sl.AddThemeColorOverride("font_color", LauncherTheme.Danger);
        v.AddChild(sl);
        v.AddChild(Wrap(r.Linked ? $"Your {r.Baseline.ClassName} there" : "Not visited yet (starts as Deprived)", "DimLabel"));

        var grid = new GridContainer { Columns = 4 };
        grid.AddThemeConstantOverride("h_separation", 14);
        var names = StatTranslator.StatNames(r.Game);
        for (int i = 0; i < names.Count; i++)
        {
            int a = r.Before.Stats[i], b = r.After.Stats[i];
            var name = Ui.Label(names[i], "ValueLabel");
            name.TooltipText = $"From launcher {LauncherPoints.NameOf(StatTranslator.HomeOf(r.Game, names[i]))}";
            name.MouseFilter = MouseFilterEnum.Pass;
            grid.AddChild(name);
            grid.AddChild(Ui.Label(a.ToString(), "DimLabel", HorizontalAlignment.Right));
            grid.AddChild(Ui.Label(a == b ? "" : "→", "DimLabel"));
            var after = Ui.Label(a == b ? "" : b.ToString(), "ValueLabel", HorizontalAlignment.Right);
            after.AddThemeColorOverride("font_color", b > a ? LauncherTheme.Accent : LauncherTheme.Danger);
            grid.AddChild(after);
        }
        v.AddChild(grid);
        v.AddChild(Wrap(GuestNote(r.Game), "DimLabel"));
        foreach (var w in r.After.Warnings)
            if (w != StatTranslator.DesignWarning && w != StatTranslator.DsrDataWarning && !w.Contains("overflow chain", StringComparison.Ordinal))
                v.AddChild(Wrap(w, "DimLabel"));
        return card;
    }

    /// <summary>Where the launcher stats this world lacks go (StatTranslator's guest routes, docs/stat-equivalence.md 2.2).</summary>
    static string GuestNote(Game g) => g switch
    {
        Game.Ds3 => "DS3 has no Adaptability: launcher ADP goes half to VIT, half to END (END up to 40).",
        Game.Ds2 => "DS2 has no Luck: launcher LCK goes half to ADP, half to DEX (DEX up to 40). Launcher ADP is DS2's own Adaptability.",
        _ => "DSR has no equip-load stat or Adaptability: launcher VIT and ADP go half to END, half to RES (RES up to 15). Launcher VGR becomes DSR VIT (HP) and LCK becomes RES.",
    };

    static string RoutesOf(LauncherStat s)
    {
        var parts = new List<string>();
        foreach (var g in Worlds)
        {
            var homes = StatTranslator.StatNames(g).Where(n => StatTranslator.HomeOf(g, n) == s).ToList();
            bool guest = StatTranslator.GuestStats(g).Contains(s);
            string gs = g switch { Game.Ds3 => "DS3", Game.Ds2 => "DS2", _ => "DSR" };
            parts.Add($"{gs}: " + (homes.Count > 0 ? string.Join("/", homes) : guest ? "split between two stats" : "—"));
        }
        return string.Join("\n", parts);
    }

    static Label Wrap(string text, string variation)
    {
        var l = Ui.Label(text, variation);
        l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        l.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return l;
    }

    // ---------------------------------------------------------------- pad

    public void AddPadHints(PadHints hints, Control? focus)
    {
        if (!_apply.Disabled) hints.Add(PadButton.X, "Apply respec");
        if (!_reset.Disabled) hints.Add(PadButton.Y, "Reset");
    }

    public bool PadAction(PadButton button)
    {
        switch (button)
        {
            case PadButton.X when !_apply.Disabled:
                Apply();
                return true;
            case PadButton.Y when !_reset.Disabled:
                _reset.EmitSignal(BaseButton.SignalName.Pressed);
                return true;
        }
        return false;
    }
}
