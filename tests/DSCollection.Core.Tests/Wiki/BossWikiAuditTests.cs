using System.Text;
using System.Text.RegularExpressions;
using DSCollection.Core.Model;
using DSCollection.Core.Wiki;

namespace DSCollection.Core.Tests.Wiki;

/// <summary>
/// Every boss's wiki info as the Bosses page shows it (summary and infobox), checked for wikitext the renderer left
/// behind. Runs only where the wikis have been imported (they live on the player's PC, never in the repo).
/// Writes the full listing to scratch\wikiaudit when DSC_WIKI_AUDIT is set.
/// </summary>
public sealed class BossWikiAuditTests
{
    static readonly (string Pattern, string Why)[] Leftovers =
    [
        (@"\{\{|\}\}", "template braces"), (@"\[\[|\]\]", "link brackets"), (@"\|", "pipe"), (@"\bIMG\b|\.(png|jpe?g|gif)\b", "image name"),
        (@" [,.;:!?]", "space before punctuation"), (@"\b(The|the|a|an|A|An)\s{2,}", "missing word"), (@"\S {2,}\S", "double space"),
        (@"^\s*$", "empty"), (@"\n\s*\n", "blank line"),
        (@"\b(\w[\w' ]{3,}?)\s*\([^)]*\)\s*\1\b", "duplicated link text"),
        // "5,270(Dragon Aerie and boss)": the <small> note lost its space.
        (@"[0-9A-Za-z]\((?!s\))", "no space before bracket"),
        // "Ornstein ⏎ (if killed last)": a note on a line of its own.
        (@"(^|\n)\([^)\n]*\)(\n|$)", "note on its own line"),
    ];

    static string? FindUp(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string path = Path.Combine(dir.FullName, relative);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    static IEnumerable<(Game Game, string Id, string Name)> Bosses()
    {
        foreach (var (game, file) in new[] { (Game.Dsr, "dsr.tsv"), (Game.Ds2, "ds2.tsv"), (Game.Ds3, "ds3.tsv") })
        {
            var path = FindUp(Path.Combine("data", "bosses", file));
            if (path == null) continue;
            var lines = File.ReadAllLines(path);
            var header = lines[0].Split('\t');
            int id = Array.IndexOf(header, "boss_id"), name = Array.IndexOf(header, "name");
            foreach (var line in lines.Skip(1))
            {
                var f = line.Split('\t');
                if (f.Length > Math.Max(id, name) && f[id].Length > 0) yield return (game, f[id], f[name]);
            }
        }
    }

    public static List<string> Problems(string text)
    {
        var found = new List<string>();
        foreach (var (pattern, why) in Leftovers)
            if (Regex.Match(text, pattern) is { Success: true } m)
                found.Add($"{why}: \"{Snip(text, m.Index)}\"");
        return found;
    }

    static string Snip(string text, int at) => text.Substring(Math.Max(0, at - 25), Math.Min(text.Length - Math.Max(0, at - 25), 60)).Replace("\n", "⏎");

    [Fact]
    public void RealWiki_EveryBossInfoIsClean_WhenImported()
    {
        var lib = WikiLibrary.Load();
        if (lib.IsEmpty) return;
        var report = new StringBuilder();
        var bad = new List<string>();
        var raw = new StringBuilder();
        foreach (var (game, id, name) in Bosses())
        {
            report.Append($"== {game} {id} ({name})\n");
            if (lib.FindBoss(name, game) is not { } page)
            {
                report.Append("   (no wiki page)\n");
                continue;
            }
            var doc = lib.Render(page);
            raw.Append($"===== {game} {id} {page.Title}\n{page.Wikitext}\n\n");
            report.Append($"   page: {page.Title}\n   summary: {doc.Summary}\n");
            var issues = Problems(Wikitext.PlainText(doc.Summary)).Select(p => "summary " + p).ToList();
            // The boss's own page shows the whole article: no wikitext syntax may be left in it either.
            string article = Wikitext.PlainText(doc.Bbcode);
            issues.AddRange(Problems(article).Where(p => p.StartsWith("template") || p.StartsWith("link")).Select(p => "article " + p));
            // Godot drops a [url=...] whose value holds a quote.
            foreach (var bb in doc.Infobox.Select(r => r.Value).Append(doc.Bbcode))
                if (Regex.Match(bb, @"\[url=[^\]]*['""]") is { Success: true } q) issues.Add($"quote in a link: \"{Snip(bb, q.Index)}\"");
            if (doc.Summary.Length == 0) issues.Add("summary empty");
            else if (!char.IsUpper(doc.Summary[0]) && !char.IsDigit(doc.Summary[0])) issues.Add($"summary starts mid-sentence: \"{Snip(doc.Summary, 0)}\"");
            // The Bosses page's stats come from the infobox; none means an empty panel.
            if (doc.Infobox.Count == 0) issues.Add("stats empty");
            foreach (var (label, value) in doc.Infobox)
            {
                // Raw NPC Equip parameters ("RH1", "LH2 Img") instead of one Equipment row.
                if (Regex.IsMatch(label, @"^(RH|LH)\d", RegexOptions.IgnoreCase)) issues.Add($"raw param key {label}");
                string plain = Wikitext.PlainText(value);
                report.Append($"   {label} = {plain.Replace("\n", " ⏎ ")}\n");
                if (plain.Length == 0) issues.Add($"{label} empty");
                // "Heide's Tower of Flame Scholar of the First Sin": an edition mark left as bare words after an entry.
                if (Regex.Match(plain, @"[\w\]] (Scholar of the First Sin|Crown of the (Sunken|Old Iron|Ivory) King|Ashes of Ariandel|The Ringed City|Artorias of the Abyss)(\n|$)") is { Success: true } mark)
                    issues.Add($"{label}: bare edition mark: \"{Snip(plain, mark.Index)}\"");
                // A bold name over a single value ("Smough ⏎ 2645/4094") reads as one line: "Smough: 2645/4094".
                if (Regex.Match(value, @"\[b\][^\[\n]+\[/b\]\n[^\n\[]{1,30}(\n|$)") is { Success: true } named)
                    issues.Add($"{label}: name and value on two lines: \"{Snip(value, named.Index)}\"");
                issues.AddRange(Problems(label + " " + plain).Select(p => $"{label}: {p}"));
            }
            foreach (var issue in issues) { report.Append($"   !! {issue}\n"); bad.Add($"{game} {id}: {issue}"); }
        }
        if (Environment.GetEnvironmentVariable("DSC_WIKI_AUDIT") is { Length: > 0 } outDir)
        {
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, "boss-wiki.txt"), report.ToString());
            File.WriteAllLines(Path.Combine(outDir, "boss-wiki-problems.txt"), bad);
            File.WriteAllText(Path.Combine(outDir, "boss-wiki-raw.txt"), raw.ToString());
        }
        Assert.True(bad.Count == 0, $"{bad.Count} problems:\n" + string.Join("\n", bad.Take(60)));
    }
}
