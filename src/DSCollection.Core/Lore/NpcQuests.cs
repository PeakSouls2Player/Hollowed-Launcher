using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DSCollection.Core.Common;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Core.Wiki;

namespace DSCollection.Core.Lore;

/// <summary>An NPC from data/npcs/npcs.tsv.</summary>
public sealed record Npc(Game Game, string Name, string? FirstMet, string? WatchOut, string WikiTitle)
{
    public string Key => $"{GameNames.Arg(Game)}/{Name}";
}

/// <summary>One step of a questline, as BBCode from the wiki. <paramref name="Key"/> stays the same while the
/// step's text does, so ticks survive re-imports that do not touch it.</summary>
public sealed record QuestStep(string Key, string Bbcode, IReadOnlyList<string> Bosses);

/// <summary>
/// The NPC questline tracker: who to follow in each game (data/npcs/npcs.tsv), their steps from the imported wiki's
/// questline section, and which steps the player has ticked (npc-quests.json beside the launcher's settings).
/// </summary>
public sealed partial class NpcQuests
{
    public IReadOnlyList<Npc> Npcs { get; }
    readonly string _progressPath;
    readonly Dictionary<string, HashSet<string>> _done;

    public NpcQuests(IReadOnlyList<Npc> npcs, string progressPath)
    {
        Npcs = npcs;
        _progressPath = progressPath;
        _done = File.Exists(progressPath)
            ? JsonSerializer.Deserialize<Dictionary<string, HashSet<string>>>(File.ReadAllText(progressPath)) ?? []
            : [];
    }

    public static string DefaultProgressPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSCollection", "npc-quests.json");

    public static NpcQuests Load(string? npcsTsv = null, string? progressPath = null) =>
        new(ReadNpcs(npcsTsv ?? RepoPaths.FindUp(Path.Combine("data", "npcs", "npcs.tsv"), RepoPaths.Kind.File)), progressPath ?? DefaultProgressPath);

    public static List<Npc> ReadNpcs(string? path)
    {
        if (path == null || !File.Exists(path)) return [];
        var list = new List<Npc>();
        string[]? header = null;
        foreach (var line in File.ReadLines(path))
        {
            if (line.StartsWith('#') || line.Length == 0) continue;
            var f = line.Split('\t');
            if (header == null) { header = f; continue; }
            string Col(string name) => Array.IndexOf(header, name) is var i and >= 0 && i < f.Length ? f[i].Trim() : "";
            if (GameNames.Parse(Col("game")) is not { } game || Col("npc").Length == 0) continue;
            string? Opt(string name) => Col(name) is { Length: > 0 } v ? v : null;
            list.Add(new Npc(game, Col("npc"), Opt("first_met"), Opt("watch_out"), Opt("wiki") ?? Col("npc")));
        }
        return list;
    }

    public bool IsDone(Npc npc, QuestStep step) => _done.TryGetValue(npc.Key, out var s) && s.Contains(step.Key);

    public int DoneCount(Npc npc, IEnumerable<QuestStep> steps) => steps.Count(s => IsDone(npc, s));

    public void SetDone(Npc npc, QuestStep step, bool done)
    {
        if (!_done.TryGetValue(npc.Key, out var set)) _done[npc.Key] = set = [];
        if (done) set.Add(step.Key);
        else set.Remove(step.Key);
        Directory.CreateDirectory(Path.GetDirectoryName(_progressPath)!);
        File.WriteAllText(_progressPath, JsonSerializer.Serialize(_done, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>
    /// The NPC's steps: each list item or paragraph of the first section titled like a questline ("Quest",
    /// "Questline", "Walkthrough", "Events", "Story"). Empty when the wiki has not been imported or has no such section.
    /// <paramref name="bossNames"/> lets a step note which bosses it mentions, for the felled-boss hint.
    /// </summary>
    public static List<QuestStep> StepsFrom(WikiPage? page, IEnumerable<string>? bossNames = null)
    {
        if (page == null) return [];
        string? section = Section(page.Wikitext, QuestHeading());
        if (section == null) return [];
        var bosses = bossNames?.ToList() ?? [];
        var steps = new List<QuestStep>();
        foreach (var raw in Wikitext.Render(section).Bbcode.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("[font_size=")) continue;
            if (line.StartsWith("•  ") || line.StartsWith("–  ")) line = line[3..];
            string plain = Wikitext.PlainText(line);
            if (plain.Length < 8) continue;
            var mentions = bosses.Where(b => plain.Contains(b.Split(',')[0], StringComparison.OrdinalIgnoreCase)).ToList();
            steps.Add(new QuestStep(Hash(plain), line, mentions));
        }
        return steps;
    }

    /// <summary>The wikitext under the first heading matching <paramref name="heading"/>, up to the next heading of
    /// the same or a higher level.</summary>
    public static string? Section(string wikitext, Regex heading)
    {
        var lines = wikitext.Replace("\r", "").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var m = HeadingLine().Match(lines[i]);
            if (!m.Success || !heading.IsMatch(m.Groups[2].Value)) continue;
            int level = m.Groups[1].Value.Length;
            var body = new StringBuilder();
            for (int j = i + 1; j < lines.Length; j++)
            {
                var n = HeadingLine().Match(lines[j]);
                if (n.Success && n.Groups[1].Value.Length <= level) break;
                body.Append(lines[j]).Append('\n');
            }
            return body.ToString();
        }
        return null;
    }

    static string Hash(string text) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text)))[..12];

    [GeneratedRegex(@"^(={2,6})\s*(.+?)\s*\1\s*$")]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"quest|walkthrough|events|story|progression|storyline", RegexOptions.IgnoreCase)]
    private static partial Regex QuestHeading();
}
