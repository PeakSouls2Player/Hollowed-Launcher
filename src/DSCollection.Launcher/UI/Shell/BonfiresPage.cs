using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Difficulty;
using DSCollection.Launcher.Model.Hubs;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The bonfire browser: every area of Lordran, Drangleic and Lothric with its difficulty tier (data/difficulty), filtered
/// by tier against the character's own tier, with the bonfires the character has lit. DSR's bonfires are not read from
/// the save yet, so its areas show without them. Travel to a bonfire needs the boot DLL to set the spawn bonfire
/// ("Skip title screen on game launch"), so the button stays disabled until then.
/// </summary>
public partial class BonfiresPage : Control
{
    readonly Roster _roster;
    readonly LauncherSettings _settings;
    readonly BonfireBrowser _browser = new();
    readonly HashSet<int> _tiers = [];
    readonly Dictionary<int, Button> _chips = new();
    Game? _game;
    bool _litOnly;
    bool _tiersChosen;
    Label _tierNumeral = null!, _tierWhy = null!, _who = null!;
    VBoxContainer _list = null!;

    public event Action<Game>? WorldFocused;

    /// <summary>Follows the world chosen on Home, like BossesPage (null = all worlds).</summary>
    public void Show(Game? game)
    {
        _game = game;
        if (_worldTabs.TryGetValue(game ?? AllWorlds, out var tab)) tab.SetPressedNoSignal(true);
        Rebuild();
    }

    const Game AllWorlds = (Game)(-1);
    readonly Dictionary<Game, Button> _worldTabs = new();

    public BonfiresPage(Roster roster, LauncherSettings settings)
    {
        _roster = roster;
        _settings = settings;
    }

    public BonfiresPage() : this(null!, new LauncherSettings()) { }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var col = Ui.VBox(16);
        var margin = Ui.Margin(col, 96, 36, 96, 28);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);

        var head = Ui.HBox(28);
        var titles = Ui.VBox(0);
        titles.AddChild(Ui.Label("TRAVEL BY BONFIRE", "Caption"));
        titles.AddChild(Ui.Label("Bonfires", "TitleLabel"));
        _who = Ui.Label("", "ItalicLabel");
        titles.AddChild(_who);
        head.AddChild(titles);
        head.AddChild(Ui.Spacer());
        var tierBox = Ui.VBox(0);
        tierBox.AddChild(Ui.Label("YOUR TIER", "Caption", HorizontalAlignment.Right));
        _tierNumeral = Ui.Label("—", "TitleLabel", HorizontalAlignment.Right);
        tierBox.AddChild(_tierNumeral);
        _tierWhy = Ui.Label("", "ItalicLabel", HorizontalAlignment.Right);
        tierBox.AddChild(_tierWhy);
        head.AddChild(tierBox);
        col.AddChild(head);

        // Tier chips I-X in their colours; worlds; lit only.
        var filters = Ui.HBox(6);
        filters.AddChild(Ui.Label("TIER", "Caption"));
        for (int t = TierStyle.Min; t <= TierStyle.Max; t++)
        {
            int tier = t;
            var chip = new Button { Text = TierStyle.Numeral(t), ToggleMode = true, CustomMinimumSize = new Vector2(44, 30), MouseDefaultCursorShape = CursorShape.PointingHand, TooltipText = $"Tier {t}" };
            chip.AddThemeColorOverride("font_color", new Color(TierStyle.Colour(t), 0.55f));
            chip.AddThemeColorOverride("font_pressed_color", new Color(TierStyle.Colour(t)));
            chip.AddThemeColorOverride("font_hover_color", new Color(TierStyle.Colour(t)));
            chip.Toggled += on => { _tiersChosen = true; if (on) _tiers.Add(tier); else _tiers.Remove(tier); Rebuild(); };
            _chips[t] = chip;
            filters.AddChild(chip);
        }
        filters.AddChild(Ui.Spacer());
        var worlds = Ui.HBox(24);
        filters.AddChild(worlds);
        var group = new ButtonGroup();
        foreach (var (label, game) in new (string, Game?)[] { ("All worlds", null), ("Lordran", Game.Dsr), ("Drangleic", Game.Ds2), ("Lothric", Game.Ds3) })
        {
            var b = new Button { Text = label, ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = group, ButtonPressed = game == null, MouseDefaultCursorShape = CursorShape.PointingHand };
            b.Pressed += () => { _game = game; Rebuild(); if (game is Game g) WorldFocused?.Invoke(g); };
            _worldTabs[game ?? AllWorlds] = b;
            worlds.AddChild(b);
        }
        var lit = new CheckBox { Text = "Lit only", MouseDefaultCursorShape = CursorShape.PointingHand };
        lit.Toggled += on => { _litOnly = on; Rebuild(); };
        filters.AddChild(lit);
        col.AddChild(filters);
        col.AddChild(Ui.Rule(1400));

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _list = Ui.VBox(18);
        _list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(_list);
        col.AddChild(scroll);

        if (_roster != null) _roster.Changed += Rebuild;
        Rebuild();
    }

    public override void _ExitTree()
    {
        if (_roster != null) _roster.Changed -= Rebuild;
    }

    DSCollection.Launcher.Model.Saves.LoadedCharacter? Character(Game g) => _roster?.Of(g);

    void Rebuild()
    {
        if (_list == null) return;
        _list.QueueFreeChildren();
        if (!_browser.HasData)
        {
            _list.AddChild(Ui.Label("No tier table found (data/difficulty/area-tiers.tsv).", "DimLabel"));
            return;
        }

        var info = BonfireBrowser.TierOf(Character);
        _tierNumeral.Text = TierStyle.Numeral(info.Tier);
        _tierNumeral.AddThemeColorOverride("font_color", new Color(TierStyle.Colour(info.Tier)));
        _tierNumeral.AddThemeFontOverride("font", LauncherTheme.Display);
        _tierWhy.Text = $"{(info.Level is int l ? $"Level {l}" : "Level unknown")}  ·  best weapon {info.BestUpgradeShare * 100:0}% upgraded";
        _who.Text = $"{_roster?.Home?.Character.Name ?? "Your character"}  ·  difficulty {Preset(_settings.Difficulty)}";

        // Until the player picks tiers, show their own tier and one either side.
        if (!_tiersChosen)
        {
            _tiers.Clear();
            for (int t = Math.Max(TierStyle.Min, info.Tier - 1); t <= Math.Min(TierStyle.Max, info.Tier + 1); t++) _tiers.Add(t);
            foreach (var (t, chip) in _chips) chip.SetPressedNoSignal(_tiers.Contains(t));
        }

        var rows = _browser.Rows(Character, info.Tier, _settings.Difficulty, _tiers.Count > 0 ? _tiers : null, _game, _litOnly);
        if (rows.Count == 0)
        {
            _list.AddChild(Ui.Label(_litOnly ? "No lit bonfires at these tiers." : "No areas at these tiers.", "DimLabel"));
            return;
        }
        foreach (var byTier in rows.GroupBy(r => r.EffectiveTier))
        {
            var heading = Ui.HBox(12);
            var name = Ui.Label($"TIER {TierStyle.Numeral(byTier.Key)}", "HeaderMedium");
            name.AddThemeColorOverride("font_color", new Color(TierStyle.Colour(byTier.Key)));
            name.AddThemeFontOverride("font", LauncherTheme.Display);
            heading.AddChild(name);
            heading.AddChild(Ui.Label(Bands[byTier.Key - 1], "DimLabel"));
            _list.AddChild(heading);
            var grid = new GridContainer { Columns = 3, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            grid.AddThemeConstantOverride("h_separation", 12);
            grid.AddThemeConstantOverride("v_separation", 12);
            foreach (var row in byTier) grid.AddChild(Card(row));
            _list.AddChild(grid);
        }
        Ui.EnterPage(_list, reduceMotion: true);
    }

    static readonly string[] Bands = ["levels 1-15", "levels 16-25", "levels 26-35", "levels 36-45", "levels 46-55", "levels 56-65", "levels 66-80", "levels 81-100", "levels 101-125", "levels 126 and up"];

    static string Preset(DifficultyPreset p) => p switch
    {
        DifficultyPreset.Off => "off (vanilla enemies)",
        DifficultyPreset.Tiered => "tiered",
        DifficultyPreset.Scaled => "scaled",
        _ => "hard",
    };

    // The games' own warp-menu pictures (DS3, DS2), read once in the background and decoded as cards need them.
    static Task<BonfireImages?>? _images, _ds2Images;
    static readonly Dictionary<int, Texture2D?> Pictures = new();

    Task<BonfireImages?> Images() => Images(_settings);

    /// <summary>DS3's bonfire table and warp pictures, loaded once for every page (the loading screen uses them too).</summary>
    internal static Task<BonfireImages?> Images(LauncherSettings settings) => _images ??= Task.Run(() =>
    {
        try { return BonfireImages.LoadDs3(settings.ResolveDs3Regulation(), settings.ResolveDs3DataDirs()); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    });

    internal static Task<BonfireImages?> Ds2Images(LauncherSettings settings) => _ds2Images ??= Task.Run(() =>
    {
        try { return BonfireImages.LoadDs2(settings.ResolveDs2MenuDirs()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    });

    /// <summary>A warp picture as a texture (cached), or null when the menu files are not there.</summary>
    internal static Texture2D? Picture(BonfireImages images, int imageId)
    {
        if (Pictures.TryGetValue(imageId, out var cached)) return cached;
        Texture2D? tex = null;
        if (images.Dds(imageId) is { } dds) tex = FromDds(dds);
        return Pictures[imageId] = tex;
    }

    /// <summary>
    /// A picture from its DDS. DS2's sit in the corner of a larger transparent texture, so the picture is cut to the
    /// part that is drawn.
    /// </summary>
    static Texture2D? FromDds(byte[] dds)
    {
        var image = new Image();
        if (image.LoadDdsFromBuffer(dds) != Error.Ok) return null;
        if (image.IsCompressed()) image.Decompress();
        var used = image.GetUsedRect();
        if (used.Size.X > 16 && used.Size.Y > 16 && used.Size != image.GetSize()) image = image.GetRegion(used);
        return ImageTexture.CreateFromImage(image);
    }

    /// <summary>
    /// The wikis' picture of a place (the Codex's local cache): DSR has no warp pictures in the game, and DS2's are
    /// small, so these come first for them. Returns false when the wikis have none. Set by LauncherRoot.
    /// </summary>
    public Func<string, Game, TextureRect, bool>? WikiPicture { get; set; }

    /// <summary>Puts the area's picture (its first lit bonfire's, else its first bonfire's) into <paramref name="frame"/>.</summary>
    async void LoadPicture(AreaRow row, TextureRect frame)
    {
        if (row.Game is Game.Dsr or Game.Ds2 && WikiPicture?.Invoke(row.Area, row.Game, frame) == true) return;
        if (row.Game is not (Game.Ds3 or Game.Ds2) || row.Bonfires.Count == 0) return;
        var images = await (row.Game == Game.Ds3 ? Images() : Ds2Images(_settings));
        if (images == null) return;
        var pick = row.Bonfires.OrderByDescending(b => b.Lit).Select(b => images.ImageOf(b.Bonfire.Id)).FirstOrDefault(i => i != null);
        if (pick is not int id) return;
        // DS2 bonfire ids and DS3 picture ids overlap (10650 is both), so DS2's are kept apart in the cache.
        int key = row.Game == Game.Ds2 ? -id : id;
        if (!Pictures.TryGetValue(key, out var tex))
        {
            var dds = await Task.Run(() => images.Dds(id));
            if (!IsInstanceValid(frame)) return;
            if (!Pictures.TryGetValue(key, out tex))
            {
                tex = dds != null ? FromDds(dds) : null;
                Pictures[key] = tex;
            }
        }
        if (tex == null || !IsInstanceValid(frame)) return;
        frame.Texture = tex;
        frame.Visible = true;
        // The stand-in (sky and the area's name) would show through a dimmed picture.
        foreach (var other in frame.GetParent().GetChildren().OfType<CanvasItem>())
            if (other != frame) other.Visible = false;
        frame.Modulate = new Color(1, 1, 1, 0);
        frame.CreateTween().TweenProperty(frame, "modulate:a", row.LitCount > 0 ? 1f : 0.45f, 0.4f);
    }

    Control Card(AreaRow row)
    {
        var colour = new Color(TierStyle.Colour(row.EffectiveTier));
        var edgeColour = row.EffectiveTier == 1 ? new Color(colour, 0.6f) : colour; // tier I's near-white would outshine the gold
        // Focusable so a pad can walk the grid (the list scrolls with it).
        var card = new PanelContainer { ThemeTypeVariation = row.LitCount > 0 ? "Card" : "CardDim", CustomMinimumSize = new Vector2(420, 96), SizeFlagsHorizontal = SizeFlags.ExpandFill, FocusMode = FocusModeEnum.All };
        var edge = Ui.HBox(10);
        card.AddChild(edge);
        edge.AddChild(new ColorRect { Color = edgeColour, CustomMinimumSize = new Vector2(2, 0), SizeFlagsVertical = SizeFlags.ExpandFill });
        var col = Ui.VBox(3);
        col.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        edge.AddChild(col);
        // The game's own warp-menu picture of the place (DS3, DS2), dimmed while no bonfire there is lit. Every card keeps
        // the frame so the grid stays even: until a picture arrives (or where the game has none, DSR) it shows the
        // world's sky.
        var style = WorldStyle.For(row.Game);
        var frame = new Control { CustomMinimumSize = new Vector2(0, 150), ClipContents = true };
        var sky = new Gradient();
        sky.SetColor(0, style.SkyTop.Lerp(style.Glow, 0.12f));
        sky.SetColor(1, style.SkyBottom.Darkened(0.4f));
        frame.AddChild(new TextureRect
        {
            AnchorRight = 1, AnchorBottom = 1, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
            Texture = new GradientTexture2D { Gradient = sky, FillFrom = new Vector2(0.5f, 0), FillTo = new Vector2(0.5f, 1), Width = 8, Height = 64 },
            Modulate = new Color(1, 1, 1, row.LitCount > 0 ? 0.9f : 0.5f),
        });
        var initial = Ui.Label(row.Area.ToUpperInvariant(), "Caption", HorizontalAlignment.Center);
        initial.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        initial.AddThemeFontSizeOverride("font_size", 18);
        initial.AddThemeColorOverride("font_color", new Color(style.Glow, 0.35f));
        initial.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        frame.AddChild(initial);
        var picture = new TextureRect
        {
            AnchorRight = 1, AnchorBottom = 1, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered, Visible = false,
        };
        frame.AddChild(picture);
        // Whichever source fills the picture, the stand-in under it goes (it would show through a dimmed picture).
        picture.VisibilityChanged += () =>
        {
            if (!picture.Visible || picture.Texture == null) return;
            foreach (var other in frame.GetChildren().OfType<CanvasItem>())
                if (other != picture) other.Visible = false;
        };
        col.AddChild(frame);
        LoadPicture(row, picture);
        var top = Ui.HBox(8);
        var realm = Ui.Label(WorldStyle.For(row.Game).Realm.ToUpperInvariant(), "Caption");
        realm.AddThemeFontSizeOverride("font_size", 10);
        realm.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        top.AddChild(realm);
        string chipText = row.EffectiveTier == row.AreaTier ? TierStyle.Numeral(row.AreaTier) : $"{TierStyle.Numeral(row.AreaTier)} → {TierStyle.Numeral(row.EffectiveTier)}";
        var chip = Ui.Label(chipText, "Caption", HorizontalAlignment.Right);
        chip.AddThemeColorOverride("font_color", colour);
        chip.AddThemeFontOverride("font", LauncherTheme.Display);
        chip.TooltipText = row.EffectiveTier == row.AreaTier ? $"Tier {row.AreaTier} area" : $"Tier {row.AreaTier} area, raised to tier {row.EffectiveTier} by the difficulty setting";
        chip.MouseFilter = MouseFilterEnum.Pass;
        top.AddChild(chip);
        col.AddChild(top);

        var name = Ui.Label(row.Area, "BodyLabel");
        name.AddThemeColorOverride("font_color", row.LitCount > 0 ? LauncherTheme.Bone : new Color(LauncherTheme.Text, 0.6f));
        name.ClipText = true;
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        col.AddChild(name);

        if (!row.BonfiresKnown)
        {
            col.AddChild(Ui.Label(row.Game == Game.Dsr ? "No warp bonfire here" : "Bonfires not read from this save yet", "Caption"));
            return card;
        }
        col.AddChild(Ui.Label($"{row.LitCount} of {row.Bonfires.Count} bonfires lit", "Caption"));
        foreach (var b in row.Bonfires.Where(b => b.Lit))
        {
            var line = Ui.HBox(8);
            line.AddChild(new TextureRect { Texture = LauncherTheme.Diamond(8, colour), StretchMode = TextureRect.StretchModeEnum.KeepCentered });
            var bn = Ui.Label(b.Bonfire.Name, "ItalicLabel");
            bn.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            line.AddChild(bn);
            line.AddChild(new Button { Text = "Travel", Disabled = true, TooltipText = "Arrives with bonfire boot", ThemeTypeVariation = "NavButton", Modulate = new Color(1, 1, 1, 0.4f) });
            col.AddChild(line);
        }
        return card;
    }
}
