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
            Task.Run(() => WithThumbs(wiki, lords)).ContinueWith(t => Callable.From(() =>
            {
                if (run == _searchRun && t.IsCompletedSuccessfully) Fill(t.Result, "LORDS  ·  OR TYPE TO SEARCH");
            }).CallDeferred());
            return;
        }
        Task.Run(() => WithThumbs(wiki, wiki.Search(q, world, kind, limit: q.Length == 0 ? 500 : 120).Select(h => h.Page)))
            .ContinueWith(t => Callable.From(() =>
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
        Task.Run(() => todo.Select(t => (t.Index, t.Path, Image: Thumb(t.Path))).ToList()).ContinueWith(t => Callable.From(() =>
        {
            if (!t.IsCompletedSuccessfully) return;
            foreach (var (i, path, img) in t.Result)
            {
                var tex = img == null ? null : ImageTexture.CreateFromImage(img);
                _thumbs[path] = tex;
                if (run == _searchRun && tex != null && i < _list.ItemCount) _list.SetItemIcon(i, tex);
            }
        }).CallDeferred());
    }

    static Image? Thumb(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            var img = CodexUi.Decode(bytes);
            if (img == null) return null;
            // Fit inside a square and centre it, so tall and wide pictures sit alike.
            float scale = (float)ThumbSize / Math.Max(img.GetWidth(), img.GetHeight());
            img.Resize(Math.Max(1, (int)(img.GetWidth() * scale)), Math.Max(1, (int)(img.GetHeight() * scale)), Image.Interpolation.Bilinear);
            img.Convert(Image.Format.Rgba8);
            var square = Image.CreateEmpty(ThumbSize, ThumbSize, false, Image.Format.Rgba8);
            square.BlitRect(img, new Rect2I(0, 0, img.GetWidth(), img.GetHeight()), new Vector2I((ThumbSize - img.GetWidth()) / 2, (ThumbSize - img.GetHeight()) / 2));
            return square;
        }
        catch (IOException) { return null; }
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

        AddModelStage(page);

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

    /// <summary>
    /// The page's 3D model on a stage like the Bosses page's (drag to turn, size in the caption): an item, an enemy
    /// caught mid-attack, an NPC at rest or in their own gear. Loaded in the background; the stage stays hidden until
    /// a model arrives, so a page without one shows no empty box.
    /// </summary>
    void AddModelStage(WikiPage page)
    {
        int run = ++_modelRun;
        if (_page.Data is not { } data || Render.CodexModelAssets.Of(page, data.GameText) is not { } source) return;
        var frame = new PanelContainer { ThemeTypeVariation = "RaisedPanel", CustomMinimumSize = new Vector2(0, 440), Visible = false };
        var stage = new CharacterView();
        frame.AddChild(stage);
        _content.AddChild(frame);
        LoadModel(source, stage, frame, () => run == _modelRun && IsInstanceValid(stage) && stage.IsInsideTree());
    }

    static async void LoadModel(Render.CodexModelSource source, CharacterView stage, Control frame, Func<bool> current)
    {
        try
        {
            switch (source)
            {
                case Render.CodexModelSource.Item item:
                {
                    // Its own game's model; the DS3 counterpart only where that is missing.
                    var part = await Render.CodexModelAssets.OwnItemAsync(item.Entry);
                    bool own = part != null || item.Game == DSCollection.Core.Model.Game.Ds3;
                    part ??= await Render.CodexModelAssets.ItemAsync(item.Entry);
                    if (!current() || part == null) return;
                    frame.Visible = true;
                    if (!await Laid(stage, current)) return;
                    var size = Render.CodexModelAssets.SizeOf(part);
                    float length = Math.Max(size.X, Math.Max(size.Y, size.Z));
                    string body = own ? "" : "  ·  drawn as its Dark Souls III counterpart";
                    stage.ShowItem(part, $"{length:0.##} m{body}  ·  drag to turn");
                    break;
                }
                case Render.CodexModelSource.Creature creature:
                {
                    var model = await Render.CodexModelAssets.CreatureAsync(creature.Entry);
                    if (!current() || model == null) return;
                    frame.Visible = true;
                    if (!await Laid(stage, current)) return;
                    // As on the Bosses page: height, unless the body is mostly length (a dog, a drake).
                    float span = Math.Max(model.Size.X, model.Size.Z);
                    string size = model.Size.Y >= span * 0.5f ? $"{model.Size.Y:0.#} m tall" : $"{span:0.#} m long";
                    stage.ShowItem(model.Part, $"{size}  ·  drag to turn");
                    break;
                }
                case Render.CodexModelSource.Human human:
                {
                    var figure = await Render.CodexModelAssets.HumanAsync(human.Entry, human.Name);
                    if (!current() || figure == null || figure.Parts.Count == 0) return;
                    frame.Visible = true;
                    if (!await Laid(stage, current)) return;
                    stage.ShowFigures(figure, $"{human.Name}, in their own gear  ·  drag to turn");
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Codex model for {source.Name}: {ex.Message}");
        }
    }

    /// <summary>Waits a frame for a stage just shown to get its size (the framing reads it); false when the page moved on.</summary>
    static async Task<bool> Laid(CharacterView stage, Func<bool> current)
    {
        await stage.ToSignal(stage.GetTree(), SceneTree.SignalName.ProcessFrame);
        return current();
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
            if (wiki.Render(p).Images is { Count: > 0 } images)
                _page.LoadWikiTexture(p, images[0], tex => { if (tex != null && IsInstanceValid(card)) card.Icon = tex; });
        }
        _content.AddChild(grid);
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
        void Report(WikiSource s, WikiImportProgress p) => Callable.From(() =>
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
        }, token).ContinueWith(t => Callable.From(() =>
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
