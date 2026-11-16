using DSCollection.Core.Games.Looks;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Looks;
using DSCollection.Launcher.Model.Saves;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;
using Look = DSCollection.Launcher.Model.Models.Appearance;
using Rgb = DSCollection.Launcher.Model.Models.Rgb;
using Part = DSCollection.Core.Games.Looks.Ds3Look.Part;

namespace DSCollection.Launcher.UI.Looks;

/// <summary>
/// Character &gt; Appearance: how the character looks in each world. Stats, items and progress are shared; the look is
/// not. Each world keeps its own face, hair, colours and body in its own save (the save writers never touch them), so
/// this page edits one world at a time and writes only that world's look, after a backup, while the game is closed.
/// All three games build faces with FaceGen on one shared model. DS3 is previewed exactly; DS1 and DS2 are drawn in DS3's
/// parts with their own face shape and skin (their FaceGen coefficients) and the nearest hair, brows and beard.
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
    Label _who = null!, _title = null!, _status = null!;
    string _noteText = "";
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

    /// <summary>"New character": the owner opens the launcher's character creator.</summary>
    public event Action? NewCharacterRequested;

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
        _stage = new CharacterView { Showcase = true, Studio = true, StudioWhite = CharacterStudioWhite };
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
        var fresh = new Button { Text = "New character", FocusMode = FocusModeEnum.None, MouseDefaultCursorShape = CursorShape.PointingHand,
            TooltipText = "Make a new shared hero in the launcher (the current one is archived)" };
        fresh.Pressed += () => NewCharacterRequested?.Invoke();
        tabs.AddChild(fresh);
        right.AddChild(tabs);
        right.AddChild(Ui.Rule(0));

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _rows = Ui.VBox(6);
        _rows.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(_rows);
        right.AddChild(scroll);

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
            if (t.IsCompletedSuccessfully) Callable.From(() => { if (IsInstanceValid(this)) { _catalog = t.Result; ApplyDevLook(_edit); Rebuild(); if (_edit != null) Preview(); } }).CallDeferred();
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
        // Each world as that game draws it where the launcher can build that game's own head with the save's face: DSR on
        // DSR's body and FaceGen head, wearing DSR's own parts with DSR's hiding flags. On DS3's parts DSR's hood was
        // fitted over DS3's larger face, which poked through it (Michael: "the mask is in bros face"). DS2 has no DS2
        // head with the save's face yet, so DS2 is drawn in DS3's parts.
        _stage.SetPresentation(_world == Game.Dsr ? Game.Dsr : Game.Ds3);
        // No caption over the figure (it sat on the legs): the footnote under the lines says what the stage shows.
        _stage.Caption = "";
        // The world's own stage light (as on the Character page), not its glow colour: that washed the whole figure orange.
        _stage.ApplyMood(Mood.For(_world), 0.6f);
        if (ch == null)
        {
            _saved = _edit = null;
            _who.Text = _roster is { Loaded: false } ? "Reading the saves…" : $"No {WorldStyle.For(_world).Title} character yet. Travel there once and the launcher makes it.";
            Rebuild();
            _stage.ShowMannequin("");
            _save.Visible = _undo.Visible = false;
            return;
        }
        _save.Visible = _undo.Visible = true;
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
                ApplyDevLook(_edit);
                Rebuild();
                Preview();
            }).CallDeferred();
        });
    }

    /// <summary>
    /// Screenshot runs: DSC_LOOK_TEMPLATE=n picks origin n (0-9) of the world's creator, DSC_LOOK_SKIN=name a skin swatch
    /// (DS3), as if chosen on the page.
    /// </summary>
    void ApplyDevLook(GameLook? look)
    {
        if (look == null || !DevHooks.Enabled) return;
        if (int.TryParse(System.Environment.GetEnvironmentVariable("DSC_LOOK_TEMPLATE"), out int t))
        {
            if (look.Ds3 is { } d3 && _catalog.Ds3Templates(d3.BodyType) is { Count: > 0 } rows) d3.ApplyTemplate(rows[Math.Clamp(t, 0, rows.Count - 1)]);
            else if (look.Dsr is { } d1 && _catalog.DsrTemplates(d1.IsMale) is { Count: > 0 } dsr) d1.ApplyTemplate(dsr[Math.Clamp(t, 0, dsr.Count - 1)]);
        }
        if (System.Environment.GetEnvironmentVariable("DSC_LOOK_SKIN") is { Length: > 0 } skin && look.Ds3 is { } s3
            && LookCatalog.Skin.FirstOrDefault(s => s.Name.Equals(skin, StringComparison.OrdinalIgnoreCase)) is { } swatch)
            s3.SetColor(Part.Face, swatch.Color);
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
        _noteText = "";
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
        // The footnote follows the last line (not pinned to the bottom), so it never crowds a row or floats in a gap.
        if (_noteText.Length > 0) _rows.AddChild(Ui.Margin(Wrap(_noteText, "DimLabel"), 2, 16, 0, 4));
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
        if (at < 0)
        {
            // The save's own shade (the game's creator mixes freely): named after the nearest swatch.
            var near = swatches.Count == 0 ? null : swatches.MinBy(s => Distance(s.Color, current));
            list.Insert(0, new LookSwatch(near == null ? "As saved" : $"{near.Name} (as saved)", current));
            at = 0;
        }
        Line(name, list.Select(s => new LookStepper.Choice(s.Name, ToColor(s.Color))).ToList(), at, i => set(list[i].Color), hint);
    }

    static int Distance(LookColor a, LookColor b) => (a.R - b.R) * (a.R - b.R) + (a.G - b.G) * (a.G - b.G) + (a.B - b.B) * (a.B - b.B);

    /// <summary>A list line: "As saved" first when the save holds a value the list lacks (kept as it is).</summary>
    void ListLine(string name, IReadOnlyList<int> values, Func<int, string> label, int current, Action<int> set, string? hint = null)
    {
        var list = values.ToList();
        if (!list.Contains(current)) list.Insert(0, current);
        Line(name, list.Select(v => C(values.Contains(v) ? label(v) : "As saved")).ToList(), list.IndexOf(current), i => set(list[i]), hint);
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
            }, "Origins from the creator");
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
        _noteText = "Shown living, as the creator shows you. Fine sculpting (nose, jaw, cheeks) stays as you made it in the game.";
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
            }, "Face types, with their skin");
        }
        Section("HAIR");
        var hairNames = l.IsMale ? LookCatalog.DsrMaleHair : LookCatalog.DsrFemaleHair;
        int hi = DsrLook.HairIndex(l.Sex, l.Hair);
        var hairChoices = hairNames.Select(C).ToList();
        if (hi < 0) hairChoices.Insert(0, C("As saved"));
        int savedHair = l.Hair;
        Line("Hairstyle", hairChoices, hi < 0 ? 0 : hi, i => l.Hair = hi < 0 ? (i == 0 ? savedHair : DsrLook.HairFor(l.Sex, i - 1)) : DsrLook.HairFor(l.Sex, i));
        ColorLine("Hair color", l.HairTint, LookCatalog.Hair, c => l.HairTint = c);
        Section("EYES");
        ColorLine("Eye color", l.EyeTint, LookCatalog.Eyes, c => l.EyeTint = c);
        _noteText = "Face shape and skin come from your Dark Souls face. Hair is the closest match in Dark Souls III's parts.";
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
        _noteText = "Face shape and skin come from your Dark Souls II face. Hair, brows and beard are the closest match in Dark Souls III's parts.";
    }

    // ---------------------------------------------------------------------------------------------------- editing

    bool Dirty => _edit != null && _saved != null && !_edit.SameAs(_saved);

    void Edited()
    {
        _status.Text = "";
        PaintActions();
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

    /// <summary>Shows the edited look on the stage in DS3's parts: exactly for DS3, the nearest match for DS1 and DS2.</summary>
    void Preview()
    {
        if (_character == null || !IsVisibleInTree()) return;
        var look = _edit switch
        {
            { Ds3: { } d3 } => Look.FromDs3Look(d3),
            { Dsr: { } d1 } => Nearest(d1),
            { Ds2: { } d2 } => Nearest(d2),
            _ => null,
        };
        // DSC_LOOK_BALD=1 (screenshots of the face edge): no hair, in any world.
        if (look != null && DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_LOOK_BALD") == "1") look = look with { Hair = 0 };
        if (look != null) Look.Preview(_character.Character, look, _savedRender);
        // On DSR's own body the head, hairstyle and sex come from the DSR look itself.
        if (_edit?.Dsr is { } dsr) Look.PreviewDsr(_character.Character, dsr.Clone());
        // Living, as the games' creators show you: a Hollow's drained skin would hide the tone being picked.
        Render.Hollowing.ShowLiving(_character.Character, true);
        _stage.ShowCharacter(_character);
    }

    static Rgb ToRgb(LookColor c) => new(c.R, c.G, c.B);

    /// <summary>
    /// The character stages' studio light (here and the creator): neutral enough to judge a colour, but keeping some of the
    /// fire, as the games' own creators light a character, so a skin shows its living tone and not an ashen grey.
    /// </summary>
    internal static float CharacterStudioWhite => float.TryParse(System.Environment.GetEnvironmentVariable("DSC_CHAR_STUDIO_WHITE"), System.Globalization.CultureInfo.InvariantCulture, out var w) ? w : 0.3f; // DEBUGENV

    /// <summary>A DS3 hair for the n-th style of another game's list (0 = shaved): DS3's base styles in order.</summary>
    static int Ds3HairFor(int n, bool shavedFirst) => Look.Ds3HairFor(n, shavedFirst);

    /// <summary>FaceGen's texture model for skin tones (DS3's face.egt, the same model DSR and DS2 use), once the parts are loaded.</summary>
    static DSCollection.Launcher.Model.Models.FaceGenSkin? FaceSkin =>
        Render.CharacterAssets.Assembler is { IsCompletedSuccessfully: true } t ? t.Result?.FaceSkin : null;

    /// <summary>
    /// DSR's look in DS3's parts: sex, hairstyle by its place in the list, hair and eye colours, no beard; the face's own
    /// FaceGen shape and skin (DSR keeps FaceGen coefficients, which DS3's face parts take as they are).
    /// </summary>
    static Look Nearest(DsrLook l) => Look.FromDsr(l, FaceSkin);

    /// <summary>
    /// DS2's look in DS3's parts: sex, hairstyle and brows by their place, beard or none, the colours; the face's own FaceGen
    /// shape and skin (the appearance block keeps 50 geometry, 30 asymmetry and 50 texture coefficients from +0x10).
    /// </summary>
    Look Nearest(Ds2Look l)
    {
        int i = Math.Max(0, Array.IndexOf(Ds2Look.HairsFor(l.IsMale), l.Hair));
        var face = DSCollection.Launcher.Model.Models.FaceGenCoefficients.FromDs2(l.Data.AsSpan(Ds2Look.FaceGeometry, 50));
        var asym = DSCollection.Launcher.Model.Models.FaceGenCoefficients.FromDs2(l.Data.AsSpan(Ds2Look.FaceAsymmetry, 30));
        var tex = DSCollection.Launcher.Model.Models.FaceGenCoefficients.FromDs2(l.Data.AsSpan(Ds2Look.FaceTexture, 50));
        // Turned from DS2's own skin colour, not DS3's default (Appearance.Ds2Skin).
        var skin = FaceSkin?.Skin(tex, Look.Ds2Skin);
        return Look.Default with
        {
            Coefficients = face, AsymCoefficients = asym, TextureCoefficients = tex, Skin = skin ?? Look.Ds2Skin,
            Female = !l.IsMale, Hair = Ds3HairFor(i, shavedFirst: false),
            Brow = Math.Clamp(l.Brow + 1, 1, 16), Beard = !l.IsMale || l.Beard == Ds2Look.NoBeard ? 0 : 1 + l.Beard % 11,
            HairColor = ToRgb(l.HairTint), BrowColor = ToRgb(l.BrowTint), BeardColor = ToRgb(l.BeardTint),
            EyeLColor = ToRgb(l.EyeTint), EyeRColor = ToRgb(l.EyeTint),
        };
    }

    /// <summary>Puts the saved look back on the character, so other pages never show an unsaved one.</summary>
    void DropPreview()
    {
        if (_character == null) return;
        Look.Preview(_character.Character, null, _savedRender);
        Look.PreviewDsr(_character.Character, null);
        Render.Hollowing.ShowLiving(_character.Character, false);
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
