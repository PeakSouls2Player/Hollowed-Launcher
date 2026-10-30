using DSCollection.Core.Model;
using DSCollection.Core.Wiki;
using DSCollection.Launcher.UI.Codex;
using DSCollection.Launcher.UI.Render;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Lords felled in each world, from the save's defeat flags in play order with the death count.
/// Main bosses first; optional and DLC bosses are marked. No boss art ships with the launcher (see
/// docs: boss images are FromSoftware's), so the cards are typographic; hovering one shows that boss's own 3D model,
/// read from the player's game files (<see cref="BossAssets"/>), on a stage beside the list.
/// </summary>
public partial class BossesPage : Control
{
    readonly Roster _roster;
    Game _game;
    readonly Dictionary<Game, Button> _tabs = new();
    Label _tally = null!, _deaths = null!, _who = null!;
    VBoxContainer _list = null!;
    ScrollContainer _scroll = null!;
    CharacterView _stage = null!;
    Label _stageName = null!, _stageArea = null!;
    VBoxContainer _dossier = null!;
    string? _previewed;
    BossEntry? _pendingPreview;
    int _previewGeneration;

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
        var col = Ui.VBox(18);
        var margin = Ui.Margin(col, 96, 36, 96, 28);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);

        var head = Ui.HBox(28);
        var titles = Ui.VBox(0);
        titles.AddChild(Ui.Label("LORDS FELLED", "Caption"));
        _tally = Ui.Label("", "TitleLabel");
        titles.AddChild(_tally);
        _who = Ui.Label("", "ItalicLabel");
        titles.AddChild(_who);
        head.AddChild(titles);
        head.AddChild(Ui.Spacer());
        var deathsBox = Ui.VBox(0);
        deathsBox.AddChild(Ui.Label("DEATHS", "Caption", HorizontalAlignment.Right));
        _deaths = Ui.Label("", "TitleLabel", HorizontalAlignment.Right);
        deathsBox.AddChild(_deaths);
        head.AddChild(deathsBox);
        col.AddChild(head);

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
        col.AddChild(Ui.Rule(1400));

        // The list on the left, the hovered boss on a turning stage on the right.
        var body = Ui.HBox(28);
        body.SizeFlagsVertical = SizeFlags.ExpandFill;
        _scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _list = Ui.VBox(22);
        _list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _scroll.AddChild(_list);
        body.AddChild(_scroll);

        var stageCol = Ui.VBox(4);
        stageCol.CustomMinimumSize = new Vector2(520, 0);
        stageCol.SizeFlagsHorizontal = SizeFlags.Fill;
        _stageArea = Ui.Label("", "Caption");
        _stageArea.ClipText = true;
        stageCol.AddChild(_stageArea);
        _stageName = Ui.Label("", "TitleLabel");
        _stageName.ClipText = true;
        _stageName.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        stageCol.AddChild(_stageName);
        _stage = new CharacterView { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.4f };
        stageCol.AddChild(_stage);
        // Under the model: the wiki's summary and stats, and the soul's own words.
        var dossierScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _dossier = Ui.VBox(8);
        _dossier.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        dossierScroll.AddChild(_dossier);
        stageCol.AddChild(dossierScroll);
        body.AddChild(stageCol);
        col.AddChild(body);

        // The page is built hidden at start-up; load the first model only once it is on screen.
        VisibilityChanged += () =>
        {
            if (IsVisibleInTree() && _pendingPreview is { } pending) { _pendingPreview = null; Preview(pending); }
        };
        _roster.Changed += Rebuild;
        Show(_game);
    }

    public override void _ExitTree() => _roster.Changed -= Rebuild;

    /// <summary>Follows the world chosen on Home.</summary>
    public void Show(Game game)
    {
        _game = game;
        if (_tabs.TryGetValue(game, out var tab)) tab.SetPressedNoSignal(true);
        Rebuild();
    }

    void Rebuild()
    {
        if (_list == null) return;
        _list.QueueFreeChildren();
        var bosses = BossList.For(_game);
        var c = _roster.Of(_game)?.Character;
        var felled = c?.BossesDefeated.ToHashSet() ?? [];
        int main = bosses.Count(b => !b.Optional && !b.Dlc), mainFelled = bosses.Count(b => !b.Optional && !b.Dlc && felled.Contains(b.Id));
        _tally.Text = $"{bosses.Count(b => felled.Contains(b.Id))} / {bosses.Count}";
        _who.Text = $"{_roster.Home?.Character.Name ?? "Your character"} in {WorldStyle.For(_game).Realm}  ·  {mainFelled} of {main} required lords";
        _deaths.Text = c?.Deaths?.ToString("N0") ?? "—";

        if (bosses.Count == 0)
        {
            _list.AddChild(Ui.Label("No boss list found (data/bosses).", "DimLabel"));
            return;
        }

        // One grid in play order (the TSVs are in play order); each card names its area.
        var grid = new GridContainer { Columns = 3, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 12);
        foreach (var boss in bosses) grid.AddChild(Card(boss, felled.Contains(boss.Id)));
        _list.AddChild(grid);
        Ui.EnterPage(_list, reduceMotion: true);
        // Open on the lord the player is up against: the first one not yet felled (or the first of all).
        if (_previewed == null || bosses.All(b => b.Id != _previewed))
            Preview(bosses.FirstOrDefault(b => !felled.Contains(b.Id)) ?? bosses[0]);
    }

    /// <summary>
    /// Puts a boss on the stage. Sweeping the pointer across the grid only loads the card it settles on; a newer
    /// hover wins over a model still loading.
    /// </summary>
    async void Preview(BossEntry boss)
    {
        if (_previewed == boss.Id) return;
        if (!IsVisibleInTree()) { _pendingPreview = boss; return; }
        _previewed = boss.Id;
        int generation = ++_previewGeneration;
        _stageArea.Text = boss.Area.ToUpperInvariant();
        _stageName.Text = boss.Name;
        _stageName.TooltipText = boss.Name;
        await ToSignal(GetTree().CreateTimer(0.12), SceneTreeTimer.SignalName.Timeout);
        if (generation != _previewGeneration || !IsInsideTree()) return;

        var game = _game;
        ShowDossier(game, boss, generation);
        var entry = BossAssets.Entry(game, boss.Id);
        if (entry == null || entry.Models.Count == 0)
        {
            _stage.ShowMannequin(entry == null ? "No model listed for this lord (data/bosses/models.tsv)." : "An armoured human: no creature model of their own.");
            return;
        }
        _stage.SetStatus("Summoning…");
        var model = await BossAssets.LoadAsync(game, boss.Id);
        if (generation != _previewGeneration || !IsInsideTree()) return;
        if (model == null)
        {
            _stage.ShowMannequin($"{boss.Name}'s model was not found in this game's files.");
            return;
        }
        // Height, unless the boss is mostly length (dragons, wolves): outstretched swords don't make a knight "long".
        float span = Math.Max(model.Size.X, model.Size.Z);
        string size = model.Size.Y >= span * 0.5f ? $"{model.Size.Y:0.#} m tall" : $"{span:0.#} m long";
        _stage.ShowItem(model.Part, model.Partial ? $"{size}  ·  part of this fight is missing from the game files" : $"{size}  ·  drag to turn");
    }

    async void ShowDossier(Game game, BossEntry boss, int generation)
    {
        _dossier.QueueFreeChildren();
        BossInfo? info = null;
        try { info = await BossInfoAssets.LoadAsync(game, boss); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
        if (generation != _previewGeneration || !IsInsideTree() || info == null) return;

        if (info.Summary.Length > 0) _dossier.AddChild(Text(Wikitext.Escape(info.Summary), 16));
        if (info.Stats.Count > 0)
        {
            var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            grid.AddThemeConstantOverride("h_separation", 14);
            grid.AddThemeConstantOverride("v_separation", 2);
            foreach (var (label, value) in info.Stats)
            {
                var l = Ui.Label(label.ToUpperInvariant(), "Caption");
                l.VerticalAlignment = VerticalAlignment.Top;
                grid.AddChild(l);
                grid.AddChild(Text(value, 15));
            }
            _dossier.AddChild(grid);
        }
        if (info.Soul is { } soul)
        {
            _dossier.AddChild(Ui.Label(soul.Name.ToUpperInvariant(), "Caption"));
            _dossier.AddChild(Text($"[i]{Wikitext.Escape(soul.Text)}[/i]", 15));
        }
        if (info.Credit.Length > 0)
        {
            var credit = Text(info.Credit, 12);
            credit.AddThemeColorOverride("default_color", LauncherTheme.TextDim);
            _dossier.AddChild(credit);
        }
        if (_dossier.GetChildCount() == 0)
            _dossier.AddChild(Ui.Label("No description yet: import the wikis on the Codex page.", "DimLabel"));
    }

    /// <summary>Wiki text with its links: other pages stay plain here, web links open in the browser.</summary>
    static RichTextLabel Text(string bbcode, int size)
    {
        var rt = CodexUi.Rich(size, selectable: false);
        rt.Text = bbcode;
        rt.MetaClicked += meta => { if (meta.AsString() is { } m && m.StartsWith("web:")) OS.ShellOpen(m[4..]); };
        return rt;
    }

    Control Card(BossEntry boss, bool felled)
    {
        var card = new PanelContainer { ThemeTypeVariation = felled ? "CardFelled" : "CardDim", CustomMinimumSize = new Vector2(300, 74), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        card.MouseEntered += () => Preview(boss);
        var col = Ui.VBox(2);
        card.AddChild(col);
        var area = Ui.Label(boss.Area.ToUpperInvariant(), "Caption");
        area.ClipText = true;
        area.AddThemeFontSizeOverride("font_size", 10);
        col.AddChild(area);
        var top = Ui.HBox(8);
        var name = Ui.Label(boss.Name, "BodyLabel");
        name.AddThemeColorOverride("font_color", felled ? LauncherTheme.Bone : new Color(LauncherTheme.Text, 0.5f));
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        name.ClipText = true;
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        name.TooltipText = boss.Name;
        name.MouseFilter = MouseFilterEnum.Pass;
        top.AddChild(name);
        if (felled) top.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(10, LauncherTheme.Accent), StretchMode = TextureRect.StretchModeEnum.KeepCentered });
        col.AddChild(top);
        var tags = new List<string> { felled ? "FELLED" : "NOT YET" };
        if (boss.Dlc) tags.Add("DLC");
        else if (boss.Optional) tags.Add("OPTIONAL");
        var tagLabel = Ui.Label(string.Join("  ·  ", tags), "Caption");
        if (!felled) tagLabel.AddThemeColorOverride("font_color", new Color(LauncherTheme.TextDim, 0.6f));
        col.AddChild(tagLabel);
        return card;
    }
}
