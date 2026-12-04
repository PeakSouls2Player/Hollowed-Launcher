using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Core.Lore;

/// <summary>One item's text as the game's menu shows it.</summary>
/// <param name="Id">The lowest id that carries this text (the plain, unupgraded item).</param>
/// <param name="Ids">Every id that shows this text: upgrade levels, infusions and other variants.</param>
/// <param name="Effect">The short effect line ("Boosts maximum equipment load"), when the game has one.</param>
/// <param name="Text">The long description: the item's lore.</param>
public sealed record LoreEntry(Game Game, ItemCategory Category, int Id, string Name, string? Effect, string Text, IReadOnlyList<int> Ids)
{
    /// <summary>A boss soul ("Soul of Sister Friede", "Lord Soul"), whose text is its boss's lore.</summary>
    public bool IsBossSoul => Category == ItemCategory.Goods
        && (Name.StartsWith("Soul of ", StringComparison.Ordinal) || Name.EndsWith(" Soul", StringComparison.Ordinal))
        // "Soul of a Proud Knight" and the like are plain soul items.
        && !Name.StartsWith("Soul of a ", StringComparison.Ordinal) && !Name.StartsWith("Soul of an ", StringComparison.Ordinal)
        && !Name.Contains("Fading Soul", StringComparison.Ordinal);
}

/// <summary>
/// Reads item names and descriptions from each game's own text files (FMG), from the player's install or unpacked
/// data. These texts are FromSoftware's: the launcher reads them at run time and never ships or copies them.
/// </summary>
public static class GameText
{
    /// <summary>
    /// DSR: msg\ENGLISH\item.msgbnd.dcx. Ids 10-29 are the original texts and 100-120 the Remastered/DLC
    /// update, which wins where both have an entry.
    /// </summary>
    public static List<LoreEntry> ReadDsr(string itemMsgbnd)
    {
        var fmgs = ReadBinder(itemMsgbnd);
        var names = new Dictionary<ItemCategory, Dictionary<int, string>>();
        var effects = new Dictionary<ItemCategory, Dictionary<int, string>>();
        var lore = new Dictionary<ItemCategory, Dictionary<int, string>>();
        // Original first, then the update on top.
        foreach (var id in fmgs.Keys.OrderBy(k => k >= 100 ? 1 : 0).ThenBy(k => k))
        {
            var (kind, cat) = DsrFmg(id);
            if (kind == null) continue;
            var target = kind switch { "name" => names, "effect" => effects, _ => lore };
            Merge(target, cat, fmgs[id], overwrite: true);
        }
        return Build(Game.Dsr, names, effects, lore);
    }

    static (string? Kind, ItemCategory Cat) DsrFmg(int id) => id switch
    {
        10 or 111 => ("name", ItemCategory.Goods), 11 or 115 => ("name", ItemCategory.Weapon), 12 or 117 => ("name", ItemCategory.Armor),
        13 or 113 => ("name", ItemCategory.Ring), 14 or 118 => ("name", ItemCategory.Spell),
        20 or 110 => ("effect", ItemCategory.Goods), 23 or 112 => ("effect", ItemCategory.Ring), 28 => ("effect", ItemCategory.Spell),
        24 or 100 => ("lore", ItemCategory.Goods), 25 or 106 => ("lore", ItemCategory.Weapon), 26 or 108 => ("lore", ItemCategory.Armor),
        27 or 109 => ("lore", ItemCategory.Ring), 29 or 105 => ("lore", ItemCategory.Spell),
        _ => (null, default),
    };

    /// <summary>DS3: msg\engus\item_dlc2.msgbnd.dcx (holds base game, Ashes of Ariandel and The Ringed City texts).</summary>
    public static List<LoreEntry> ReadDs3(string itemMsgbnd)
    {
        var fmgs = ReadBinder(itemMsgbnd);
        var names = new Dictionary<ItemCategory, Dictionary<int, string>>();
        var effects = new Dictionary<ItemCategory, Dictionary<int, string>>();
        var lore = new Dictionary<ItemCategory, Dictionary<int, string>>();
        foreach (var (id, fmg) in fmgs.OrderBy(kv => kv.Key))
        {
            // DLC1 names sit at 210-214 (base + 200) and its texts at 217-226 (base + 197); DLC2 at +240 and +237.
            int baseId = id switch { >= 250 and <= 256 => id - 240, >= 257 => id - 237, >= 210 and <= 216 => id - 200, >= 217 => id - 197, _ => id };
            var (kind, cat) = baseId switch
            {
                10 => ("name", ItemCategory.Goods), 11 => ("name", ItemCategory.Weapon), 12 => ("name", ItemCategory.Armor),
                13 => ("name", ItemCategory.Ring), 14 => ("name", ItemCategory.Spell),
                20 => ("effect", ItemCategory.Goods), 23 => ("effect", ItemCategory.Ring), 28 => ("effect", ItemCategory.Spell),
                24 => ("lore", ItemCategory.Goods), 25 => ("lore", ItemCategory.Weapon), 26 => ("lore", ItemCategory.Armor),
                27 => ("lore", ItemCategory.Ring), 29 => ("lore", ItemCategory.Spell),
                _ => ((string?)null, default(ItemCategory)),
            };
            if (kind == null) continue;
            Merge(kind switch { "name" => names, "effect" => effects, _ => lore }, cat, fmg, overwrite: false);
        }
        return Build(Game.Ds3, names, effects, lore);
    }

    /// <summary>DS2 SotFS: menu\text\english\ itemname.fmg, detailedexplanation.fmg (lore), simpleexplanation.fmg.</summary>
    public static List<LoreEntry> ReadDs2(string englishTextDir) =>
        ReadDs2(f => File.Exists(Path.Combine(englishTextDir, f)) ? FMG.Read(Path.Combine(englishTextDir, f)) : null, englishTextDir);

    /// <summary>
    /// DS2 SotFS from the player's own install: the same files packed in GameDataEbl (Game\GameDataEbl.bhd/.bdt), read
    /// in place and never copied. A Steam install has no unpacked menu\text, so this is what a player's PC uses.
    /// </summary>
    public static List<LoreEntry> ReadDs2Install(string gameDir)
    {
        var archive = Difficulty.Ds2GameArchive.OpenGameData(gameDir) ?? throw new FileNotFoundException("GameDataEbl not found", gameDir);
        return ReadDs2(f => archive.Read("/menu/text/english/" + f) is { } bytes ? FMG.Read(bytes) : null, gameDir);
    }

    static List<LoreEntry> ReadDs2(Func<string, FMG?> Load, string where)
    {
        var nameFmg = Load("itemname.fmg") ?? throw new FileNotFoundException("itemname.fmg not found", where);
        var names = new Dictionary<ItemCategory, Dictionary<int, string>>();
        var effects = new Dictionary<ItemCategory, Dictionary<int, string>>();
        var lore = new Dictionary<ItemCategory, Dictionary<int, string>>();
        void Split(FMG? fmg, Dictionary<ItemCategory, Dictionary<int, string>> into)
        {
            if (fmg == null) return;
            foreach (var e in fmg.Entries)
                if (Ds2Category(e.ID) is { } cat && Usable(e.Text))
                    Bucket(into, cat).TryAdd(e.ID, e.Text.Trim());
        }
        Split(nameFmg, names);
        Split(Load("simpleexplanation.fmg"), effects);
        Split(Load("detailedexplanation.fmg"), lore);
        return Build(Game.Ds2, names, effects, lore);
    }

    /// <summary>DS2 ItemParam id ranges: weapons and shields below 20M, armor 20-30M, spells 31-39M, rings 40-49M,
    /// goods 50-69M. Higher ids are internal duplicates.</summary>
    public static ItemCategory? Ds2Category(int id) => id switch
    {
        < 1_000_000 => null,
        < 20_000_000 => ItemCategory.Weapon,
        < 31_000_000 => ItemCategory.Armor,
        < 40_000_000 => ItemCategory.Spell,
        < 50_000_000 => ItemCategory.Ring,
        < 70_000_000 => ItemCategory.Goods,
        _ => null,
    };

    static Dictionary<int, FMG> ReadBinder(string path)
    {
        IBinder binder = BND4.Is(path) ? BND4.Read(path) : BND3.Read(path);
        return binder.Files.ToDictionary(f => f.ID, f => FMG.Read(f.Bytes));
    }

    static bool Usable(string? text) => !string.IsNullOrWhiteSpace(text) && text.Trim() is var t && t != "no text" && !t.StartsWith("%null%");

    static Dictionary<int, string> Bucket(Dictionary<ItemCategory, Dictionary<int, string>> d, ItemCategory c) =>
        d.TryGetValue(c, out var b) ? b : d[c] = [];

    static void Merge(Dictionary<ItemCategory, Dictionary<int, string>> into, ItemCategory cat, FMG fmg, bool overwrite)
    {
        var bucket = Bucket(into, cat);
        foreach (var e in fmg.Entries)
            if (Usable(e.Text))
            {
                if (overwrite) bucket[e.ID] = e.Text.Trim();
                else bucket.TryAdd(e.ID, e.Text.Trim());
            }
    }

    /// <summary>
    /// One entry per distinct description: upgrade levels and infusions of a weapon share a description, so they
    /// fold into the entry of the lowest id. Items without a description (hair styles, test rows) are left out.
    /// </summary>
    static List<LoreEntry> Build(Game game,
        Dictionary<ItemCategory, Dictionary<int, string>> names,
        Dictionary<ItemCategory, Dictionary<int, string>> effects,
        Dictionary<ItemCategory, Dictionary<int, string>> lore)
    {
        var result = new List<LoreEntry>();
        foreach (var (cat, texts) in lore)
        {
            var nameOf = names.GetValueOrDefault(cat) ?? [];
            var effectOf = effects.GetValueOrDefault(cat) ?? [];
            foreach (var group in texts.Where(kv => nameOf.TryGetValue(kv.Key, out var n) && !Placeholder(n)).GroupBy(kv => (kv.Value, Family(game, cat, kv.Key))))
            {
                var ids = group.Select(kv => kv.Key).OrderBy(i => i).ToList();
                int id = ids[0];
                result.Add(new LoreEntry(game, cat, id, nameOf[id], effectOf.GetValueOrDefault(id), Tidy(group.Key.Value), ids));
            }
        }
        return result.OrderBy(e => e.Category).ThenBy(e => e.Id).ToList();
    }

    /// <summary>Same text only folds within one item family (a weapon and its infusions), never across items.</summary>
    static int Family(Game game, ItemCategory cat, int id) => cat switch
    {
        ItemCategory.Weapon when game == Game.Dsr => id / 1000,
        ItemCategory.Weapon when game == Game.Ds3 => id / 10000,
        // DS3 ring+1/+2/+3 sit next to the ring (Havel's Ring 20020..20023).
        ItemCategory.Ring when game == Game.Ds3 => id / 10,
        _ => id,
    };

    /// <summary>The games wrap lore at fixed widths; join wrapped lines back into paragraphs.</summary>
    public static string Tidy(string text)
    {
        var paragraphs = text.Replace("\r", "").Split("\n\n").Select(p => JoinLines(p.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList()));
        return string.Join("\n\n", paragraphs.Where(p => p.Length > 0));
    }

    /// <summary>Joins a paragraph's wrapped lines, but keeps "Weapon type: Great Hammer" style lines apart.</summary>
    static string JoinLines(List<string> lines)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0) sb.Append(Field(lines[i]) || Field(lines[i - 1]) ? '\n' : ' ');
            sb.Append(lines[i]);
        }
        return sb.ToString();
    }

    static bool Field(string line) => System.Text.RegularExpressions.Regex.IsMatch(line, @"^[A-Z][A-Za-z ]{1,22}: ");

    /// <summary>The bare-body rows (Head, No Travel Gear / Arms…) the armor tables carry: not items.</summary>
    static bool Placeholder(string name) => name is "Head" or "Body" or "Arms" or "Legs" || name.StartsWith("No Travel Gear", StringComparison.Ordinal);
}
