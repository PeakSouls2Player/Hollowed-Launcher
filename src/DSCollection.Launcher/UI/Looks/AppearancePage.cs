using DSCollection.Core.Games.Looks;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Looks;
using DSCollection.Launcher.Model.Saves;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;
using Look = DSCollection.Launcher.Model.Models.Appearance;
using Part = DSCollection.Core.Games.Looks.Ds3Look.Part;

namespace DSCollection.Launcher.UI.Looks;

/// <summary>
/// Character &gt; Appearance: how the character looks in each world. Stats, items and progress are shared; the look is
/// not. Each world keeps its own face, hair, colours and body in its own save (the save writers never touch them), so
/// this page edits one world at a time and writes only that world's look, after a backup, while the game is closed.
/// DS3 is previewed live on the stage (its face is built from parts the launcher draws). DS1 and DS2 make faces with
/// FaceGen, which the launcher does not draw: their choices are the games' own creator presets, seen in game.
/// Pad: up/down move, left/right change, A steps forward, X undoes, Y changes world, the Save button seals the look.
/// </summary>
public partial class AppearancePage : Control, IPadPage, IPadHints, IPadActions
{
    static readonly Game[] Worlds = [Game.Ds3, Game.Ds2, Game.Dsr];

    readonly Roster _roster;
    readonly LauncherSettings _settings;
    readonly LookService _service;
    LookCatalog _catalog = LookCatalog.Empty;

    Game _world = Game.Ds3;
    GameLook? _saved, _edit;
    LoadedCharacter? _character;
    Look? _savedRender;
    int _generation;
    bool _busy;

    CharacterView _stage = null!;
    VBoxContainer _rows = null!;
    Label _who = null!, _title = null!, _note = null!, _status = null!;
    Button _save = null!, _undo = null!;
    readonly Dictionary<Game, Button> _tabs = new();
    readonly List<LookStepper> _steppers = [];
    SceneTreeTimer? _previewTimer;

    public AppearancePage(Roster roster, LauncherSettings settings)
    {
        _roster = roster;
        _settings = settings;
        _service = new LookService(LauncherSettings.DefaultDirectory);
    }

    public AppearancePage() : this(null!, null!) { }

    /// <summary>Asked when the page saved a look, so the other pages read the save again.</summary>
    public event Action? Saved;

    public bool ReduceMotion { set => LookStepper.ReduceMotion = value; }

    public Control? PadFocus => _steppers.FirstOrDefault(s => s.IsVisibleInTree()) ?? (_save.Disabled ? null : _save);

    // ---------------------------------------------------------------------------------------------------- layout

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var split = Ui.HBox(0);
        split.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(split);

        // Left: the stage, the character turning under a neutral studio light.
        var stageHost = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Pass };
        stageHost.SizeFlagsStretchRatio = 1.1f;
        // Studio light: skin, hair and eye colours are being chosen here, so they must read true, not under the fire's orange.
        _stage = new CharacterView { Showcase = true, Studio = true };
        _stage.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        stageHost.AddChild(_stage);
        split.AddChild(stageHost);

        // Right: the world tabs, then the lines of the look, then Save.
        var right = Ui.VBox(10);
        right.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        right.SizeFlagsStretchRatio = 0.9f;
        split.AddChild(Ui.Margin(right, 24, 34, 84, 26));

        right.AddChild(Ui.Label("APPEARANCE", "Caption"));
        _title = Ui.Label("Your look in each world", "TitleLabel");
        right.AddChild(_title);
        _who = Wrap("Stats, items and progress travel with you. Your face does not: each world keeps its own.", "ItalicLabel");
        right.AddChild(_who);

        var tabs = Ui.HBox(8);
        foreach (var g in Worlds)
        {
            var b = new Button
            {
                Text = WorldStyle.For(g).Title, ToggleMode = true, FocusMode = FocusModeEnum.None,
                MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = $"{WorldStyle.For(g).Title}'s look",
            };
            b.Pressed += () => ShowWorld(g);
            _tabs[g] = b;
            tabs.AddChild(b);
        }
        tabs.AddChild(Ui.Spacer());
        tabs.AddChild(new PadGlyph { Button = PadButton.Y, SizeFlagsVertical = SizeFlags.ShrinkCenter });
        right.AddChild(tabs);
        right.AddChild(Ui.Rule(0));

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _rows = Ui.VBox(6);
        _rows.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(_rows);
        right.AddChild(scroll);

        _note = Wrap("", "DimLabel");
        right.AddChild(_note);

        var actions = Ui.HBox(10);
        actions.Alignment = BoxContainer.AlignmentMode.End;
        _status = Wrap("", "BodyLabel");
        actions.AddChild(_status);
        _undo = new Button { Text = "Undo changes", MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = "Back to the look in the save" };
        _undo.Pressed += Undo;
        actions.AddChild(_undo);
        _save = new Button { Text = "Save appearance", ThemeTypeVariation = "PrimaryButton", MouseDefaultCursorShape = CursorShape.PointingHand,
            TooltipText = "Write this look into the world's save (a backup is kept on the Saves page)" };
        _save.Pressed += Save;
        actions.AddChild(_save);
        right.AddChild(actions);

        // DSC_LOOK_WORLD=ds2|dsr|ds3 opens that world (screenshots, like DSC_PAGE).
        if (System.Environment.GetEnvironmentVariable("DSC_LOOK_WORLD") is { Length: > 0 } w)
            foreach (var g in Worlds) if (g.ToString().Equals(w, StringComparison.OrdinalIgnoreCase)) _world = g;

        _ = Task.Run(LoadCatalog).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully) Callable.From(() => { if (IsInstanceValid(this)) { _catalog = t.Result; Rebuild(); } }).CallDeferred();
        });
        if (_roster != null) _roster.Changed += Reload;
        VisibilityChanged += () => { if (!IsVisibleInTree()) DropPreview(); else if (_character != null) Preview(); };
        Reload();
    }

    public override void _ExitTree()
    {
        if (_roster != null) _roster.Changed -= Reload;
        DropPreview();
    }

    LookCatalog LoadCatalog()
    {
        try
        {
            string dsrParams = Path.Combine(_settings.InstallDirOf(Game.Dsr), "param", "GameParam", "GameParam.parambnd.dcx");
            return LookCatalog.Load(_settings.ResolveDs3Regulation(), DataFiles.FindUp(Path.Combine("data", "ref", "paramdefs", "DS3")), dsrParams);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { return LookCatalog.Empty; }
    }

    // ---------------------------------------------------------------------------------------------------- reading

    void ShowWorld(Game game)
    {
        if (_busy) { PaintTabs(); return; }
        DropPreview();
        _world = game;
        Reload();
    }

    void Reload()
    {
        PaintTabs();
        int gen = ++_generation;
        var ch = _roster?.Of(_world);
        _character = ch;
        _stage.SetPresentation(_world);
        // The world's own stage light (as on the Character page), not its glow colour: that washed the whole figure orange.
        _stage.ApplyMood(Mood.For(_world), 0.6f);
        if (ch == null)
        {
            _saved = _edit = null;
            _who.Text = _roster is { Loaded: false } ? "Reading the saves…" : $"No {WorldStyle.For(_world).Title} character yet. Travel there once and the launcher makes it.";
            Rebuild();
            _stage.ShowMannequin("");
            return;
        }
        _who.Text = $"{ch.Character.Name} in {WorldStyle.For(_world).Title}. Stats, items and progress travel with you; this look stays in this world.";
        _status.Text = "";
        _savedRender = Look.Of(ch.Character);
        _ = Task.Run(() => LookService.Read(_world, ch.SavePath, ch.Character.Slot)).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully) return;
            Callable.From(() =>
            {
                if (gen != _generation || !IsInstanceValid(this)) return;
                _saved = t.Result;
                _edit = t.Result?.Copy();
                Rebuild();
                Preview();
            }).CallDeferred();
        });
    }

    void PaintTabs()
    {
        foreach (var (g, b) in _tabs)
        {
            b.SetPressedNoSignal(g == _world);
            b.AddThemeColorOverride("font_color", g == _world ? WorldStyle.For(g).Glow.Lerp(LauncherTheme.Bone, 0.4f) : LauncherTheme.TextDim);
        }
    }

    // ---------------------------------------------------------------------------------------------------- the lines

    void Rebuild()
    {
        if (_rows == null) return;
        _rows.QueueFreeChildren();
        _steppers.Clear();
        _note.Text = "";
        if (_edit == null)
        {
            if (_character != null) _rows.AddChild(Wrap($"This {WorldStyle.For(_world).Title} save's look could not be read as the launcher knows it, so it is left alone here. Change it in the game.", "ItalicLabel"));
            PaintActions();
            return;
        }
        if (_edit.Ds3 is { } d3) Ds3Lines(d3);
        else if (_edit.Dsr is { } d1) DsrLines(d1);
        else if (_edit.Ds2 is { } d2) Ds2Lines(d2);
        var accent = LauncherTheme.Accent.Lerp(WorldStyle.For(_world).Glow, 0.35f);
        foreach (var s in _steppers) s.Accent = accent;
        PaintActions();
    }

    LookStepper Line(string name, IReadOnlyList<LookStepper.Choice> choices, int index, Action<int> changed, string? hint = null)
    {
        var s = new LookStepper(name, hint);
        s.Set(choices, index);
        s.Changed += i => { changed(i); Edited(); };
        _rows.AddChild(s);
        _steppers.Add(s);
        return s;
    }

    void Section(string title)
    {
        var l = Ui.Label(title, "Caption");
        l.AddThemeColorOverride("font_color", LauncherTheme.AccentDim);
        _rows.AddChild(Ui.Margin(l, 2, _rows.GetChildCount() == 0 ? 0 : 12, 0, 2));
    }

    static LookStepper.Choice C(string label) => new(label);
    static Color ToColor(LookColor c) => new(c.Rf, c.Gf, c.Bf);

    /// <summary>A swatch line: the save's own colour first when it is none of the swatches, then the swatches.</summary>
    void ColorLine(string name, LookColor current, IReadOnlyList<LookSwatch> swatches, Action<LookColor> set, string? hint = null)
    {
        var list = swatches.ToList();
        int at = list.FindIndex(s => s.Color == current);
        if (at < 0) { list.Insert(0, new LookSwatch("Your own", current)); at = 0; }
        Line(name, list.Select(s => new LookStepper.Choice(s.Name, ToColor(s.Color))).ToList(), at, i => set(list[i].Color), hint);
    }

    /// <summary>A list line: "Your own" first when the save holds a value the list lacks (kept as it is).</summary>
    void ListLine(string name, IReadOnlyList<int> values, Func<int, string> label, int current, Action<int> set, string? hint = null)
    {
        var list = values.ToList();
        if (!list.Contains(current)) list.Insert(0, current);
        Line(name, list.Select(v => C(values.Contains(v) ? label(v) : "Your own")).ToList(), list.IndexOf(current), i => set(list[i]), hint);
    }

    void Ds3Lines(Ds3Look l)
    {
        Section("BODY");
        Line("Body type", [C("Type A"), C("Type B")], l.BodyType == Ds3Look.TypeA ? 0 : 1, i =>
        {
            int t = l.MatchTemplate(_catalog.Ds3Templates(l.BodyType));
            l.BodyType = i == 0 ? (byte)Ds3Look.TypeA : (byte)Ds3Look.TypeB;
            // The same origin's face for the other build, as the creator does.
            if (t >= 0 && _catalog.Ds3Templates(l.BodyType) is { Count: > 0 } rows) l.ApplyTemplate(rows[t]);
            Callable.From(Rebuild).CallDeferred();
        });
        var templates = _catalog.Ds3Templates(l.BodyType);
        if (templates.Count > 0)
        {
            int t = l.MatchTemplate(templates);
            var names = LookCatalog.Ds3TemplateNames.Select(C).ToList();
            if (t < 0) names.Insert(0, C("Your own face"));
            Line("Face", names, t < 0 ? 0 : t, i =>
            {
                int pick = t < 0 ? i - 1 : i;
                if (pick >= 0) l.ApplyTemplate(templates[pick]);
                Callable.From(Rebuild).CallDeferred();
            }, "The creator's origins; your own sculpt stays until you pick one");
        }
        ColorLine("Skin", l.ColorOf(Part.Face), LookCatalog.Skin, c => l.SetColor(Part.Face, c));

        Section("HAIR");
        ListLine("Hairstyle", LookCatalog.Ds3Hair, v => v == 0 ? "None" : $"Style {Array.IndexOf(LookCatalog.Ds3Hair, v)}", l[Part.Hair], v => l[Part.Hair] = v);
        ColorLine("Hair color", l.ColorOf(Part.Hair), LookCatalog.Hair, c =>
        {
            // Brows and beard follow the hair unless they were set apart.
            bool browFollows = l.ColorOf(Part.Brow) == l.ColorOf(Part.Hair), beardFollows = l.ColorOf(Part.Beard) == l.ColorOf(Part.Hair);
            l.SetColor(Part.Hair, c);
            if (browFollows) l.SetColor(Part.Brow, c);
            if (beardFollows) l.SetColor(Part.Beard, c);
        });
        ListLine("Eyebrows", LookCatalog.Ds3Brows, v => v == 0 ? "None" : $"Style {v}", l[Part.Brow], v => l[Part.Brow] = v);
        if (l.BodyType == Ds3Look.TypeA)
            ListLine("Beard", LookCatalog.Ds3Beards, v => v == 0 ? "None" : $"Style {v}", l[Part.Beard], v => l[Part.Beard] = v);

        Section("EYES");
        ColorLine("Eye color", l.ColorOf(Part.EyeL), LookCatalog.Eyes, c => { l.SetColor(Part.EyeL, c); l.SetColor(Part.EyeR, c); });
        _note.Text = "Shown live. Fine sculpting (nose, jaw, cheeks) stays as you made it in the game.";
    }

    void DsrLines(DsrLook l)
    {
        var templates = _catalog.DsrTemplates(l.IsMale);
        Section("BODY");
        Line("Gender", [C("Male"), C("Female")], l.IsMale ? 0 : 1, i =>
        {
            int t = l.MatchTemplate(_catalog.DsrTemplates(l.IsMale));
            l.SetSex(i == 0 ? (byte)DsrLook.Male : (byte)DsrLook.Female);
            if (_catalog.DsrTemplates(l.IsMale) is { Count: > 0 } rows) l.ApplyTemplate(rows[t < 0 ? 0 : t]);
            Callable.From(Rebuild).CallDeferred();
        });
        Line("Physique", LookCatalog.DsrBuilds.Select(C).ToList(), l.Build < LookCatalog.DsrBuilds.Length ? l.Build : 0, i => l.Build = (byte)i);
        if (templates.Count > 0)
        {
            int t = l.MatchTemplate(templates);
            var names = (l.IsMale ? LookCatalog.DsrMaleFaces : LookCatalog.DsrFemaleFaces).Select(C).ToList();
            if (t < 0) names.Insert(0, C("Your own face"));
            Line("Face", names, t < 0 ? 0 : t, i =>
            {
                int pick = t < 0 ? i - 1 : i;
                if (pick >= 0) l.ApplyTemplate(templates[pick]);
                Callable.From(Rebuild).CallDeferred();
            }, "Dark Souls' face types, with their skin");
        }
        Section("HAIR");
        var hairNames = l.IsMale ? LookCatalog.DsrMaleHair : LookCatalog.DsrFemaleHair;
        int hi = DsrLook.HairIndex(l.Sex, l.Hair);
        Line("Hairstyle", hairNames.Select(C).ToList(), hi < 0 ? 0 : hi, i => l.Hair = DsrLook.HairFor(l.Sex, i));
        ColorLine("Hair color", l.HairTint, LookCatalog.Hair, c => l.HairTint = c);
        Section("EYES");
        ColorLine("Eye color", l.EyeTint, LookCatalog.Eyes, c => l.EyeTint = c);
        _note.Text = "Dark Souls draws its faces with FaceGen, which the launcher can't show: you'll see this look in the game.";
    }

    void Ds2Lines(Ds2Look l)
    {
        Section("BODY");
        Line("Gender", [C("Male"), C("Female")], l.IsMale ? 0 : 1, i => { l.SetMale(i == 0); Callable.From(Rebuild).CallDeferred(); });
        int buildBase = l.IsMale ? 0 : 20;
        ListLine("Build", Enumerable.Range(buildBase, 8).ToArray(), v => $"Build {v - buildBase + 1}", l.Build, v => l.Build = v);
        Section("HAIR");
        var hairs = Ds2Look.HairsFor(l.IsMale);
        ListLine("Hairstyle", hairs, v => $"Style {Array.IndexOf(hairs, v) + 1}", l.Hair, v => l.Hair = v);
        ColorLine("Hair color", l.HairTint, LookCatalog.Hair, c =>
        {
            bool browFollows = l.BrowTint == l.HairTint, beardFollows = l.BeardTint == l.HairTint;
            l.HairTint = c;
            if (browFollows) l.BrowTint = c;
            if (beardFollows) l.BeardTint = c;
        });
        ListLine("Eyebrows", LookCatalog.Ds2Brows, v => $"Style {v + 1}", l.Brow, v => l.Brow = v);
        if (l.IsMale) ListLine("Beard", LookCatalog.Ds2Beards, v => v == Ds2Look.NoBeard ? "None" : $"Style {v + 1}", l.Beard, v => l.Beard = v);
        Section("EYES");
        ColorLine("Eye color", l.EyeTint, LookCatalog.Eyes, c => l.EyeTint = c);
        _note.Text = "Dark Souls II draws its faces with FaceGen, which the launcher can't show: you'll see this look in the game. Your face's sculpt is kept.";
    }

    // ---------------------------------------------------------------------------------------------------- editing

    bool Dirty => _edit != null && _saved != null && !_edit.SameAs(_saved);

    void Edited()
    {
        _status.Text = "";
        PaintActions();
        if (_world != Game.Ds3) return;
        // Coalesce quick steps into one rebuild of the model.
        _previewTimer = GetTree().CreateTimer(0.18);
        var mine = _previewTimer;
        mine.Timeout += () => { if (mine == _previewTimer && IsInstanceValid(this)) Preview(); };
    }

    void PaintActions()
    {
        if (_save == null) return;
        _save.Disabled = _busy || !Dirty;
        _undo.Disabled = _busy || !Dirty;
        _save.Text = _busy ? "Saving…" : "Save appearance";
    }

    /// <summary>Shows the edited look on the stage (DS3's parts), or the saved character as it is (DS1, DS2).</summary>
    void Preview()
    {
        if (_character == null || !IsVisibleInTree()) return;
        if (_edit?.Ds3 is { } d3) Look.Preview(_character.Character, Look.FromDs3Look(d3), _savedRender);
        _stage.ShowCharacter(_character);
    }

    /// <summary>Puts the saved look back on the character, so other pages never show an unsaved one.</summary>
    void DropPreview()
    {
        if (_character != null && _world == Game.Ds3) Look.Preview(_character.Character, null, _savedRender);
    }

    void Undo()
    {
        if (_saved == null) return;
        _edit = _saved.Copy();
        _status.Text = "";
        Rebuild();
        Preview();
        PadFocus?.GrabFocus();
    }

    void Save()
    {
        if (_edit == null || !Dirty || _busy) return;
        var look = _edit.Copy();
        var world = _world;
        _busy = true;
        PaintActions();
        _status.Text = "";
        _ = Task.Run(() => _service.Save(look)).ContinueWith(t =>
        {
            Callable.From(() =>
            {
                if (!IsInstanceValid(this)) return;
                _busy = false;
                var r = t.IsCompletedSuccessfully ? t.Result : new LookSaveOutcome(false, "Saving failed: " + t.Exception?.GetBaseException().Message, null, []);
                _status.Text = r.Ok ? $"Saved. {WorldStyle.For(world).Title} will show it on your next visit." : r.Message;
                _status.AddThemeColorOverride("font_color", r.Ok ? LauncherTheme.Accent : LauncherTheme.Danger);
                if (r.Ok && world == _world)
                {
                    _saved = look.Copy();
                    if (look.Ds3 is { } d3) _savedRender = Look.FromDs3Look(d3);
                    Saved?.Invoke();
                }
                PaintActions();
            }).CallDeferred();
        });
    }

    // ---------------------------------------------------------------------------------------------------- pad

    public void AddPadHints(PadHints hints, Control? focus)
    {
        if (focus is LookStepper) { hints.Add(PadButton.DPadH, "Change"); hints.Add(PadButton.A, "Next"); }
        if (Dirty) hints.Add(PadButton.X, "Undo changes");
        hints.Add(PadButton.Y, "World");
    }

    public bool PadAction(PadButton button)
    {
        if (button == PadButton.X && Dirty) { Undo(); return true; }
        if (button == PadButton.Y)
        {
            ShowWorld(Worlds[(Array.IndexOf(Worlds, _world) + 1) % Worlds.Length]);
            Callable.From(() => PadFocus?.GrabFocus()).CallDeferred();
            return true;
        }
        return false;
    }

    static Label Wrap(string text, string variation)
    {
        var l = Ui.Label(text, variation);
        l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        l.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return l;
    }
}
