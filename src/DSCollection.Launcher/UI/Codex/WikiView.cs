using DSCollection.Core.Model;
using DSCollection.Core.Wiki;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Codex;

/// <summary>
/// The Wiki tab. Left: one search box (instant, forgiving of typos, "ds3" in it picks the game), category chips and
/// the results with their pictures; an empty box lists what was read lately. Right: the page, with back/forward
/// (also Alt+arrows and the mouse's side buttons), its contents to jump through, the infobox beside the picture, and
/// the credit line every page carries (source, contributors, license). Before the first import it offers to
/// download the wikis.
/// </summary>
public partial class WikiView : HBoxContainer
{
    static readonly (string Label, WikiKind? Kind)[] Kinds =
    [
        ("All", null), ("Bosses", WikiKind.Boss), ("NPCs", WikiKind.Npc), ("Places", WikiKind.Location),
        ("Weapons", WikiKind.Weapon), ("Armor", WikiKind.Armor), ("Rings", WikiKind.Ring), ("Items", WikiKind.Item),
        ("Spells", WikiKind.Spell), ("Enemies", WikiKind.Enemy), ("Lore", WikiKind.Lore), ("Covenants", WikiKind.Covenant),
    ];

    const int ThumbSize = 44;

    readonly CodexPage _page;
    LineEdit _search = null!;
    ItemList _list = null!;
    Label _count = null!;
    Label _status = null!;
    Button _update = null!;
    VBoxContainer _content = null!;
    ScrollContainer _scroll = null!;
    readonly List<Button> _chips = [];
    WikiKind? _kind;
    readonly List<WikiPage> _results = [];
    readonly List<WikiPage> _back = [], _forward = [];
    readonly List<WikiPage> _recent = [];
    readonly Dictionary<string, Texture2D?> _thumbs = new();
    WikiPage? _shown;
    double _searchDelay = -1;
    int _searchRun;
    CancellationTokenSource? _import;

    public WikiView(CodexPage page) => _page = page;

    public WikiView() : this(null!) { }

    public override void _Ready()
    {
        AddThemeConstantOverride("separation", 22);
        var (col, search, list) = CodexUi.ListColumn("Search all three games…   ( / )");
        _search = search;
        _list = list;
        _list.FixedIconSize = new Vector2I(ThumbSize, ThumbSize);
        _list.IconMode = ItemList.IconModeEnum.Left;

        var chips = new HFlowContainer();
        chips.AddThemeConstantOverride("h_separation", 6);
        chips.AddThemeConstantOverride("v_separation", 6);
        var group = new ButtonGroup();
        foreach (var (label, kind) in Kinds)
        {
            var chip = CodexUi.Chip(label, group);
            chip.ButtonPressed = kind == null;
            chip.Pressed += () => { _kind = kind; RunSearch(); };
            chips.AddChild(chip);
            _chips.Add(chip);
        }
        col.AddChild(chips);
        col.MoveChild(chips, 1);
        _count = Ui.Label("", "Caption");
        col.AddChild(_count);
        col.MoveChild(_count, 2);

        _status = Ui.Label("", "DimLabel");
        _status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _update = CodexUi.SmallButton("Update", StartImport);
        _update.TooltipText = "Fetch the pages that changed on the wikis since the last download.";
        var foot = Ui.HBox(8);
        _status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        foot.AddChild(_status);
        foot.AddChild(_update);
        col.AddChild(foot);
        AddChild(col);

        var (card, content, scroll) = CodexUi.ReadingPane();
        _content = content;
        _scroll = scroll;
        _scroll.Resized += FitHero;
        AddChild(card);

        _search.TextChanged += _ => _searchDelay = 0.12;
        _search.TextSubmitted += _ => OpenSelectedOrFirst();
        _search.GuiInput += SearchKeys;
        _list.ItemSelected += i => { if (i < _results.Count) ShowPage(_results[(int)i], remember: true); };
        _list.ItemActivated += i => { if (i < _results.Count) ShowPage(_results[(int)i], remember: true); };
    }

    public override void _Process(double delta)
    {
        // Search a moment after typing stops, not on every key.
        if (_searchDelay < 0) return;
        _searchDelay -= delta;
        if (_searchDelay < 0) RunSearch();
    }

    /// <summary>Keys anywhere in the tab: "/" or Ctrl+F to search, Alt+arrows and the mouse's side buttons to go back and forward.</summary>
    public override void _UnhandledInput(InputEvent e)
    {
        if (!IsVisibleInTree()) return;
        if (e is InputEventKey { Pressed: true } k)
        {
            if ((k.Keycode == Key.Slash && !_search.HasFocus()) || (k.Keycode == Key.F && k.CtrlPressed))
            {
                _search.GrabFocus();
                _search.SelectAll();
            }
            else if (k.AltPressed && k.Keycode == Key.Left) GoBack();
            else if (k.AltPressed && k.Keycode == Key.Right) GoForward();
            else return;
            AcceptEvent();
        }
        else if (e is InputEventMouseButton { Pressed: true } m && m.ButtonIndex is MouseButton.Xbutton1 or MouseButton.Xbutton2)
        {
            if (m.ButtonIndex == MouseButton.Xbutton1) GoBack();
            else GoForward();
            AcceptEvent();
        }
    }

    void SearchKeys(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true } k) return;
        if (k.Keycode == Key.Down && _list.ItemCount > 0)
        {
            int next = _list.GetSelectedItems() is { Length: > 0 } sel ? Math.Min(sel[0] + 1, _list.ItemCount - 1) : 0;
            _list.Select(next);
            _list.EnsureCurrentIsVisible();
            _search.AcceptEvent();
        }
        else if (k.Keycode == Key.Up && _list.GetSelectedItems() is { Length: > 0 } up && up[0] > 0)
        {
            _list.Select(up[0] - 1);
            _list.EnsureCurrentIsVisible();
            _search.AcceptEvent();
        }
        else if (k.Keycode == Key.Escape && _search.Text.Length > 0)
        {
            _search.Clear();
            RunSearch();
            _search.AcceptEvent();
        }
    }

    void OpenSelectedOrFirst()
    {
        RunSearchNow();
        int i = _list.GetSelectedItems() is { Length: > 0 } sel ? sel[0] : 0;
        if (i < _results.Count) ShowPage(_results[i], remember: true);
    }

    WikiLibrary? Wiki => _page.Data?.Wiki;

    public void Refresh()
    {
        if (Wiki is not { } wiki) return;
        var info = wiki.Sources;
        _status.Text = info.Count == 0 ? "No wiki downloaded yet."
            : string.Join("  ·  ", info.Select(s => $"{s.Name} {s.RetrievedUtc.ToLocalTime():d MMM}{(s.Complete ? "" : " (partial)")}"));
        _update.Visible = _import == null && !wiki.IsEmpty;
        RunSearch();
        if (wiki.IsEmpty) ShowWelcome();
        else if (_shown == null) ShowHome();
    }

    public void Search(string query)
    {
        _search.Text = query;
        RunSearchNow();
        // From the overlay: open the best match straight away.
        if (_results.Count > 0) ShowPage(_results[0], remember: true);
    }

    public void OpenTitle(string title, Game? game)
    {
        if (Wiki?.Find(title, game ?? _page.World) is { } page) ShowPage(page, remember: true);
        else ShowMissing(title);
    }

    // ---- Search

    /// <summary>Searches on a worker thread (page text is large); the newest search wins.</summary>
    void RunSearch()
    {
        _searchDelay = -1;
        if (Wiki is not { IsEmpty: false } wiki)
        {
            _list.Clear();
            _results.Clear();
            _count.Text = "";
            return;
        }
        int run = ++_searchRun;
        string q = _search.Text.Trim();
        var kind = _kind;
        var world = _page.World;
        if (q.Length == 0 && kind == null)
        {
            if (_recent.Count > 0)
            {
                Fill(WithThumbs(wiki, _recent), "READ LATELY");
                return;
            }
            var lords = Lords(wiki);
            Task.Run(() => WithThumbs(wiki, lords)).ContinueWith(t => PerfProbe.Deferred("WikiView:216", () =>
            {
                if (run == _searchRun && t.IsCompletedSuccessfully) Fill(t.Result, "LORDS  ·  OR TYPE TO SEARCH");
            }).CallDeferred());
            return;
        }
        Task.Run(() => WithThumbs(wiki, wiki.Search(q, world, kind, limit: q.Length == 0 ? 500 : 120).Select(h => h.Page)))
            .ContinueWith(t => PerfProbe.Deferred("WikiView:223", () =>
            {
                if (run != _searchRun || !t.IsCompletedSuccessfully) return;
                var pages = t.Result;
                string scope = world is { } g ? CodexUi.Short(g) : "ALL THREE GAMES";
                string what = Kinds.First(k => k.Kind == kind).Label.ToUpperInvariant();
                Fill(pages, pages.Count == 0 ? $"NOTHING FOUND IN {scope}"
                    : q.Length == 0 ? $"{what} A TO Z  ·  {pages.Count}  ·  {scope}"
                    : $"{pages.Count}{(pages.Count >= 120 ? "+" : "")} RESULTS  ·  {scope}");
            }).CallDeferred());
    }

    void RunSearchNow()
    {
        // Enter or the overlay: no waiting for the worker.
        _searchDelay = -1;
        if (Wiki is not { IsEmpty: false } wiki) return;
        string q = _search.Text.Trim();
        if (q.Length == 0 && _kind == null) return;
        ++_searchRun;
        var pages = WithThumbs(wiki, wiki.Search(q, _page.World, _kind, limit: 120).Select(h => h.Page));
        Fill(pages, $"{pages.Count} RESULTS");
    }

    /// <summary>The wiki pages of the bosses of the world in view (every world's when none is picked), in game order.</summary>
    List<WikiPage> Lords(WikiLibrary wiki) =>
        _page.Bosses().Where(b => _page.World == null || b.Game == _page.World).Select(b => wiki.Find(b.Name, b.Game)).OfType<WikiPage>().Distinct().ToList();

    /// <summary>Each page with its cached main picture, if any (rendering pages is slow: done on the search's worker).</summary>
    static List<(WikiPage Page, string? Thumb)> WithThumbs(WikiLibrary wiki, IEnumerable<WikiPage> pages) =>
        pages.Select(p => (p, wiki.Render(p).Images is { Count: > 0 } images ? wiki.ImagesOf(p)?.Cached(images[0]) : null)).ToList();

    void Fill(List<(WikiPage Page, string? Thumb)> pages, string caption)
    {
        _list.Clear();
        _results.Clear();
        _count.Text = caption;
        var thumbs = new List<(int Index, string Path)>();
        foreach (var (p, thumb) in pages)
        {
            _results.Add(p);
            string game = p.Game is { } g ? "   ·  " + CodexUi.Short(g) : "";
            int i = _list.AddItem(WikiClassifier.BaseTitle(p.Title) + game);
            _list.SetItemIcon(i, Blank);
            if (p.Kind != WikiKind.Other) _list.SetItemTooltip(i, KindName(p.Kind));
            if (p == _shown) _list.Select(i);
            if (thumb != null) thumbs.Add((i, thumb));
        }
        LoadThumbs(_searchRun, thumbs);
    }

    static ImageTexture? _blank;

    /// <summary>An empty square so every row lines up, with or without a picture.</summary>
    static ImageTexture Blank => _blank ??= ImageTexture.CreateFromImage(Image.CreateEmpty(ThumbSize, ThumbSize, false, Image.Format.Rgba8));

    /// <summary>Small pictures for the result rows, from this PC's cache only (nothing is downloaded for a list).</summary>
    void LoadThumbs(int run, List<(int Index, string Path)> thumbs)
    {
        var todo = new List<(int Index, string Path)>();
        foreach (var (i, path) in thumbs)
            if (_thumbs.TryGetValue(path, out var tex)) { if (tex != null) _list.SetItemIcon(i, tex); }
            else todo.Add((i, path));
        if (todo.Count == 0) return;
        // Godot Images created on pool threads could crash the launcher natively: the Images are made here, on the main
        // thread, and only filled off it (file read, decode, fit into the square), so a list's thumbnails no longer take
        // 2 ms each of one frame. The textures are made back here.
        var blanks = todo.Select(_ => (Picture: new Image(), Square: new Image())).ToList();
        Task.Run(() => todo.Select((t, k) => (t.Index, t.Path, Thumb: ReadOrNull(t.Path) is { } bytes ? ThumbInto(bytes, blanks[k].Picture, blanks[k].Square) : null)).ToList())
            .ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully) return;
            // The textures a few a frame (Shell.SpreadWork), not the whole list's in one.
            foreach (var (i, path, img) in t.Result)
                Shell.SpreadWork.Post(() =>
                {
                    if (!IsInstanceValid(this)) return;
                    var tex = img == null ? null : ImageTexture.CreateFromImage(img);
                    _thumbs[path] = tex;
                    if (run == _searchRun && tex != null && i < _list.ItemCount) _list.SetItemIcon(i, tex);
                });
        });
    }

    static byte[]? ReadOrNull(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>A thumbnail made in <paramref name="square"/> from <paramref name="bytes"/> decoded into <paramref name="img"/> (both made on the main thread; any thread).</summary>
    static Image? ThumbInto(byte[] bytes, Image img, Image square)
    {
        if (!CodexUi.DecodeInto(bytes, img)) return null;
        // Fit inside a square and centre it, so tall and wide pictures sit alike.
        float scale = (float)ThumbSize / Math.Max(img.GetWidth(), img.GetHeight());
        img.Resize(Math.Max(1, (int)(img.GetWidth() * scale)), Math.Max(1, (int)(img.GetHeight() * scale)), Image.Interpolation.Bilinear);
        img.Convert(Image.Format.Rgba8);
        square.SetData(ThumbSize, ThumbSize, false, Image.Format.Rgba8, new byte[ThumbSize * ThumbSize * 4]);
        square.BlitRect(img, new Rect2I(0, 0, img.GetWidth(), img.GetHeight()), new Vector2I((ThumbSize - img.GetWidth()) / 2, (ThumbSize - img.GetHeight()) / 2));
        return square;
    }

    static string KindName(WikiKind k) => k switch
    {
        WikiKind.Npc => "NPC",
        WikiKind.Location => "Place",
        _ => k.ToString(),
    };

    // ---- Reading

    void Clear()
    {
        _modelRun++;
        foreach (var c in _content.GetChildren()) c.QueueFree();
        _scroll.ScrollVertical = 0;
    }

    void GoBack()
    {
        if (_back.Count == 0) return;
        if (_shown != null) _forward.Add(_shown);
        var page = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        ShowPage(page, remember: false);
    }

    void GoForward()
    {
        if (_forward.Count == 0) return;
        if (_shown != null) _back.Add(_shown);
        var page = _forward[^1];
        _forward.RemoveAt(_forward.Count - 1);
        ShowPage(page, remember: false);
    }

    void GoHome()
    {
        if (_shown != null) _back.Add(_shown);
        _forward.Clear();
        _shown = null;
        ShowHome();
    }

    /// <summary>The bar over every page: back, forward, home, where the page belongs, and its web link.</summary>
    Control NavBar(WikiPage? page)
    {
        var bar = Ui.HBox(6);
        var back = CodexUi.SmallButton("‹", GoBack);
        back.Disabled = _back.Count == 0;
        back.TooltipText = "Back (Alt+Left)";
        bar.AddChild(back);
        var forward = CodexUi.SmallButton("›", GoForward);
        forward.Disabled = _forward.Count == 0;
        forward.TooltipText = "Forward (Alt+Right)";
        bar.AddChild(forward);
        var home = CodexUi.SmallButton("Wiki home", GoHome);
        home.Disabled = page == null;
        bar.AddChild(home);
        if (page != null)
        {
            var where = new List<string>();
            if (page.Game is { } g) where.Add(WorldStyle.For(g).Title);
            if (page.Kind != WikiKind.Other) where.Add(KindName(page.Kind).ToUpperInvariant());
            bar.AddChild(Ui.Margin(Ui.Label(string.Join("  ·  ", where), "Caption"), 10, 0, 0, 0));
            bar.AddChild(Ui.Spacer());
            if (Wiki?.SourceOf(page) is { } source)
                bar.AddChild(CodexUi.SmallButton("Open on the web ↗", () => OS.ShellOpen(source.UrlOf(page.Title))));
        }
        return bar;
    }

    void ShowPage(WikiPage page, bool remember)
    {
        if (Wiki is not { } wiki) return;
        if (remember && _shown != null && _shown != page)
        {
            _back.Add(_shown);
            _forward.Clear();
        }
        _shown = page;
        _recent.Remove(page);
        _recent.Insert(0, page);
        if (_recent.Count > 30) _recent.RemoveAt(_recent.Count - 1);
        Clear();
        var doc = wiki.Render(page);

        _content.AddChild(NavBar(page));
        var title = CodexUi.Wrapped(WikiClassifier.BaseTitle(page.Title), "TitleLabel");
        title.AddThemeFontSizeOverride("font_size", 34);
        _content.AddChild(title);
        _content.AddChild(Ui.Rule(600, jewel: true));

        var body = CodexUi.Rich();

        AddModelStage(page);

        // What an enemy drops and how often (the games' own params), with each item's icon, under its model.
        if (page.Game is { } dropGame && page.Kind is not (WikiKind.Weapon or WikiKind.Armor or WikiKind.Ring or WikiKind.Item
                or WikiKind.Spell or WikiKind.Location or WikiKind.Covenant or WikiKind.Mechanic or WikiKind.Lore))
            EnemyDropsView.Add(_content, dropGame, WikiClassifier.BaseTitle(page.Title), _page.Data?.GameText ?? [],
                name => _page.FollowLink("page:" + name, dropGame));

        // Contents: the page's sections, one click away.
        if (doc.Sections.Count >= 3)
        {
            var toc = new HFlowContainer();
            toc.AddThemeConstantOverride("h_separation", 4);
            toc.AddThemeConstantOverride("v_separation", 4);
            toc.AddChild(Ui.Margin(Ui.Label("ON THIS PAGE", "Caption"), 0, 6, 8, 0));
            foreach (var section in doc.Sections.Distinct().Take(18))
            {
                var link = CodexUi.LinkButton(section, () => JumpTo(body, section));
                toc.AddChild(link);
            }
            _content.AddChild(toc);
        }

        // The main picture beside the infobox; the page's other pictures in a strip under the text.
        if (doc.Images.Count > 0 || doc.Infobox.Count > 0)
        {
            var top = Ui.HBox(18);
            if (doc.Images.Count > 0)
            {
                var frame = new PanelContainer { ThemeTypeVariation = "RaisedPanel", SizeFlagsVertical = SizeFlags.ShrinkBegin };
                var pic = CodexUi.Picture(new Vector2(280, 280));
                frame.AddChild(pic);
                top.AddChild(frame);
                _page.LoadWikiImage(page, doc.Images[0], pic, () => frame.Visible = false);
            }
            if (doc.Infobox.Count > 0)
            {
                var box = new PanelContainer { ThemeTypeVariation = "RaisedPanel", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkBegin };
                var grid = new GridContainer { Columns = 2 };
                grid.AddThemeConstantOverride("h_separation", 18);
                grid.AddThemeConstantOverride("v_separation", 6);
                foreach (var (label, value) in doc.Infobox.Take(24))
                {
                    var l = Ui.Label(label.ToUpperInvariant(), "Caption");
                    l.VerticalAlignment = VerticalAlignment.Top;
                    l.CustomMinimumSize = new Vector2(120, 0);
                    grid.AddChild(l);
                    var v = CodexUi.Rich(16);
                    v.Text = value;
                    v.MetaClicked += meta => _page.FollowLink(meta.AsString(), page.Game);
                    grid.AddChild(v);
                }
                box.AddChild(Ui.Margin(grid, 14, 10, 14, 10));
                top.AddChild(box);
            }
            _content.AddChild(top);
        }

        body.Text = doc.Bbcode.Length > 0 ? doc.Bbcode : "[i]This page has no text of its own.[/i]";
        body.MetaClicked += meta => _page.FollowLink(meta.AsString(), page.Game);
        _content.AddChild(body);

        if (doc.Images.Count > 1)
        {
            _content.AddChild(Ui.Label("PICTURES", "Caption"));
            var strip = new HFlowContainer();
            strip.AddThemeConstantOverride("h_separation", 10);
            strip.AddThemeConstantOverride("v_separation", 10);
            foreach (var file in doc.Images.Skip(1).Take(16))
            {
                var thumb = CodexUi.Picture(new Vector2(170, 130));
                thumb.TooltipText = file;
                strip.AddChild(thumb);
                _page.LoadWikiImage(page, file, thumb, () => thumb.QueueFree());
            }
            _content.AddChild(strip);
        }

        _content.AddChild(new HSeparator());
        var credit = CodexUi.Rich(13);
        credit.AddThemeColorOverride("default_color", LauncherTheme.TextDim);
        credit.Text = wiki.CreditOf(page);
        credit.MetaClicked += meta => _page.FollowLink(meta.AsString(), page.Game);
        _content.AddChild(credit);

        // Keep the list in step with the page shown.
        int row = _results.IndexOf(page);
        if (row >= 0 && !_list.IsSelected(row)) _list.Select(row);
    }

    // Bumped by every page shown (and every clear): a model still loading for an older page drops its result.
    int _modelRun;
    // The page's showcase band and its share of the reading pane's height (items take less than creatures).
    Control? _hero;
    float _heroShare;

    /// <summary>
    /// The page's 3D model in a showcase band under the title, as the Bosses page shows lords (lords themselves with
    /// their pose, view_yaw and effects): an item on a studio turntable, an enemy caught mid-attack, an NPC at rest or
    /// in their own gear. The band takes its room at once, so nothing jumps when the model arrives; the model fades in,
    /// with a "Summoning…" placeholder only if it takes over 200 ms. A page whose model the game data lacks folds the
    /// band away. Once shown, the list's next and previous pages' models load in the background.
    /// </summary>
    void AddModelStage(WikiPage page)
    {
        int run = ++_modelRun;
        _hero = null;
        ModelLoading = false;
        if (_page.Data is not { } data || Render.CodexModelAssets.Of(page, data.GameText, data.Wiki) is not { } source) return;
        ModelLoading = true;
        _heroShare = source is Render.CodexModelSource.Item ? 0.42f : 0.56f;
        var frame = new PanelContainer { ThemeTypeVariation = "RaisedPanel", ClipContents = true };
        frame.AddChild(Render.StageBackdrop.Create());
        var stage = new CharacterView { Showcase = true, Studio = source is Render.CodexModelSource.Item };
        frame.AddChild(stage);
        _content.AddChild(frame);
        _hero = frame;
        FitHero();
        stage.ShowPending();
        LoadModel(source, stage, frame, () => run == _modelRun && IsInstanceValid(stage) && stage.IsInsideTree(), () => PreloadNeighbours(page));
    }

    /// <summary>Sizes the showcase band to the reading pane: generous, but leaving the article's start in view.</summary>
    void FitHero()
    {
        if (_hero == null || !IsInstanceValid(_hero) || _hero.IsQueuedForDeletion()) return;
        float min = _heroShare < 0.5f ? 300 : 360;
        _hero.CustomMinimumSize = new Vector2(0, Mathf.Clamp(_scroll.Size.Y * _heroShare, min, 640));
    }

    /// <summary>Loads the models of the pages before and after this one in the list, so stepping through it shows them at once.</summary>
    void PreloadNeighbours(WikiPage page)
    {
        int at = _results.IndexOf(page);
        if (at < 0 || _page.Data is not { } data) return;
        foreach (int i in new[] { at + 1, at - 1 })
            if (i >= 0 && i < _results.Count && Render.CodexModelAssets.Of(_results[i], data.GameText, data.Wiki) is { } next)
                Render.CodexModelAssets.Preload(next);
    }

    async void LoadModel(Render.CodexModelSource source, CharacterView stage, Control frame, Func<bool> current, Action shown)
    {
        try
        {
            // A moment's wait first: arrowing down the list only loads the page it stops on (and lets the band lay out).
            await stage.ToSignal(stage.GetTree().CreateTimer(0.12), SceneTreeTimer.SignalName.Timeout);
            if (!current()) return;
            bool ok = false;
            switch (source)
            {
                case Render.CodexModelSource.Boss boss:
                    ok = await BossesPage.ShowModel(stage, boss.Game, boss.Entry, current, mannequin: false);
                    break;
                case Render.CodexModelSource.Item item:
                {
                    // Its own game's model; the DS3 counterpart only where that is missing. Sized against a greatsword.
                    if (await Render.CodexModelAssets.LoadAsync(item) is not Render.CodexModelAssets.ItemModel model || !current()) break;
                    var part = item.Entry.Category == ItemCategory.Weapon ? Render.CodexModelAssets.Upright(model.Part) : model.Part;
                    stage.ShowItem(part, Render.CodexModelAssets.Caption(model, hint: false), item.Entry.Category == ItemCategory.Weapon && part != model.Part ? 0 : 0.35f, Render.CodexModelAssets.FrameAs(item.Entry.Category, part));
                    ok = true;
                    break;
                }
                case Render.CodexModelSource.Creature creature:
                {
                    if (await Render.CodexModelAssets.LoadAsync(creature) is not DSCollection.Launcher.Model.Models.BossModel model || !current()) break;
                    // As on the Bosses page: height, unless the body is mostly length (a dog, a drake).
                    float span = Math.Max(model.Size.X, model.Size.Z);
                    string size = model.Size.Y >= span * 0.5f ? $"{model.Size.Y:0.#} m tall" : $"{span:0.#} m long";
                    // A body much deeper than wide (a rat, a leech, a lying cat) starts in a 3/4 view, its length across
                    // the stage, unless its pose names a view of its own.
                    float yaw = Render.CodexModelAssets.ViewYaw(creature.Entry);
                    if (yaw == 0 && model.Size.Z > model.Size.X * 1.5f) yaw = 55f * MathF.PI / 180f;
                    stage.ShowItem(model.Part, size, yaw);
                    ok = true;
                    break;
                }
                case Render.CodexModelSource.Human human:
                {
                    if (await Render.CodexModelAssets.LoadAsync(human) is not DSCollection.Launcher.Model.Models.AssembledCharacter { Parts.Count: > 0 } figure || !current()) break;
                    stage.ShowFigures(figure, $"{human.Name}, in their own gear");
                    ok = true;
                    break;
                }
                case Render.CodexModelSource.ArmorSet set:
                {
                    if (await Render.CodexModelAssets.LoadAsync(set) is not DSCollection.Launcher.Model.Models.AssembledCharacter { Parts.Count: > 0 } worn || !current()) break;
                    stage.ShowFigures(worn, $"{set.Name}, worn ({string.Join(", ", set.Pieces.Select(p => p.Name))})");
                    ok = true;
                    break;
                }
            }
            if (!current()) return;
            if (ok && source is Render.CodexModelSource.Creature or Render.CodexModelSource.Human
                && Render.CodexModelAssets.Phantoms.Find(source.Name, source.Game) is { } phantom)
                AddPhantomToggle(stage, frame, phantom);
            if (ok) shown();
            else Fold(frame);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Codex model for {source.Name}: {ex.Message}");
            if (current()) Fold(frame);
        }
        finally
        {
            if (current()) ModelLoading = false;
        }
    }

    /// <summary>
    /// A character met in game as a phantom (data/codex/phantoms.tsv) glows as one, with a "Phantom glow" button on the
    /// stage (mouse or pad) to see the plain model; the choice is kept for every page (CodexViewPrefs).
    /// </summary>
    static void AddPhantomToggle(CharacterView stage, Control frame, DSCollection.Launcher.Model.Models.CodexPhantom phantom)
    {
        static Color Of(DSCollection.Launcher.Model.Models.Rgb c) => new(c.R / 255f, c.G / 255f, c.B / 255f);
        void Apply() => stage.SetPhantomGlow(Of(phantom.Rim), Of(phantom.Tint), CodexViewPrefs.PhantomGlow);
        Apply();
        var layer = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        var button = new Button
        {
            ToggleMode = true,
            ButtonPressed = CodexViewPrefs.PhantomGlow,
            Text = $"Phantom glow ({phantom.Kind})",
            TooltipText = "Draw this character as the phantom they are in game, or as the plain model",
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            FocusMode = Control.FocusModeEnum.All,
            Position = new Vector2(14, 12),
        };
        button.Toggled += on => { CodexViewPrefs.PhantomGlow = on; Apply(); };
        layer.AddChild(button);
        frame.AddChild(layer);
    }

    /// <summary>The page shown is still loading its model (the screenshot sheets wait for it before shooting).</summary>
    internal bool ModelLoading { get; private set; }

    /// <summary>Folds away the band of a page whose model the game data lacks, instead of leaving an empty stage.</summary>
    void Fold(Control frame)
    {
        if (_hero == frame) _hero = null;
        var t = frame.CreateTween().SetParallel().SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.InOut);
        t.TweenProperty(frame, "modulate:a", 0f, 0.2f);
        t.TweenProperty(frame, "custom_minimum_size:y", 0f, 0.3f);
        t.Chain().TweenCallback(PerfProbe.Deferred("WikiView:664", () => frame.Visible = false));
    }

    /// <summary>Scrolls the pane to a section heading in the page body.</summary>
    void JumpTo(RichTextLabel body, string section)
    {
        string text = body.GetParsedText();
        int at = -1;
        for (int from = 0; from < text.Length;)
        {
            int i = text.IndexOf(section, from, StringComparison.Ordinal);
            if (i < 0) break;
            if (i == 0 || text[i - 1] == '\n') { at = i; break; }
            from = i + 1;
        }
        if (at < 0) return;
        int line = body.GetCharacterLine(at);
        float y = body.GlobalPosition.Y - _content.GlobalPosition.Y + body.GetLineOffset(line);
        _scroll.ScrollVertical = Math.Max(0, (int)y - 8);
    }

    void ShowHome()
    {
        Clear();
        _content.AddChild(NavBar(null));
        var title = CodexUi.Wrapped("The wikis of all three games", "TitleLabel");
        title.AddThemeFontSizeOverride("font_size", 34);
        _content.AddChild(title);
        _content.AddChild(Ui.Rule(600, jewel: true));
        _content.AddChild(CodexUi.Wrapped("Type anything on the left: a boss, an NPC, an item, a place. Typos are fine, and \"ds2\" or \"ds3\" in the search picks the game. " +
                                          "Pick a category to browse it A to Z. Press / to search from anywhere, Alt+Left to go back.", "ItalicLabel"));
        if (Wiki is not { } wiki) return;

        if (_recent.Count > 0)
        {
            _content.AddChild(Ui.Label("READ LATELY", "Caption"));
            var flow = new HFlowContainer();
            flow.AddThemeConstantOverride("h_separation", 6);
            flow.AddThemeConstantOverride("v_separation", 6);
            foreach (var p in _recent.Take(12)) flow.AddChild(CodexUi.SmallButton(WikiClassifier.BaseTitle(p.Title), () => ShowPage(p, remember: true)));
            _content.AddChild(flow);
        }

        // The lords of the world in view, as picture cards.
        var bosses = Lords(wiki);
        if (bosses.Count == 0) return;
        _content.AddChild(Ui.Label(_page.World is { } g ? $"LORDS OF {WorldStyle.For(g).Title}" : "LORDS OF ALL THREE WORLDS", "Caption"));
        var grid = new HFlowContainer();
        grid.AddThemeConstantOverride("h_separation", 10);
        grid.AddThemeConstantOverride("v_separation", 10);
        var cards = new List<(WikiPage Page, Button Card)>();
        foreach (var p in bosses)
        {
            var card = new Button
            {
                Text = WikiClassifier.BaseTitle(p.Title), ThemeTypeVariation = "SlotButton", CustomMinimumSize = new Vector2(176, 150),
                ExpandIcon = true, IconAlignment = HorizontalAlignment.Center, VerticalIconAlignment = VerticalAlignment.Top,
                ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, TooltipText = WikiClassifier.BaseTitle(p.Title),
                MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.None,
            };
            card.AddThemeFontOverride("font", LauncherTheme.Serif);
            card.AddThemeFontSizeOverride("font_size", 15);
            card.Pressed += () => ShowPage(p, remember: true);
            grid.AddChild(card);
            cards.Add((p, card));
        }
        _content.AddChild(grid);
        // Each card's picture: the pages are rendered on a worker to find it (rendering them here took 45 ms of the frame
        // that opened the Codex), then loaded as before. Cards gone by then (another page shown) are skipped.
        Task.Run(() => cards.Select(c => wiki.Render(c.Page).Images is { Count: > 0 } images ? images[0] : null).ToList())
            .ContinueWith(t => Callable.From(() =>
            {
                if (!t.IsCompletedSuccessfully) return;
                for (int i = 0; i < cards.Count; i++)
                {
                    var (p, card) = cards[i];
                    if (t.Result[i] is not { } file || !IsInstanceValid(card)) continue;
                    _page.LoadWikiTexture(p, file, tex => { if (tex != null && IsInstanceValid(card)) card.Icon = tex; });
                }
            }).CallDeferred());
    }

    void ShowMissing(string title)
    {
        Clear();
        _content.AddChild(NavBar(null));
        _content.AddChild(CodexUi.Wrapped(title, "TitleLabel"));
        _content.AddChild(CodexUi.Wrapped(Wiki is { IsEmpty: false }
            ? "This page is not in the downloaded wiki. Try searching, or update the wiki."
            : "Download the wiki to read this page.", "ItalicLabel"));
        if (Wiki is { IsEmpty: true }) ShowWelcome(append: true);
    }

    ProgressBar? _bar;
    Label? _progress;

    void ShowWelcome(bool append = false)
    {
        if (!append) Clear();
        _content.AddChild(Ui.Label("THE WIKIS", "Caption"));
        _content.AddChild(CodexUi.Wrapped(
            "The Codex keeps a copy of the Dark Souls Wiki (all three games) and the Dark Souls II Wiki on this PC, " +
            "so it works offline and in the in-game overlay. Their text is shared under Creative Commons " +
            "Attribution-ShareAlike licenses; every page shows where it came from, who wrote it and its license. " +
            "Pictures come along too, kept on this PC only: they are FromSoftware's art, not under the text license, so they are never shared. " +
            "Fextralife is not included: its pages are not openly licensed.", "BodyLabel"));
        _content.AddChild(CodexUi.Wrapped(
            "The first download takes about an hour at a polite one request per second, and resumes if stopped. " +
            "Later updates only fetch pages that changed.", "ItalicLabel"));
        var row = Ui.HBox(12);
        var go = new Button { Text = _import == null ? "Download the wikis" : "Downloading…", ThemeTypeVariation = "PrimaryButton", Disabled = _import != null };
        go.Pressed += StartImport;
        row.AddChild(go);
        if (_import != null) row.AddChild(CodexUi.SmallButton("Stop", () => _import?.Cancel()));
        _content.AddChild(row);
        _bar = new ProgressBar { CustomMinimumSize = new Vector2(0, 6), ShowPercentage = false, Visible = _import != null };
        _content.AddChild(_bar);
        _progress = Ui.Label("", "DimLabel");
        _content.AddChild(_progress);
    }

    void StartImport()
    {
        if (_import != null) return;
        _import = new CancellationTokenSource();
        var token = _import.Token;
        _update.Visible = false;
        if (Wiki is { IsEmpty: true }) ShowWelcome();
        void Report(WikiSource s, WikiImportProgress p) => PerfProbe.Deferred("WikiView:779", () =>
        {
            string text = $"{s.Name}: {p.Phase}" + (p.Total > 0 ? $" {p.Done:N0} of {p.Total:N0}" : "");
            if (_progress != null && IsInstanceValid(_progress)) _progress.Text = text;
            if (_bar != null && IsInstanceValid(_bar)) { _bar.Visible = true; _bar.MaxValue = Math.Max(1, p.Total); _bar.Value = p.Done; }
            _status.Text = text;
        }).CallDeferred();

        Task.Run(async () =>
        {
            using var http = MediaWikiClient.CreateHttp();
            foreach (var source in WikiSource.Defaults)
            {
                var client = new MediaWikiClient(http, source);
                await WikiImporter.ImportAsync(source, client, WikiStore.For(source), new InlineProgress(p => Report(source, p)), ct: token, images: WikiImageScope.Main);
            }
        }, token).ContinueWith(t => PerfProbe.Deferred("WikiView:795", () =>
        {
            _import = null;
            string outcome = t.IsCanceled || t.Exception?.GetBaseException() is OperationCanceledException ? "Stopped. Download again to carry on."
                : t.IsFaulted ? $"Download failed: {t.Exception?.GetBaseException().Message}" : "Wiki downloaded.";
            _status.Text = outcome;
            _page.ReloadWiki(() => { if (Wiki is { IsEmpty: true }) { ShowWelcome(); if (_progress != null) _progress.Text = outcome; } });
        }).CallDeferred());
    }

    /// <summary>Reports on the import's own thread (Progress&lt;T&gt; would post to a context the pool thread lacks); Report moves it to the main thread.</summary>
    sealed class InlineProgress(Action<WikiImportProgress> report) : IProgress<WikiImportProgress>
    {
        public void Report(WikiImportProgress value) => report(value);
    }
}
