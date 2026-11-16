using DSCollection.Core.Common;

namespace DSCollection.Core.Tests.Data;

/// <summary>
/// DS2's developer and NPC-only armour rows are no player items (2026-11-16): the balance-test rows ("Balance adjustment
/// armor: head"), the nameless "UNKNOWN", the naked body ("1001 [Body] - chest"), work-in-progress model rows named by their
/// model id ("3060 [Demon Armor: Captain] Arms", "3081 (Making) ...") and the NPC-only copies ("Hunter's Hat (NPC
/// exclusive)"). Bonfire's DS2 → DS3 port leaves them out (Ds2ArmorParams.DevOrNpcRow); the Collection's copies of its tables
/// must not list them either.
/// </summary>
public class Ds2DevRowsTests
{
    static bool DevOrNpc(string name) => name.StartsWith("Balance adjustment", StringComparison.OrdinalIgnoreCase)
        || name.Trim().Equals("UNKNOWN", StringComparison.OrdinalIgnoreCase) || (name.Length > 0 && char.IsDigit(name[0]))
        || name.Contains("NPC exclusive", StringComparison.OrdinalIgnoreCase);

    [Theory]
    [InlineData("data/ref/ds2-armor-rows.tsv", 3)]
    [InlineData("data/planner/gear.tsv", 1)]
    public void No_developer_or_NPC_only_DS2_armour_is_listed(string relative, int nameColumn)
    {
        var path = RepoPaths.FindUp(relative, RepoPaths.Kind.File);
        Assert.NotNull(path);
        var bad = File.ReadLines(path!)
            .Where(l => l.Length > 0 && l[0] != '#')
            .Select(l => l.Split('\t'))
            // the planner lists every game's gear: only its DS2 → DS3 rows (120M) are Bonfire's DS2 armour
            .Where(c => c.Length > nameColumn && (nameColumn == 3 || c[0].StartsWith("120", StringComparison.Ordinal)))
            .Where(c => DevOrNpc(c[nameColumn]))
            .Select(c => string.Join(" ", c.Take(nameColumn + 1)))
            .ToList();
        Assert.True(bad.Count == 0, $"{relative} lists {bad.Count} DS2 developer/NPC rows: {string.Join(" | ", bad.Take(5))}");
    }
}
