using DSCollection.Core.Lore;
using DSCollection.Core.Model;
using DSCollection.Core.Wiki;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Codex;

/// <summary>
/// The Codex: the three games' wikis (copied from openly licensed wikis, text only, credited per page), the lore of
/// every item and boss the character has found (from the games' own texts), NPC questlines to tick off, and the build
/// planner (the Builds tab, the same planner as Character &gt; Planner, so it is at hand over a live game too).
/// Opened from the nav or from the in-game overlay's Codex button (<see cref="Open"/>).
/// </summary>
public partial class CodexPage : Control
{
    static readonly string[] Tabs = ["WIKI", "LORE", "NPC QUESTS", "BUILDS"];
    static readonly string[] Titles = ["Wiki", "Lore", "Questlines", "Build Planner"];
    const int BuildsTab = 3;
    static readonly string[] Subtitles =
    [
        "The three games' wikis, kept on this PC for reading anywhere, even in game.",
        "Every description of what you have found, in the games' own words.",
        "Where each NPC's story goes, so no one is missed.",
        "Plan stats and gear across all three worlds before you spend souls, and see what is still to find.",
    ];

    readonly Roster _roster;
    readonly LauncherSettings _settings;
    Game? _game;
    CodexData? _data;
    Task? _loading;
    string? _pendingQuery;
    readonly List<(string Title, Game Game, TextureRect Target)> _pendingPictures = new();

    readonly List<Button> _tabButtons = [];
    readonly Dictionary<int, Button> _worldButtons = new();
    readonly List<Control> _views = [];
    Label _title = null!, _subtitle = null!, _loadingLabel = null!;
    WikiView _wiki = null!;
    LoreView _lore = null!;
    NpcView _npcs = null!;
    Planner.PlannerPage _builds = null!;
    Control _worldRow = null!;
    int _tab;

    public event Action<Game>? WorldFocused;

    public CodexPage(Roster roster, LauncherSettings settings, Game game)
    {
        _roster = roster;
        _settings = settings;
        _game = game;
    }

    public CodexPage() : this(null!, null!, Game.Ds3) { }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var col = Ui.VBox(14);
        var margin = Ui.Margin(col, 96, 30, 96, 24);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);

        var head = Ui.HBox(28);
        var titles = Ui.VBox(0);
        titles.AddChild(Ui.Label("THE CODEX", "Caption"));
        _title = Ui.Label("", "TitleLabel");
        titles.AddChild(_title);
        _subtitle = Ui.Label("", "ItalicLabel");
        titles.AddChild(_subtitle);
        head.AddChild(titles);
        head.AddChild(Ui.Spacer());
        var tabs = Ui.HBox(30);
        tabs.Alignment = BoxContainer.AlignmentMode.End;
        var tabGroup = new ButtonGroup();
        for (int i = 0; i < Tabs.Length; i++)
        {
            int index = i;
            // No focus frame on a clicked tab (it looked selected while another was); LT / RT step the tabs on a pad.
            var b = new Button { Text = Tabs[i], ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = tabGroup, MouseDefaultCursorShape = CursorShape.PointingHand,
                                 FocusMode = FocusModeEnum.None };
            b.SetMeta("pad_skip", true);
            b.Pressed += () => ShowTab(index);
            _tabButtons.Add(b);
            tabs.AddChild(b);
        }
        // Tabs and the world filter stacked on the right, beside the title: one header block, not three rows.
        var right = Ui.VBox(4);
        right.AddChild(tabs);
        head.AddChild(right);
        col.AddChild(head);

        var worlds = Ui.HBox(22);
        worlds.Alignment = BoxContainer.AlignmentMode.End;
        _worldRow = worlds;
        var worldGroup = new ButtonGroup();
        void AddWorld(string text, Game? game)
        {
            var b = new Button { Text = text, ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonGroup = worldGroup, MouseDefaultCursorShape = CursorShape.PointingHand,
                                 FocusMode = FocusModeEnum.None };
            b.AddThemeFontSizeOverride("font_size", 13);
            b.Pressed += () =>
            {
                _game = game;
                if (game is { } g) WorldFocused?.Invoke(g);
                Refresh();
            };
            _worldButtons[game is { } g2 ? (int)g2 : -1] = b;
            worlds.AddChild(b);
        }
        AddWorld("ALL THREE", null);
        foreach (var style in WorldStyle.All) AddWorld(style.Title, style.Game);
        right.AddChild(worlds);
        col.AddChild(Ui.Rule(1400));

        var body = new Control { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        col.AddChild(body);
        _wiki = new WikiView(this);
        _lore = new LoreView(this);
        _npcs = new NpcView(this);
        _builds = new Planner.PlannerPage(_roster, this);
        foreach (var v in new Control[] { _wiki, _lore, _npcs, _builds })
        {
            v.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            v.Visible = false;
            body.AddChild(v);
            _views.Add(v);
        }
        _loadingLabel = Ui.Label("Opening the Codex…", "ItalicLabel", HorizontalAlignment.Center);
        _loadingLabel.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        body.AddChild(_loadingLabel);

        _roster.Changed += OnRosterChanged;
        VisibilityChanged += () =>
        {
            if (!IsVisibleInTree()) return;
            if (_viewsPending) FillViews();
            EnsureLoaded();
            if (_rosterStale) OnRosterChanged();
        };
        ShowTab(0);
        SelectWorldButton();
    }

    public override void _ExitTree() => _roster.Changed -= OnRosterChanged;

    // The roster changed while the Codex was out of view (OnRosterChanged).
    bool _rosterStale;

    internal CodexData? Data => _data;
    internal Game? World => _game;
    internal Roster Roster => _roster;
    internal LauncherSettings Settings => _settings;

    /// <summary>Follows the world chosen on Home, unless "All three" is picked.</summary>
    public void Show(Game game)
    {
        if (_game == null) return;
        _game = game;
        SelectWorldButton();
        // Opened for the first time: the pending fill (on becoming visible, right after this) refreshes it once.
        if (!_viewsPending) Refresh();
    }

    /// <summary>
    /// From the overlay: the wiki tab, searching <paramref name="query"/> when given. "builds" (or "planner") opens the
    /// Builds tab instead, for the overlay's own planner button.
    /// </summary>
    public void Open(string? query)
    {
        if (query?.Trim().ToLowerInvariant() is "builds" or "build" or "planner" or "build planner")
        {
            OpenPlanner();
            return;
        }
        ShowTab(0);
        if (_data == null) _pendingQuery = query;
        else if (!string.IsNullOrWhiteSpace(query)) OpenQuery(query);
        EnsureLoaded();
    }

    /// <summary>The Builds tab (the build planner).</summary>
    public void OpenPlanner()
    {
        ShowTab(BuildsTab);
        EnsureLoaded();
    }

    /// <summary>The planner on the Builds tab, for "Plan a build with it" on a lore entry.</summary>
    internal Planner.PlannerPage Builds => _builds;

    /// <summary>Puts an item into the plan and shows the Builds tab.</summary>
    internal void PlanWith(DSCollection.Core.Planner.GearItem item)
    {
        ShowTab(BuildsTab);
        _builds.Add(item);
    }

    /// <summary>Opens a wiki page in the Wiki tab (from a lore entry or a questline step).</summary>
    internal void OpenWikiPage(string title, Game? game)
    {
        ShowTab(0);
        _wiki.OpenTitle(title, game);
    }

    void SelectWorldButton()
    {
        // SetPressedNoSignal skips the button group, so the others are released by hand.
        int key = _game is { } g ? (int)g : -1;
        foreach (var (k, b) in _worldButtons) b.SetPressedNoSignal(k == key);
    }

    void ShowTab(int index)
    {
        _tab = index;
        // As with the worlds, the group does not release the other tabs.
        for (int i = 0; i < _tabButtons.Count; i++) _tabButtons[i].SetPressedNoSignal(i == index);
        _title.Text = Titles[index];
        _subtitle.Text = Subtitles[index];
        // The planner always shows all three worlds, and needs nothing the Codex loads (its "Where to get it" waits for the wikis).
        _worldRow.Visible = index != BuildsTab;
        if (_data == null) _loadingLabel.Visible = index != BuildsTab;
        for (int i = 0; i < _views.Count; i++)
        {
            bool show = i == index && (_data != null || i == BuildsTab);
            if (show && !_views[i].Visible) Ui.EnterPage(_views[i], reduceMotion: true);
            _views[i].Visible = show;
        }
        Refresh();
    }

    /// <summary>
    /// Loads the Codex's data once, on a worker (a second call while loading waits for the same load), then fills the
    /// page on the main thread. The page may be gone or not in the tree by then (startup, switching pages): nothing is
    /// touched once it is freed, and a failure while filling it is logged and shown instead of taking the launcher down.
    /// </summary>
    void EnsureLoaded()
    {
        if (_loading != null || _data != null) return;
        var settings = _settings;
        _loading = CodexData.Shared(settings).ContinueWith(t => Callable.From(() =>
        {
            if (!IsInstanceValid(this) || IsQueuedForDeletion()) return;
            // Off the tree for now (a page swap at startup): fill it when it comes back.
            if (!IsInsideTree()) Connect(Node.SignalName.TreeEntered, Callable.From(() => Fill(t)), (uint)ConnectFlags.OneShot);
            else Fill(t);
        }).CallDeferred(), TaskScheduler.Default);
    }

    void Fill(Task<CodexData> t)
    {
        try { Loaded(t); }
        catch (Exception ex)
        {
            GD.PushError($"Codex: filling the page failed: {ex}");
            if (IsInstanceValid(_loadingLabel))
            {
                _loadingLabel.Visible = true;
                _loadingLabel.Text = $"The Codex could not open: {ex.Message}";
            }
        }
    }

    bool _viewsPending;

    /// <summary>The tabs' contents from the loaded data, and a search asked for before it was read.</summary>
    void FillViews()
    {
        _viewsPending = false;
        // OnRosterChanged's rebuild without its refresh: ShowTab refreshes the shown tab (it was refreshed twice).
        if (_data != null) _lore.Rebuild(Codex());
        ShowTab(_tab);
        if (!string.IsNullOrWhiteSpace(_pendingQuery)) OpenQuery(_pendingQuery!);
        _pendingQuery = null;
    }

    void Loaded(Task<CodexData> t)
    {
        if (!t.IsCompletedSuccessfully)
        {
            GD.PushWarning($"Codex: loading failed: {t.Exception?.GetBaseException()}");
            _loadingLabel.Text = $"The Codex could not open: {t.Exception?.GetBaseException().Message}";
            _loading = null;
            return;
        }
        _data = t.Result;
        foreach (var p in _data.Problems) GD.PushWarning($"Codex: {p}");
        _loadingLabel.Visible = false;
        // Hidden (read at start-up for the Bonfires page's pictures and the loading cards): the lists are built when the
        // page is first shown. Built here they took 160 ms of the main thread, and their thumbnails 50 more, in the
        // launcher's second frame.
        if (IsInsideTree() && !IsVisibleInTree()) _viewsPending = true;
        else FillViews();
        foreach (var (title, game, target) in _pendingPictures)
            if (IsInstanceValid(target)) TryLoadPicture(title, game, target);
        _pendingPictures.Clear();
        // Screenshots without a person at the screen: DSC_CODEX=wiki:<search> | lore[:<name>] | npc picks what shows.
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_CODEX") is { Length: > 0 } shot)
        {
            // A named page or entry is looked up in all three worlds, whichever one Home last showed.
            if (shot.StartsWith("wiki:") || shot.StartsWith("lore:"))
            {
                _game = null;
                SelectWorldButton();
            }
            if (shot.StartsWith("wiki:")) _wiki.Search(shot[5..]);
            else ShowTab(shot.StartsWith("lore") ? 1 : shot.StartsWith("npc") ? 2 : shot.StartsWith("builds") ? BuildsTab : 0);
            if (shot.StartsWith("lore:")) _lore.Open(shot[5..]);
        }
        // DSC_CODEX_PAGE=<title> opens that wiki page (any world); DSC_CODEX_SHEET=<folder> shoots a sample of the
        // pages with 3D models and quits. Both with DSC_PAGE=Codex.
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_CODEX_PAGE") is { Length: > 0 } openTitle)
        {
            _game = null;
            SelectWorldButton();
            OpenWikiPage(openTitle, null);
        }
        if (DevHooks.Enabled && System.Environment.GetEnvironmentVariable("DSC_CODEX_SHEET") is { Length: > 0 } sheet) SheetRun(sheet);
    }

    /// <summary>
    /// DSC_CODEX_SHEET=&lt;folder&gt;: opens a sample of the wiki pages that show a 3D model (a few weapons and armor
    /// pieces, creatures and NPCs of each game), saves each as &lt;game&gt;-&lt;title&gt;.png at half size, then quits.
    /// </summary>
    async void SheetRun(string dir)
    {
        Directory.CreateDirectory(dir);
        _game = null;
        SelectWorldButton();
        await ToSignal(GetTree().CreateTimer(3.0), SceneTreeTimer.SignalName.Timeout);
        double wait = double.TryParse(System.Environment.GetEnvironmentVariable("DSC_CODEX_SHEET_WAIT"), out var w) ? w : 3;
        var wiki = _data!.Wiki;
        var pages = new List<(string Title, Game Game)>();
        // DSC_CODEX_SHEET_ALL=1: the audit instead of the sample (see AuditRun).
        if (System.Environment.GetEnvironmentVariable("DSC_CODEX_SHEET_ALL") == "1") pages = await AuditRun(dir);
        else foreach (var g in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
        {
            foreach (var c in new[] { ItemCategory.Weapon, ItemCategory.Armor })
                pages.AddRange(_data.GameText.Where(e => e.Game == g && e.Category == c && wiki.Find(e.Name, g) != null)
                    .Select(e => (e.Name, g)).Distinct().Take(3));
            pages.AddRange(Render.CodexModelAssets.Models.All.Where(r => r.Game == g)
                .GroupBy(r => (r.Chr == null, r.Pose)).SelectMany(x => x.Take(3)).Select(r => (r.Title, g)));
        }
        // DSC_CODEX_SHEET_ONLY=<file>: only the pages it lists, one "<game>-<title>" shot name per line (a reshoot after fixes).
        if (System.Environment.GetEnvironmentVariable("DSC_CODEX_SHEET_ONLY") is { Length: > 0 } onlyFile && File.Exists(onlyFile))
        {
            var only = File.ReadAllLines(onlyFile).Select(l => l.Trim().Replace(".png", "")).ToHashSet(StringComparer.OrdinalIgnoreCase);
            pages = pages.Where(p => only.Contains($"{p.Game.ToString().ToLowerInvariant()}-{SheetName(p.Title)}")).ToList();
        }
        foreach (var (title, game) in pages)
        {
            OpenWikiPage(title, game);
            await ToSignal(GetTree().CreateTimer(wait), SceneTreeTimer.SignalName.Timeout);
            // Big models (DS3's lords) can take longer than the wait: shoot once the page's model is in (at most 30 s
            // more), after its fade-in.
            for (int i = 0; i < 300 && _wiki.ModelLoading; i++)
                await ToSignal(GetTree().CreateTimer(0.1), SceneTreeTimer.SignalName.Timeout);
            await ToSignal(GetTree().CreateTimer(0.8), SceneTreeTimer.SignalName.Timeout);
            var image = GetViewport().GetTexture().GetImage();
            image.Resize(image.GetWidth() / 2, image.GetHeight() / 2, Image.Interpolation.Bilinear);
            string name = $"{game.ToString().ToLowerInvariant()}-{SheetName(title)}.png";
            image.SavePng(Path.Combine(dir, name));
            GD.Print($"codex sheet: {name}");
        }
        GetTree().Quit();
    }

    /// <summary>A sheet shot's file name for a page title: lower case letters and digits, anything else a dash.</summary>
    static string SheetName(string title) => string.Concat(title.Select(ch => char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : '-'));

    /// <summary>
    /// The model audit (DSC_CODEX_SHEET_ALL=1 with DSC_CODEX_SHEET): every enemy, NPC and boss page of each game and
    /// every weapon and armor page. Writes &lt;dir&gt;/coverage.tsv (per game and kind: pages, with a model, without),
    /// missing.tsv (the enemy, NPC and boss pages with none), missing-items.tsv (the weapon and armor pages with none),
    /// textures.tsv (loaded models with meshes whose base colour texture is missing from every bank searched) and
    /// kinds.tsv (each shot's kind, for the contact sheets). Returns the enemy, NPC and boss pages that have a model
    /// (DSC_CODEX_SHEET_KINDS picks other kinds), to be shot.
    /// </summary>
    async Task<List<(string Title, Game Game)>> AuditRun(string dir)
    {
        var wiki = _data!.Wiki;
        var shots = new List<(string Title, Game Game)>();
        var coverage = new List<string> { "game\tkind\tpages\twith_model\twithout" };
        var missing = new List<string> { "game\tkind\ttitle" };
        var textures = new List<string> { "game\tkind\ttitle\tpart\tmeshes_without_albedo\tmeshes" };
        var kinds = new List<string> { "file\tkind" };
        var missingItems = new List<string> { "game\tkind\ttitle" };
        WikiKind[] listed = [WikiKind.Enemy, WikiKind.Npc, WikiKind.Boss];
        // DSC_CODEX_SHEET_KINDS=Weapon,Armor: shoot those kinds' pages instead (default Enemy,Npc,Boss).
        WikiKind[] shown = System.Environment.GetEnvironmentVariable("DSC_CODEX_SHEET_KINDS") is { Length: > 0 } only
            ? only.Split(',').Select(k => Enum.Parse<WikiKind>(k.Trim(), ignoreCase: true)).ToArray()
            : listed;
        foreach (var g in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
            foreach (var kind in new[] { WikiKind.Enemy, WikiKind.Npc, WikiKind.Boss, WikiKind.Weapon, WikiKind.Armor })
            {
                var all = wiki.Pages.Where(p => p.Game == g && p.Kind == kind).GroupBy(p => p.Title).Select(x => x.First()).ToList();
                int with = 0;
                foreach (var page in all)
                {
                    var source = Render.CodexModelAssets.Of(page, _data.GameText, wiki);
                    if (source == null)
                    {
                        (listed.Contains(kind) ? missing : missingItems).Add($"{g}\t{kind}\t{page.Title}");
                        continue;
                    }
                    with++;
                    if (!shown.Contains(kind)) continue;
                    shots.Add((page.Title, g));
                    kinds.Add($"{g.ToString().ToLowerInvariant()}-{SheetName(page.Title)}.png\t{kind}");
                    object? model = null;
                    try { model = source is Render.CodexModelSource.Boss ? null : await Render.CodexModelAssets.LoadAsync(source); }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
                    IEnumerable<(DSCollection.Launcher.Model.Models.PartModel Part, IEnumerable<int> Meshes)> parts = model switch
                    {
                        DSCollection.Launcher.Model.Models.BossModel b => [(b.Part, Enumerable.Range(0, b.Part.Meshes.Count))],
                        DSCollection.Launcher.Model.Models.AssembledCharacter c => c.Parts.Select(p => (p.Model, (IEnumerable<int>)p.VisibleMeshes)),
                        Render.CodexModelAssets.ItemModel item => [(item.Part, Enumerable.Range(0, item.Part.Meshes.Count))],
                        _ => [],
                    };
                    foreach (var (part, meshes) in parts)
                    {
                        var list = meshes.ToList();
                        int bare = list.Count(i => part.Meshes[i].Material >= part.Materials.Count
                            || part.Materials[part.Meshes[i].Material].Albedo is not { } a || !part.Textures.ContainsKey(a));
                        if (bare > 0) textures.Add($"{g}\t{kind}\t{page.Title}\t{part.Name}\t{bare}\t{list.Count}");
                    }
                }
                coverage.Add($"{g}\t{kind}\t{all.Count}\t{with}\t{all.Count - with}");
            }
        File.WriteAllLines(Path.Combine(dir, "coverage.tsv"), coverage);
        File.WriteAllLines(Path.Combine(dir, "missing.tsv"), missing);
        File.WriteAllLines(Path.Combine(dir, "missing-items.tsv"), missingItems);
        File.WriteAllLines(Path.Combine(dir, "textures.tsv"), textures);
        File.WriteAllLines(Path.Combine(dir, "kinds.tsv"), kinds);
        GD.Print($"codex audit: {shots.Count} model pages to shoot");
        if (System.Environment.GetEnvironmentVariable("DSC_CODEX_AUDIT_ONLY") == "1") shots.Clear();
        return shots;
    }

    /// <summary>A new wiki import finished: read the copy again off the main thread.</summary>
    internal void ReloadWiki(Action done)
    {
        var data = _data;
        if (data == null) return;
        Task.Run(data.ReloadWiki).ContinueWith(_ => Callable.From(() => { done(); Refresh(); }).CallDeferred());
    }

    /// <summary>Saves changed: felled bosses and found items unlock lore.</summary>
    void OnRosterChanged()
    {
        if (_data == null) return;
        // Out of view: rebuilt as it comes into view. The roster reads again whenever the window comes back (the game
        // behind wrote its save), and this rebuild (20-90 ms) landed while the pages were coming up over the game.
        if (!IsVisibleInTree())
        {
            _rosterStale = true;
            return;
        }
        _rosterStale = false;
        _lore.Rebuild(Codex());
        Refresh();
    }

    /// <summary>Starts reading the wikis and game text in the background, if not already.</summary>
    internal void Preload() => EnsureLoaded();

    /// <summary>
    /// Loading-screen cards for a world: the items the character holds there with the game's own text, else any of
    /// that game's items (as the games themselves show). Empty until the game text is read.
    /// </summary>
    internal List<LaunchCurtain.CurtainItem> LoadingItems(Game game)
    {
        EnsureLoaded();
        if (_data == null) return [];
        static bool Shown(LoreEntry e) => e.Category is ItemCategory.Weapon or ItemCategory.Armor or ItemCategory.Ring or ItemCategory.Goods
            or ItemCategory.Spell && e.Text.Length > 40 && !string.IsNullOrWhiteSpace(e.Name);
        var all = _data.GameText.Where(e => e.Game == game && Shown(e)).ToList();
        var codex = Codex();
        var held = all.Where(codex.IsUnlocked).ToList();
        return (held.Count > 0 ? held : all).Select(e => new LaunchCurtain.CurtainItem(e.Name, KindOf(e.Category), e.Text.Trim(),
            target => { if (!TryLoadPicture(e.Name, e.Game, target)) target.Visible = false; })).ToList();
    }

    static string KindOf(ItemCategory category) => category switch
    {
        ItemCategory.Weapon => "Weapon",
        ItemCategory.Armor => "Armor",
        ItemCategory.Ring => "Ring",
        ItemCategory.Spell => "Spell",
        _ => "Item",
    };

    /// <summary>The lore codex for the current saves: every world's character, every world's bosses.</summary>
    internal LoreCodex Codex()
    {
        var characters = Enum.GetValues<Game>().Select(g => _roster.Of(g)?.Character).OfType<GameCharacter>().ToList();
        return new LoreCodex(_data?.GameText ?? [], characters, Bosses());
    }

    internal List<CodexBoss> Bosses()
    {
        var list = new List<CodexBoss>();
        foreach (var g in new[] { Game.Ds3, Game.Ds2, Game.Dsr })
        {
            var felled = _roster.Of(g)?.Character.BossesDefeated.ToHashSet() ?? [];
            list.AddRange(BossList.For(g).Select(b => new CodexBoss(g, b.Id, b.Name, b.Area, felled.Contains(b.Id))));
        }
        return list;
    }

    void Refresh()
    {
        if (_data == null) return;
        switch (_tab)
        {
            case 0: _wiki.Refresh(); break;
            case 1: _lore.Refresh(); break;
            case 2: _npcs.Refresh(); break;
        }
    }

    System.Net.Http.HttpClient? _http;

    /// <summary>
    /// Shows a wiki picture in <paramref name="target"/>: from the cache on this PC, else downloaded now (and cached).
    /// <paramref name="missing"/> runs when there is no picture to show (offline, no such file, or a format Godot
    /// cannot read, such as GIF).
    /// </summary>
    internal void LoadWikiImage(DSCollection.Core.Wiki.WikiPage page, string file, TextureRect target, Action missing, Func<bool>? superseded = null) =>
        LoadWikiTexture(page, file, tex =>
        {
            if (!IsInstanceValid(target) || superseded?.Invoke() == true) return;
            if (tex == null) { missing(); return; }
            target.Texture = tex;
            // Small pictures (an item icon) are not blown up past half again their size.
            var max = tex.GetSize() * 1.5f;
            var size = target.CustomMinimumSize;
            if (size.X > max.X || size.Y > max.Y)
                target.CustomMinimumSize = size * Math.Min(max.X / size.X, max.Y / size.Y);
        });

    /// <summary>A wiki picture as a texture (null when missing), downloaded into this PC's cache first if needed; called on the main thread.</summary>
    internal void LoadWikiTexture(DSCollection.Core.Wiki.WikiPage page, string file, Action<Texture2D?> done)
    {
        var cache = _data?.Wiki.ImagesOf(page);
        var source = _data?.Wiki.SourceOf(page);
        if (cache == null || source == null) { done(null); return; }
        _http ??= DSCollection.Core.Wiki.MediaWikiClient.CreateHttp();
        var http = _http;
        // Godot Images created on pool threads crashed the launcher natively (0xC0000005 tying the new object to its
        // managed side): the Image is made here, on the main thread, and only filled (download, read, decode) off it,
        // so a page's pictures no longer take 4-6 ms of one frame each. The texture is made back here.
        var image = new Image();
        Task.Run(async () =>
        {
            var path = cache.Cached(file) ?? await cache.GetAsync(new DSCollection.Core.Wiki.MediaWikiClient(http, source, TimeSpan.Zero), file);
            return path != null && await File.ReadAllBytesAsync(path) is { } bytes && CodexUi.DecodeInto(bytes, image) ? image : null;
        }).ContinueWith(t => Shell.SpreadWork.Post(() =>
            done(t.IsCompletedSuccessfully && t.Result is { } img ? ImageTexture.CreateFromImage(img) : null)));
    }

    /// <summary>
    /// Shows the main wiki picture for a title (its page, or the same name on the other wiki or in another game) in
    /// <paramref name="target"/>, downloading it into this PC's cache if needed; hides the target when there is none.
    /// <paramref name="superseded"/> says a better picture (the game's own icon) arrived meanwhile.
    /// </summary>
    internal void LoadPicture(string title, Game game, TextureRect target, Func<bool>? superseded = null)
    {
        if (_data?.Wiki.PictureOf(title, game) is not { } picture)
        {
            if (superseded?.Invoke() != true) target.Visible = false;
            return;
        }
        LoadWikiImage(picture.Page, picture.File, target, () => { if (superseded?.Invoke() != true && IsInstanceValid(target)) target.Visible = false; }, superseded);
    }

    /// <summary>
    /// The main wiki picture for a title into <paramref name="target"/> (cached on this PC; downloaded once when online).
    /// False when the wikis have none, so the caller can fall back to its own picture. Used by the Bonfires page.
    /// </summary>
    internal bool TryLoadPicture(string title, Game game, TextureRect target)
    {
        // The wikis open with the Codex; asked before that (the Bonfires page first), they are opened now and the
        // picture follows once they are read.
        if (_data == null)
        {
            _pendingPictures.Add((title, game, target));
            EnsureLoaded();
            return true;
        }
        if (_data.Wiki.PictureOf(title, game) is not { } picture) return false;
        LoadWikiTexture(picture.Page, picture.File, tex =>
        {
            if (tex == null || !IsInstanceValid(target)) return;
            target.Texture = tex;
            target.Visible = true;
        });
        return true;
    }

    /// <summary>A link in any reading pane: wiki pages open in the Wiki tab, web links in the browser.</summary>
    internal void FollowLink(string meta, Game? game)
    {
        if (meta.StartsWith("page:")) OpenWikiPage(DSCollection.Core.Wiki.Wikitext.LinkedPage(meta[5..]), game);
        else if (meta.StartsWith("web:")) OS.ShellOpen(meta[4..]);
    }
}

/// <summary>Building blocks shared by the Codex's three tabs.</summary>
static class CodexUi
{
    /// <summary>A picture frame that keeps the picture's shape inside <paramref name="size"/>.</summary>
    public static TextureRect Picture(Vector2 size) => new()
    {
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        CustomMinimumSize = size, SizeFlagsVertical = Control.SizeFlags.ShrinkBegin,
    };

    /// <summary>Text with links, in the shell's serif. Grows with its text; the pane around it scrolls.</summary>
    public static RichTextLabel Rich(int size = 19, bool selectable = true)
    {
        var rt = new RichTextLabel
        {
            BbcodeEnabled = true, FitContent = true, ScrollActive = false, SelectionEnabled = selectable,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MetaUnderlined = true,
        };
        rt.AddThemeFontOverride("normal_font", LauncherTheme.Serif);
        rt.AddThemeFontOverride("italics_font", LauncherTheme.SerifItalic);
        rt.AddThemeFontOverride("bold_font", LauncherTheme.Serif);
        rt.AddThemeFontSizeOverride("normal_font_size", size);
        rt.AddThemeFontSizeOverride("italics_font_size", size);
        rt.AddThemeFontSizeOverride("bold_font_size", size);
        rt.AddThemeFontSizeOverride("mono_font_size", size - 3);
        rt.AddThemeConstantOverride("line_separation", 3);
        rt.AddThemeColorOverride("default_color", LauncherTheme.Text);
        rt.AddThemeColorOverride("table_odd_row_bg", new Color(1, 1, 1, 0.025f));
        rt.AddThemeColorOverride("table_border", LauncherTheme.Border);
        return rt;
    }

    /// <summary>The left column: a search box over a list.</summary>
    public static (VBoxContainer Column, LineEdit Search, ItemList List) ListColumn(string placeholder)
    {
        var col = Ui.VBox(10);
        col.CustomMinimumSize = new Vector2(430, 0);
        var search = new LineEdit { PlaceholderText = placeholder, ClearButtonEnabled = true };
        search.AddThemeFontOverride("font", LauncherTheme.Serif);
        search.AddThemeFontSizeOverride("font_size", 18);
        col.AddChild(search);
        var list = new ItemList { SizeFlagsVertical = Control.SizeFlags.ExpandFill, AllowReselect = true, FocusMode = Control.FocusModeEnum.All };
        list.AddThemeFontOverride("font", LauncherTheme.Serif);
        list.AddThemeFontSizeOverride("font_size", 17);
        col.AddChild(list);
        return (col, search, list);
    }

    /// <summary>The right side: a card whose content scrolls.</summary>
    public static (PanelContainer Card, VBoxContainer Content, ScrollContainer Scroll) ReadingPane()
    {
        var card = new PanelContainer { ThemeTypeVariation = "Card", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        card.AddChild(scroll);
        var content = Ui.VBox(12);
        content.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        // The scroll only stretches a child that asks to expand; without it the page hugs its widest rule (600px).
        var margin = Ui.Margin(content, 18, 10, 26, 18);
        margin.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        scroll.AddChild(margin);
        return (card, content, scroll);
    }

    public static Label Wrapped(string text, string variation)
    {
        var l = Ui.Label(text, variation);
        l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        return l;
    }

    /// <summary>A small toggle in a row of choices (the wiki's categories).</summary>
    public static Button Chip(string text, ButtonGroup group)
    {
        var b = new Button { Text = text, ToggleMode = true, ButtonGroup = group, MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None };
        b.AddThemeFontSizeOverride("font_size", 13);
        StyleBoxFlat Pill(Color bg, Color border)
        {
            var box = LauncherTheme.Box(bg, border, 1, 10, 4);
            box.ContentMarginLeft = box.ContentMarginRight = 10;
            return box;
        }
        b.AddThemeStyleboxOverride("normal", Pill(new Color(0, 0, 0, 0.25f), LauncherTheme.Border));
        b.AddThemeStyleboxOverride("hover", Pill(new Color("1d1913"), LauncherTheme.AccentDim));
        b.AddThemeStyleboxOverride("pressed", Pill(new Color("2f281c"), LauncherTheme.Accent));
        b.AddThemeStyleboxOverride("hover_pressed", Pill(new Color("2f281c"), LauncherTheme.Accent));
        return b;
    }

    /// <summary>Text that reads as a link: no box, accent colour, a hand cursor.</summary>
    public static Button LinkButton(string text, Action pressed)
    {
        var b = new Button { Text = text, Flat = true, MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None };
        b.AddThemeFontOverride("font", LauncherTheme.Serif);
        b.AddThemeFontSizeOverride("font_size", 16);
        b.AddThemeColorOverride("font_color", LauncherTheme.Accent);
        b.AddThemeColorOverride("font_hover_color", LauncherTheme.Bone);
        var pad = new StyleBoxEmpty { ContentMarginLeft = 6, ContentMarginRight = 6, ContentMarginTop = 2, ContentMarginBottom = 2 };
        foreach (var state in new[] { "normal", "hover", "pressed", "hover_pressed", "focus" }) b.AddThemeStyleboxOverride(state, pad);
        b.Pressed += pressed;
        return b;
    }

    public static Button SmallButton(string text, Action pressed)
    {
        var b = new Button { Text = text, MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None };
        b.Pressed += pressed;
        return b;
    }

    /// <summary>Decodes PNG, JPEG or WebP bytes (told apart by their first bytes; safe off the main thread); null for anything else.</summary>
    public static Image? Decode(byte[] bytes)
    {
        var img = new Image();
        return DecodeInto(bytes, img) ? img : null;
    }

    /// <summary>As <see cref="Decode"/>, into an Image that already exists (made on the main thread): any thread.</summary>
    public static bool DecodeInto(byte[] bytes, Image img)
    {
        Error err = bytes.Length > 12 && bytes[0] == 0x89 && bytes[1] == (byte)'P' ? img.LoadPngFromBuffer(bytes)
            : bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 ? img.LoadJpgFromBuffer(bytes)
            : bytes.Length > 12 && bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P' ? img.LoadWebpFromBuffer(bytes)
            : Error.FileUnrecognized;
        return err == Error.Ok;
    }

    public static string Short(Game g) => g switch { Game.Dsr => "DS1", Game.Ds2 => "DS2", _ => "DS3" };
}
