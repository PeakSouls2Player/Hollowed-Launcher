using DSCollection.Launcher.Model.Inventory;
using System.Diagnostics;
using DSCollection.Core.Common;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Core.Online;
using DSCollection.Core.Overlay;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Difficulty;
using DSCollection.Launcher.Model.Journey;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.Multiplayer;
using DSCollection.Launcher.UI.Journey;
using DSCollection.Launcher.UI.Codex;
using DSCollection.Launcher.UI.Render;
using DSCollection.Launcher.UI.Saves;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// The main scene and the shell around every page: the world backdrop and its music, the title screen, the top
/// navigation (Home, Character, Bonfires, Map, Bosses, Journey, Codex, Multiplayer, PvP, Settings) with page transitions, and the travel curtain.
/// Wires the launch to the pre-launch steps, the Multiplayer tab's online modes and the skip-title boot DLL.
/// See docs/launcher-ux.md for the design.
/// </summary>
public partial class LauncherRoot : Control
{
    public const string CollectionVersion = "0.9.0-alpha";

    static readonly string[] Pages = ["Home", "Character", "Planner", "Respec", "Appearance", "Inventory", "Covenants", "Bonfires", "Map", "Bosses", "Merchants", "Journey", "Gallery", "Codex", "Multiplayer", "PvP", "Settings", "Saves"];
    // How much each page darkens the world behind it.
    static readonly float[] PageDim = [0f, 0.3f, 0.3f, 0.3f, 0.3f, 0.45f, 0.35f, 0.4f, 0.45f, 0.45f, 0.45f, 0.45f, 0.5f, 0.5f, 0.5f, 0.55f, 0.5f, 0.5f];

    LauncherSettings _settings = null!;
    UiSettings _ui = null!;
    GameLauncher _launcher = null!;
    DSCollection.Launcher.UI.Pvp.PvpPage? _pvpPage;
    CharacterStore _characters = null!;
    ReadBackStep _readBack = null!;
    // The one-character launch flow: offline guard, online guard, the save write in one-character mode, the read-back.
    LauncherWiring _wiring = null!;
    // The Multiplayer tab's hub (co-op / private server starts); made after the launch steps, read when a launch starts.
    MultiplayerHub? _hub;
    ProfileSwitch _profiles = null!;
    ModMountWiring _mods = null!;
    /// <summary>The last launch's request, for the mount recovery when its launch throws.</summary>
    (LaunchRequest Request, DateTime LaunchedUtc)? _lastRequest;
    readonly FrameGenStep _frameGen = new();
    Roster _roster = null!;
    JourneyBook _journey = null!;
    JourneyPage _journeyPage = null!;
    Backdrop _backdrop = null!;
    AudioDirector _audio = null!;
    NavBar _nav = null!;
    Control _chrome = null!, _pageHost = null!;
    readonly List<Control> _pages = [];
    HomePage _home = null!;
    BossesPage _bosses = null!;
    MerchantsPage _merchants = null!;
    MapPage _map = null!;
    CodexPage _codex = null!;
    InventoryScreen _inventory = null!;
    DSCollection.Launcher.UI.Inventory.InventoryBrowser _carried = null!;
    Control? _respecCover;
    LaunchCurtain _curtain = null!;
    PlayModeChooser _chooser = null!;
    QuitPrompt _quitPrompt = null!;
    Game? _travelAfterChoice;
    int _page = -1;
    Game _world;
    bool _launching, _titleShowing;
    // The running boot's last stage ("menus", "loading", "world"); cleared when a trip begins (TravelGate).
    string? _bootStage;
    // A bonfire picked in the game's own Travel menu while its arrival's curtain was still lifting, with the warp it
    // resolved to: run as soon as the curtain has lifted (TravelGate, LauncherRoot.CrossTravel.cs).
    (Game Game, (Game Game, DSCollection.Core.Difficulty.BonfireTier Bonfire)? Warp, (Game Game, DSCollection.Core.Difficulty.BonfireTier Bonfire)? LitFromSave)? _queuedGamePick;
    Task _curtainUp = Task.CompletedTask;
    // The last lines of a launch that did not start, for the travel curtain.
    string? _launchFailure;
    // Why the launch under way never reached the world although it started (the game crashed in its boot, or me3 refused
    // to start it), as the curtain says it; set off the main thread by the boot function. Null: no such failure.
    volatile string? _bootCrash;

    /// <summary>
    /// me3's own last output lines for a DS3 start it refused (me3 exits 0 then, e.g. "require_steam"), from its
    /// last-launch.log; null for other games or when there is nothing to show.
    /// </summary>
    /// <summary>
    /// DSC_BOOT_INI_EXTRA=&lt;file&gt; (test runs only, DevHooks): dscboot.ini text added to every boot the launcher makes, as
    /// <c>dsc boot --ini-extra</c> does: a real Travel test plays a copied save through its [save] redirect (required = 1).
    /// </summary>
    static string? TestBootIni() =>
        DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_BOOT_INI_EXTRA") is { Length: > 0 } f && File.Exists(f) ? File.ReadAllText(f) : null;

    string? StarterOutput(Game game)
    {
        try
        {
            if (_launcher.DefaultStarter(game) is not Me3Starter me3 || !File.Exists(me3.Launch().LogPath)) return null;
            // me3 writes coloured terminal output (ANSI colours, a window-title sequence); its ERROR lines say why
            // (real run 2026-11-03: "require_steam: me3_launcher::steam: error=Steam is required to run this game").
            var lines = File.ReadAllLines(me3.Launch().LogPath)
                .Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"\x1B(\[[0-9;]*[A-Za-z]|\][^\x07]*\x07?)", "").Trim())
                .Where(l => l.Length > 0 && !l.StartsWith('['))
                .ToList();
            var errors = lines.Where(l => l.StartsWith("ERROR", StringComparison.Ordinal)).ToList();
            var shown = (errors.Count > 0 ? errors : lines).TakeLast(errors.Count > 0 ? 2 : 3).ToList();
            return shown.Count == 0 ? null : $"me3 refused to start it: {string.Join(" ", shown)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    public override void _Ready()
    {
        PerfProbe.Mark("root _Ready");
        PerfAllocations.Start();
        PerfProbe.TimeContinuations();
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Theme = LauncherTheme.Create();
        AppIcon.Apply();
        // One launcher at a time: a second start shows the running one (LauncherRoot.Instance.cs).
        if (!ClaimSingleInstance()) return;

        // A packaged launcher's data may live in the package's private folder: say so, and move an older copy out first
        // (the migration may create launcher.json, so before it is read).
        if (AppDataPaths.Warning is { } packagedWarning) GD.PushWarning(packagedWarning);
        // A screenshot or scripted run never moves data (it may point DSC_DATA_DIR at a scratch folder).
        if (!AutomatedRun)
            foreach (var r in PackagedDataMigration.RunAtStartup()) foreach (var line in r.Summary()) GD.Print($"Packaged data: {line}");

        _settings = LauncherSettings.Load();
        _ui = UiSettings.Load();
        PerfProbe.Mark("settings loaded");
        // DSC_PREVIEW_MODE=classic|cross shows that play mode for a screenshot run only (never saved).
        if (AutomatedRun && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_MODE")?.ToLowerInvariant() is { } previewMode && previewMode is "classic" or "cross")
            _settings.PlayMode = previewMode == "classic" ? PlayMode.Classic : PlayMode.Collection;
        if (AutomatedRun && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_CLASSIC_GAME") is { } pg && Enum.TryParse<Game>(pg, true, out var pgame)) _ui.ClassicGame = pgame;
        _world = _ui.World;
        CharacterAssets.Configure(_settings);
        BonfireScene.Configure(_settings);
        // A hub's first cache save waits while a game starts or runs (it reads every texture back: memory the game needs).
        BonfireScene.GameRunning = () => _launching || _inGame || GameSessionActive;
        LaunchCurtain.Configure(_settings.ResolveDs3DataDirs());
        ThemeAssets.EnsureFolders();
        RegisterInput();
        PadBindings.Apply(_ui, GetTree().Root);
        Accessibility.Apply(this, _ui);
        // The games' type: mixed-case Garamond, never tracked capitals (UI/Shell/MenuType.cs).
        if (GetNodeOrNull("MenuType") == null) AddChild(new MenuType { Name = "MenuType" });
        // Drop-downs as the games' option values, between two arrows (UI/Shell/MenuWidgets.cs).
        if (GetNodeOrNull("OptionRows") == null) AddChild(new OptionRows { Name = "OptionRows" });

        _launcher = new GameLauncher(_settings);
        // Steam only proves ownership: the launcher brings its client up itself (in the background) before a Collection start.
        if (OperatingSystem.IsWindows()) _launcher.EnsureSteam = ct => new SteamClient().EnsureRunningAsync(ct);
        // Classic play (each game normally, its own characters): the Classic side's save and game files go in place for
        // the launch and the Collection's come back after it, so everything below always sees the Collection's files.
        // First step, so a Collection launch has the Collection's files back before the save sync reads anything.
        // Mods mount for a Collection session only (docs/research/mod-mount.md 9): the game folders rest vanilla.
        // LauncherWiring.Install (below) recovers a crash's leftover mounts and registers the mount step.
        _mods = new ModMountWiring(_settings);
        _mods.DeferredRecovered += line => GD.Print($"Mods: {line}");
        // Closing the launcher while a game runs must not leave that game's folder mounted: the close handler waits.
        GetTree().AutoAcceptQuit = false;
        _profiles = new ProfileSwitch();
        // Start-up recoveries (play mode, mounts, frame gen, difficulty, private server) put game folders back after a
        // crash. A screenshot or scripted run skips them all: it runs beside the player's own launcher and games.
        if (!AutomatedRun)
            foreach (var line in _profiles.Recover(GameInfo.All.Select(g => g.Game))) GD.Print($"Play mode: {line}");
        // Before anything reads or writes a save: every world's saves that changed since their last backup are backed up
        // (Cross Mode and Classic), so the Saves page can roll any Travel back.
        _launcher.AddStep(TravelBackupStep.For(_settings, _profiles));
        _launcher.AddStep(new PlayModeStep(_profiles, g => ClassicFiles.For(g, _settings, ClassicFiles.CollectionSaveOf(g, _settings)), _mods));
        _launcher.AddStep(new PendingLoadoutStep());
        InstallGraphicsStep();
        // Difficulty (Settings): Scaled/Hard raise DSR/DS3 areas to the character's tier and add the tier line under area
        // names, written into the mod's source files (GearPort's DSR out, Bonfire's ds3-build) before the mods are mounted;
        // Off and online put the shipped values back. DS2: enemy HP in the pack's regulation, put back byte for byte after
        // the game exits (DifficultyRestoreStep) or at the next start. Never the vanilla game folder.
        _launcher.AddStep(new DifficultyStep(_settings,
            () => _roster?.Home == null ? null : BonfireBrowser.TierOf(g => _roster.Of(g)).Tier,
            g => (_hub?.ModeFor(g) ?? OnlineMode.Offline) != OnlineMode.Offline,
            files: g => DifficultyStep.FilesFrom(new ModSources(_settings.ModSourceRoots(), LauncherSettings.DefaultDirectory), g)));
        // Every item's info screen says which game the item is from ("From DS1/DS2/DS3"), in the mod's item text, before the mount.
        _launcher.AddStep(new OriginTagStep(_settings));
        // The one character (DS3's) is written into the game's save before launch and read back after it exits, through
        // the one-character flow (LauncherWiring: offline guard, online guard, a save write that never writes the character
        // over a slot it did not come from). Its guard also decides how the game starts (StarterOverride).
        // Frame gen comes right after the mount (Collection boots only, never fails a boot, restored after the unmount and
        // when a launch does not start). The save write and the read-back take DS3's Collection save by the name me3 plays.
        _wiring = LauncherWiring.Install(_launcher,
            new OneCharacterService(new CharacterStore()) { CollectionSaveName = SaveWriteStep.CollectionSaveNameFrom(_settings) },
            steam: () => SteamOnlineState.Probe(_settings.SteamRoot),
            offServer: LauncherWiring.OffServerStarterFrom(g => _hub?.ModeFor(g) ?? OnlineMode.Offline,
                (g, ct) => _hub?.PrepareLaunchAsync(g, ct) ?? Task.FromResult<Func<Process>?>(null)),
            mods: _mods,
            frameGen: _frameGen,
            recoverAtStartup: !AutomatedRun);
        foreach (var line in _wiring.Recovered) GD.Print($"Mods: {line}");
        PerfProbe.Mark("launch wiring");
        // One look at the running games for both start-up clean-ups below.
        var runningAtStart = AutomatedRun ? null : RunningGame();
        // A private-server DS3 that outlived the last launcher left its steam_appid.txt in the game folder: remove it.
        if (!AutomatedRun && runningAtStart != Game.Ds3)
            try { new Ds3osLauncher(Ds3osInjectorPath).CleanUpLeftovers(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning($"Private server: leftover steam_appid.txt not removed ({ex.Message})"); }
        _ = _wiring.FrameGenRecovery!.ContinueWith(t => GD.Print($"Frame gen: {t.Result}"));
        // A DS2 session the last launcher never saw end left the pack's regulation scaled: put its own bytes back.
        if (!AutomatedRun && runningAtStart != Game.Ds2)
            _ = Task.Run(() => DifficultyStep.RestoreDs2()).ContinueWith(t => { if (t.Result is { } line) GD.Print($"Difficulty: {line}"); });
        // DS3 starts through me3 only for an Offline start without a launch program; only then are me3's prerequisites checked.
        _mods.Me3Required = g => g == Game.Ds3 && (_hub?.ModeFor(g) ?? OnlineMode.Offline) == OnlineMode.Offline
            && string.IsNullOrWhiteSpace(_settings.For(g).LaunchProgram);
        _characters = _wiring.OneCharacter.Store;
        _readBack = _wiring.ReadBack;
        _roster = new Roster(_settings) { Store = _characters };
        _roster.ClassicSlotOf = ClassicSlotOf;
        ApplyRosterMode();
        // The journey records each read of the saves; right after a sync write it records the written save as a baseline.
        _journey = new JourneyBook();
        _launcher.AddStep(new JourneyBaselineStep(_journey, g => IsClassic(g) ? null : JourneySource.Read(g, _settings, _characters.Directory)));
        // The welcome-back card measures each trip from the save as just written (LauncherRoot.Recap.cs).
        InstallRecapStep();

        PerfProbe.Mark("roster + journey");
        _audio = new AudioDirector();
        AddChild(_audio);
        // The wallpaper each world uses, chosen in Settings (LauncherRoot.HomeArt), known before the backdrop first draws.
        ThemeAssets.ChosenArt = g => _ui.GameArt.TryGetValue(g.ToString(), out var name) ? name : null;
        _backdrop = new Backdrop();
        AddChild(_backdrop);
        _backdrop.SetReduceMotion(_ui.ReduceMotion);
        _backdrop.SetSimple(SimpleHome);
        _backdrop.ShowWorld(_world, instant: true);
        // Home's bonfire scene, carried on under the translucent top and bottom bars.
        AddChild(new StageBleed
        {
            View = () => _home?.View,
            Bars = () => (_nav?.Size.Y ?? 0, _prompts is { } p && IsInstanceValid(p) && p.IsVisibleInTree() ? p.Size.Y : 0),
        });

        // Chrome: navigation over the pages.
        var chrome = Ui.VBox(0);
        chrome.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _chrome = chrome;
        AddChild(chrome);
        _nav = new NavBar(Pages);
        _nav.SetMode(_settings.PlayMode);
        _nav.SetWorld(_world);
        chrome.AddChild(_nav);
        _pageHost = new Control { SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true };
        chrome.AddChild(_pageHost);

        _home = new HomePage(_roster, _world);
        SetUpHomeArt();
        _home.WorldFocused += SetWorld;
        _home.TravelRequested += RequestTravel;
        _home.EquipmentRequested += () => GoTo(1);
        _home.GuideFor = PlayModeGuideOf;
        WireContinue();
        _home.Sound = _ui;
        _home.SoundChanged += ApplyUi;
        _home.ShowPlayMode(_settings.PlayMode);
        _home.PlayModeChosen += mode =>
        {
            SetPlayMode(mode);
            // The first switch explains both modes once; How it works opens it again.
            if (!_ui.PlayModeGuideSeen)
            {
                _ui.PlayModeGuideSeen = true;
                _ui.Save();
                _home.OpenGuide();
            }
        };
        _home.PlayModeChooserRequested += () => OpenPlayModeChooser();
        PlayModeChanged += _home.ShowPlayMode;
        AddPage(_home);

        _inventory = new InventoryScreen();
        _inventory.Initialize(_settings, _launcher);
        // Classic Mode: each game's own character from its own save, one game at a time; the choice is remembered.
        _inventory.Roster = _roster;
        _inventory.ClassicSaveOf = ClassicSaveOf;
        _inventory.ClassicSlotOf = ClassicSlotOf;
        // Over a running game Equipment shows that game's own character live: the slot the launcher wrote it to.
        _inventory.LiveSlotOf = g => SaveSyncRecord.Load(_characters.Directory, g) is { SavePath.Length: > 0 } r ? (r.SavePath, r.Slot) : null;
        _inventory.SetMode(_settings.PlayMode, _ui.ClassicGame);
        _inventory.ClassicSlotChosen += SetClassicDefault;
        _inventory.ClassicGameChosen += g => { _ui.ClassicGame = g; _ui.Save(); };
        // The running game's character, live (gear and items): the roster's pages and the shared box follow it, in memory
        // only; the read-back after the game exits replaces it.
        _inventory.LiveCharacterChanged += (g, c) =>
        {
            _liveCharacter = c == null ? null : new LiveCharacter(g, c.Character);
            _roster.SetLive(g, c);
        };
        // The shared characters (Settings > Characters, the picker's switch) before the page's first read of the save.
        WireInventoryCharacters();

        AddPage(_inventory);

        // Build planner (Character > Planner): stats and gear against all three games' requirements.
        var planner = new DSCollection.Launcher.UI.Planner.PlannerPage(_roster);
        AddPage(planner);

        // Character > Respec: move the shared character's points between stats; every world gets them on its next Travel.
        var respecService = new DSCollection.Launcher.Model.Stats.RespecService(_characters, _wiring.OneCharacter.IsGameRunning, GameProcesses.Running);
        // The master is a large file: read ahead on a worker, so the page's first showing does not wait for it.
        _ = Task.Run(respecService.Prepare);
        var respec = new DSCollection.Launcher.UI.Planner.RespecPage(respecService);
        AddPage(respec);
        // Classic Mode has no shared character to respec: the page says so instead.
        _respecCover = ModeStyle.ClassicCover("Respec is for your shared character",
            "In Classic Mode each game plays its own character and levels it in the game itself, at its own Firekeeper, " +
            "Emerald Herald or level-up NPC. Respec moves the points of your Cross Mode character, which waits unchanged until you switch back.",
            () => SetPlayMode(PlayMode.Collection));
        respec.AddChild(_respecCover);
        _respecCover.Visible = _settings.PlayMode == PlayMode.Classic;

        // Character > Appearance: each world's own look (face, hair, colours, body), written into that world's save only.
        var appearance = new DSCollection.Launcher.UI.Looks.AppearancePage(_roster, _settings) { ReduceMotion = _ui.ReduceMotion };
        appearance.Saved += () => _ = _roster.RefreshAsync(a => Callable.From(a).CallDeferred());
        appearance.NewCharacterRequested += () => OpenCreator();
        AddPage(appearance);

        // Character > Inventory: everything carried in all three worlds; Equip changes the Equipment tab's loadout.
        var carried = new DSCollection.Launcher.UI.Inventory.InventoryBrowser(_roster, _settings);
        carried.Loadout = _inventory;
        // While a game runs the box waits (the game holds its own box) and shows the master as the game has it now.
        carried.Box = new SharedBoxService(_characters) { RunningGame = RunningGame, LiveView = LiveMasterView, MovesInGame = MovesInGame, MoveInGame = MoveInGame };
        carried.EquipsInGame = EquipsInGame;
        carried.EquipInGame = EquipInGame;
        // The Equipment page's own EQUIP / Remove over a running game.
        _inventory.EquipsInGame = EquipsInGame;
        _inventory.EquipSlotInGame = EquipSlotInGame;
        carried.SideBySide = _ui.InventorySideBySide;
        carried.SideBySideChanged += on => { _ui.InventorySideBySide = on; _ui.Save(); };
        // Starred items: kept with the shared character, the same list on the Inventory page and Equipment's picker.
        var favorites = new ItemFavorites(_characters);
        carried.Favorites = favorites;
        _inventory.Favorites = favorites;
        favorites.Changed += () => Callable.From(_inventory.RefreshFavorites).CallDeferred();
        carried.SetMode(_settings.PlayMode);
        _carried = carried;
        carried.WikiRequested += (meta, game) => { GoToPage("Codex"); _codex.FollowLink(meta, game); };
        AddPage(carried);

        // Character > Covenants: each world's own covenant and its ranks, read from that world's save (never carried across).
        var covenants = new CovenantsPage(_roster);
        covenants.CodexRequested += (title, game) => { GoToPage("Codex"); _codex.OpenWikiPage(title, game); };
        AddPage(covenants);

        var bonfires = new BonfiresPage(_roster, _settings);
        bonfires.WorldFocused += SetWorld;
        AddPage(bonfires);

        _map = new MapPage(_roster, _settings, _world);
        _map.WorldShare = (g, p) => _journey.Completion(g, _roster.Of(g)?.Character, p).Share;
        _map.WorldFocused += SetWorld;
        _map.TravelRequested += RequestTravel;
        _map.GameActive = () => GameSessionActive;
        AddPage(_map);
        WireBonfires(bonfires);

        _bosses = new BossesPage(_roster, _world);
        _bosses.WorldFocused += SetWorld;
        AddPage(_bosses);

        // World > Merchants: who sells what in each world, unlock by unlock (data/npcs, the games' ShopLineupParam).
        _merchants = new MerchantsPage(_roster, _settings, _world);
        _merchants.WorldFocused += SetWorld;
        AddPage(_merchants);

        _journeyPage = new JourneyPage(_roster, _journey);
        _journeyPage.WorldFocused += SetWorld;
        AddPage(_journeyPage);

        // Journey > Gallery: the shots from photo mode in the games (native/AutoBoot/src/photo.h).
        AddPage(new DSCollection.Launcher.UI.Gallery.GalleryPage());

        _codex = new CodexPage(_roster, _settings, _world);
        bonfires.WikiPicture = (title, game, target) => _codex.TryLoadPicture(title, game, target);
        _codex.WorldFocused += SetWorld;
        if (_world != Game.Ds3) _codex.Preload();
        // The build planner is Character, Builds (it was also a Codex tab): the Codex hands items to it, it reads the Codex's wikis.
        _codex.Builds = planner;
        planner.Links = _codex;
        planner.BeforeLink = () => GoToPage("Codex");
        _codex.PlannerRequested += item => { GoToPage("Planner"); if (item != null) planner.Add(item); };
        AddPage(_codex);

        var multiplayer = GD.Load<PackedScene>("res://Multiplayer/MultiplayerTab.tscn").Instantiate<MultiplayerTab>();
        multiplayer.Initialize(MultiplayerOptions(_settings));
        multiplayer.Lineup = new DSCollection.Launcher.UI.Pvp.PartyLineup(_roster);
        _hub = multiplayer.Hub;
        AddPage(multiplayer);

        // Online > PvP: arena matchmaking (Quick Match and custom lobbies) in DS3's engine.
        AddPage(_pvpPage = new DSCollection.Launcher.UI.Pvp.PvpPage(_roster, _hub) { ReduceMotion = _ui.ReduceMotion });

        SetUpMenuMusic();
        var settingsPage = new SettingsPage(_ui, _settings) { MenuMusic = _menuMusic, MenuSounds = _menuSounds };
        // Settings > Classic Mode characters: each game's default character (the same choice as Equipment's picker).
        var classicDefaults = new ClassicDefaults(ClassicSaveOf, ClassicSlotOf);
        classicDefaults.Chosen += (g, slot) => { SetClassicDefault(g, slot); _inventory.ClassicDefaultChanged(g); };
        settingsPage.ClassicCharacters = classicDefaults;
        settingsPage.BringCharacterIn = () => OpenBringIn();
        settingsPage.Changed += ApplyUi;
        settingsPage.GamesChanged += () => _ = _roster.RefreshAsync(a => Callable.From(a).CallDeferred());
        settingsPage.GamesChanged += () => _home.ShowPlayMode(_settings.PlayMode);
        settingsPage.PlayModeChanged += SetPlayMode;
        WireSavedCharacters(settingsPage);
        AddPage(settingsPage);

        // Restore points: browse the save backups and rewind the character to one.
        var saves = new SavesPage(new RestorePoints(_characters) { FallbackSavePath = g => _settings.For(g).SavePath, ClassicInPlace = _profiles.NeedsSwitchBack,
            ClassicSavePath = g => TravelBackupStep.ClassicSaveOf(g, _settings, _profiles) })
        { BackUpNow = () => TravelBackupStep.For(_settings, _profiles).BackUp("Backed up by hand") };
        saves.Restored += () => _ = _roster.RefreshAsync(a => Callable.From(a).CallDeferred());
        AddPage(saves);

        _ = BonfiresPage.Images(_settings);  // bonfire names and pictures for the loading screen, read in the background
        // Achievements earned by a read of the saves (back from a game, or the in-game overlay's launcher) announce themselves.
        var toast = new JourneyToast();
        AddChild(toast);
        toast.Activated += () => GoTo(Array.IndexOf(Pages, "Journey"));
        // An update found by the check at start (Settings > Updates) shows on the same line; a click opens Settings.
        settingsPage.UpdateFound += line => Callable.From(() => toast.Announce("Update available",
            line.StartsWith("Update available: ") ? line["Update available: ".Length..] : line, "UPDATE", () => GoTo(Array.IndexOf(Pages, "Settings")))).CallDeferred();
        _journey.Recorded += events =>
        {
            var earned = events.Where(e => e.Kind == JourneyEventKind.Achievement && e.Ref != null).ToList();
            if (earned.Count == 0) return;
            Callable.From(() =>
            {
                foreach (var e in earned)
                    if (_journey.AchievementList.All.FirstOrDefault(a => a.Id == e.Ref) is { } a) toast.Announce(a.Title, a.Description);
                    else if (_journey.SteamList.All.FirstOrDefault(s => s.Key == e.Ref) is { } s) toast.Announce(s.Title, s.Description);
            }).CallDeferred();
        };
        // DSC_PREVIEW_JOURNEY_TOAST=1 shows the card without earning anything (for screenshots).
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_JOURNEY_TOAST") == "1" && _journey.AchievementList.All.FirstOrDefault() is { } preview)
            GetTree().CreateTimer(1.0).Timeout += () => toast.Announce(preview.Title, preview.Description);
        AddRecapCard();
        // First run: choose which of DS3's Collection characters becomes the shared one (LauncherRoot.Bind.cs).
        AddBindCard();
        // First run: the setup wizard (games, Steam, mods, play mode, character), after the title (LauncherRoot.Setup.cs).
        AddSetupWizard();
        // The launcher's own character creator, opened from the wizard, the choose card and Character > Appearance (LauncherRoot.Creator.cs).
        AddCharacterCreator();
        // Bring a character that was never the shared one in, or merge it (LauncherRoot.BringIn.cs).
        AddBringInCard();
        PerfProbe.Mark("toast, recap, bind, wizard, creator");

        // Cross Mode or Classic: asked on the first Travel, changed any time from Home's chip under Travel.
        _chooser = new PlayModeChooser();
        AddChild(_chooser);
        _chooser.Chosen += mode =>
        {
            SetPlayMode(mode);
            if (_travelAfterChoice is { } g) { _travelAfterChoice = null; _ = TravelAsync(g); }
        };
        _chooser.Cancelled += () => _travelAfterChoice = null;

        // Exit in the top bar: "Quit to desktop?", then the same way out as the window's close button.
        _quitPrompt = new QuitPrompt();
        AddChild(_quitPrompt);
        _quitPrompt.Confirmed += () => _ = ForceQuitAsync();
        _nav.ExitPressed += OpenQuitPrompt;
        SetUpProfile();
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_QUIT") is { Length: > 0 })
            Callable.From(OpenQuitPrompt).CallDeferred();

        _curtain = new LaunchCurtain();
        AddChild(_curtain);
        _launcher.Progress += line => Callable.From(() => _curtain.Progress(line)).CallDeferred();
        // The music stays out while a game is on (it came up, or is still coming up); a trip that went nowhere brings it back.
        _curtain.Closed += () =>
        {
            _launching = false;
            // A pick made in the game while its arrival's curtain lifted: now it goes.
            if (_queuedGamePick is { } queued)
            {
                _queuedGamePick = null;
                _warp = queued.Warp;
                _warpLitFromSave = queued.LitFromSave;
                GD.Print($"Travel to {queued.Game}: the pick queued behind the arrival's curtain runs now.");
                _ = TravelAsync(queued.Game, fromGame: true);
            }
            if (!GameSessionActive)
            {
                _audio.SetGameActive(false);
                // The game ended while the curtain was still up (crashed in its boot): the window goes back too.
                if (!Embedded && !_inGame) RestoreEmbedWindowMode();
            }
            // Back on the launcher by pad or keys: the focus lands on the page again (Home's Travel / Continue), as the
            // curtain took it away when it came up.
            if (!_inGame && !Embedded && PadInput.Device != InputDevice.Mouse) Callable.From(() => _pad.FocusDefault()).CallDeferred();
        };
        // A halted trip: with no game left the music comes back with the reason (not only once it is dismissed); with no
        // game inside the launcher, a launcher that was a window goes back to one behind the black, even while some other
        // game runs outside it. Deferred: the failed launch ends its embedding right after the curtain shows why.
        _curtain.Halted += () => Callable.From(() =>
        {
            if (!GameSessionActive) _audio.SetGameActive(false);
            if (!Embedded && !_embedWatching && _pendingPid == 0 && !_inGame) RestoreEmbedWindowMode();
        }).CallDeferred();

        _roster.Changed += UpdateCharacterChip;
        _roster.Changed += RecordJourney;
        _ = _roster.RefreshAsync(a => Callable.From(a).CallDeferred());

        // A game set to co-op or private server in the Multiplayer tab starts its way, through the offline guard (above).

        // Skip logos and title screen: the boot DLL from the auto-boot work, when it is present (Windows only).
        string? bootDll = OperatingSystem.IsWindows() ? FindBootDll(_settings) : null;
        if (OperatingSystem.IsWindows() && bootDll == null)
            GD.PushWarning("dscboot.dll not found: games start without skipping the logos and title screen.");
        if (OperatingSystem.IsWindows() && bootDll is { } dll)
        {
            var booter = new GameBooter(dll, GameBooter.DefaultWorkDir) { EarlyInjection = _settings.DirectStartEarlyInjection };
            // The boot DLL's stages (menus skipped, loading, in the world) drive the loading screen's status line.
            booter.StageReached += stage => Callable.From(() =>
            {
                _curtain.Stage(stage);
                // Play inside the launcher: the boot reveals the world, the adopted game comes on screen.
                _bootStage = stage;
                if (stage == "world") RevealEmbedded();
            }).CallDeferred();
            // The guard's offline confirmation rides with the launcher's own boot settings (overlay, frame cap, embed).
            _wiring.UseBooter(_launcher, async (game, start, boot, ct) =>
            {
                if (!OperatingSystem.IsWindows()) return "Boot: skipped (Windows only)";
                // Always through the booter, also with the skip-title boot off: it proves the in-game block of
                // FromSoftware's servers or closes the game, so Steam's online state never matters.
                var result = await booter.BootAsync(game, start, WithBonfireWarp(game, BootSettingsFor(game) with
                {
                    Enabled = _ui.AutoBoot,
                    OfflineConfirmed = boot.OfflineConfirmed,
                    ServerBlock = boot.ServerBlock,
                    RequireServerBlock = boot.RequireServerBlock,
                    ExtraIni = TestBootIni(),
                }), ct);
                if (result.Outcome == BootOutcome.ServerBlockFailed) throw new InvalidOperationException(result.Detail);
                // The game crashed before it reached the world: the trip failed, whatever the launch's "started" says.
                if (result.CrashCode != null) _bootCrash = $"{GameInfo.Of(game).Name} closed before it reached the world. {result.Detail}";
                // The program in front of the game (me3) exited without starting it: its own last words say why.
                else if (result.StarterExited)
                    _bootCrash = $"{GameInfo.Of(game).Name} was not started: {StarterOutput(game) ?? result.Detail}";
                // Either way the game is not coming: no 30 s look for it (GameLauncher.GameAppearTimeout). The launch still
                // counts as started, so the post-exit steps recover whatever it mounted.
                if (_bootCrash != null) throw new InvalidOperationException(result.Detail);
                return $"Boot: {result.Outcome} ({result.Detail}). {booter.LastTimeline?.Describe()}";
            }, blocksServers: true);
            // PvP: a started match boots DS3 on a copy of the save into the arena (LauncherRoot.Arena.cs).
            _pvpPage?.UseLoader(ArenaLoader(booter));
        }

        PerfProbe.Mark("chooser, curtain, booter");
        // The in-game overlay: F1 in a game brings this window up over it (LauncherRoot.Overlay.cs).
        SetUpOverlay();
        // Play inside the launcher: the game's window becomes a child of this one (LauncherRoot.Embed.cs).
        SetUpEmbed();
        // Controller first: sections on the bumpers, tabs on the triggers, prompts and the focus frame (LauncherRoot.Pad.cs).
        SetUpPad();
        // Search over every page: Ctrl+K, "/", View on a pad (LauncherRoot.Search.cs).
        SetUpSearch();
        // Sections: the header's tabs, Home's menu and the quick menu (LauncherRoot.Sections.cs).
        SetUpSections();

        PerfProbe.Mark("overlay, embed, pad, search");
        ApplyUi();
        int startPage = Math.Max(0, Array.FindIndex(Pages, p => p.Equals(System.Environment.GetEnvironmentVariable("DSC_PAGE"), StringComparison.OrdinalIgnoreCase)));
        // A put-off page (NavBar.Wip) never opens: asked for at start, the launcher opens on Home, not on nothing.
        if (NavBar.Wip.Contains(Pages[startPage])) startPage = 0;
        GoTo(startPage, instant: true);
        _audio.PlayWorld(_world);

        // DSC_SHOW_TITLE=1 shows the title screen whatever Settings say (screenshots).
        bool skipIntro = !(DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_SHOW_TITLE") == "1")
            && (_ui.SkipIntro || System.Environment.GetEnvironmentVariable("DSC_SKIP_INTRO") == "1");
        if (!skipIntro)
        {
            // Hidden by alpha, not Visible: a hidden container gets no layout, and the 3D views inside would be
            // created at zero size with screen effects on (a flood of rendering errors on Forward+).
            _chrome.Modulate = new Color(1, 1, 1, 0);
            _titleShowing = true;
            var title = new TitleScreen();
            title.Continued += () =>
            {
                _audio.Start();
                _titleShowing = false;
                CreateTween().TweenProperty(_chrome, "modulate:a", 1f, 0.8f).SetDelay(0.3f);
                // "Choose your character" waits for the title to go (it would otherwise sit under the title's logo).
                Callable.From(ShowBindIfNeeded).CallDeferred();
                // The title held focus and is going away: keys and the pad land on Home at once (the first Enter travels).
                if (PadInput.Device != InputDevice.Mouse) Callable.From(() => _pad.FocusDefault()).CallDeferred();
            };
            AddChild(title);
            MoveChild(_curtain, -1);
            // Home grabs focus deferred; take it back so keys reach the title, not a world button.
            title.CallDeferred(Control.MethodName.GrabFocus);
        }

        // DSC_PREVIEW_PLAYMODE=1 opens "How will you play?" as the first Travel would (for screenshots).
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_PLAYMODE") == "1")
            GetTree().CreateTimer(0.5).Timeout += () => OpenPlayModeChooser(_world);

        // DSC_PREVIEW_CURTAIN=1 shows the travel curtain without launching anything (for screenshots).
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_CURTAIN") == "1")
            GetTree().CreateTimer(6).Timeout += () =>
            {
                BeginTravel(_world);
                _curtain.Stage("menus");
            };

        // DSC_PREVIEW_GAMEACTIVE=1 plays a game session without a game (for checking the fades): a trip's curtain and the
        // music fading out at 6 s, the curtain lifting at 12 s, the in-game launcher up at 16 s and back at 20 s, then the
        // game "closing" at 24 s (the return curtain, the music fading in). The music level is logged every 0.25 s.
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_GAMEACTIVE") == "1")
            PreviewGameSession();
        // DSC_PREVIEW_GAMEACTIVE=handoff: the whole hand-off without a game (LauncherRoot.HandoffPreview.cs).
        else if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_GAMEACTIVE") == "handoff")
            PreviewHandoff();

        // DSC_PREVIEW_MODE_GUIDE=1 opens Home's Cross / Classic guide (for screenshots); DSC_MODE_GUIDE_SCROLL=pixels scrolls it.
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_PREVIEW_MODE_GUIDE") == "1")
            GetTree().CreateTimer(5).Timeout += () =>
            {
                _home.OpenGuide();
                if (int.TryParse(System.Environment.GetEnvironmentVariable("DSC_MODE_GUIDE_SCROLL"), out int px))
                    foreach (var s in _home.FindChildren("*", nameof(ScrollContainer), true, false).OfType<ScrollContainer>()) s.ScrollVertical = px;
            };

        PerfProbe.Mark("root _Ready end");
        PerfAllocations.Dump("during _Ready");
        PerfProbe.HookFrames(GetTree());
        PerfSampler.Start();
        if (PerfProbe.Enabled)
            AddChild(new PerfProbe { Pages = Pages, GoToPage = p => GoTo(Array.IndexOf(Pages, p), instant: true) });

        // Automated screenshots for checking the UI without a person at the screen:
        // DSC_SCREENSHOT=<file.png> [DSC_SCREENSHOT_DELAY=seconds] saves one frame, then quits.
        if (System.Environment.GetEnvironmentVariable("DSC_SCREENSHOT") is { Length: > 0 } shot)
        {
            // No scripted input: real controllers do nothing here (Godot reads them unfocused; a pad in a game beside the run
            // pressed Back and the shot came out on Home, View and R3 opened Search). PadGate shuts them out at every way in.
            if (System.Environment.GetEnvironmentVariable("DSC_PAD_SCRIPT") is not { Length: > 0 })
                Shell.Pad.PadGate.ShutOut(GetTree().Root);
            double delay = double.TryParse(System.Environment.GetEnvironmentVariable("DSC_SCREENSHOT_DELAY"), out var d) ? d : 8;
            // DSC_CLICKS=seconds:x,y;seconds:x,y (window pixels): left clicks at those times after start, through Godot's
            // input like a real one (opening the profile's list and choosing a row, for example).
            foreach (string step in (System.Environment.GetEnvironmentVariable("DSC_CLICKS") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                if (step.Split(':') is not { Length: 2 } parts || parts[1].Split(',') is not { Length: 2 } xy
                    || !double.TryParse(parts[0], inv, out double when) || !float.TryParse(xy[0], inv, out float cx) || !float.TryParse(xy[1], inv, out float cy)) continue;
                var point = new Vector2(cx, cy);
                GetTree().CreateTimer(when).Timeout += () =>
                {
                    Input.ParseInputEvent(new InputEventMouseMotion { Position = point, GlobalPosition = point });
                    Input.ParseInputEvent(new InputEventMouseButton { Position = point, GlobalPosition = point, ButtonIndex = MouseButton.Left, Pressed = true });
                    GetTree().CreateTimer(0.08).Timeout += () =>
                        Input.ParseInputEvent(new InputEventMouseButton { Position = point, GlobalPosition = point, ButtonIndex = MouseButton.Left, Pressed = false });
                };
            }
            // DSC_DRAGS=seconds:x1,y1>x2,y2[:shift][:hold];... (window pixels): a left-button drag between two points in steps,
            // Shift held at the drop when asked, held without letting go for "hold" (the drop highlight in a shot).
            foreach (string step in (System.Environment.GetEnvironmentVariable("DSC_DRAGS") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                var parts = step.Split(':');
                if (parts.Length < 2 || !double.TryParse(parts[0], inv, out double when) || parts[1].Split('>') is not { Length: 2 } ends) continue;
                Vector2? Pt(string s) => s.Split(',') is { Length: 2 } xy && float.TryParse(xy[0], inv, out float x) && float.TryParse(xy[1], inv, out float y) ? new Vector2(x, y) : null;
                if (Pt(ends[0]) is not { } from || Pt(ends[1]) is not { } to) continue;
                bool shift = parts.Contains("shift"), hold = parts.Contains("hold");
                GetTree().CreateTimer(when).Timeout += () =>
                {
                    Input.ParseInputEvent(new InputEventMouseMotion { Position = from, GlobalPosition = from });
                    Input.ParseInputEvent(new InputEventMouseButton { Position = from, GlobalPosition = from, ButtonIndex = MouseButton.Left, Pressed = true });
                    const int steps = 12;
                    for (int i = 1; i <= steps; i++)
                    {
                        var at = from.Lerp(to, i / (float)steps);
                        var prev = from.Lerp(to, (i - 1) / (float)steps);
                        GetTree().CreateTimer(0.05 * i).Timeout += () => Input.ParseInputEvent(new InputEventMouseMotion
                            { Position = at, GlobalPosition = at, Relative = at - prev, ButtonMask = MouseButtonMask.Left });
                    }
                    if (hold) return;
                    GetTree().CreateTimer(0.05 * steps + 0.2).Timeout += () =>
                    {
                        if (shift) Input.ParseInputEvent(new InputEventKey { Keycode = Key.Shift, PhysicalKeycode = Key.Shift, Pressed = true });
                        Input.ParseInputEvent(new InputEventMouseButton { Position = to, GlobalPosition = to, ButtonIndex = MouseButton.Left, Pressed = false, ShiftPressed = shift });
                        if (shift) GetTree().CreateTimer(0.1).Timeout += () => Input.ParseInputEvent(new InputEventKey { Keycode = Key.Shift, PhysicalKeycode = Key.Shift, Pressed = false });
                    };
                };
            }
            // DSC_HOVER=x,y (window pixels): the mouse moves there two seconds before the shot, for hover states.
            if (System.Environment.GetEnvironmentVariable("DSC_HOVER")?.Split(',') is { Length: 2 } at
                && float.TryParse(at[0], System.Globalization.CultureInfo.InvariantCulture, out float hx)
                && float.TryParse(at[1], System.Globalization.CultureInfo.InvariantCulture, out float hy))
                GetTree().CreateTimer(Math.Max(0.1, delay - 2)).Timeout += () =>
                    Input.ParseInputEvent(new InputEventMouseMotion { Position = new Vector2(hx, hy), GlobalPosition = new Vector2(hx, hy) });
            GetTree().CreateTimer(delay).Timeout += () =>
            {
                // DSC_SCREENSHOT_3D=<file.png>: the largest 3D stage on screen too, without the pages over it.
                if (System.Environment.GetEnvironmentVariable("DSC_SCREENSHOT_3D") is { Length: > 0 } bare)
                {
                    static IEnumerable<CharacterView> Views(Node n) => n is CharacterView v ? [v] : n.GetChildren().SelectMany(Views);
                    Views(this).Where(v => v.StagePixels > 0).MaxBy(v => v.StagePixels)?.SaveStage(bare);
                }
                GetViewport().GetTexture().GetImage().SavePng(shot);
                GetTree().Quit();
            };
        }
        // DSC_ITEM_SWEEP=<tsv> (automated runs): every listed item on a stage of its own, one PNG set each (Dev.ItemSweep).
        if (Dev.ItemSweep.Wanted) AddChild(new Dev.ItemSweep());
    }

    void AddPage(Control page)
    {
        page.Visible = false;
        page.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _pageHost.AddChild(page);
        _pages.Add(page);
        PerfProbe.Mark($"page {page.GetType().Name}");
    }

    /// <summary><paramref name="back"/>: a step back (Esc, B, the pad's cancel), which plays the cancel sound instead of the move.</summary>
    void GoTo(int index, bool instant = false, bool back = false)
    {
        index = (index % _pages.Count + _pages.Count) % _pages.Count;
        // Over a game Home and Online have no place (LauncherRoot.Overlay.cs).
        index = InGameRedirect(index);
        // Put-off pages (NavBar.Wip: the PvP arena) never open, whatever asked for them.
        if (NavBar.Wip.Contains(Pages[index])) return;
        NoteInGamePage(index);
        if (index == _page) return;
        var old = _page >= 0 ? _pages[_page] : null;
        bool forward = index > _page;
        _page = index;
        var page = _pages[index];
        _nav.Select(index, (page as ISectionViews)?.SectionView ?? -1);
        _pad?.PageShown();
        _backdrop.Dim(PageDim[index], instant ? 0 : 0.5f);
        if (!instant)
        {
            if (back) _audio.Back();
            else _audio.Move();
        }
        if (page == _bosses) _bosses.Show(_world);
        if (page == _merchants) _merchants.Show(_world);
        if (page == _bonfires) _bonfires.Show(_world);
        if (page == _map) _map.Show(_world);
        if (page == _codex) _codex.Show(_world);
        if (page == _journeyPage) _journeyPage.Show(_world);

        if (old == null || instant)
        {
            if (old != null) old.Visible = false;
            page.Visible = true;
            page.Modulate = Colors.White;
            page.Position = Vector2.Zero;
            return;
        }
        Ui.LeavePage(old, _ui.ReduceMotion, forward ? -28 : 28).TweenCallback(Callable.From(() =>
        {
            if (_pages[_page] != old) old.Visible = false;
        }));
        page.Visible = true;
        Ui.EnterPage(page, _ui.ReduceMotion, forward ? 28 : -28);
    }

    /// <summary>Goes to a page by its name in <see cref="Pages"/> ("Codex", "Bosses" ...); unknown names do nothing.</summary>
    public void GoToPage(string name)
    {
        int index = Array.FindIndex(Pages, p => p.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) GoTo(index);
    }

    /// <summary>
    /// The in-game overlay's Codex button (pipe line open_codex): bring the launcher to the front on the Codex,
    /// searching <paramref name="query"/> when it has one.
    /// </summary>
    public void OpenCodex(string? query)
    {
        // Over a game (or about to come up over it: the game may ask for the launcher just after this) it opens on the Codex.
        _inGamePage = _inGameMain = "Codex";
        if (DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Minimized)
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
        DisplayServer.WindowMoveToForeground();
        GoToPage("Codex");
        _codex.Open(query);
    }

    void SetWorld(Game game)
    {
        if (game == _world) return;
        _world = game;
        _ui.World = game;
        _ui.Save();
        _audio.Move();
        _backdrop.ShowWorld(game);
        _nav.SetWorld(game);
        _audio.PlayWorld(game);
        // DS2's and DS1's loading-screen items come from the Codex's game text: read it before the journey starts.
        if (game != Game.Ds3) _codex.Preload();
        UpdateCharacterChip();
    }

    void UpdateCharacterChip()
    {
        // (The roster outlives the window's nodes.)
        if (!IsInstanceValid(this) || !IsInstanceValid(_nav)) return;
        UpdateProfile();
    }

    /// <summary>After every read of the saves: what changed since the last read goes into the journey (off the main thread).</summary>
    void RecordJourney() =>
        _ = Task.Run(() =>
        {
            try
            {
                // A game whose Classic files are in place holds the player's own characters, not the Collection's.
                foreach (var g in GameInfo.All)
                    if (!IsClassic(g.Game) && JourneySource.Read(g.Game, _settings, _characters.Directory) is { } c) _journey.Observe(c);
                _journey.Save();
            }
            catch (Exception ex) { GD.PushWarning($"journey: {ex.Message}"); }
        });

    /// <summary>What a Classic launch of <paramref name="game"/> would move, from the same entries the launch uses.</summary>
    PlayModeGuide.GameGuide? PlayModeGuideOf(Game game)
    {
        try
        {
            string? save = ClassicFiles.CollectionSaveOf(game, _settings);
            return PlayModeGuide.For(game, ClassicFiles.For(game, _settings, save), save, _profiles, _settings.ExeDirOf(game));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            GD.PushWarning($"Play mode guide for {game}: {ex.Message}");
            return null;
        }
    }

    bool IsClassic(Game game) => _profiles.State(game) is { } s && (s.Active == PlayMode.Classic || s.Phase != SwitchPhase.Stable);

    void ApplyUi()
    {
        _audio.ApplyVolumes(_ui);
        _backdrop.SetReduceMotion(_ui.ReduceMotion);
        ApplyHomeBackground();
        _map.ReduceMotion = _ui.ReduceMotion;
        Accessibility.Apply(this, _ui);
        ApplyPlayerCount();
        var mode = _ui.Fullscreen ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed;
        if (DisplayServer.WindowGetMode() != mode && DisplayServer.WindowGetMode() != DisplayServer.WindowMode.Maximized | _ui.Fullscreen)
            DisplayServer.WindowSetMode(mode);
    }

    /// <summary>Opens "How will you play?". With <paramref name="travelTo"/>, the journey goes on once a mode is picked.</summary>
    public void OpenPlayModeChooser(Game? travelTo = null)
    {
        // The edition is chosen between games, never over a running one.
        if (_inGame) return;
        _travelAfterChoice = travelTo;
        _audio.Move();
        _chooser.Open(_settings.PlayMode, forTravel: travelTo != null);
    }

    /// <summary>Raised after the play mode changes (Home's card and Settings follow it).</summary>
    public event Action<PlayMode>? PlayModeChanged;

    public void SetPlayMode(PlayMode mode)
    {
        // Over a running game the mode stays as the game was started (Settings shows it back as it is).
        if (_inGame && mode != _settings.PlayMode)
        {
            PlayModeChanged?.Invoke(_settings.PlayMode);
            return;
        }
        _settings.PlayMode = mode;
        try { _settings.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning(ex.Message); }
        _ui.PlayModeChosen = true;
        _ui.Save();
        ApplyMode(mode);
        PlayModeChanged?.Invoke(mode);
    }

    /// <summary>
    /// Every page follows the mode: the top bar's edition and colours, the Character pages (the shared character, or
    /// each game's own), Respec's cover, and the roster, which re-reads the saves the mode plays.
    /// </summary>
    void ApplyMode(PlayMode mode)
    {
        ApplyRosterMode();
        _nav.SetMode(mode);
        _inventory.SetMode(mode);
        _carried.SetMode(mode);
        if (_respecCover != null) _respecCover.Visible = mode == PlayMode.Classic;
        UpdateCharacterChip();
        _ = _roster.RefreshAsync(a => Callable.From(a).CallDeferred());
    }

    void ApplyRosterMode() =>
        _roster.ClassicSaveOf = _settings.PlayMode == PlayMode.Classic ? ClassicSaveOf : null;

    string? ClassicSaveOf(Game game) => ClassicSaves.PathOf(game, _settings, _profiles);

    int? ClassicSlotOf(Game game) => _ui.ClassicSlots.TryGetValue(game, out int slot) ? slot : null;

    /// <summary>
    /// Classic Mode's default character for <paramref name="game"/> (Settings or Equipment's picker): every page that
    /// reads the roster (Home, Inventory, Covenants, Journey, the planner, the top bar) follows it.
    /// </summary>
    void SetClassicDefault(Game game, int slot)
    {
        _ui.ClassicSlots[game] = slot;
        _ui.Save();
        _ = _roster.RefreshAsync(a => Callable.From(a).CallDeferred());
    }

    /// <summary>Travel, asking "How will you play?" first until a mode has been picked once.</summary>
    void RequestTravel(Game g)
    {
        if (!_ui.PlayModeChosen) OpenPlayModeChooser(g);
        else _ = TravelAsync(g);
    }

    /// <summary>
    /// A screenshot, scripted-input, perf-tour or DSC_AUTOMATED=1 run (<see cref="DevHooks.AutomatedRun"/>): it must never write a
    /// save or start a game, whatever gets pressed, because it runs on the player's own PC beside their real saves.
    /// </summary>
    static bool AutomatedRun => DevHooks.AutomatedRun;

    /// <param name="fromGame">The game's own Travel menu asked over the overlay pipe (the player picked it in the game).</param>
    async Task TravelAsync(Game game, bool fromGame = false)
    {
        // A pick from the game's own Travel menu while the launcher is busy: queued behind its arrival's curtain, or
        // refused with a toast in the game; never dropped without a word (TravelGate).
        if (fromGame && (_launching || _curtain.Visible))
        {
            var verdict = TravelGate.ForGamePick(_launching, _curtain.Visible, _bootStage,
                _overlay?.ConnectedGame is { } linked && linked == RunningGame(), _queuedGamePick != null);
            if (verdict == TravelGate.Verdict.Queue)
            {
                _queuedGamePick = (game, _warp, _warpLitFromSave);
                GD.Print($"Travel to {game} from the game: queued until the arrival's curtain has lifted.");
                return;
            }
            GD.Print($"Travel to {game} from the game refused: busy (launching {_launching}, curtain {_curtain.Visible}, stage {_bootStage ?? "none"}, queued {_queuedGamePick != null}).");
            _ = _overlay?.SendAsync(OverlayProtocol.Toast(TravelGate.BusyToast));
            return;
        }
        if (_launching)
        {
            GD.Print($"Travel to {game} ignored: a launch is under way.");
            return;
        }
        // A curtain is up (a trip's, or the way back from a game still lifting): a key or pad press that reaches a
        // button under it never starts another trip.
        if (_curtain.Visible)
        {
            GD.Print($"Travel to {game} ignored: the curtain is up.");
            return;
        }
        if (AutomatedRun)
        {
            GD.Print($"Travel to {game} skipped: automated run (no save is written, no game starts).");
            return;
        }
        // A game plays inside the launcher and its pages are not up over it: nothing the player sees asked for a trip.
        // (Pad input reaches the launcher whatever has the focus; during the boot nothing swallows it yet.) A pick in the
        // game's own Travel menu did come from the player, so it goes.
        if (!fromGame && !_inGame && (Embedded || _embedWatching))
        {
            GD.Print($"Travel to {game} ignored: {_embedGame} is playing inside the launcher and the launcher is not up over it.");
            return;
        }
        // One Dark Souls game at a time. Over the game it is already in, Travel just goes back to it.
        var running = RunningGame();
        // A bonfire of the same game picked on the Bonfires page over it (LauncherRoot.CrossTravel.cs): the trip route
        // with the boot's warp, since the launcher cannot drive that game's own warp. Any other Travel goes back to it.
        bool sameGameWarp = running == game && _inGame && SameGameWarpPossible(game);
        if (running == game && _inGame && !sameGameWarp)
        {
            BackToGame();
            return;
        }
        _launching = true;
        _launchFailure = null;
        _lastRequest = null;
        _audio.Confirm();
        _audio.Travel();
        // Silent from here until the game closes: the boot, the game, the launcher over it, any trip on to another game.
        _audio.SetGameActive(true, 2f);
        // Home / Continue in Collection play: the shared character's last bonfire (DSR, DS2), warped to as a pick is, so
        // the game lands where the loading screen says (CrossGameDestinations.HomeWarp).
        if (!fromGame && _warp == null && _settings.PlayMode != PlayMode.Classic &&
            CrossGameDestinations.HomeWarp(Tiers, game, SharedLastBonfire(game)) is { } home)
        {
            _warp = (game, home);
            GD.Print($"Travel to {game}: the shared character's last bonfire, {home.Name} ({home.Id}); the boot warps there");
        }
        BeginTravel(game);
        // Warp preload: the spawn lookup (DS2 opens its archive and regulation, ~2 s the first time) runs while the curtain comes
        // up and any running game quits; the save write waits for it.
        _preloadLookup = PreloadSpawn(game) is { } lookup ? (game, Task.Run(lookup)) : null;
        // The curtain takes 1.2 s to come up. The launch's steps run meanwhile; the game starts once it is up.
        _curtainUp = Task.Delay(1200);
        try
        {
            // Pre-travel health check (Settings > Health check): a failing line for this world stops the trip with its fix.
            if (await HealthRefusalAsync(game) is { } unhealthy)
            {
                _curtain.Fail(unhealthy);
                return;
            }
            if (running is { } from)
            {
                // From one game to another: the running game quits to its title (it saves), closes fast, its save is
                // read back, then the target launches. The curtain covers all of it. Needs the in-game overlay, which
                // is what asks the game to quit; without it the player quits first.
                if (from == game && !sameGameWarp || _travel == null || _overlay?.ConnectedGame != from)
                {
                    _curtain.Fail(from == game
                        ? $"{GameInfo.Of(from).Name} is already running."
                        : $"{GameInfo.Of(from).Name} is still running. Quit it from its menu first, then travel.");
                    return;
                }
                var trip = await _travel.TravelAsync(from, game, 0, default, allowSameGame: sameGameWarp);
                GD.Print($"Travel: {trip.Message}");
                if (trip.Outcome != TravelOutcome.Arrived)
                {
                    // The launch's own lines say why it stopped; the trip's message alone only says that it did.
                    _curtain.Fail(_launchFailure is { } why ? $"{trip.Message}\n{why}" : trip.Message);
                    // The old game closed: the window goes back to how it was instead of staying a borderless layer on
                    // top of nothing. (When the quit failed the game is still there and the launcher stays over it.)
                    if (_inGame && RunningGame() == null) LeaveGame(minimise: false);
                }
                return;
            }
            await LaunchIntoAsync(game);
        }
        catch (Exception ex)
        {
            _curtain.Fail(ex.Message);
            // LaunchAsync only throws after undoing a launch that did not start, or when the boot failed after the start
            // (Steam may still be bringing the game up). Recovering now could unmount under that game; the post-exit wait
            // finds it (or gives up after 3 minutes) and then unmounts.
            if (_lastRequest is { } failed && failed.Request.Game == game)
                _ = _wiring.RunAfterExitAsync(failed.Request, new LaunchOutcome(true, [], null), failed.LaunchedUtc,
                    failed.Request.Mode == PlayMode.Classic ? null : [new DifficultyRestoreStep()]);
        }
        // A finished game changes saves: read them again when the launcher gets focus back.
        _ = _roster.RefreshAsync(a => Callable.From(a).CallDeferred());
    }

    /// <summary>The launch itself, under a curtain that is already up: steps, start, boot, read back after exit.</summary>
    async Task<bool> LaunchIntoAsync(Game game)
    {
        if (AutomatedRun) return false;
        // The inventory's request carries its edited loadout when it shows this game's character.
        var request = _inventory.RequestFor(game) with { Mode = _settings.PlayMode };
        var launchedUtc = DateTime.UtcNow;
        _lastRequest = (request, launchedUtc);
        _bootCrash = null;
        // The auto-boot presses Continue: the shared character's slot must be the one it loads, or the trip stops.
        _wiring.SaveWrite.RequireLastPlayed = _ui.AutoBoot;
        // Warp preload (launcher.json WarpPreload): the slot is written standing at the trip's bonfire (WithBonfireWarp).
        _wiring.SaveWrite.Spawn = _preloadLookup is { } started && started.Game == game ? () => started.Task.GetAwaiter().GetResult() : PreloadSpawn(game);
        _preloadLookup = null;
        // Off the main thread, so a step's file work never stutters the curtain coming up.
        var curtainUp = _curtainUp;
        StartEmbedding(game);
        LaunchOutcome outcome;
        try { outcome = await Task.Run(() => _launcher.LaunchAsync(request, default, curtainUp)); }
        finally { _wiring.SaveWrite.Spawn = null; }
        // A launch that did not start prints its whole log: the step that refused says why.
        foreach (var line in outcome.Started ? outcome.Log.Where(l => l.StartsWith("Step timing:") || l.StartsWith("Boot:")) : outcome.Log)
            GD.Print($"Launch: {line}");
        if (outcome.Warning is { } warning) GD.Print($"Launch: warning: {warning}");
        // The refusing step's own words (e.g. DS3's Cross Mode save refusal, which names the way out), not the undo lines after it.
        _launchFailure = outcome.Started ? outcome.Warning : outcome.Refusal ?? string.Join("\n", outcome.Log.TakeLast(3));
        // The save write needs a slot for the character first (free one, or start the game once): say what to do.
        if (!outcome.Started && outcome.RefusedBy == _wiring.SaveWrite.Name && _wiring.SaveWrite.LastReport?.ProvisionQuestion is { } question)
            _launchFailure = question.Text;
        // Started, but the game crashed in its boot (real DS2 run 2026-11-03, 0xC00000FD while loading): no "You have
        // arrived". The curtain says what happened and offers the way back; the music returns with it (Halted).
        bool crashed = outcome.Started && _bootCrash != null;
        if (crashed)
        {
            _launchFailure = _bootCrash;
            GD.Print($"Launch: the boot failed: {_bootCrash}");
        }
        // A launch that did not start shows its refusal (or the slot question), not the undo lines after it.
        if (outcome.Started && !crashed) _curtain.Finish(outcome);
        else _curtain.Fail(_launchFailure ?? "The launch did not start.");
        EmbedLaunchFinished(outcome.Started && !crashed);
        if (outcome.Started)
        {
            // Arrived from over another game: the launcher stops being the layer on top of it.
            if (_inGame) LeaveGame(minimise: true);
            AfterLaunchGraphics(request, launchedUtc);
            // Collection: the unmount, the frame-gen restore, the read-back; the mount and frame gen are recovered in every case.
            _ = _wiring.RunAfterExitAsync(request, outcome, launchedUtc,
                request.Mode == PlayMode.Classic ? [new SwitchBackStep(_profiles)] : [new DifficultyRestoreStep()]).ContinueWith(t =>
                Callable.From(() =>
                {
                    GD.Print(t.IsCompletedSuccessfully ? string.Join("\n", t.Result) : $"read-back: {t.Exception?.GetBaseException().Message}");
                    RecapAfterTrip(request.Game);
                    // The page (and what the next Travel takes along) follows the save just read back.
                    _inventory.SessionEnded(RunningGame() != null);
                    // A game outside the launcher (Play inside the launcher off) ends here; inside it, EndEmbedding did.
                    if (!_launching && !GameSessionActive) _audio.SetGameActive(false);
                    _ = _roster.RefreshAsync(a => Callable.From(a).CallDeferred());
                }).CallDeferred());
        }
        return outcome.Started && !crashed;
    }

    bool _quitting;

    /// <summary>
    /// The window's close: a game still running (or a mount still being undone) keeps the launcher alive, hidden, until
    /// its mods are unmounted (docs/research/mod-mount.md 11.1); otherwise it quits at once.
    /// </summary>
    async Task QuitWhenIdleAsync()
    {
        if (_quitting) return;
        _quitting = true;
        await LeavePlayerCountAsync();
        if (_mods != null && _mods.HasPendingWork)
        {
            GD.Print("Mods: closing after the running game's mods are unmounted");
            GetWindow().Hide();
            _quitWait = new System.Threading.CancellationTokenSource();
            try { await _mods.WhenIdleAsync(_quitWait.Token); }
            // Started again meanwhile (BringBack): the launcher stays open.
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { GD.PushWarning($"Mods: waiting for the unmount failed ({ex.Message}); the next start recovers it"); }
        }
        GetTree().Quit();
    }

    /// <summary>Exit (Home, the quick menu, System > Quit): "Quit to desktop?", naming the game that closes with it.</summary>
    void OpenQuitPrompt() => _quitPrompt.Open(RunningGame() is { } g ? GameInfo.Of(g).Name : null);

    /// <summary>
    /// Exit's Quit: end the running game and every helper the launcher started at once (ForceClose), give a running
    /// game's mods a few seconds to unmount (the next start recovers them otherwise), and close.
    /// </summary>
    async Task ForceQuitAsync()
    {
        if (_quitting) return;
        _quitting = true;
        foreach (var line in await Task.Run(() => ForceClose.Run(System.Environment.ProcessId))) GD.Print($"Exit: {line}");
        try { await LeavePlayerCountAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (TimeoutException) { }
        if (_mods != null && _mods.HasPendingWork)
        {
            using var wait = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(8));
            try { await _mods.WhenIdleAsync(wait.Token); }
            catch (Exception ex) { GD.PushWarning($"Exit: the mods were left mounted ({ex.Message}); the next start recovers them"); }
        }
        GetTree().Quit();
    }

    // The running game's character as Equipment shows it live (InventoryScreen.LiveCharacterChanged); null between games.
    sealed record LiveCharacter(Game Game, GameCharacter Character);
    volatile LiveCharacter? _liveCharacter;
    static readonly Lazy<DSCollection.Core.Migration.Migrator?> LiveMigrator = new(() =>
    {
        try { return new DSCollection.Core.Migration.Migrator(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { GD.PushWarning($"live master: {ex.Message}"); return null; }
    });

    /// <summary>
    /// The master as the running game has it now: its live character folded in on a copy (LiveMaster), never saved. Runs
    /// off the main thread (the box reads character.json there).
    /// </summary>
    DSCollection.Core.Migration.LauncherCharacter LiveMasterView(DSCollection.Core.Migration.LauncherCharacter master)
    {
        if (_liveCharacter is not { } live || LiveMigrator.Value is not { } m) return master;
        var folded = DSCollection.Core.Migration.LiveMaster.Fold(m, master, live.Game, live.Character, out var problem);
        if (problem != null) GD.Print($"Inventory: live {live.Game}: the box shows the character file as is ({problem})");
        return folded;
    }

    /// <summary>Whether box moves apply inside the running <paramref name="game"/> (its DLL said "box" in its hello).</summary>
    bool MovesInGame(Game game) => _overlay is { } o && o.ConnectedGame == game && o.CanMoveBox;

    /// <summary>
    /// A box move inside the running game (stage 2 of live sync; DSR so far): the item's own record, sent over the overlay
    /// link, answered by the game and confirmed by its next inventory batch. Runs off the main thread (the box page's
    /// Task.Run), so it can wait.
    /// </summary>
    (bool Ok, string Message) MoveInGame(Game game, InventoryItem item, bool toBox, int count)
    {
        if (_overlay is not { } o) return (false, "the game is not linked");
        // The record the game holds: DSR's typed id (its reader decodes the level out of it), DS3's typed id as is, DS2's ItemParam id.
        (int Type, int Id)? record = game switch
        {
            Game.Dsr => DSCollection.Core.Saves.LiveInventory.DsrRecordOf(item),
            Game.Ds3 => DSCollection.Core.Saves.LiveInventory.Ds3RecordOf(item),
            Game.Ds2 => (0, item.Id),
            _ => null,
        };
        if (record is not { } rec) return (false, "not in this game yet");
        var r = o.MoveBoxAsync(toBox, rec.Type, rec.Id, count).GetAwaiter().GetResult();
        GD.Print($"Inventory: {(toBox ? "put" : "take")} {game} {rec.Type:x}:{rec.Id} x{count} in game: {(r.Ok ? "done" : "refused")} {r.Message}");
        return r;
    }

    /// <summary>Whether equipment changes apply inside the running <paramref name="game"/> (its DLL said "equip").</summary>
    bool EquipsInGame(Game game) => _overlay is { } o && o.ConnectedGame == game && o.CanEquip;

    /// <summary>
    /// Puts an item on, or takes it off, inside the running game (stage 2b; DS3 so far): the slot is the item's own kind's
    /// (a weapon or catalyst the right hand, a shield the left, armour its piece, a ring the first free ring slot); taking off
    /// finds the slot that holds it in the equip stream. Confirmed by the game's answer and its next equip message. Off the
    /// main thread (the box page's Task.Run).
    /// </summary>
    (bool Ok, string Message) EquipInGame(Game game, DSCollection.Launcher.Model.Inventory.OwnedItem item, bool on)
    {
        if (_overlay is not { } o) return (false, "Not changed: the game is not linked.");
        // The record the game holds, and its equip slots (the equip id array's order: equip_live.h).
        bool dsr = game == Game.Dsr;
        (int Type, int Id)? record = game switch
        {
            Game.Dsr => DSCollection.Core.Saves.LiveInventory.DsrRecordOf(item.Item),
            Game.Ds3 => DSCollection.Core.Saves.LiveInventory.Ds3RecordOf(item.Item),
            Game.Ds2 => (0, item.Item.Id),
            _ => null,
        };
        if (record is not { } rec) return (false, $"Not changed: {SharedBoxService.WaitsFor(game)}");
        bool ds2 = game == Game.Ds2;
        var ids = _inventory.LiveEquipIds;
        if (ids == null || ids.Count < (dsr || ds2 ? 20 : 22)) return (false, "Not changed: the game has not sent its equipment yet.");
        int head = dsr ? 8 : ds2 ? 6 : 12;
        int[] rings = dsr ? [13, 14] : ds2 ? [16, 17, 18, 19] : [17, 18, 19, 20];
        int? slot;
        if (on)
        {
            slot = item.Category switch
            {
                DSCollection.Launcher.Model.Inventory.OwnedCategory.Weapons or DSCollection.Launcher.Model.Inventory.OwnedCategory.Catalysts => 1,
                DSCollection.Launcher.Model.Inventory.OwnedCategory.Shields => 0,
                DSCollection.Launcher.Model.Inventory.OwnedCategory.Head => head,
                DSCollection.Launcher.Model.Inventory.OwnedCategory.Chest => head + 1,
                DSCollection.Launcher.Model.Inventory.OwnedCategory.Hands => head + 2,
                DSCollection.Launcher.Model.Inventory.OwnedCategory.Legs => head + 3,
                DSCollection.Launcher.Model.Inventory.OwnedCategory.Rings => rings.Cast<int?>().FirstOrDefault(k => ids[k!.Value] is 0 or 0xFFFFFFFF) ?? rings[0],
                _ => null,
            };
        }
        // DS2 keeps armour as its ArmorParam id (the item id - 10,000,000) in the equip records (LiveEquipment).
        else slot = Enumerable.Range(0, dsr ? 15 : ds2 ? 20 : 21).Cast<int?>().FirstOrDefault(k =>
            (ids[k!.Value] & 0x0FFFFFFF) == (uint)rec.Id || (ds2 && ids[k.Value] + 10_000_000u == (uint)rec.Id));
        if (slot is not int s) return (false, on ? "Not changed: no slot for it." : "Not changed: it is not on.");
        return EquipAt(o, game, s, rec, item.Name, on);
    }

    /// <summary>
    /// The Equipment page's EQUIP / Remove over a running game: <paramref name="item"/> goes into the very slot the player
    /// picked (Right Hand 2, Ring 3...), or with null the slot's piece comes off, through the game's own equip calls (the
    /// same calls as the Inventory page's card). Until 2026-12-03 the page hid both buttons over a running game, so the
    /// in-game overlay could not equip from it (Michael: "im not able to equip items inside the in game overlay launcher").
    /// Off the main thread.
    /// </summary>
    (bool Ok, string Message) EquipSlotInGame(Game game, EquipSlot slot, InventoryItem? item, InventoryItem? worn)
    {
        if (_overlay is not { } o) return (false, "Not changed: the game is not linked.");
        if (LiveEquipSlots.IndexOf(game, slot) is not int s)
            return (false, $"Not changed: {slot.Label} is set in {GameInfo.Of(game).Name}'s own menu.");
        var ids = _inventory.LiveEquipIds;
        if (ids == null || s >= ids.Count) return (false, "Not changed: the game has not sent its equipment yet.");
        bool on = item != null;
        // Taking off: the piece the slot holds now, as the page shows it.
        if ((item ?? worn) is not { } piece) return (false, "Not changed: the slot is already empty.");
        (int Type, int Id)? record = game switch
        {
            Game.Dsr => DSCollection.Core.Saves.LiveInventory.DsrRecordOf(piece),
            Game.Ds3 => DSCollection.Core.Saves.LiveInventory.Ds3RecordOf(piece),
            Game.Ds2 => (0, piece.Id),
            _ => null,
        };
        if (record is not { } rec) return (false, $"Not changed: {SharedBoxService.WaitsFor(game)}");
        return EquipAt(o, game, s, rec, piece.Name ?? "It", on);
    }

    /// <summary>One equip / take-off inside the running game at its slot number, confirmed by the game's answer.</summary>
    static (bool Ok, string Message) EquipAt(OverlayHost o, Game game, int slot, (int Type, int Id) rec, string name, bool on)
    {
        var r = o.EquipAsync(on, slot, rec.Type, rec.Id).GetAwaiter().GetResult();
        GD.Print($"Equipment: {(on ? "equip" : "unequip")} {game} slot {slot} {rec.Type:x}:{rec.Id} in game: {(r.Ok ? "done" : "refused")} {r.Message}");
        if (!r.Ok) return (false, $"Not changed: {r.Message}.");
        return (true, on ? $"{name} is on in {GameInfo.Of(game).Name}, now." : $"{name} came off in {GameInfo.Of(game).Name}, now.");
    }

    /// <summary>The Collection game that is running now, if any.</summary>
    static Game? RunningGame()
    {
        // The hand-off simulation with DSC_PREVIEW_IGNORE_REAL_GAMES=1: another player's game on this PC is not ours.
        if (IgnoreRealGames) return null;
        // One look at the process list for all three (a scan per game cost 5-15 ms each).
        var running = GameProcesses.Running();
        foreach (var g in GameInfo.All.Select(i => i.Game))
            if (running.Contains(g)) return g;
        return null;
    }

    /// <summary>
    /// Where the journey ends: the bonfire the character last rested at and its warp-menu picture, when the save and
    /// the game's bonfire table know it. Null name = the realm.
    /// </summary>
    (string? Name, Texture2D? Picture) TravelPlace(Game game)
    {
        var (name, _, picture) = TravelDestination(game);
        return (name, picture);
    }

    /// <summary>
    /// The bonfire a trip ends at (picked on the Bonfires page, or where the save last rested), the area it is in, and its
    /// warp-menu picture. DS3 keeps a BonfireWarpParam row through the game's bonfire table; DS2 a MapObjectBonfireParam
    /// id and DSR the bonfire's entity id, both named by data/difficulty/bonfires.tsv (DSR: its 21 warp bonfires).
    /// </summary>
    (string? Name, string? Area, Texture2D? Picture) TravelDestination(Game game)
    {
        var atlas = DSCollection.Launcher.Model.Journey.JourneyAtlas.Default;
        if (_warp is { } pick && WarpPlace(game) is { } warp) return (warp.Name, atlas.AreaOfBonfire(game, pick.Bonfire.Id), warp.Picture);
        if (_settings.PlayMode == PlayMode.Classic || SharedLastBonfire(game) is not int saved) return (null, null, null);
        if (game == Game.Ds3)
        {
            var images = BonfiresPage.Images(_settings);
            if (!images.IsCompletedSuccessfully || images.Result is not { } table || table.RowOfLastBonfire(saved) is not int row) return (null, null, null);
            return (atlas.BonfireName(game, row), atlas.AreaOfBonfire(game, row), BonfiresPage.PictureOfBonfire(_settings, game, row));
        }
        if (atlas.BonfireName(game, saved) is not { } name) return (AreaNear(game, saved), null, null);
        return (name, atlas.AreaOfBonfire(game, saved), BonfiresPage.PictureOfBonfire(_settings, game, saved));
    }

    static IReadOnlyList<DSCollection.Core.Difficulty.BonfireTier>? _bonfireTable;

    /// <summary>
    /// The area of a bonfire the table does not list (DSR's bonfires outside the warp menu, e.g. 1302962 in the
    /// Catacombs): the nearest listed bonfire in the same map block (same thousand, within 20), as the Map page places it.
    /// </summary>
    static string? AreaNear(Game game, int id)
    {
        try { _bonfireTable ??= DSCollection.Core.Difficulty.TierTable.Load().Bonfires; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException) { _bonfireTable = []; }
        return _bonfireTable.Where(b => b.Game == game && b.Id / 1000 == id / 1000 && Math.Abs(b.Id - id) <= 20)
            .MinBy(b => Math.Abs(b.Id - id)) is { } near ? DSCollection.Launcher.Model.Journey.JourneyAtlas.Area(near.Area) : null;
    }

    void BeginTravel(Game game)
    {
        _bootStage = null;  // this trip's boot reports its own stages; until "world" no game pick is queued (TravelGate)
        var (place, area, picture) = TravelDestination(game);
        // Under the bonfire's name: its area (when the bonfire is not named after it) and the realm.
        string realm = WorldStyle.For(game).Realm;
        string? detail = place == null ? null
            : area is { Length: > 0 } && !string.Equals(area, place, StringComparison.OrdinalIgnoreCase) ? $"{area}  ·  {realm}" : realm;
        // Classic: the curtain names the edition, not a bonfire (the game opens at its own title screen).
        if (_settings.PlayMode == PlayMode.Classic) (place, detail) = ($"{ModeStyle.Short(game)}  ·  Classic Mode", null);
        // The card shows the destination's own items: DS3's the character holds, from its catalog; DS2's and DS1's (and
        // DS3's while its catalog is still being read) from their games' own text.
        var items = game == Game.Ds3 ? LaunchCurtain.Ds3Items(_roster.Home?.Character.Inventory).ToList() : [];
        if (items.Count == 0) items = _codex.LoadingItems(game);
        GD.Print($"Curtain: travelling to {place ?? realm} ({detail ?? "-"}; saved bonfire {SharedLastBonfire(game)?.ToString() ?? "none"}), {items.Count} items");
        _curtain.Begin(game, place, items, picture, detail);
    }

    static void RegisterInput()
    {
        void Add(string action, Key key, JoyButton pad)
        {
            if (InputMap.HasAction(action)) return;
            InputMap.AddAction(action);
            InputMap.ActionAddEvent(action, new InputEventKey { Keycode = key });
            InputMap.ActionAddEvent(action, new InputEventJoypadButton { ButtonIndex = pad });
        }
        Add("nav_prev", Key.Q, JoyButton.LeftShoulder);
        Add("nav_next", Key.E, JoyButton.RightShoulder);
        PadInput.RegisterActions();
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (_titleShowing || _curtain.Visible || _chooser.Visible || _quitPrompt.Visible) return;
        // Typing in a text box must not flip pages (the pad's bumpers still do).
        if (GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit && PadInput.Device != InputDevice.Pad) return;
        // Bumpers step the header's tabs (the section's pages); the triggers step the page's own row (PadInput.TabStep).
        if (e.IsActionPressed("nav_prev")) { StepHeader(-1); AcceptEvent(); }
        else if (e.IsActionPressed("nav_next")) { StepHeader(1); AcceptEvent(); }
        else if (PadBack(e) || PadAction(e)) AcceptEvent();
    }

    public override void _ExitTree()
    {
        // The roster's reads finish on their own time: they must not reach this window's freed nodes.
        if (_roster != null)
        {
            _roster.Changed -= UpdateCharacterChip;
            _roster.Changed -= RecordJourney;
        }
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest)
        {
            _ = QuitWhenIdleAsync();
            return;
        }
        // Back from a game: the saves may have changed.
        if (what == NotificationApplicationFocusIn) PerfProbe.Note($"application focus in (in game: {_inGame})", 0);
        if (what == NotificationApplicationFocusIn && _roster != null && _roster.Loaded && !_launching && !AutomatedRun)
        {
            // A Classic game that outlived an earlier launcher: put the Collection's files back once it has exited.
            // RecoverAll leaves a game with a live session alone, so a mount whose game Steam is still starting stays.
            _ = Task.Run(() =>
                {
                    foreach (var line in _mods.RecoverAll()) GD.Print($"Mods: {line}");
                    return _profiles.Recover(GameInfo.All.Select(g => g.Game));
                })
                .ContinueWith(_ => _roster.RefreshAsync(a => Callable.From(a).CallDeferred(), onlyIfChanged: true));
        }
        // Perf runs over a real game (DSC_PERF_OVERLAY, a scripted launcher): the roster's part of coming back only, which
        // reads; the recoveries above stay off in scripted runs.
        else if (what == NotificationApplicationFocusIn && PerfProbe.OverlayMode && AutomatedRun && _roster is { Loaded: true } && !_launching)
            _ = _roster.RefreshAsync(a => Callable.From(a).CallDeferred(), onlyIfChanged: true);
        if (what == NotificationApplicationFocusIn || what == NotificationApplicationFocusOut) PaceFrames(what == NotificationApplicationFocusIn);
    }

    /// <summary>
    /// The launcher in the background (another window has the focus: a game it started, a browser) draws at most
    /// <see cref="BackgroundFps"/> frames a second; with the focus, as fast as the display shows them. Its 3D views and
    /// the animated backdrop otherwise kept the GPU busy at the monitor's full rate behind whatever was in front.
    /// </summary>
    void PaceFrames(bool focused)
    {
        if (PerfProbe.FocusOverride is { } pretend) focused = pretend;
        else if (PerfProbe.HoldFullRate) return;
        Engine.MaxFps = focused ? 0 : BackgroundFps;
    }

    const int BackgroundFps = 30;

    /// <summary>
    /// dscboot.dll: launcher.json BootDll, next to the launcher assembly (the build copies it there), in
    /// %LocalAppData%\DSCollection, or the repo's prebuilt copy when running from the source tree.
    /// </summary>
    static string? FindBootDll(LauncherSettings settings)
    {
        string assemblyDir = Path.GetDirectoryName(typeof(LauncherRoot).Assembly.Location) ?? AppContext.BaseDirectory;
        string[] candidates =
        [
            settings.BootDll ?? "",
            Path.Combine(assemblyDir, "dscboot.dll"),
            Path.Combine(AppContext.BaseDirectory, "dscboot.dll"),
            Path.Combine(LauncherSettings.DefaultDirectory, "dscboot.dll"),
            Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "..", "native", "AutoBoot", "prebuilt", "dscboot.dll")),
        ];
        // A copy with the FromSoftware server block comes first: an older one makes every boot close the game (fail closed).
        return candidates.FirstOrDefault(p => p.Length > 0 && File.Exists(p) && DllInjector.HasExport(p, GameBooter.ServerBlockExport))
            ?? candidates.FirstOrDefault(p => p.Length > 0 && File.Exists(p));
    }

    /// <summary>ds3os Injector.dll for the private-server start (its folder also holds the steam_appid.txt marker).</summary>
    static string Ds3osInjectorPath => Path.Combine(LauncherSettings.DefaultDirectory, "ds3os", "Injector.dll");

    static MultiplayerHubOptions MultiplayerOptions(LauncherSettings settings)
    {
        string tokenFile = Path.Combine(LauncherSettings.DefaultDirectory, "multiplayer.token");
        string modRoot = settings.ModRoot is { Length: > 0 } m ? m
            : Directory.Exists(LauncherSettings.DefaultModRoot) ? LauncherSettings.DefaultModRoot
            : AppDataPaths.Combine("mod");
        Directory.CreateDirectory(modRoot);
        string injector = Ds3osInjectorPath;
        return new MultiplayerHubOptions
        {
            ServerUrl = new Uri(System.Environment.GetEnvironmentVariable("DSC_SERVER") ?? "http://localhost:5080/"),
            CollectionVersion = CollectionVersion,
            ModRoot = modRoot,
            GameDirectories = GameInfo.All.ToDictionary(g => g.Game, g => settings.ExeDirOf(g.Game)),
            GameExecutables = GameInfo.All.ToDictionary(g => g.Game, g => settings.ExePathOf(g.Game)),
            Ds3osInjectorPath = File.Exists(injector) ? injector : null,
            LoadToken = () => File.Exists(tokenFile) ? File.ReadAllText(tokenFile) : null,
            SaveToken = token =>
            {
                Directory.CreateDirectory(LauncherSettings.DefaultDirectory);
                if (token is null) File.Delete(tokenFile);
                else File.WriteAllText(tokenFile, token);
            },
            OpenBrowser = url => OS.ShellOpen(url),
        };
    }

    sealed class FuncStarter(string description, Func<Process?> start) : IGameStarter
    {
        public string Describe(Game game) => description;

        public Process? Start(Game game) => start();
    }
}
