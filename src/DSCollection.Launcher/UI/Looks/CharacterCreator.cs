using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Looks;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Looks;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.Model.Saves;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;
using Look = DSCollection.Launcher.Model.Models.Appearance;
using Part = DSCollection.Core.Games.Looks.Ds3Look.Part;

namespace DSCollection.Launcher.UI.Looks;

/// <summary>
/// The launcher's character creator: the one shared character made here, not in DS3's own menu. Four steps on one card,
/// the hero turning on the stage beside it in the chosen class's gear: Name, Class (DS3's ten, with their stats and
/// gear), Look (body, face origin, skin, hair, brows, beard, eyes: the DS3 creator's own choices) and Seal. Sealing writes
/// a new slot of the Collection's DS3 save through <see cref="NewCharacterService"/> (backup first, every step proved and
/// re-read) and makes it the character; DS1 and DS2 copies follow on their first launch as always.
/// Controller first: up/down move, left/right change a line, A next, B back. DSC_PREVIEW_CREATOR=name|class|look|seal
/// opens it on that step for screenshots (nothing is written).
/// </summary>
public partial class CharacterCreator : Control
{
    enum Step { Name, Class, Look, Seal }
    static readonly Step[] Steps = [Step.Name, Step.Class, Step.Look, Step.Seal];

    /// <summary>The character was made: its name. The owner refreshes the roster and closes the creator.</summary>
    public event Action<string>? Created;
    /// <summary>Closed without making one.</summary>
    public event Action? Cancelled;

    public Func<NewCharacterService>? Service { get; set; }
    public LauncherSettings? Settings { get; set; }
    public bool ReduceMotion { get; set; }
    /// <summary>A character exists: sealing replaces it (it is archived first). Set by the owner before <see cref="Open"/>.</summary>
    public string? Replaces { get; set; }
    /// <summary>Screenshots: never writes.</summary>
    public bool PreviewOnly { get; set; }

    Step _step = Step.Name;
    string _name = "Ashen One";
    int _classId;
    Ds3Look? _look;
    IReadOnlyList<Ds3ClassStart> _classes = Ds3ClassStarts.FromTables();
    Core.Games.Ds3.Ds3WriterOptions? _writer;
    LookCatalog _catalog = LookCatalog.Empty;
    NewCharacterReadiness? _ready;
    bool _busy, _closing;
    string? _note;
    int _generation;
    GameCharacter? _previewChar;
    VBoxContainer _pinned = null!;
    VBoxContainer? _statsHost;

    CharacterView _stage = null!;
    Label _caption = null!, _title = null!, _lede = null!;
    VBoxContainer _body = null!;
    HBoxContainer _hints = null!;
    Button _back = null!, _next = null!;
    LineEdit? _nameEdit;
    readonly List<LookStepper> _steppers = [];

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;
        AddChild(new ColorRect { Color = new Color(0.012f, 0.01f, 0.008f, 1f), AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore });

        var split = Ui.HBox(0);
        split.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(split);

        var stageHost = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Pass };
        stageHost.SizeFlagsStretchRatio = 1.05f;
        _stage = new CharacterView { Showcase = true, Studio = true };
        _stage.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        stageHost.AddChild(_stage);
        split.AddChild(stageHost);

        var card = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        card.SizeFlagsStretchRatio = 0.95f;
        card.AddThemeStyleboxOverride("panel", LauncherTheme.Box(new Color(0.07f, 0.062f, 0.05f, 0.97f), LauncherTheme.AccentDim, 1, 0, 0));
        split.AddChild(card);
        var col = Ui.VBox(8);
        card.AddChild(Ui.Margin(col, 44, 40, 52, 28));
        _caption = Ui.Label("", "Caption");
        col.AddChild(_caption);
        _title = Ui.Label("", "TitleLabel");
        col.AddChild(_title);
        _lede = Ui.Label("", "ItalicLabel");
        _lede.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        col.AddChild(_lede);
        col.AddChild(Ui.Rule(0));

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _body = Ui.VBox(6);
        _body.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(_body);
        col.AddChild(scroll);
        // Under the scroll, always in view: the class step's stats.
        _pinned = Ui.VBox(0);
        _pinned.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        col.AddChild(_pinned);

        var foot = Ui.HBox(14);
        _hints = Ui.HBox(18);
        _hints.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        foot.AddChild(_hints);
        _back = new Button { Text = "BACK", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand, CustomMinimumSize = new Vector2(120, 46) };
        _back.Pressed += Back;
        foot.AddChild(_back);
        _next = new Button { Text = "NEXT", ThemeTypeVariation = "PrimaryButton", MouseDefaultCursorShape = CursorShape.PointingHand, CustomMinimumSize = new Vector2(220, 46) };
        _next.AddThemeFontSizeOverride("font_size", 16);
        _next.Pressed += Next;
        foot.AddChild(_next);
        foreach (var b in new[] { _back, _next }) Focusable(b);
        col.AddChild(Ui.Margin(foot, 0, 10, 0, 0));
    }

    // ================================================================== open and close

    /// <summary>Opens on the Name step and reads the classes, the looks and whether a character can be made.</summary>
    public void Open(string? onStep = null)
    {
        _closing = false; _busy = false; _note = null;
        _step = Enum.TryParse<Step>(onStep ?? "", ignoreCase: true, out var s) ? s : Step.Name;
        Visible = true;
        Modulate = new Color(1, 1, 1, ReduceMotion ? 1 : 0);
        if (!ReduceMotion) CreateTween().TweenProperty(this, "modulate:a", 1f, 0.25);
        _stage.SetPresentation(Game.Ds3);
        _stage.Caption = "";
        _stage.ApplyMood(Mood.For(Game.Ds3), 0.6f);
        _stage.ShowMannequin("");
        Go(_step);
        int gen = ++_generation;
        var settings = Settings;
        var service = Service;
        _ = Task.Run(() =>
        {
            string? reg = settings?.ResolveDs3Regulation();
            string? defs = DataFiles.FindUp(Path.Combine("data", "ref", "paramdefs", "DS3"));
            var classes = Ds3ClassStarts.Load(reg, defs, ItemName);
            var writer = Ds3ClassStarts.WriterOptions(reg, defs);
            var catalog = LookCatalog.Load(reg, defs, null);
            NewCharacterReadiness? ready = null;
            Ds3Look? start = null;
            if (service?.Invoke() is { } svc)
            {
                ready = svc.Readiness();
                if (svc.FindTemplate(store: false).Template is { } t) start = Ds3Look.Read(t.Part(Ds3SlotProvisioner.PartSlot));
                // No starting slot yet: the sculpt base of the first character in the Collection save (the face origin is
                // applied over it, so it is only the fine sliders the origins leave alone).
                else if (ready?.Save is { } save)
                    for (int i = 0; i < 10 && start == null; i++)
                        try { start = LookWriter.ReadDs3(save, i); }
                        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException) { }
            }
            return (classes, writer, catalog, ready, start);
        }).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully) { GD.PushWarning($"creator: {t.Exception?.GetBaseException().Message}"); return; }
            Callable.From(() =>
            {
                if (gen != _generation || !IsInstanceValid(this)) return;
                var (classes, writer, catalog, ready, start) = t.Result;
                _classes = classes; _writer = writer; _catalog = catalog; _ready = ready;
                _look ??= FreshLook(start, catalog);
                Go(_step, keepFocus: true);
            }).CallDeferred();
        });
    }

    static Ds3ItemNames? _names;
    /// <summary>English item names (Smithbox row names in data/ref), for the class cards' gear lines.</summary>
    static string? ItemName(ItemCategory c, int id)
    {
        _names ??= new Ds3ItemNames(DataFiles.FindUp(Ds3ItemNames.RowNamesRelativeDir), DataFiles.FindUp(Ds3ItemNames.RefRelativeDir));
        uint type = c switch { ItemCategory.Armor => 0x10000000u, ItemCategory.Ring => 0x20000000u, ItemCategory.Goods or ItemCategory.Spell => 0x40000000u, _ => 0u };
        try { return _names.Describe(type | (uint)id, modded: false).Name; }
        catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException) { return null; }
    }

    /// <summary>The first look: the starting slot's own when there is one (sculpt included), on the first face origin.</summary>
    static Ds3Look? FreshLook(Ds3Look? start, LookCatalog catalog)
    {
        var rows = catalog.Ds3Templates(Ds3Look.TypeA);
        if (start == null) return null;
        var l = start.Clone();
        l.BodyType = Ds3Look.TypeA;
        if (rows.Count > 0) l.ApplyTemplate(rows[0]);
        return l;
    }

    void Close(bool made, string? name = null)
    {
        if (_closing) return;
        _closing = true;
        _generation++;
        if (_previewChar != null) Look.Preview(_previewChar, null);
        void Done()
        {
            Visible = false;
            if (made && name != null) Created?.Invoke(name); else Cancelled?.Invoke();
        }
        if (ReduceMotion) { Done(); return; }
        var tw = CreateTween();
        tw.TweenProperty(this, "modulate:a", 0f, 0.2);
        tw.TweenCallback(Callable.From(Done));
    }

    // ================================================================== steps

    void Go(Step step, bool keepFocus = false)
    {
        _step = step;
        int at = Array.IndexOf(Steps, step) + 1;
        _caption.Text = $"NEW CHARACTER  ·  STEP {at} OF {Steps.Length}  ·  {Name(step).ToUpperInvariant()}";
        _body.QueueFreeChildren();
        _pinned.QueueFreeChildren();
        _statsHost = null;
        _steppers.Clear();
        _nameEdit = null;
        switch (step)
        {
            case Step.Name: BuildName(); break;
            case Step.Class: BuildClass(); break;
            case Step.Look: BuildLook(); break;
            case Step.Seal: BuildSeal(); break;
        }
        _back.Text = step == Step.Name ? "CANCEL" : "BACK";
        _next.Text = step == Step.Seal ? (_busy ? "MAKING…" : "CREATE CHARACTER") : "NEXT";
        _next.Disabled = _busy || step == Step.Seal && !CanSeal;
        RefreshHints();
        Preview();
        if (!keepFocus || GetViewport()?.GuiGetFocusOwner() is not Control f || !IsAncestorOf(f) || f.IsQueuedForDeletion())
            Callable.From(FocusDefault).CallDeferred();
    }

    static string Name(Step s) => s switch { Step.Name => "Name", Step.Class => "Class", Step.Look => "Appearance", _ => "Begin" };

    Ds3ClassStart Class => _classes.FirstOrDefault(c => c.Id == _classId) ?? _classes[0];
    bool CanSeal => !_busy && _ready is { Ready: true } && NewCharacterSpec.NameProblem(_name) == null && (PreviewOnly || Service != null);

    void BuildName()
    {
        _title.Text = "Who will carry the flame?";
        _lede.Text = "One hero for all three worlds. They begin in Lothric, and their souls, gear and spells travel with them to Drangleic and Lordran.";
        var edit = new LineEdit
        {
            Text = _name, MaxLength = NewCharacterSpec.MaxNameLength, PlaceholderText = "Name", CustomMinimumSize = new Vector2(0, 60),
            SizeFlagsHorizontal = SizeFlags.ExpandFill, CaretBlink = true, SelectAllOnFocus = true,
        };
        edit.AddThemeFontSizeOverride("font_size", 28);
        edit.AddThemeFontOverride("font", LauncherTheme.Display);
        edit.TextChanged += t => { _name = t; NameNote(); };
        edit.TextSubmitted += _ => Next();
        edit.SetMeta("pad_skip", true);
        _nameEdit = edit;
        _body.AddChild(Ui.Margin(edit, 0, 18, 0, 6));
        var note = Ui.Label("", "DimLabel");
        note.Name = "NameNote";
        _body.AddChild(note);
        NameNote();
        var picks = Ui.HBox(8);
        foreach (var n in new[] { "Ashen One", "Unkindled", "Bearer", "Chosen" })
        {
            var b = new Button { Text = n, ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand };
            Focusable(b);
            b.Pressed += () => { _name = n; edit.Text = n; NameNote(); };
            picks.AddChild(b);
        }
        _body.AddChild(Ui.Margin(picks, 0, 10, 0, 0));
        _body.AddChild(Ui.Margin(Wrap($"Up to {NewCharacterSpec.MaxNameLength} letters. The name shows in every world's menus.", "DimLabel"), 0, 14, 0, 0));
    }

    void NameNote()
    {
        if (_body.GetNodeOrNull<Label>("NameNote") is not { } l) return;
        string? p = NewCharacterSpec.NameProblem(_name);
        l.Text = p ?? "";
        l.Visible = p != null;
        l.AddThemeColorOverride("font_color", LauncherTheme.Danger);
    }

    void BuildClass()
    {
        _title.Text = "Choose a class";
        _lede.Text = "Where your strength starts. Every point you gain later is yours in all three worlds.";
        foreach (var c in _classes)
        {
            var cls = c;
            var b = new Button { ThemeTypeVariation = "SlotButton", CustomMinimumSize = new Vector2(0, 60), ToggleMode = true, MouseDefaultCursorShape = CursorShape.PointingHand };
            Focusable(b);
            b.SetPressedNoSignal(c.Id == _classId);
            var inner = Ui.HBox(14);
            inner.MouseFilter = MouseFilterEnum.Ignore;
            inner.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            inner.OffsetLeft = 18; inner.OffsetRight = -18;
            var text = Ui.VBox(0);
            text.MouseFilter = MouseFilterEnum.Ignore;
            text.Alignment = BoxContainer.AlignmentMode.Center;
            text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var name = Ui.Label(c.Name, "HeaderSmall");
            name.AddThemeFontSizeOverride("font_size", 20);
            name.AddThemeColorOverride("font_color", c.Id == _classId ? LauncherTheme.Accent : LauncherTheme.Bone);
            name.MouseFilter = MouseFilterEnum.Ignore;
            text.AddChild(name);
            var d = Ui.Label(c.GearLine ?? Stats(c), "DimLabel");
            d.ClipText = true; d.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            d.MouseFilter = MouseFilterEnum.Ignore;
            text.AddChild(d);
            inner.AddChild(text);
            var lvl = Ui.Label($"LEVEL {c.SoulLevel}", "Caption", HorizontalAlignment.Right);
            lvl.MouseFilter = MouseFilterEnum.Ignore;
            inner.AddChild(lvl);
            b.AddChild(inner);
            b.FocusEntered += () => { if (_classId != cls.Id) { _classId = cls.Id; PaintClassRows(); Preview(); } StatsPanel(); };
            b.Pressed += () => { _classId = cls.Id; Next(); };
            _body.AddChild(b);
        }
        _statsHost = new VBoxContainer { Name = "Stats", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _pinned.AddChild(_statsHost);
        StatsPanel();
    }

    void PaintClassRows()
    {
        int i = 0;
        foreach (var b in _body.GetChildren().OfType<Button>())
        {
            var c = _classes[i++];
            b.SetPressedNoSignal(c.Id == _classId);
            if (b.GetChild(0).GetChild(0).GetChild(0) is Label n) n.AddThemeColorOverride("font_color", c.Id == _classId ? LauncherTheme.Accent : LauncherTheme.Bone);
        }
    }

    static string Stats(Ds3ClassStart c) => string.Join("  ", Ds3SaveReader.StatNames.Select((n, i) => $"{n} {c.Stats[i]}"));

    /// <summary>The focused class's attributes under the list, the way DS3's creator shows them.</summary>
    void StatsPanel()
    {
        if (_statsHost is not { } host || !IsInstanceValid(host)) return;
        foreach (var ch in host.GetChildren()) ch.QueueFree();
        var c = Class;
        var grid = new GridContainer { Columns = 3 };
        grid.AddThemeConstantOverride("h_separation", 26);
        grid.AddThemeConstantOverride("v_separation", 2);
        string[] full = ["Vigor", "Attunement", "Endurance", "Vitality", "Strength", "Dexterity", "Intelligence", "Faith", "Luck"];
        for (int i = 0; i < full.Length; i++)
        {
            var pair = Ui.HBox(8);
            pair.AddChild(Ui.Label(full[i].ToUpperInvariant(), "Caption"));
            var v = Ui.Label(c.Stats[i].ToString(), "HeaderSmall");
            v.AddThemeColorOverride("font_color", LauncherTheme.Bone);
            pair.AddChild(v);
            grid.AddChild(pair);
        }
        var hp = Ui.HBox(8);
        hp.AddChild(Ui.Label("HP", "Caption"));
        var hv = Ui.Label(c.Hp.ToString(), "HeaderSmall");
        hv.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        hp.AddChild(hv);
        grid.AddChild(hp);
        host.AddChild(Ui.Margin(grid, 4, 14, 0, 0));
        if (host is not Container)
        {
            // A plain Control does not size to its child: give it the grid's height.
            Callable.From(() => { if (IsInstanceValid(grid)) host.CustomMinimumSize = new Vector2(0, grid.GetCombinedMinimumSize().Y + 18); }).CallDeferred();
        }
    }

    void BuildLook()
    {
        _title.Text = "Appearance";
        _lede.Text = "How you look in Lothric. Drangleic and Lordran keep their own faces: change them on Character > Appearance.";
        if (_look is not { } l)
        {
            _body.AddChild(Ui.Margin(Wrap(_ready is { Ready: false } ? "The look is chosen once the launcher has its DS3 starting character." : "Reading the creator's choices…", "ItalicLabel"), 0, 12, 0, 0));
            return;
        }
        Section("BODY");
        Line("Body type", [C("Type A"), C("Type B")], l.BodyType == Ds3Look.TypeA ? 0 : 1, i =>
        {
            int t = l.MatchTemplate(_catalog.Ds3Templates(l.BodyType));
            l.BodyType = i == 0 ? (byte)Ds3Look.TypeA : (byte)Ds3Look.TypeB;
            if (_catalog.Ds3Templates(l.BodyType) is { Count: > 0 } rows) l.ApplyTemplate(rows[t < 0 ? 0 : t]);
            Callable.From(() => Go(Step.Look, keepFocus: true)).CallDeferred();
        });
        var templates = _catalog.Ds3Templates(l.BodyType);
        if (templates.Count > 0)
        {
            int t = Math.Max(0, l.MatchTemplate(templates));
            Line("Face", LookCatalog.Ds3TemplateNames.Select(C).ToList(), t, i => { l.ApplyTemplate(templates[i]); Callable.From(() => Go(Step.Look, keepFocus: true)).CallDeferred(); },
                "Origins from the creator");
        }
        ColorLine("Skin", l.ColorOf(Part.Face), LookCatalog.Skin, c => l.SetColor(Part.Face, c));
        Section("HAIR");
        ListLine("Hairstyle", LookCatalog.Ds3Hair, v => v == 0 ? "None" : $"Style {Array.IndexOf(LookCatalog.Ds3Hair, v)}", l[Part.Hair], v => l[Part.Hair] = v);
        ColorLine("Hair color", l.ColorOf(Part.Hair), LookCatalog.Hair, c => { l.SetColor(Part.Hair, c); l.SetColor(Part.Brow, c); l.SetColor(Part.Beard, c); });
        ListLine("Eyebrows", LookCatalog.Ds3Brows, v => v == 0 ? "None" : $"Style {v}", l[Part.Brow], v => l[Part.Brow] = v);
        if (l.BodyType == Ds3Look.TypeA)
            ListLine("Beard", LookCatalog.Ds3Beards, v => v == 0 ? "None" : $"Style {v}", l[Part.Beard], v => l[Part.Beard] = v);
        Section("EYES");
        ColorLine("Eye color", l.ColorOf(Part.EyeL), LookCatalog.Eyes, c => { l.SetColor(Part.EyeL, c); l.SetColor(Part.EyeR, c); });
        foreach (var s in _steppers) s.Accent = LauncherTheme.Accent;
    }

    void BuildSeal()
    {
        var c = Class;
        _title.Text = NewCharacterSpec.NameProblem(_name) == null ? _name.Trim() : "Your character";
        _lede.Text = $"{c.Name}, level {c.SoulLevel}. Their journey begins at the Cemetery of Ash.";
        Section("CLASS");
        _body.AddChild(Wrap(Stats(c), "BodyLabel"));
        if (c.GearLine != null) _body.AddChild(Wrap(c.GearLine, "DimLabel"));
        Section("WHERE THEY LIVE");
        if (_ready == null) _body.AddChild(Wrap("Checking the Dark Souls III save…", "ItalicLabel"));
        else if (!_ready.Ready) _body.AddChild(Wrap(_ready.Problem ?? "The launcher can't make a character right now.", "BodyLabel", LauncherTheme.Danger));
        else
        {
            _body.AddChild(Wrap($"A new slot in {Path.GetFileName(_ready.Save)}, your Collection save for Dark Souls III. The save is backed up first; your other characters stay as they are.", "BodyLabel"));
            _body.AddChild(Wrap("Lordran and Drangleic get their copies the first time you travel there.", "DimLabel"));
        }
        if (Replaces != null)
        {
            Section("YOUR CURRENT CHARACTER");
            _body.AddChild(Wrap($"{Replaces} stops being the shared character. They are archived, and stay in each game's save to play in Classic.", "BodyLabel", LauncherTheme.Danger.Lerp(LauncherTheme.Bone, 0.3f)));
        }
        if (_note != null) _body.AddChild(Ui.Margin(Wrap(_note, "BodyLabel", LauncherTheme.Danger), 0, 14, 0, 0));
    }

    // ================================================================== preview

    /// <summary>The hero on the stage: the class's gear and the chosen look, in DS3's parts.</summary>
    void Preview()
    {
        if (!Visible) return;
        var c = Class;
        var stats = Ds3SaveReader.StatNames.Select((n, i) => new KeyValuePair<string, int>(n, c.Stats[i])).ToList();
        if (_previewChar != null) Look.Preview(_previewChar, null);
        _previewChar = new GameCharacter
        {
            Game = Game.Ds3, Slot = 0, Name = _name, SoulLevel = c.SoulLevel, Stats = stats, Inventory = c.Items,
            // On the Appearance step the hood comes off so face and hair can be seen.
            Equipped = _step == Step.Look && c.Equipped is { } eq ? eq with { Head = null } : c.Equipped,
        };
        if (_look != null) Look.Preview(_previewChar, Look.FromDs3Look(_look));
        _stage.ShowCharacter(new LoadedCharacter(_previewChar, "", c.Name));
    }

    // ================================================================== lines (as Character > Appearance)

    static LookStepper.Choice C(string label) => new(label);
    static Color ToColor(LookColor c) => new(c.Rf, c.Gf, c.Bf);

    LookStepper Line(string name, IReadOnlyList<LookStepper.Choice> choices, int index, Action<int> changed, string? hint = null)
    {
        var s = new LookStepper(name, hint);
        s.Set(choices, index);
        s.Changed += i => { changed(i); Edited(); };
        s.SetMeta("pad_skip", true);
        _body.AddChild(s);
        _steppers.Add(s);
        return s;
    }

    SceneTreeTimer? _previewTimer;
    void Edited()
    {
        _previewTimer = GetTree().CreateTimer(0.18);
        var mine = _previewTimer;
        mine.Timeout += () => { if (mine == _previewTimer && IsInstanceValid(this)) Preview(); };
    }

    void Section(string title)
    {
        var l = Ui.Label(title, "Caption");
        l.AddThemeColorOverride("font_color", LauncherTheme.AccentDim);
        _body.AddChild(Ui.Margin(l, 2, _body.GetChildCount() == 0 ? 4 : 14, 0, 2));
    }

    void ColorLine(string name, LookColor current, IReadOnlyList<LookSwatch> swatches, Action<LookColor> set)
    {
        var list = swatches.ToList();
        int at = list.FindIndex(s => s.Color == current);
        if (at < 0) { list.Insert(0, new LookSwatch("Origin's own", current)); at = 0; }
        Line(name, list.Select(s => new LookStepper.Choice(s.Name, ToColor(s.Color))).ToList(), at, i => set(list[i].Color));
    }

    void ListLine(string name, IReadOnlyList<int> values, Func<int, string> label, int current, Action<int> set)
    {
        var list = values.ToList();
        if (!list.Contains(current)) list.Insert(0, current);
        Line(name, list.Select(v => C(values.Contains(v) ? label(v) : "Origin's own")).ToList(), list.IndexOf(current), i => set(list[i]));
    }

    static Label Wrap(string text, string variation, Color? color = null)
    {
        var l = Ui.Label(text, variation);
        l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        l.CustomMinimumSize = new Vector2(1, 0);
        if (color is { } c) l.AddThemeColorOverride("font_color", c);
        return l;
    }

    static void Focusable(Button b)
    {
        b.FocusMode = FocusModeEnum.All;
        b.AddThemeStyleboxOverride("focus", LauncherTheme.Box(new Color(0, 0, 0, 0), LauncherTheme.Accent, 2, 3, 6));
        b.SetMeta("pad_skip", true);
    }

    // ================================================================== moving

    void Next()
    {
        if (_busy) return;
        if (_step == Step.Name && NewCharacterSpec.NameProblem(_name) is { } np) { NameNote(); _nameEdit?.GrabFocus(); return; }
        if (_step == Step.Seal) { Seal(); return; }
        Go(Steps[Array.IndexOf(Steps, _step) + 1]);
    }

    void Back()
    {
        if (_busy) return;
        if (_step == Step.Name) { Close(false); return; }
        _note = null;
        Go(Steps[Array.IndexOf(Steps, _step) - 1]);
    }

    void Seal()
    {
        if (!CanSeal) return;
        if (PreviewOnly) { _note = "Preview: nothing was written."; Go(Step.Seal, keepFocus: true); return; }
        var svc = Service!();
        var spec = new NewCharacterSpec(_name.Trim(), _classId, _look?.Clone());
        var classes = _classes; var writer = _writer; bool replace = Replaces != null;
        _busy = true; _note = null;
        Go(Step.Seal, keepFocus: true);
        _ = Task.Run(() => svc.CreateNew(spec, classes, replace, writer)).ContinueWith(t =>
        {
            Callable.From(() =>
            {
                if (!IsInstanceValid(this)) return;
                _busy = false;
                var r = t.IsCompletedSuccessfully ? t.Result : new NewCharacterOutcome(false, "Making the character failed: " + t.Exception?.GetBaseException().Message, null, null, null, null);
                if (r.Ok) { Close(true, spec.Name); return; }
                _note = r.Message;
                GD.PushWarning($"creator: {r.Message} {string.Join(" | ", r.Made?.Problems ?? [])}");
                Go(Step.Seal, keepFocus: true);
            }).CallDeferred();
        });
    }

    void FocusDefault()
    {
        if (!Visible) return;
        if (_nameEdit != null) { _nameEdit.GrabFocus(); return; }
        if (_step == Step.Class && _body.GetChildren().OfType<Button>().ElementAtOrDefault(_classId) is { } row) { row.GrabFocus(); return; }
        if (_steppers.FirstOrDefault() is { } s) { s.GrabFocus(); return; }
        (_next.Disabled ? _back : _next).GrabFocus();
    }

    void RefreshHints()
    {
        foreach (var c in _hints.GetChildren()) c.QueueFree();
        void Hint(PadButton b, string text)
        {
            var h = Ui.HBox(6);
            h.AddChild(new PadGlyph(b));
            h.AddChild(Ui.Label(text, "DimLabel"));
            _hints.AddChild(h);
        }
        if (_step == Step.Look) Hint(PadButton.DPadH, "Change");
        Hint(PadButton.A, _step == Step.Seal ? "Create" : "Next");
        Hint(PadButton.B, _step == Step.Name ? "Cancel" : "Back");
        if (_step != Step.Seal) Hint(PadButton.Menu, "Skip to the end");
    }

    public override void _Input(InputEvent e)
    {
        if (!Visible || _closing || e is InputEventMouse) return;
        var focus = GetViewport().GuiGetFocusOwner();
        bool typing = focus is LineEdit && e is InputEventKey { Keycode: not Key.Escape and not Key.Up and not Key.Down };
        if (typing) return;
        if (e.IsActionPressed("ui_cancel")) Back();
        else if (e.IsActionPressed("pad_menu")) { if (_step != Step.Seal && NewCharacterSpec.NameProblem(_name) == null) Go(Step.Seal); }
        else if (e.IsActionPressed("ui_accept"))
        {
            if (focus is LookStepper) Next();
            else if (focus is not Button { } b || !IsAncestorOf(b)) FocusDefault();
            else return;
        }
        else if ((e.IsActionPressed("ui_left", allowEcho: true) || e.IsActionPressed("ui_right", allowEcho: true)) && focus is LookStepper) return;
        else if (e.IsActionPressed("ui_up", allowEcho: true) || e.IsActionPressed("ui_down", allowEcho: true) || e.IsActionPressed("ui_left") || e.IsActionPressed("ui_right"))
            Move(e.IsActionPressed("ui_up", allowEcho: true) || e.IsActionPressed("ui_left") ? -1 : 1, e.IsActionPressed("ui_left") || e.IsActionPressed("ui_right"));
        else if (!e.IsPressed()) return;
        GetViewport().SetInputAsHandled();
    }

    void Move(int step, bool sideways)
    {
        var rows = Focusables(_body).Where(c => c is not Button { Disabled: true }).ToList();
        var foot = new List<Control> { _back };
        if (!_next.Disabled) foot.Add(_next);
        var focus = GetViewport().GuiGetFocusOwner();
        // Left/right walk the footer and a row of buttons (the name picks); up/down walk the rows, then the footer.
        var order = sideways && (focus == null || foot.Contains(focus) || rows.Count == 0) ? foot : rows.Concat(foot).ToList();
        if (order.Count == 0) return;
        int at = focus == null ? -1 : order.IndexOf(focus);
        var next = order[at < 0 ? (step > 0 ? 0 : order.Count - 1) : Math.Clamp(at + step, 0, order.Count - 1)];
        next.GrabFocus();
        if (FindScroll(next) is { } sc) sc.EnsureControlVisible(next);
    }

    static ScrollContainer? FindScroll(Node n)
    {
        for (var p = n.GetParent(); p != null; p = p.GetParent()) if (p is ScrollContainer s) return s;
        return null;
    }

    static List<Control> Focusables(Node root)
    {
        var list = new List<Control>();
        foreach (var child in root.GetChildren())
        {
            if (child is not Control c || !c.Visible || c.IsQueuedForDeletion()) continue;
            if (c is LineEdit || c is Button && c.FocusMode == FocusModeEnum.All) list.Add(c);
            else list.AddRange(Focusables(c));
        }
        return list;
    }
}
