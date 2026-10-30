using DSCollection.Core.Lore;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Core.Wiki;

namespace DSCollection.Cli;

/// <summary>dsc wiki ...: copies the openly licensed wikis for the launcher's Codex and reads them back.</summary>
public static class WikiCommands
{
    public const string Usage = """
          dsc wiki import [--source fandom|ds2wikigg|all] [--dump file.xml[.gz]] [--max-pages N] [--images none|main|all] [--root DIR]
          dsc wiki status [--root DIR]
          dsc wiki search <words> [--game dsr|ds2|ds3] [--root DIR]
          dsc wiki show <title> [--game dsr|ds2|ds3] [--root DIR]
          dsc wiki sources <item> [--game dsr|ds2|ds3] [--root DIR]
          dsc lore <dsr item.msgbnd.dcx> <ds2 menu\text\english> <ds3 item_dlc2.msgbnd.dcx> [<words>] [--pictures [--download]]

        dsc wiki import copies a wiki's article text into %LocalAppData%\DSCollection\wiki for the Codex page:
        the whole wiki the first time (about an hour for the Dark Souls Wiki at one request a second), then only pages
        that changed. Stop it any time; the next run carries on. --dump reads a MediaWiki XML export instead of the
        API. Only openly licensed wikis are offered; each page keeps its credit and license. --images: each page's main
        picture (default), every picture, or none; pictures stay on this PC (they are FromSoftware's, not CC BY-SA).
        dsc wiki sources lists where to get an item in each game (or one game): places, drops, merchants, trades.
        dsc lore --pictures counts the Lore entries and bosses with a wiki picture; --download fetches the missing ones.
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        string? root = null, dump = null, sourceArg = null;
        var images = WikiImageScope.Main;
        int? maxPages = null;
        Game? game = null;
        var words = new List<string>();
        for (int i = 2; i < args.Length; i++)
        {
            string a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");
            switch (a)
            {
                case "--root": root = Next(); break;
                case "--dump": dump = Next(); break;
                case "--source": sourceArg = Next(); break;
                case "--max-pages": maxPages = int.Parse(Next()); break;
                case "--images": images = Enum.Parse<WikiImageScope>(Next(), ignoreCase: true); break;
                case "--game": game = GameNames.Parse(Next()) ?? throw new ArgumentException("unknown game (use dsr, ds2 or ds3)"); break;
                default:
                    if (a.StartsWith("--")) throw new ArgumentException($"unknown option {a}");
                    words.Add(a);
                    break;
            }
        }
        string verb = args.Length > 1 ? args[1] : "";
        switch (verb)
        {
            case "import":
            {
                var sources = sourceArg is null or "all" ? WikiSource.Defaults
                    : [WikiSource.ById(sourceArg) ?? throw new ArgumentException($"unknown source '{sourceArg}' ({string.Join(", ", WikiSource.Defaults.Select(s => s.Id))})")];
                if (dump != null && sources.Count != 1) throw new ArgumentException("--dump needs --source to say which wiki it is");
                using var cts = new CancellationTokenSource();
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
                foreach (var source in sources)
                {
                    var store = WikiStore.For(source, root);
                    output.WriteLine($"{source.Name} ({source.License}) -> {store.Folder}");
                    var progress = new Progress<WikiImportProgress>(p =>
                        output.WriteLine(p.Total > 0 ? $"  {p.Phase}: {p.Done}/{p.Total}" : $"  {p.Phase}{(p.Done > 0 ? $": {p.Done}" : "")}"));
                    try
                    {
                        var info = dump != null
                            ? WikiImporter.ImportDump(source, dump, store, progress)
                            : await WikiImporter.ImportAsync(source, new MediaWikiClient(MediaWikiClient.CreateHttp(), source), store, progress, maxPages, cts.Token, images);
                        output.WriteLine($"  {info.Pages} pages, {info.Redirects} redirects{(info.Complete ? "" : " (trial run, not the whole wiki)")}");
                    }
                    catch (OperationCanceledException)
                    {
                        output.WriteLine("  stopped; run the same command again to carry on.");
                        return 1;
                    }
                }
                return 0;
            }
            case "status":
            {
                foreach (var source in WikiSource.Defaults)
                {
                    var info = WikiStore.For(source, root).LoadInfo();
                    output.WriteLine(info == null
                        ? $"{source.Name}: not imported"
                        : $"{source.Name}: {info.Pages} pages, {info.Redirects} redirects, {info.RetrievedUtc:yyyy-MM-dd HH:mm} UTC via {info.Method}{(info.Complete ? "" : " (partial)")}; {info.License}");
                }
                return 0;
            }
            case "search":
            {
                var lib = WikiLibrary.Load(root);
                foreach (var hit in lib.Search(string.Join(' ', words), game, limit: 25))
                    output.WriteLine($"{hit.Page.Title}  [{(hit.Page.Game is { } g ? GameNames.Short(g) : "all")}, {hit.Page.Kind}]{(hit.Snippet.Length > 0 ? "\n    " + hit.Snippet : "")}");
                return 0;
            }
            case "show":
            {
                var lib = WikiLibrary.Load(root);
                var page = lib.Find(string.Join(' ', words), game) ?? lib.Search(string.Join(' ', words), game, limit: 1).FirstOrDefault()?.Page;
                if (page == null)
                {
                    error.WriteLine("no such page");
                    return 1;
                }
                var doc = lib.Render(page);
                output.WriteLine(page.Title);
                foreach (var (label, value) in doc.Infobox) output.WriteLine($"  {label}: {Wikitext.PlainText(value)}");
                output.WriteLine();
                output.WriteLine(Wikitext.PlainText(doc.Bbcode));
                output.WriteLine();
                output.WriteLine(Wikitext.PlainText(lib.CreditOf(page)));
                return 0;
            }
            case "sources":
            {
                var lib = WikiLibrary.Load(root);
                var sources = new ItemSources(lib);
                string name = string.Join(' ', words);
                var games = game is { } one ? [one] : Enum.GetValues<Game>();
                var found = sources.Across(games.Select(g => (name, g)));
                if (found.Count == 0)
                {
                    error.WriteLine("no wiki page lists where to get that");
                    return 1;
                }
                foreach (var s in found)
                {
                    output.WriteLine($"{GameNames.Short(s.Game)}: {s.Page.Title}  [{string.Join(", ", s.Kinds.Select(ItemSources.KindLabel))}]");
                    foreach (var e in s.Entries)
                        output.WriteLine($"  - ({string.Join(", ", e.Kinds.Select(ItemSources.KindLabel))}) {Wikitext.PlainText(e.Bbcode).Replace("\n", "\n    ")}");
                    foreach (var l in s.ListedBy)
                        output.WriteLine($"  * {ItemSources.KindLabel(l.Kind)}: {l.Name}{(l.Detail.Length > 0 ? $" ({l.Detail})" : "")}");
                    output.WriteLine($"  {Wikitext.PlainText(s.Credit)}");
                }
                return 0;
            }
            default:
                error.WriteLine(Usage);
                return 1;
        }
    }

    public static int RunLore(string[] args, TextWriter output)
    {
        bool pictures = args.Contains("--pictures"), download = args.Contains("--download");
        args = args.Where(a => a is not ("--pictures" or "--download")).ToArray();
        if (args.Length < 4)
        {
            output.WriteLine(Usage);
            return 1;
        }
        var entries = GameText.ReadDsr(args[1]).Concat(GameText.ReadDs2(args[2])).Concat(GameText.ReadDs3(args[3])).ToList();
        var codex = new LoreCodex(entries, [], []);
        foreach (var g in Enum.GetValues<Game>())
            output.WriteLine($"{GameNames.Short(g)}: {entries.Count(e => e.Game == g)} descriptions");
        if (args.Length > 4)
            foreach (var e in codex.Search(string.Join(' ', args[4..])).Take(10))
            {
                output.WriteLine($"\n{e.Name}  [{GameNames.Short(e.Game)} {e.Category} {e.Id}]");
                output.WriteLine(e.Text);
                var also = codex.Counterparts(e).Select(o => GameNames.Short(o.Game)).Distinct().ToList();
                if (also.Count > 0) output.WriteLine($"  also in {string.Join(", ", also)}");
            }
        if (pictures) Pictures(entries, download, output).GetAwaiter().GetResult();
        return 0;
    }

    /// <summary>Boss names from data/bosses/*.tsv (the launcher's boss lists).</summary>
    static IEnumerable<(string Name, Game Game)> BossNames()
    {
        foreach (var (game, file) in new[] { (Game.Dsr, "dsr.tsv"), (Game.Ds2, "ds2.tsv"), (Game.Ds3, "ds3.tsv") })
        {
            string? path = null;
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null && path == null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "data", "bosses", file))) path = Path.Combine(dir.FullName, "data", "bosses", file);
            if (path == null) continue;
            var lines = File.ReadAllLines(path);
            int name = Array.IndexOf(lines[0].Split('\t'), "name");
            foreach (var line in lines.Skip(1))
                if (line.Split('\t') is var f && name >= 0 && name < f.Length && f[name].Length > 0)
                    yield return (f[name], game);
        }
    }

    /// <summary>How many Lore entries and bosses have a wiki picture, per game; optionally downloads the missing ones.</summary>
    static async Task Pictures(List<LoreEntry> entries, bool download, TextWriter output)
    {
        var wiki = WikiLibrary.Load();
        if (wiki.IsEmpty)
        {
            output.WriteLine("No wiki imported yet (dsc wiki import).");
            return;
        }
        var names = entries.Select(e => (e.Name, e.Game))
            .Concat(BossNames()).Distinct().ToList();
        var found = new List<(WikiPage Page, string File)>();
        foreach (var g in Enum.GetValues<Game>())
        {
            var mine = names.Where(n => n.Game == g).ToList();
            var missing = new List<string>();
            foreach (var (name, game) in mine)
                if (wiki.PictureOf(name, game) is { } p) found.Add(p);
                else missing.Add(name);
            output.WriteLine($"{GameNames.Short(g)}: {mine.Count - missing.Count} of {mine.Count} have a wiki picture");
            foreach (var m in missing.Take(25)) output.WriteLine($"  none: {m}");
            if (missing.Count > 25) output.WriteLine($"  … and {missing.Count - 25} more");
        }
        int cached = found.Count(f => wiki.ImagesOf(f.Page)?.Cached(f.File) != null);
        output.WriteLine($"{cached} of {found.Count} pictures are cached on this PC");
        if (!download) return;
        using var http = MediaWikiClient.CreateHttp();
        foreach (var bySource in found.GroupBy(f => f.Page.SourceId))
        {
            var page = bySource.First().Page;
            if (wiki.ImagesOf(page) is not { } cache || wiki.SourceOf(page) is not { } source) continue;
            int saved = await cache.DownloadAsync(new MediaWikiClient(http, source), bySource.Select(f => f.File));
            output.WriteLine($"{source.Name}: downloaded {saved} pictures");
        }
    }
}
