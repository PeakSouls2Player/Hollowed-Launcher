using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using Xunit;

namespace DSCollection.Core.Tests.Writers;

// run 22 (2026-11-15): the DS3 writer wrote durability 1 for every weapon / armour piece it added when its caller passed no
// table (the launcher's save write), and DS3 drew its "about to break" crack over each of them. The writers now read the
// Collection's params by default (Ds3ParamTables / Ds2ParamTables). These tests skip when the Collection's builds are absent.

public sealed class Ds3ParamTablesFactAttribute : FactAttribute
{
    public Ds3ParamTablesFactAttribute()
    {
        if (!File.Exists(Ds3ParamTables.DefaultRegulations[0])) Skip = "the Collection's DS3 build (BonfireCollection\\data\\ds3-build\\Data0.bdt) is not present";
    }
}

public sealed class Ds2ParamTablesFactAttribute : FactAttribute
{
    public Ds2ParamTablesFactAttribute()
    {
        if (!File.Exists(Ds2ParamTables.DefaultRegulations[0])) Skip = "the Collection's DS2 pack (Ds2Collection\\pack\\title\\enc_regulation.bnd.dcx) is not present";
    }
}

public class ParamTablesTests
{
    [Ds3ParamTablesFact]
    public void Ds3_default_table_has_full_durability_for_vanilla_and_ported_rows()
    {
        var t = Ds3ParamTables.Default;
        Assert.NotNull(t);
        // vanilla Dagger, Bandit's Knife (DS2 port, Bonfire), Ghost Blade (DS1 port, GearPort), Warlock Mask (DS2 armour port)
        foreach (int row in new[] { 1000000, 40010000, 60000000, 120207000 })
        {
            Assert.True(t!.Durability.TryGetValue(row, out int d), $"row {row} has no durability");
            Assert.True(d > 1, $"row {row} durability {d}");
        }
        Assert.True(t!.SortIds.Count > 1000);
    }

    [Fact]
    public void Ds3_writer_options_use_the_default_tables_unless_told_not_to()
    {
        Assert.True(new Ds3WriterOptions().UseDefaultParamTables);
        Assert.Null(Ds3ParamTables.Load(null, null));
        Assert.Null(Ds3ParamTables.Load(Path.Combine(Path.GetTempPath(), "no-such-Data0.bdt"), Path.GetTempPath()));
    }

    [Ds2ParamTablesFact]
    public void Ds2_default_table_has_full_durability_for_weapons_armour_and_rings()
    {
        var t = Ds2ParamTables.Default;
        if (t == null)
        {
            string? defs = null;
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && defs == null; d = d.Parent)
                if (Directory.Exists(Path.Combine(d.FullName, "data", "ref", "paramdefs", "DS2S"))) defs = Path.Combine(d.FullName, "data", "ref", "paramdefs", "DS2S");
            Ds2ParamTables.Load(Ds2ParamTables.DefaultRegulations[0], defs ?? Path.Combine(Directory.GetCurrentDirectory(), "data", "ref", "paramdefs", "DS2S"), out var why);
            Assert.Fail($"no DS2 table: {why}");
        }
        Assert.True(t!.Durability.Count > 1000, $"{t.Durability.Count} rows");
        // Dagger (ItemParam 1000000): the weapon's own durability, not the writer's old placeholder 30
        Assert.True(t.Durability.TryGetValue(1000000, out float dagger) && dagger > 0 && dagger != 30f, $"Dagger durability {dagger}");
        Assert.Contains(t.Durability.Keys, id => id is >= 20_000_000 and < 30_000_000);  // armour
        Assert.Contains(t.Durability.Keys, id => id is >= 40_000_000 and < 50_000_000);  // rings
        Assert.True(new Ds2WriterOptions().UseDefaultParamTables);
    }
}
