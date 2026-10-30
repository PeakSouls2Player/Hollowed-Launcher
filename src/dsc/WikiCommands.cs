using DSCollection.Core.Lore;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Core.Wiki;

namespace DSCollection.Cli;

/// <summary>dsc wiki ...: copies the openly licensed wikis for the launcher's Codex and reads them back.</summary>
public static class WikiCommands
{
    public const string Usage = """
          dsc wiki import [--source fandom|ds2wikigg|all] [--dump file.xml[.gz]] [--max-pages N] [--root DIR]
          dsc wiki status [--root DIR]
          dsc wiki search <words> [--game dsr|ds2|ds3] [--root DIR]
          dsc wiki show <title> [--game dsr|ds2|ds3] [--root DIR]
          dsc lore <dsr item.msgbnd.dcx> <ds2 menu\text\english> <ds3 item_dlc2.msgbnd.dcx> [<words>]

        dsc wiki import copies a wiki's article text into %LocalAppData%\DSCollection\wiki for the Codex page:
        the whole wiki the first time (about an hour for the Dark Souls Wiki at one request a second), then only pages
        that changed. Stop it any time; the next run carries on. --dump reads a MediaWiki XML export instead of the
        API. Only openly licensed wikis are offered (text only; each page keeps its credit and license).
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        string? root = null, dump = null, sourceArg = null;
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
                            : await WikiImporter.ImportAsync(source, new MediaWikiClient(MediaWikiClient.CreateHttp(), source), store, progress, maxPages, cts.Token);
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
            default:
                error.WriteLine(Usage);
                return 1;
        }
    }

    public static int RunLore(string[] args, TextWriter output)
    {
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
        return 0;
    }
}
