using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Settings in three columns: Display and Sound (ui.json), Games (install folders and saves, launcher.json) and
/// Themes. Every change applies at once and is saved.
/// </summary>
public partial class SettingsPage : Control
{
    readonly UiSettings _ui;
    readonly LauncherSettings _settings;

    /// <summary>Raised after any change, so the shell can apply volume, fullscreen and motion.</summary>
    public event Action? Changed;
    /// <summary>A game's install or save changed: re-read characters.</summary>
    public event Action? GamesChanged;
    /// <summary>The play mode was changed here: the shell repaints every page for it.</summary>
    public event Action<DSCollection.Launcher.Model.Launch.Classic.PlayMode>? PlayModeChanged;
    /// <summary>Classic Mode's default character per game, its own section above Games. Set by the root before the page is added.</summary>
    public ClassicDefaults? ClassicCharacters { get; set; }
    /// <summary>Opens "Bring a character in" (any other character made shared, or merged into it); null hides the section.</summary>
    public Action? BringCharacterIn { get; set; }
    /// <summary>The menu-music import behind Worlds' button and status lines. Set by the root before the page is added.</summary>
    public MenuMusicImports? MenuMusic { get; set; }
    /// <summary>The menu-sound import behind Worlds' "Menu sounds" line. Set by the root before the page is added.</summary>
    public MenuSoundImports? MenuSounds { get; set; }

    public SettingsPage(UiSettings ui, LauncherSettings settings)
    {
        _ui = ui;
        _settings = settings;
    }

    public SettingsPage() : this(new UiSettings(), new LauncherSettings()) { }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        // Follows the pad's focus down to the sections below the fold.
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
        scroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(scroll);
        var page = Ui.VBox(10);
        page.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var titles = Ui.VBox(0);
        titles.AddChild(Ui.Label("Display, sound, travel and where each game lives. Changes are kept at once.", "ItalicLabel"));
        page.AddChild(titles);
        var cols = Ui.HBox(28);
        cols.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        page.AddChild(cols);
        // Narrower sides at large text sizes, so the three columns still fit.
        int side = Accessibility.TextScale > 1.2f ? 56 : 96;
        var m = Ui.Margin(page, side, 20, side, 20);
        m.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(m);

        var left = Column(cols);
        var display = Section(left, "Display");
        HomeBackgroundRow(display);
        Toggle(display, "Fullscreen", _ui.Fullscreen, v => _ui.Fullscreen = v);
        Toggle(display, "Skip the launcher's title screen", _ui.SkipIntro, v => _ui.SkipIntro = v);
        Toggle(display, "Live player count", _ui.LivePlayerCount, v => _ui.LivePlayerCount = v,
            "Home shows how many are playing and in which world. Counts you too, anonymously: only which game is running.");

        AccessibilitySection(left);

        // Frame generation (FrameGeneration below) is cut from launch: not offered.
        var graphics = Section(left, "Graphics");
        GraphicsSection(graphics);

        MinimapSection(left);
        PerformanceSection(left);

        var sound = Section(left, "Sound");
        Slider(sound, "Master", _ui.MasterVolume, v => _ui.MasterVolume = v);
        var musicSlider = Slider(sound, "Music", _ui.MusicVolume, v => _ui.MusicVolume = v);
        // Home's music slider moves the same value.
        VisibilityChanged += () => { if (IsVisibleInTree()) musicSlider.Value = _ui.MusicVolume; };
        Slider(sound, "Effects", _ui.EffectsVolume, v => _ui.EffectsVolume = v);
        Toggle(sound, "Bonfire crackle", _ui.BonfireAmbience, v => _ui.BonfireAmbience = v);
        MusicLock(sound);

        var launch = Section(left, "Travel");
        Toggle(launch, "Skip logos and title screen in game", _ui.AutoBoot, v => _ui.AutoBoot = v,
            "Loads your character straight into the world (needs dscboot.dll). Off: the game starts normally.");
        Toggle(launch, "Play inside the launcher", _ui.PlayInLauncher, v => _ui.PlayInLauncher = v,
            "The game runs inside the launcher's fullscreen window and never leaves it. F1, or L3 (Open launcher) in the game's own start menu on a pad, brings the launcher over the running game. The game must be set to windowed or borderless, not fullscreen.");
        var mode = new OptionButton { MouseDefaultCursorShape = CursorShape.PointingHand };
        mode.AddItem("Cross Mode: one character across all three worlds");
        mode.AddItem("Classic: each game's own characters");
        mode.Selected = (int)_settings.PlayMode;
        var modeNote = Ui.Label(PlayModeNote(_settings.PlayMode), "DimLabel");
        modeNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        mode.ItemSelected += i =>
        {
            _settings.PlayMode = (DSCollection.Launcher.Model.Launch.Classic.PlayMode)(int)i;
            _ui.PlayModeChosen = true;
            _ui.Save();
            modeNote.Text = PlayModeNote(_settings.PlayMode);
            SaveGames();
            PlayModeChanged?.Invoke(_settings.PlayMode);
        };
        launch.AddChild(mode);
        // Home's switch changes the same setting.
        VisibilityChanged += () => { mode.Selected = (int)_settings.PlayMode; modeNote.Text = PlayModeNote(_settings.PlayMode); };
        launch.AddChild(modeNote);

        var difficulty = Section(left, "Difficulty");
        var preset = new OptionButton { MouseDefaultCursorShape = CursorShape.PointingHand };
        foreach (var name in new[] { "Off", "Tiered", "Scaled", "Hard" }) preset.AddItem(name);
        preset.Selected = (int)_settings.Difficulty;
        var presetNote = Ui.Label(DifficultyNote(_settings.Difficulty), "DimLabel");
        presetNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        preset.ItemSelected += i =>
        {
            _settings.Difficulty = (DSCollection.Core.Difficulty.DifficultyPreset)(int)i;
            presetNote.Text = DifficultyNote(_settings.Difficulty);
            SaveGames();
        };
        difficulty.AddChild(preset);
        difficulty.AddChild(presetNote);

        var middle = Column(cols);

        CharactersSection(middle);
        // Cross Mode: a character that was never the shared one can become it, or be merged into it (BringInCard).
        if (BringCharacterIn is { } bringIn)
        {
            var cross = Section(middle, "Cross Mode character");
            var note = Ui.Label("Any of your other characters, Classic ones included, can become the one who travels between the three worlds, or give their gear, spells and souls to the one who does.", "DimLabel");
            note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            cross.AddChild(note);
            var bringButton = new Button { Text = "Bring a character in…", MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
            bringButton.Pressed += bringIn;
            cross.AddChild(bringButton);
        }

        // Classic Mode: which character in each game's own save counts as that game's character.
        if (ClassicCharacters is { } defaults)
        {
            var classic = Section(middle, "Classic Mode characters");
            var note = Ui.Label("Each game's default character in Classic Mode. Home, Equipment, Inventory, Covenants, Journey and the planner all show it.", "DimLabel");
            note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            classic.AddChild(note);
            classic.AddChild(defaults);
            defaults.Refresh();
            VisibilityChanged += () => { if (IsVisibleInTree()) defaults.Refresh(); };
        }
        var games = Section(middle, "Games");
        foreach (var info in GameInfo.All)
        {
            var g = info.Game;
            games.AddChild(Ui.Margin(Ui.Label(WorldStyle.For(g).Title, "HeaderSmall"), 0, 8, 0, 0));
            PathRow(games, "Install folder", () => _settings.InstallDirOf(g), path =>
            {
                _settings.For(g).InstallDir = path;
                SaveGames();
            }, folder: true);
            PathRow(games, "Save", () => _settings.For(g).SavePath ?? "Newest save found automatically", path =>
            {
                _settings.For(g).SavePath = path;
                _settings.For(g).Slot = null;
                SaveGames();
            }, folder: false);
        }

        ControlsSection(middle);

        var right = Column(cols);
        HealthSection(right);
        UpdatesSection(right);
        var themes = Section(right, "Worlds");
        var about = Ui.Label("Each world can have its own backdrop and music. Its menu music comes from your own game; to use your own instead, put background.ogv (Theora video) or a still (png, jpg), and music.ogg, mp3 or wav, into its folder.", "DimLabel");
        about.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        themes.AddChild(about);
        var open = new Button { Text = "Open themes folder", ThemeTypeVariation = "PrimaryButton" };
        open.AddThemeFontSizeOverride("font_size", 15);
        open.Pressed += () =>
        {
            ThemeAssets.EnsureFolders();
            OS.ShellOpen(ThemeAssets.Root);
        };
        themes.AddChild(open);
        MenuMusicRows(themes);
        MenuSoundRow(themes);

        var aboutBox = Section(right, "About");
        var text = Ui.Label($"Dark Souls Hollowed Collection {LauncherRoot.CollectionVersion}\nOne character across Dark Souls Remastered, Dark Souls II: Scholar of the First Sin and Dark Souls III.\nSettings: {LauncherSettings.DefaultDirectory}{(DSCollection.Core.Common.AppDataPaths.Warning is { } w ? $"\n{w}" : "")}", "DimLabel");
        text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        aboutBox.AddChild(text);
        ClipLongChoices(this);
        // One category at a time, as the games' Options window (SettingsPage.Categories.cs).
        GroupIntoCategories(cols);
    }

    public static string PlayModeNote(DSCollection.Launcher.Model.Launch.Classic.PlayMode mode) =>
        mode == DSCollection.Launcher.Model.Launch.Classic.PlayMode.Classic
            ? "Each game starts normally through Steam at its own title screen, with its own characters. No shared character, no mods, no save sync. How it works on Home shows what this moves on this PC."
            : "Your one character travels between the worlds: its save is written before each game starts and read back after. How it works on Home compares it with Classic.";

    /// <summary>
    /// Worlds: each world's backdrop and music line, and "Import menu music from your games" (decodes the menu theme of
    /// every installed game that has no music yet; files already there are kept). The lines follow the import as it runs.
    /// </summary>
    void MenuMusicRows(VBoxContainer themes)
    {
        var import = new Button { Text = "Import menu music from your games", ThemeTypeVariation = "PrimaryButton", MouseDefaultCursorShape = CursorShape.PointingHand };
        import.AddThemeFontSizeOverride("font_size", 15);
        themes.AddChild(import);
        var lines = new Dictionary<DSCollection.Core.Model.Game, Label>();
        foreach (var style in WorldStyle.All)
            themes.AddChild(lines[style.Game] = Ui.Label("", "ItalicLabel"));

        void Refresh(DSCollection.Core.Model.Game g)
        {
            bool art = ThemeAssets.VideoPath(g) != null || ThemeAssets.Image(g) != null;
            bool music = DSCollection.Launcher.Model.Themes.MenuMusicImporter.ExistingMusic(ThemeAssets.FolderOf(g)) != null;
            lines[g].Text = $"{WorldStyle.For(g).Realm}:  {(art ? "backdrop" : "built-in backdrop")}  ·  {MenuMusicImports.Describe(MenuMusic?.Last(g), music)}";
        }
        void RefreshButton() => import.Disabled = MenuMusic == null || MenuMusic.Running;

        foreach (var g in lines.Keys) Refresh(g);
        RefreshButton();
        import.Pressed += () =>
        {
            MenuMusic?.Start();
            MenuSounds?.Start();
            RefreshButton();
        };
        if (MenuMusic is { } imports)
        {
            Action<DSCollection.Launcher.Model.Themes.MenuMusicResult> changed = r =>
            {
                if (!IsInstanceValid(this)) return;
                Refresh(r.Game);
                // Posted before the run's task completes: look again once it has.
                Callable.From(RefreshButton).CallDeferred();
            };
            imports.Changed += changed;
            TreeExiting += () => imports.Changed -= changed;
        }
    }

    /// <summary>
    /// Worlds: the menu sounds' line, each file with its size or "built-in" (the synthesized chime), and the import's
    /// status. The import button above runs this import too.
    /// </summary>
    void MenuSoundRow(VBoxContainer themes)
    {
        var line = Ui.Label("", "ItalicLabel");
        line.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        themes.AddChild(line);
        void Refresh() => line.Text = MenuSoundImports.Describe(MenuSounds?.Last, ThemeAssets.Common);
        Refresh();
        if (MenuSounds is { } imports)
        {
            Action<DSCollection.Launcher.Model.Themes.MenuSoundResult> changed = _ =>
            {
                if (IsInstanceValid(this)) Refresh();
            };
            imports.Changed += changed;
            TreeExiting += () => imports.Changed -= changed;
        }
    }

    /// <summary>Music: each world's own (crossfaded on a switch), or one world's track kept everywhere.</summary>
    void MusicLock(VBoxContainer box)
    {
        var worlds = new DSCollection.Core.Model.Game?[] { null, DSCollection.Core.Model.Game.Dsr, DSCollection.Core.Model.Game.Ds2, DSCollection.Core.Model.Game.Ds3 };
        var row = Ui.HBox(16);
        var name = Ui.Label("Music", "BodyLabel");
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(name);
        var pick = new OptionButton { MouseDefaultCursorShape = CursorShape.PointingHand };
        foreach (var w in worlds) pick.AddItem(w is { } g ? $"Always {WorldStyle.For(g).Realm}" : "Each world's own");
        pick.Selected = Array.IndexOf(worlds, _ui.MusicLock);
        pick.ItemSelected += i => { _ui.MusicLock = worlds[(int)i]; Commit(); };
        row.AddChild(pick);
        box.AddChild(row);
    }

    /// <summary>The frame rate cap for all three games (dscboot [fps], docs/research/fps-unlock.md).</summary>
    void FrameRateCap(VBoxContainer box)
    {
        var choices = DSCollection.Core.Launch.FpsSettings.Choices;
        var row = Ui.HBox(16);
        var name = Ui.Label("Frame rate cap", "BodyLabel");
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(name);
        var pick = new OptionButton { MouseDefaultCursorShape = CursorShape.PointingHand };
        foreach (var cap in choices) pick.AddItem(cap == DSCollection.Core.Launch.FpsSettings.Native ? "60 (as shipped)" : $"{cap} FPS");
        int current = DSCollection.Core.Launch.FpsSettings.Normalize(_ui.FrameRateCap);
        for (int i = 0; i < choices.Count; i++) if (choices[i] == current) pick.Selected = i;
        pick.ItemSelected += i => { _ui.FrameRateCap = choices[(int)i]; Commit(); };
        row.AddChild(pick);
        box.AddChild(row);
        var note = Ui.Label("All three games, from the next Travel. Game speed, ladders, jumps, sprinting and durability stay as at 60. Turn the game's own vsync off and play borderless for more than 60.", "DimLabel");
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        box.AddChild(Ui.Margin(note, 4, -6, 0, 4));
    }

    /// <summary>
    /// NVIDIA Smooth Motion per game (framegen.json, FrameGenSettings), applied by FrameGenStep for a Collection boot only.
    /// Greyed out with FrameGenStep.Unavailable's reason when this PC cannot use it yet.
    /// </summary>
    void FrameGeneration(VBoxContainer box)
    {
        var settings = DSCollection.Launcher.Model.Launch.FrameGenSettings.Load();
        box.AddChild(Ui.Margin(Ui.Label("Frame generation (NVIDIA Smooth Motion)", "BodyLabel"), 0, 8, 0, 0));
        bool anyEditable = false;
        foreach (var info in GameInfo.All)
        {
            var g = info.Game;
            // Editable, State (as the driver has it now) and why not, per game (FrameGenStep.ToggleFor).
            var toggle = DSCollection.Launcher.Model.Launch.FrameGenStep.ToggleFor(g);
            if (!toggle.Editable)
            {
                box.AddChild(Ui.Label($"{WorldStyle.For(g).Title}: {toggle.State}", "BodyLabel"));
                if (toggle.Hint is { } hint)
                {
                    var why = Ui.Label(char.ToUpperInvariant(hint[0]) + hint[1..] + ".", "DimLabel");
                    why.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                    box.AddChild(Ui.Margin(why, 4, -6, 0, 4));
                }
                continue;
            }
            anyEditable = true;
            var t = new CheckButton
            {
                Text = WorldStyle.For(g).Title,
                ButtonPressed = settings.IsOn(g),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
            };
            t.Toggled += v =>
            {
                settings.Set(g, v);
                try { settings.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning(ex.Message); }
            };
            box.AddChild(t);
        }
        var note = Ui.Label(anyEditable
                ? "The driver doubles the frames each game shows, only while it runs from here. Pair it with the 120 FPS cap: 240 on screen."
                : "With Smooth Motion, a 120 FPS cap shows 240 on screen.",
            "DimLabel");
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        box.AddChild(Ui.Margin(note, 4, -6, 0, 4));
    }

    void SaveGames()
    {
        try { _settings.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning(ex.Message); }
        GamesChanged?.Invoke();
    }

    // Home background: the animated bonfire scene (default) or Simple, each world's official art held still.
    void HomeBackgroundRow(VBoxContainer box)
    {
        var row = Ui.HBox(16);
        var name = Ui.Label("Home background", "BodyLabel");
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(name);
        var pick = new OptionButton { MouseDefaultCursorShape = CursorShape.PointingHand };
        pick.AddItem("Bonfire scene");
        pick.AddItem("Game art");
        pick.Selected = (int)_ui.HomeBackground;
        row.AddChild(pick);
        box.AddChild(row);
        var note = Ui.Label("", "DimLabel");
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        box.AddChild(Ui.Margin(note, 4, -6, 0, 4));
        void Describe() => note.Text = _ui.HomeBackground == HomeBackground.Simple
            ? "Simple: each world's art as a still, with no 3D scene or moving embers. Lightest on your PC. The official art comes once from the Steam store; pick your own for each world below."
            : "Your character resting at each world's bonfire, in its hub, with the fire and embers alive.";
        Describe();
        pick.ItemSelected += i => { _ui.HomeBackground = (HomeBackground)(int)i; Describe(); Commit(); };
        foreach (var g in new[] { Game.Ds3, Game.Ds2, Game.Dsr }) GameArtRow(box, g);
    }

    /// <summary>
    /// A world's art: its official art, any picture in its wallpapers folder, or a picture of the player's own (copied in
    /// there). The art is Simple's backdrop and the Continue card's picture, filled to the screen the way the official art is.
    /// </summary>
    void GameArtRow(VBoxContainer box, Game game)
    {
        var row = Ui.HBox(14);
        var picture = new TextureRect
        {
            CustomMinimumSize = new Vector2(80, 45), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered, ClipContents = true, MouseFilter = MouseFilterEnum.Ignore,
            TextureFilter = TextureFilterEnum.LinearWithMipmaps,
        };
        var well = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        well.AddThemeStyleboxOverride("panel", LauncherTheme.Box(new Color(0, 0, 0, 0.6f), new Color(LauncherTheme.Accent, 0.3f), 1, 0, 0));
        well.AddChild(picture);
        row.AddChild(well);
        var name = Ui.Label($"{WorldStyle.For(game).Title} art", "BodyLabel");
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        name.VerticalAlignment = VerticalAlignment.Center;
        row.AddChild(name);
        var pick = new OptionButton { MouseDefaultCursorShape = CursorShape.PointingHand, SizeFlagsVertical = SizeFlags.ShrinkCenter, FitToLongestItem = false, CustomMinimumSize = new Vector2(190, 0) };
        pick.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        pick.ClipText = true;
        row.AddChild(pick);
        box.AddChild(row);

        string key = game.ToString();
        List<string> files = [];
        int fills = 0;
        void Fill()
        {
            files = ThemeAssets.Wallpapers(game).ToList();
            _ui.GameArt.TryGetValue(key, out var chosen);
            pick.Clear();
            pick.AddItem("Official art");
            foreach (var f in files) pick.AddItem(Path.GetFileNameWithoutExtension(f));
            pick.AddItem("Your own picture…");
            int at = chosen is { } c ? files.FindIndex(f => string.Equals(f, c, StringComparison.OrdinalIgnoreCase)) : -1;
            pick.Selected = at + 1;
            // Decoded on a worker: three 4K key arts held the launcher's start up ~0.4 s for these thumbnails.
            int version = ++fills;
            ThemeAssets.KeyArtLater(game, texture => { if (version == fills && IsInstanceValid(picture)) picture.Texture = texture; });
        }
        void Choose(string? file)
        {
            if (file == null) _ui.GameArt.Remove(key);
            else _ui.GameArt[key] = file;
            Fill();
            Commit();
        }
        Fill();
        pick.ItemSelected += i =>
        {
            if (i == 0) Choose(null);
            else if (i <= files.Count) Choose(files[(int)i - 1]);
            else
            {
                // Back to what was chosen until a picture is picked: the dialog may be cancelled.
                Fill();
                var dialog = new FileDialog
                {
                    FileMode = FileDialog.FileModeEnum.OpenFile,
                    Access = FileDialog.AccessEnum.Filesystem,
                    Filters = ["*.jpg, *.jpeg, *.png, *.webp ; Pictures"],
                    Title = $"A picture for {WorldStyle.For(game).Title}",
                    UseNativeDialog = true,
                };
                dialog.FileSelected += path =>
                {
                    dialog.QueueFree();
                    if (ThemeAssets.ImportWallpaper(game, path) is { } added) Choose(added);
                };
                dialog.Canceled += dialog.QueueFree;
                AddChild(dialog);
                dialog.PopupCentered(new Vector2I(900, 600));
            }
        };
        // Pictures dropped into the folder by hand show up the next time Settings opens.
        VisibilityChanged += () => { if (IsVisibleInTree()) Fill(); };
    }

    void Commit()
    {
        _ui.Save();
        Changed?.Invoke();
    }

    static VBoxContainer Column(HBoxContainer cols)
    {
        var c = Ui.VBox(24);
        c.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        cols.AddChild(c);
        return c;
    }

    static string DifficultyNote(DSCollection.Core.Difficulty.DifficultyPreset p) => p switch
    {
        DSCollection.Core.Difficulty.DifficultyPreset.Off => "Every game keeps its own enemies and files; area tiers are shown here only.",
        DSCollection.Core.Difficulty.DifficultyPreset.Tiered => "Enemies as shipped; DS1 and DS3 show a tier line under each area name.",
        DSCollection.Core.Difficulty.DifficultyPreset.Scaled => "Single-player: outgrown DS1/DS3 areas rise to one tier below yours, with the tier line. Never easier.",
        _ => "Single-player: outgrown DS1/DS3 areas rise to your tier, with the tier line. Never easier.",
    };

    static VBoxContainer Section(VBoxContainer column, string title)
    {
        var card = new PanelContainer { ThemeTypeVariation = "Card" };
        var box = Ui.VBox(10);
        card.AddChild(box);
        box.AddChild(Ui.Label(title, "SectionTitle"));
        column.AddChild(card);
        return box;
    }

    void Toggle(VBoxContainer box, string label, bool value, Action<bool> set, string? note = null)
    {
        var t = new CheckButton { Text = label, ButtonPressed = value, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        t.Toggled += v => { set(v); Commit(); };
        box.AddChild(t);
        if (note != null)
        {
            var n = Ui.Label(note, "DimLabel");
            n.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            box.AddChild(Ui.Margin(n, 4, -6, 0, 4));
        }
    }

    HSlider Slider(VBoxContainer box, string label, float value, Action<float> set)
    {
        var row = Ui.HBox(16);
        var name = Ui.Label(label, "BodyLabel");
        name.CustomMinimumSize = new Vector2(90, 0);
        row.AddChild(name);
        var s = new HSlider { MinValue = 0, MaxValue = 1, Step = 0.01, Value = value, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        var pct = Ui.Label($"{value * 100:0}", "ValueLabel", HorizontalAlignment.Right);
        pct.CustomMinimumSize = new Vector2(40, 0);
        s.ValueChanged += v => { set((float)v); pct.Text = $"{v * 100:0}"; Changed?.Invoke(); };
        s.DragEnded += _ => _ui.Save();
        row.AddChild(s);
        row.AddChild(pct);
        box.AddChild(row);
        return s;
    }

    void PathRow(VBoxContainer box, string label, Func<string> current, Action<string> set, bool folder)
    {
        var row = Ui.HBox(10);
        var name = Ui.Label(label, "DimLabel");
        name.CustomMinimumSize = new Vector2(100, 0);
        row.AddChild(name);
        var value = Ui.Label(current(), "DimLabel");
        value.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        value.ClipText = true;
        value.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        value.TooltipText = value.Text;
        value.MouseFilter = MouseFilterEnum.Pass;
        row.AddChild(value);
        var browse = new Button { Text = "Change…" };
        browse.Pressed += () =>
        {
            var dialog = new FileDialog
            {
                FileMode = folder ? FileDialog.FileModeEnum.OpenDir : FileDialog.FileModeEnum.OpenFile,
                Access = FileDialog.AccessEnum.Filesystem,
                UseNativeDialog = true,
                Title = label,
            };
            if (!folder) dialog.Filters = ["*.sl2 ; Dark Souls saves", "*.dscol ; Seamless Co-op saves"];
            void Picked(string path)
            {
                set(path);
                value.Text = value.TooltipText = current();
                dialog.QueueFree();
            }
            if (folder) dialog.DirSelected += Picked; else dialog.FileSelected += Picked;
            dialog.Canceled += dialog.QueueFree;
            AddChild(dialog);
            dialog.PopupCentered(new Vector2I(900, 600));
        };
        row.AddChild(browse);
        box.AddChild(row);
    }
}
