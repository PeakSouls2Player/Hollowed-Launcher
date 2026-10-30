using DSCollection.Core.Model;
using DSCollection.Core.Wiki;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Codex;

/// <summary>
/// The Wiki tab: search on the left, the page on the right with its infobox, links that open other pages, a back
/// button, and the credit line every page carries (source, contributors, license). Before the first import it offers
/// to download the wikis.
/// </summary>
public partial class WikiView : HBoxContainer
{
    static readonly (string Label, WikiKind? Kind)[] Kinds =
    [
        ("Everything", null), ("Bosses", WikiKind.Boss), ("NPCs", WikiKind.Npc), ("Locations", WikiKind.Location),
        ("Weapons", WikiKind.Weapon), ("Armor", WikiKind.Armor), ("Rings", WikiKind.Ring), ("Items", WikiKind.Item),
        ("Spells", WikiKind.Spell), ("Enemies", WikiKind.Enemy), ("Lore", WikiKind.Lore), ("Covenants", WikiKind.Covenant),
    ];

    readonly CodexPage _page;
    LineEdit _search = null!;
    ItemList _list = null!;
    OptionButton _kind = null!;
    Label _status = null!;
    Button _update = null!;
    VBoxContainer _content = null!;
    ScrollContainer _scroll = null!;
    readonly List<WikiPage> _results = [];
    readonly Stack<WikiPage> _back = new();
    WikiPage? _shown;
    double _searchDelay = -1;
    CancellationTokenSource? _import;

    public WikiView(CodexPage page) => _page = page;

    public WikiView() : this(null!) { }

    public override void _Ready()
    {
        AddThemeConstantOverride("separation", 22);
        var (col, search, list) = CodexUi.ListColumn("Search the wikis…");
        _search = search;
        _list = list;
        _kind = new OptionButton();
        foreach (var (label, _) in Kinds) _kind.AddItem(label);
        _kind.ItemSelected += _ => RunSearch();
        col.AddChild(_kind);
        col.MoveChild(_kind, 1);
        _status = Ui.Label("", "DimLabel");
        _status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _update = CodexUi.SmallButton("Update wiki", StartImport);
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

        _search.TextChanged += _ => _searchDelay = 0.25;
        _search.TextSubmitted += _ => RunSearch();
        _list.ItemSelected += i => { if (i < _results.Count) ShowPage(_results[(int)i], remember: true); };
    }

    public override void _Process(double delta)
    {
        // Search a moment after typing stops, not on every key.
        if (_searchDelay < 0) return;
        _searchDelay -= delta;
        if (_searchDelay < 0) RunSearch();
    }

    WikiLibrary? Wiki => _page.Data?.Wiki;

    public void Refresh()
    {
        if (Wiki is not { } wiki) return;
        var info = wiki.Sources;
        _status.Text = info.Count == 0 ? "No wiki downloaded yet."
            : string.Join("\n", info.Select(s => $"{s.Name}: {s.Pages:N0} pages, {s.RetrievedUtc.ToLocalTime():d MMM yyyy}{(s.Complete ? "" : " (partial)")}"));
        _update.Visible = _import == null && !wiki.IsEmpty;
        RunSearch();
        if (wiki.IsEmpty) ShowWelcome();
        else if (_shown == null) ShowHome();
    }

    public void Search(string query)
    {
        _search.Text = query;
        RunSearch();
        // From the overlay: open the best match straight away.
        if (_results.Count > 0) ShowPage(_results[0], remember: true);
    }

    public void OpenTitle(string title, Game? game)
    {
        if (Wiki?.Find(title, game ?? _page.World) is { } page) ShowPage(page, remember: true);
        else ShowMissing(title);
    }

    void RunSearch()
    {
        _searchDelay = -1;
        _list.Clear();
        _results.Clear();
        if (Wiki is not { IsEmpty: false } wiki) return;
        var kind = Kinds[Math.Max(0, _kind.Selected)].Kind;
        string q = _search.Text.Trim();
        // An empty box with "Everything" lists nothing; with a kind picked it lists that kind A to Z.
        if (q.Length == 0 && kind == null) return;
        foreach (var hit in wiki.Search(q, _page.World, kind, limit: q.Length == 0 ? 400 : 80))
        {
            _results.Add(hit.Page);
            string game = hit.Page.Game is { } g ? CodexUi.Short(g) : "—";
            int i = _list.AddItem($"{WikiClassifier.BaseTitle(hit.Page.Title)}   ·  {game}");
            if (hit.Snippet.Length > 0) _list.SetItemTooltip(i, hit.Snippet);
        }
    }

    void Clear()
    {
        foreach (var c in _content.GetChildren()) c.QueueFree();
        _scroll.ScrollVertical = 0;
    }

    void ShowPage(WikiPage page, bool remember)
    {
        if (Wiki is not { } wiki) return;
        if (remember && _shown != null && _shown != page) _back.Push(_shown);
        _shown = page;
        Clear();
        var doc = wiki.Render(page);

        var top = Ui.HBox(10);
        if (_back.Count > 0) top.AddChild(CodexUi.SmallButton("‹ Back", () => ShowPage(_back.Pop(), remember: false)));
        var where = new List<string>();
        if (page.Game is { } g) where.Add(WorldStyle.For(g).Title);
        if (page.Kind != WikiKind.Other) where.Add(page.Kind.ToString().ToUpperInvariant());
        top.AddChild(Ui.Label(string.Join("  ·  ", where), "Caption"));
        top.AddChild(Ui.Spacer());
        var source = wiki.SourceOf(page);
        if (source != null) top.AddChild(CodexUi.SmallButton("Open on the web", () => OS.ShellOpen(source.UrlOf(page.Title))));
        _content.AddChild(top);

        var title = CodexUi.Wrapped(WikiClassifier.BaseTitle(page.Title), "TitleLabel");
        title.AddThemeFontSizeOverride("font_size", 34);
        _content.AddChild(title);
        _content.AddChild(Ui.Rule(600, jewel: true));

        // The main picture beside the infobox; the page's other pictures in a strip under the text.
        var top2 = Ui.HBox(18);
        if (doc.Images.Count > 0)
        {
            var frame = new PanelContainer { ThemeTypeVariation = "RaisedPanel", CustomMinimumSize = new Vector2(300, 300), SizeFlagsVertical = SizeFlags.ShrinkBegin };
            var pic = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(300, 300) };
            frame.AddChild(pic);
            top2.AddChild(frame);
            _page.LoadWikiImage(page, doc.Images[0], pic, () => frame.Visible = false);
        }
        _content.AddChild(top2);
        if (doc.Infobox.Count > 0)
        {
            var box = new PanelContainer { ThemeTypeVariation = "RaisedPanel", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkBegin };
            var grid = new GridContainer { Columns = 2 };
            grid.AddThemeConstantOverride("h_separation", 18);
            grid.AddThemeConstantOverride("v_separation", 4);
            foreach (var (label, value) in doc.Infobox.Take(24))
            {
                var l = Ui.Label(label.ToUpperInvariant(), "Caption");
                l.VerticalAlignment = VerticalAlignment.Top;
                grid.AddChild(l);
                var v = CodexUi.Rich(16);
                v.Text = value;
                v.MetaClicked += meta => _page.FollowLink(meta.AsString(), page.Game);
                grid.AddChild(v);
            }
            box.AddChild(Ui.Margin(grid, 12, 8, 12, 8));
            top2.AddChild(box);
        }

        var body = CodexUi.Rich();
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
                var thumb = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(170, 130), TooltipText = file };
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
    }

    void ShowHome()
    {
        Clear();
        _content.AddChild(CodexUi.Wrapped("Search for anything: a boss, an NPC, an item, a place. Pick a kind to browse it A to Z.", "ItalicLabel"));
        if (Wiki is not { } wiki) return;
        // A few starting points for the world in view.
        var picks = wiki.Search("", _page.World, WikiKind.Boss, limit: 400).Select(h => h.Page).Take(24).ToList();
        if (picks.Count == 0) return;
        _content.AddChild(Ui.Label("BOSSES", "Caption"));
        var flow = new HFlowContainer();
        flow.AddThemeConstantOverride("h_separation", 8);
        flow.AddThemeConstantOverride("v_separation", 8);
        foreach (var p in picks) flow.AddChild(CodexUi.SmallButton(WikiClassifier.BaseTitle(p.Title), () => ShowPage(p, remember: true)));
        _content.AddChild(flow);
    }

    void ShowMissing(string title)
    {
        Clear();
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
