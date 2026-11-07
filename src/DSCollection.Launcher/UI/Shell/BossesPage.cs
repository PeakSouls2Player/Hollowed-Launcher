using DSCollection.Core.Model;
using DSCollection.Core.Wiki;
using DSCollection.Launcher.UI.Codex;
using DSCollection.Launcher.UI.Render;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Lords of each world, from the save's defeat flags in play order, with the death count. Two halves: a ledger on the
/// left (one row per lord: felled sigil, name, area, DLC/optional) and a showcase on the right, where the lord under
/// the pointer (or the focused row) stands in 3D, caught mid-attack, with its key stats. Clicking a row (or "Read the
/// lore") opens the lord's own page over the list: a large model, the full wiki article (credited), the soul's text.
/// No boss art ships with the launcher: models and texts come from the player's games and imported wikis
/// (<see cref="BossAssets"/>, <see cref="BossInfoAssets"/>).
/// </summary>
public partial class BossesPage : Control
{
    enum Filter { All, Remaining, Felled, Optional, Dlc }

    readonly Roster _roster;
    Game _game;
    Filter _filter = Filter.All;
    readonly Dictionary<Game, Button> _tabs = new();
    readonly Dictionary<Filter, Button> _filters = new();
    Label _tally = null!, _deaths = null!, _who = null!;
    ProgressBar _progress = null!;
    VBoxContainer _ledger = null!;
    ScrollContainer _scroll = null!;
    readonly Dictionary<string, Button> _rows = new();

    // Showcase (right half).
    CharacterView _stage = null!;
    Label _showArea = null!, _showName = null!, _showStatus = null!;
    HBoxContainer _quickStats = null!;
    Button _readLore = null!;
    BossEntry? _shown;
    BossEntry? _pendingPreview;
    int _previewGeneration;

    // Boss page (over everything, on click).
    Control _detail = null!, _main = null!;
    CharacterView _detailStage = null!;
    VBoxContainer _detailText = null!;
    Label _detailArea = null!, _detailName = null!, _detailStatus = null!;
    BossEntry? _detailBoss;
    int _detailGeneration;

    public event Action<Game>? WorldFocused;

    public BossesPage(Roster roster, Game game)
    {
        _roster = roster;
        _game = game;
    }

    public BossesPage() : this(null!, Game.Ds3) { }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var body = Ui.HBox(40);
        var margin = Ui.Margin(body, 96, 30, 72, 24);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);
        _main = margin;

        body.AddChild(BuildLedger());
        body.AddChild(BuildShowcase());
        AddChild(BuildDetail());

        // The page is built hidden at start-up; load the first model only once it is on screen.
        VisibilityChanged += () =>
        {
            if (IsVisibleInTree() && _pendingPreview is { } pending) { _pendingPreview = null; Preview(pending); }
        };
        _roster.Changed += RebuildIfShown;
        // Built once while hidden: its first showing then rebuilds a warmed page (a first build costs twice a rebuild).
        Show(_game);
        // DSC_BOSS=<boss id> opens that lord's page at start (screenshots, like DSC_PAGE).
        // The world from ui.json may be applied after _Ready, so the lord is looked up in every game and its world shown.
        if (System.Environment.GetEnvironmentVariable("DSC_BOSS") is { Length: > 0 } open
            && new[] { Game.Ds3, Game.Ds2, Game.Dsr }.SelectMany(g => BossList.For(g).Select(b => (Game: g, Boss: b)))
                .FirstOrDefault(x => x.Boss.Id == open) is { Boss: not null } start)
        {
            // The shell applies the saved world a moment later; for the first seconds the lord's world wins.
            _startBoss = start;
            Callable.From(() => { Show(start.Game); OpenDetail(start.Boss); }).CallDeferred();
            GetTree().CreateTimer(4.0).Timeout += () => _startBoss = null;
        }
        if (System.Environment.GetEnvironmentVariable("DSC_BOSS_SHEET") is { Length: > 0 } sheet) SheetRun(sheet);
    }

    (Game Game, BossEntry Boss)? _startBoss;

    /// <summary>
    /// DSC_BOSS_SHEET=&lt;folder&gt;: opens every lord's page in turn (DSR, DS2, DS3), saves each as
    /// &lt;game&gt;-&lt;id&gt;.png at half size, then quits. For checking every model's textures and pose in one run.
    /// </summary>
    async void SheetRun(string dir)
    {
        Directory.CreateDirectory(dir);
        await ToSignal(GetTree().CreateTimer(4.0), SceneTreeTimer.SignalName.Timeout);
        double wait = double.TryParse(System.Environment.GetEnvironmentVariable("DSC_BOSS_SHEET_WAIT"), out var w) ? w : 2.5;
        // DSC_BOSS_SHEET_ONLY=<id>,<id>... shoots only those lords.
        var only = (System.Environment.GetEnvironmentVariable("DSC_BOSS_SHEET_ONLY") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
        foreach (var game in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
            foreach (var boss in BossList.For(game).Where(b => only.Count == 0 || only.Contains(b.Id)))
            {
                bool switched = _game != game;
                Show(game);
                OpenDetail(boss);
                // A new world's first page also waits out the page's fade in.
                await ToSignal(GetTree().CreateTimer(switched ? wait + 2 : wait), SceneTreeTimer.SignalName.Timeout);
                // Shot at the boss's starting view (models.tsv view_yaw), not wherever the idle turn has got to.
                _detailStage.FaceYaw(Mathf.DegToRad(BossAssets.Entry(game, boss.Id)?.ViewYaw ?? 0));
                await ToSignal(GetTree().CreateTimer(0.1), SceneTreeTimer.SignalName.Timeout);
                var image = GetViewport().GetTexture().GetImage();
                image.Resize(image.GetWidth() / 2, image.GetHeight() / 2, Image.Interpolation.Bilinear);
                string name = $"{game.ToString().ToLowerInvariant()}-{boss.Id}.png";
                image.SavePng(Path.Combine(dir, name));
                GD.Print($"boss sheet: {name}");
            }
        GetTree().Quit();
    }

    public override void _ExitTree() => _roster.Changed -= RebuildIfShown;

    /// <summary>
    /// The saves were read again. Only the page on show redraws now: every showing (LauncherRoot.GoTo, the overlay) calls
    /// Show, which rebuilds from the roster as it is then. Rebuilding the hidden page at start-up cost the second frame
    /// ~13 ms.
    /// </summary>
    void RebuildIfShown() { if (Visible) Rebuild(); }

    public override void _UnhandledInput(InputEvent e)
    {
        if (!_detail.Visible || !IsVisibleInTree()) return;
        if (e.IsActionPressed("ui_cancel")) { CloseDetail(); GetViewport().SetInputAsHandled(); }
        else if (e.IsActionPressed("ui_page_down") || e is InputEventKey { Pressed: true, Keycode: Key.Right }) { StepDetail(1); GetViewport().SetInputAsHandled(); }
        else if (e.IsActionPressed("ui_page_up") || e is InputEventKey { Pressed: true, Keycode: Key.Left }) { StepDetail(-1); GetViewport().SetInputAsHandled(); }
    }

    // ---- Ledger -------------------------------------------------------------------------------------------------

    Control BuildLedger()
    {
        var col = Ui.VBox(14);
        col.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        col.SizeFlagsStretchRatio = 0.82f;

        var tabs = Ui.HBox(28);
        var group = new ButtonGroup();
        foreach (var style in WorldStyle.All)
        {
            var g = style.Game;
            var b = new Button { Text = style.Title, ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, MouseDefaultCursorShape = CursorShape.PointingHand };
            b.Pressed += () => { Show(g); WorldFocused?.Invoke(g); };
            _tabs[g] = b;
            tabs.AddChild(b);
        }
        col.AddChild(tabs);

        var head = Ui.HBox(24);
        var titles = Ui.VBox(0);
        titles.AddChild(Ui.Label("LORDS FELLED", "Caption"));
        _tally = Ui.Label("", "TitleLabel");
        titles.AddChild(_tally);
        head.AddChild(titles);
        head.AddChild(Ui.Spacer());
        var deathsBox = Ui.VBox(0);
        deathsBox.AddChild(Ui.Label("DEATHS", "Caption", HorizontalAlignment.Right));
        _deaths = Ui.Label("", "TitleLabel", HorizontalAlignment.Right);
        deathsBox.AddChild(_deaths);
        head.AddChild(deathsBox);
        col.AddChild(head);

        // A thin gold line: how far through this world's lords the player is.
        _progress = new ProgressBar { ShowPercentage = false, CustomMinimumSize = new Vector2(0, 3), MaxValue = 1 };
        _progress.AddThemeStyleboxOverride("background", LauncherTheme.Box(new Color(1, 1, 1, 0.06f), null, 0, 0, 0));
        _progress.AddThemeStyleboxOverride("fill", LauncherTheme.Box(LauncherTheme.Accent, null, 0, 0, 0));
        col.AddChild(_progress);
        _who = Ui.Label("", "ItalicLabel");
        col.AddChild(_who);

        var chips = Ui.HBox(6);
        var chipGroup = new ButtonGroup();
        foreach (var (f, label) in new[] { (Filter.All, "ALL"), (Filter.Remaining, "REMAINING"), (Filter.Felled, "FELLED"), (Filter.Optional, "OPTIONAL"), (Filter.Dlc, "DLC") })
        {
            var chip = new Button { Text = label, ToggleMode = true, ButtonGroup = chipGroup, ButtonPressed = f == _filter, MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.None };
            Chip(chip);
            chip.Pressed += () => { _filter = f; Rebuild(); };
            _filters[f] = chip;
            chips.AddChild(chip);
        }
        col.AddChild(chips);

        _scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _ledger = Ui.VBox(2);
        _ledger.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _scroll.AddChild(_ledger);
        col.AddChild(_scroll);
        return col;
    }

    static void Chip(Button chip)
    {
        chip.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        chip.AddThemeFontSizeOverride("font_size", 11);
        chip.AddThemeColorOverride("font_color", LauncherTheme.TextDim);
        chip.AddThemeColorOverride("font_hover_color", LauncherTheme.Text);
        chip.AddThemeColorOverride("font_pressed_color", LauncherTheme.Bone);
        chip.AddThemeColorOverride("font_hover_pressed_color", LauncherTheme.Bone);
        chip.AddThemeStyleboxOverride("normal", LauncherTheme.Box(new Color(0, 0, 0, 0), LauncherTheme.Border, 1, 10, 7));
        chip.AddThemeStyleboxOverride("hover", LauncherTheme.Box(new Color(1, 1, 1, 0.04f), LauncherTheme.AccentDim, 1, 10, 7));
        chip.AddThemeStyleboxOverride("pressed", LauncherTheme.Box(new Color(0.2f, 0.15f, 0.08f, 0.85f), LauncherTheme.Accent, 1, 10, 7));
        chip.AddThemeStyleboxOverride("hover_pressed", LauncherTheme.Box(new Color(0.24f, 0.17f, 0.09f, 0.9f), LauncherTheme.Accent, 1, 10, 7));
    }

    /// <summary>Follows the world chosen on Home.</summary>
    public void Show(Game game)
    {
        if (_startBoss is { } start) game = start.Game;
        if (_game != game) CloseDetail();
        _game = game;
        if (_tabs.TryGetValue(game, out var tab)) tab.SetPressedNoSignal(true);
        Rebuild();
        if (_startBoss is { } again && !_detail.Visible) Callable.From(() => OpenDetail(again.Boss)).CallDeferred();
    }

    IReadOnlyList<BossEntry> Bosses => BossList.For(_game);
    HashSet<string> Felled => _roster.Of(_game)?.Character.BossesDefeated.ToHashSet() ?? [];

    void Rebuild()
    {
        if (_ledger == null) return;
        _ledger.QueueFreeChildren();
        _rows.Clear();
        var bosses = Bosses;
        var c = _roster.Of(_game)?.Character;
        var felled = Felled;
        int main = bosses.Count(b => !b.Optional && !b.Dlc), mainFelled = bosses.Count(b => !b.Optional && !b.Dlc && felled.Contains(b.Id));
        int all = bosses.Count(b => felled.Contains(b.Id));
        _tally.Text = $"{all} / {bosses.Count}";
        _progress.Value = bosses.Count == 0 ? 0 : (double)all / bosses.Count;
        _who.Text = $"{_roster.Home?.Character.Name ?? "Your character"} in {WorldStyle.For(_game).Realm}  ·  {mainFelled} of {main} required lords";
        _deaths.Text = c?.Deaths?.ToString("N0") ?? "—";

        if (bosses.Count == 0)
        {
            _ledger.AddChild(Ui.Label("Boss data is missing from this install. Reinstall the launcher to restore it.", "DimLabel"));
            return;
        }
        var shown = bosses.Select((b, i) => (Boss: b, Number: i + 1)).Where(x => _filter switch
        {
            Filter.Remaining => !felled.Contains(x.Boss.Id),
            Filter.Felled => felled.Contains(x.Boss.Id),
            Filter.Optional => x.Boss.Optional && !x.Boss.Dlc,
            Filter.Dlc => x.Boss.Dlc,
            _ => true,
        }).ToList();
        if (shown.Count == 0)
            _ledger.AddChild(Ui.Label(_filter == Filter.Felled ? "No lord felled here yet." : "None left. Every lord here has fallen.", "DimLabel"));
        foreach (var (boss, number) in shown)
        {
            var row = Row(boss, number, felled.Contains(boss.Id));
            _rows[boss.Id] = row;
            _ledger.AddChild(row);
        }
        Ui.EnterPage(_ledger, reduceMotion: true);
        Highlight();
        // Open on the lord the player is up against: the first one not yet felled (or the first of all).
        if (_shown == null || bosses.All(b => b.Id != _shown.Id))
            Preview(bosses.FirstOrDefault(b => !felled.Contains(b.Id)) ?? bosses[0]);
        // Same lord, newer save (the first build can run before the roster has loaded): refresh its felled line.
        else ShowStatus(_shown, felled.Contains(_shown.Id));
    }

    /// <summary>One ledger line: number, sigil, name over area, tags. A button, so mouse, keys and pad all work.</summary>
    Button Row(BossEntry boss, int number, bool felled)
    {
        var row = new Button
        {
            CustomMinimumSize = new Vector2(0, 58), SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.All, TooltipText = "",
        };
        var clear = new StyleBoxEmpty();
        row.AddThemeStyleboxOverride("normal", clear);
        row.AddThemeStyleboxOverride("pressed", clear);
        row.AddThemeStyleboxOverride("hover", LauncherTheme.Box(new Color(1, 1, 1, 0.035f), null, 0, 1, 0));
        row.AddThemeStyleboxOverride("focus", LauncherTheme.Box(new Color(0, 0, 0, 0), LauncherTheme.AccentDim, 1, 1, 0));

        var line = Ui.HBox(16);
        line.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        line.OffsetLeft = 14;
        line.OffsetRight = -14;
        line.MouseFilter = MouseFilterEnum.Ignore;
        row.AddChild(line);

        var num = Ui.Label(number.ToString("00"), "Caption");
        num.CustomMinimumSize = new Vector2(26, 0);
        num.VerticalAlignment = VerticalAlignment.Center;
        num.AddThemeColorOverride("font_color", new Color(LauncherTheme.TextDim, 0.7f));
        line.AddChild(num);

        var sigil = new TextureRect
        {
            Texture = LauncherTheme.Diamond(10, felled ? LauncherTheme.Accent : new Color(LauncherTheme.TextDim, 0.35f)),
            StretchMode = TextureRect.StretchModeEnum.KeepCentered, CustomMinimumSize = new Vector2(12, 0), MouseFilter = MouseFilterEnum.Ignore,
        };
        line.AddChild(sigil);

        var text = Ui.VBox(0);
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        text.Alignment = BoxContainer.AlignmentMode.Center;
        text.MouseFilter = MouseFilterEnum.Ignore;
        var name = Ui.Label(boss.Name, "ValueLabel");
        name.AddThemeFontSizeOverride("font_size", 20);
        name.AddThemeColorOverride("font_color", felled ? LauncherTheme.Bone : new Color(LauncherTheme.Text, 0.72f));
        name.ClipText = true;
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        text.AddChild(name);
        var area = Ui.Label(boss.Area.ToUpperInvariant(), "Caption");
        area.AddThemeFontSizeOverride("font_size", 10);
        area.ClipText = true;
        text.AddChild(area);
        line.AddChild(text);

        string tag = boss.Dlc ? "DLC" : boss.Optional ? "OPTIONAL" : "";
        if (tag.Length > 0)
        {
            var t = Ui.Label(tag, "Caption");
            t.VerticalAlignment = VerticalAlignment.Center;
            t.AddThemeFontSizeOverride("font_size", 10);
            t.AddThemeColorOverride("font_color", new Color(LauncherTheme.TextDim, 0.75f));
            line.AddChild(t);
        }
        foreach (var child in line.GetChildren().OfType<Control>()) child.MouseFilter = MouseFilterEnum.Ignore;

        row.MouseEntered += () => Preview(boss);
        row.FocusEntered += () => Preview(boss);
        row.Pressed += () => OpenDetail(boss);
        return row;
    }

    /// <summary>The shown lord's row gets a gold edge on its left, so the ledger says what the stage shows.</summary>
    void Highlight()
    {
        foreach (var (id, row) in _rows)
        {
            bool on = _shown?.Id == id;
            row.AddThemeStyleboxOverride("normal", on
                ? EdgeBox(new Color(0.2f, 0.15f, 0.08f, 0.55f))
                : new StyleBoxEmpty());
            row.AddThemeStyleboxOverride("hover", on ? EdgeBox(new Color(0.24f, 0.17f, 0.09f, 0.65f)) : LauncherTheme.Box(new Color(1, 1, 1, 0.035f), null, 0, 1, 0));
        }
    }

    static StyleBoxFlat EdgeBox(Color bg)
    {
        var box = LauncherTheme.Box(bg, LauncherTheme.Accent, 0, 1, 0);
        box.BorderWidthLeft = 2;
        return box;
    }

    // ---- Showcase -----------------------------------------------------------------------------------------------

    Control BuildShowcase()
    {
        var root = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Pass };
        _stage = new CharacterView { Showcase = true };
        _stage.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        root.AddChild(_stage);

        // Title block over the stage's upper left; it does not take the mouse, so dragging still turns the model.
        var title = Ui.VBox(4);
        title.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
        title.OffsetLeft = 8;
        title.MouseFilter = MouseFilterEnum.Ignore;
        _showArea = Ui.Label("", "Caption");
        title.AddChild(_showArea);
        _showName = Ui.Label("", "HeaderLarge");
        _showName.AddThemeFontSizeOverride("font_size", 44);
        _showName.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        _showName.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        title.AddChild(_showName);
        _showStatus = Ui.Label("", "Caption");
        title.AddChild(_showStatus);
        _quickStats = Ui.HBox(28);
        _quickStats.MouseFilter = MouseFilterEnum.Ignore;
        title.AddChild(_quickStats);
        root.AddChild(title);

        _readLore = new Button { Text = "READ THE LORE", ThemeTypeVariation = "PrimaryButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        _readLore.AddThemeFontSizeOverride("font_size", 15);
        _readLore.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomLeft);
        _readLore.GrowVertical = GrowDirection.Begin;
        _readLore.OffsetLeft = 8;
        _readLore.OffsetBottom = -8;
        _readLore.Pressed += () => { if (_shown != null) OpenDetail(_shown); };
        _readLore.Resized += () => _stage.StatusLift = _readLore.Size.Y + 8;   // the stage's caption sits above the button
        root.AddChild(_readLore);
        return root;
    }

    /// <summary>
    /// Puts a lord on the showcase stage. Sweeping the pointer across the ledger only loads the row it settles on; a
    /// newer hover wins over a model still loading.
    /// </summary>
    async void Preview(BossEntry boss)
    {
        if (_shown?.Id == boss.Id && _pendingPreview == null) return;
        if (!IsVisibleInTree()) { _pendingPreview = boss; return; }
        _shown = boss;
        Highlight();
        int generation = ++_previewGeneration;
        _showArea.Text = boss.Area.ToUpperInvariant();
        _showName.Text = boss.Name;
        ShowStatus(boss, Felled.Contains(boss.Id));
        _quickStats.QueueFreeChildren();
        await ToSignal(GetTree().CreateTimer(0.12), SceneTreeTimer.SignalName.Timeout);
        if (generation != _previewGeneration || !IsInsideTree()) return;

        var game = _game;
        LoadInfo(game, boss, generation, () => _previewGeneration, info => FillQuickStats(info));
        await ShowModel(_stage, game, boss, () => generation == _previewGeneration);
    }

    void ShowStatus(BossEntry boss, bool felled)
    {
        _showStatus.Text = string.Join("  ·  ", new[] { felled ? "FELLED" : "NOT YET FELLED", boss.Dlc ? "DLC" : boss.Optional ? "OPTIONAL" : "" }.Where(s => s.Length > 0));
        _showStatus.AddThemeColorOverride("font_color", felled ? LauncherTheme.Accent : LauncherTheme.TextDim);
    }

    void FillQuickStats(BossInfo info)
    {
        _quickStats.QueueFreeChildren();
        foreach (var (label, value) in QuickStats(info))
        {
            var cell = Ui.VBox(0);
            cell.MouseFilter = MouseFilterEnum.Ignore;
            cell.AddChild(Ui.Label(label, "Caption"));
            var v = Ui.Label(value, "ValueLabel");
            v.AddThemeColorOverride("font_color", LauncherTheme.Bone);
            v.CustomMinimumSize = new Vector2(0, 0);
            v.ClipText = true;
            v.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            v.MaxLinesVisible = 1;
            cell.AddChild(v);
            cell.CustomMinimumSize = new Vector2(Math.Min(260, 40 + value.Length * 9), 0);
            _quickStats.AddChild(cell);
        }
    }

    /// <summary>HP, souls and weakness from the infobox, as short plain text for the showcase.</summary>
    static IEnumerable<(string Label, string Value)> QuickStats(BossInfo info)
    {
        foreach (var (label, keys) in new[] { ("HP", new[] { "hp", "health" }), ("SOULS", new[] { "soul" }), ("WEAK TO", new[] { "weak" }) })
        {
            var row = info.Stats.FirstOrDefault(s => keys.Any(k => s.Label.Contains(k, StringComparison.OrdinalIgnoreCase)));
            if (row.Value == null) continue;
            string plain = Wikitext.PlainText(row.Value).Replace('\n', ' ').Trim();
            if (plain.Length == 0) continue;
            if (plain.Length > 40) plain = plain[..39] + "…";
            yield return (label, plain);
        }
    }

    // ---- Shared loading -----------------------------------------------------------------------------------------

    /// <summary>
    /// Loads a lord's model onto a stage, as the Bosses page and the Codex's boss pages both show it: model, pose,
    /// view_yaw and effects. <paramref name="current"/> says whether the request still stands. False when nothing was
    /// shown; with <paramref name="mannequin"/> a stand-in says why instead.
    /// </summary>
    internal static async Task<bool> ShowModel(CharacterView stage, Game game, BossEntry boss, Func<bool> current, bool mannequin = true)
    {
        var entry = BossAssets.Entry(game, boss.Id);
        if ((entry == null || entry.Models.Count == 0) && BossAssets.HumansOf(game, boss.Id) is { Count: > 0 } humans)
        {
            stage.ShowPending();
            DSCollection.Launcher.Model.Models.AssembledCharacter? figures = null;
            try { figures = await CharacterAssets.AssembleFiguresAsync(game, humans); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
            if (!current() || !stage.IsInsideTree()) return false;
            if (figures != null && figures.Parts.Count > 0)
            {
                stage.ShowFigures(figures, humans.Count == 1 ? $"{humans[0].Name}, in their own gear" : string.Join(", ", humans.Select(h => h.Name)));
                return true;
            }
        }
        if (entry == null || entry.Models.Count == 0)
        {
            if (mannequin)
                stage.ShowMannequin(entry == null ? "No model is available for this lord." : "An armoured human: no creature model of their own.");
            return false;
        }
        stage.ShowPending();
        var model = await BossAssets.LoadAsync(game, boss.Id);
        if (!current() || !stage.IsInsideTree()) return false;
        if (model == null)
        {
            if (mannequin) stage.ShowMannequin("No model in this game's files.");
            return false;
        }
        // Height, unless the boss is mostly length (dragons, wolves): outstretched swords don't make a knight "long".
        float span = Math.Max(model.Size.X, model.Size.Z);
        string size = model.Size.Y >= span * 0.5f ? $"{model.Size.Y:0.#} m tall" : $"{span:0.#} m long";
        stage.ShowItem(model.Part, model.Partial ? $"{size}  ·  part of this fight is missing from the game files" : size, Mathf.DegToRad(entry.ViewYaw),
            focus: FocusOf(model.Part, entry.Focus));
        // The Smelter Demon's fire, Gwyn's sword, the Nameless King's lightning (data/bosses/fx.tsv).
        BossFx.Attach(stage, game, boss.Id, model.Part);
        return true;
    }

    /// <summary>
    /// The box round the vertices carried mostly by the bones models.tsv's focus names ("&lt;regex&gt; [room]"), grown by
    /// its room (default 1.3) about its centre. Null without a focus or when no bone matches.
    /// </summary>
    static Aabb? FocusOf(DSCollection.Launcher.Model.Models.PartModel part, string focus)
    {
        var f = focus.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (f.Length == 0) return null;
        var bones = new System.Text.RegularExpressions.Regex(f[0]);
        float room = f.Length > 1 && float.TryParse(f[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float r) ? r : 1.3f;
        var matching = part.NodeNames.Select(n => bones.IsMatch(n.Trim())).ToArray();
        Vector3 min = Vector3.One * float.MaxValue, max = Vector3.One * float.MinValue;
        foreach (var m in part.Meshes)
            for (int v = 0; v * 3 + 2 < m.Positions.Length; v++)
            {
                int best = -1; float weight = -1;
                for (int k = 0; k < 4 && v * 4 + k < m.Weights.Length; k++)
                    if (m.Weights[v * 4 + k] > weight) { weight = m.Weights[v * 4 + k]; best = m.Bones[v * 4 + k]; }
                if (best < 0 || best >= matching.Length || !matching[best]) continue;
                var p = new Vector3(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]);
                min = min.Min(p); max = max.Max(p);
            }
        if (min.X > max.X) return null;
        var size = (max - min) * room;
        return new Aabb((min + max) / 2 - size / 2, size);
    }

    async void LoadInfo(Game game, BossEntry boss, int generation, Func<int> latest, Action<BossInfo> show)
    {
        BossInfo? info = null;
        try { info = await BossInfoAssets.LoadAsync(game, boss); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
        if (generation != latest() || !IsInsideTree() || info == null) return;
        show(info);
    }

    // ---- Boss page ----------------------------------------------------------------------------------------------

    Control BuildDetail()
    {
        _detail = new Control { Visible = false, MouseFilter = MouseFilterEnum.Stop };
        _detail.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var shade = new ColorRect { Color = new Color(0.03f, 0.025f, 0.02f, 0.97f), MouseFilter = MouseFilterEnum.Ignore };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _detail.AddChild(shade);

        var body = Ui.HBox(48);
        var margin = Ui.Margin(body, 72, 26, 72, 24);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _detail.AddChild(margin);

        // Left: the lord, large.
        var left = Ui.VBox(8);
        left.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        left.SizeFlagsStretchRatio = 1.25f;
        var nav = Ui.HBox(14);
        var back = new Button { Text = "‹  ALL LORDS", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        back.Pressed += CloseDetail;
        nav.AddChild(back);
        nav.AddChild(Ui.Spacer());
        var prev = new Button { Text = "‹ PREVIOUS", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        prev.Pressed += () => StepDetail(-1);
        var next = new Button { Text = "NEXT ›", ThemeTypeVariation = "NavButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        next.Pressed += () => StepDetail(1);
        nav.AddChild(prev);
        nav.AddChild(next);
        left.AddChild(nav);
        _detailStage = new CharacterView { SizeFlagsVertical = SizeFlags.ExpandFill, Showcase = true };
        left.AddChild(_detailStage);
        body.AddChild(left);

        // Right: who they are, then everything known about them.
        var right = Ui.VBox(6);
        right.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _detailArea = Ui.Label("", "Caption");
        right.AddChild(_detailArea);
        _detailName = Ui.Label("", "HeaderLarge");
        _detailName.AddThemeFontSizeOverride("font_size", 40);
        _detailName.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        _detailName.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        right.AddChild(_detailName);
        _detailStatus = Ui.Label("", "Caption");
        right.AddChild(_detailStatus);
        right.AddChild(Ui.Rule(560, jewel: true));
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _detailText = Ui.VBox(14);
        _detailText.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(_detailText);
        right.AddChild(scroll);
        body.AddChild(right);
        return _detail;
    }

    void OpenDetail(BossEntry boss)
    {
        _detailBoss = boss;
        int generation = ++_detailGeneration;
        bool felled = Felled.Contains(boss.Id);
        _detailArea.Text = boss.Area.ToUpperInvariant();
        _detailName.Text = boss.Name;
        _detailStatus.Text = string.Join("  ·  ", new[] { felled ? "FELLED" : "NOT YET FELLED", boss.Dlc ? "DLC" : boss.Optional ? "OPTIONAL" : "" }.Where(s => s.Length > 0));
        _detailStatus.AddThemeColorOverride("font_color", felled ? LauncherTheme.Accent : LauncherTheme.TextDim);
        _detailText.QueueFreeChildren();
        _detailText.AddChild(Ui.Label("Reading…", "DimLabel"));
        // Reopening while the page is still fading out (switching worlds) cancels the fade, which would hide it.
        bool closing = _detailFade is { } running && running.IsRunning() && _closing;
        if (closing) _detailFade!.Kill();
        if (!_detail.Visible || closing)
        {
            _detail.Visible = true;
            if (!closing) _detail.Modulate = new Color(1, 1, 1, 0);
            _closing = false;
            // Once faded in, the list is hidden: nothing of it shows through, and its stage stops drawing.
            var t = _detailFade = CreateTween();
            t.TweenProperty(_detail, "modulate:a", 1f, 0.25f).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            t.TweenCallback(Callable.From(() => { if (_detail.Visible) _main.Visible = false; }));
        }
        var game = _game;
        LoadInfo(game, boss, generation, () => _detailGeneration, FillDetail);
        _ = ShowModel(_detailStage, game, boss, () => generation == _detailGeneration);
    }

    Tween? _detailFade;
    bool _closing;

    void CloseDetail()
    {
        if (_detail == null || !_detail.Visible) return;
        _detailGeneration++;
        _main.Visible = true;
        _detailFade?.Kill();
        _closing = true;
        var t = _detailFade = CreateTween();
        t.TweenProperty(_detail, "modulate:a", 0f, 0.18f);
        t.TweenCallback(Callable.From(() => { _detail.Visible = false; _closing = false; }));
        if (_detailBoss != null && _rows.TryGetValue(_detailBoss.Id, out var row)) row.GrabFocus();
    }

    void StepDetail(int delta)
    {
        if (_detailBoss == null) return;
        var bosses = Bosses;
        int i = bosses.ToList().FindIndex(b => b.Id == _detailBoss.Id);
        if (i < 0 || bosses.Count == 0) return;
        OpenDetail(bosses[(i + delta + bosses.Count) % bosses.Count]);
    }

    void FillDetail(BossInfo info)
    {
        _detailText.QueueFreeChildren();
        if (info.Soul is { } soul)
        {
            _detailText.AddChild(Ui.Label(soul.Name.ToUpperInvariant(), "Caption"));
            var quote = Text($"[i]{Wikitext.Escape(soul.Text)}[/i]", 17);
            quote.AddThemeColorOverride("default_color", new Color(LauncherTheme.Text, 0.85f));
            _detailText.AddChild(quote);
        }
        if (info.Stats.Count > 0)
        {
            var panel = new PanelContainer { ThemeTypeVariation = "Card" };
            var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            grid.AddThemeConstantOverride("h_separation", 18);
            grid.AddThemeConstantOverride("v_separation", 4);
            foreach (var (label, value) in info.AllStats)
            {
                var l = Ui.Label(label.ToUpperInvariant(), "Caption");
                l.VerticalAlignment = VerticalAlignment.Top;
                grid.AddChild(l);
                grid.AddChild(Text(value, 16));
            }
            panel.AddChild(grid);
            _detailText.AddChild(panel);
        }
        if (info.Article.Length > 0) _detailText.AddChild(Text(info.Article, 17));
        else if (info.Soul == null)
            _detailText.AddChild(Ui.Label("Nothing written yet: import the wikis on the Codex page.", "DimLabel"));
        if (info.Credit.Length > 0)
        {
            _detailText.AddChild(new HSeparator());
            var credit = Text(info.Credit, 13);
            credit.AddThemeColorOverride("default_color", LauncherTheme.TextDim);
            _detailText.AddChild(credit);
        }
    }

    /// <summary>Wiki text with its links: links to other wiki pages stay plain here, web links open in the browser.</summary>
    static RichTextLabel Text(string bbcode, int size)
    {
        var rt = CodexUi.Rich(size, selectable: false);
        rt.Text = bbcode;
        rt.MetaClicked += meta => { if (meta.AsString() is { } m && m.StartsWith("web:")) OS.ShellOpen(m[4..]); };
        return rt;
    }
}
