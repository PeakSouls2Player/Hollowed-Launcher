using System.Runtime.CompilerServices;
using DSCollection.Core.Games.Ds2;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// The Codex's and the Inventory's DS2 item models: the live pack's params first, data/codex/ds2-item-models.tsv (vanilla DS2)
/// after. 2026-11-18: ported DS2 items (DS1 and DS3 gear) were missing from the tsv and fell back to a DS3 name match.
/// </summary>
public class Ds2ItemModelsTests
{
    static string Repo([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
    static string Tsv => Path.Combine(Repo(), "data", "codex", "ds2-item-models.tsv");
    static string Defs => Path.Combine(Repo(), "data", "ref", "paramdefs", "DS2S");

    [Fact]
    public void Params_come_first_and_the_tsv_fills_in_what_they_lack()
    {
        string tsv = Path.Combine(Path.GetTempPath(), $"ds2-item-models-{Guid.NewGuid():N}.tsv");
        try
        {
            File.WriteAllLines(tsv, ["# comment", "category\titem_id\tmodel\tslot\tname", "weapon\t1000000\t1000\t-\tDagger",
                "armor\t24028103\t9999\tlegs\tstale", "weapon\t1\t0\t-\ttest row"]);
            var pack = new Dictionary<int, Ds2ItemModel> { [24028103] = new(4028, "legs"), [7354000] = new(6354, "-"), [5] = new(0, "-") };
            var models = new Ds2ItemModels([pack], tsv);
            Assert.Equal(new Ds2ItemModel(4028, "legs"), models.Of(24028103));   // the pack's row wins over the tsv's
            Assert.Equal(new Ds2ItemModel(6354, "-"), models.Of(7354000));      // a port only the pack has
            Assert.Equal(new Ds2ItemModel(1000, "-"), models.Of(1000000));      // vanilla, from the tsv
            Assert.Null(models.Of(1));                                          // model 0: no part
            Assert.Null(models.Of(5));
            Assert.Equal(2, models.FromParams);
        }
        finally { File.Delete(tsv); }
    }

    [Theory]
    [InlineData(14028103, "legs")]
    [InlineData(14036100, "head")]
    [InlineData(11080101, "chest")]
    [InlineData(12360102, "hands")]
    public void Armour_slot_is_the_rows_last_digit(int row, string slot) => Assert.Equal(slot, Ds2ItemModel.SlotOfArmorRow(row));

    [Fact]
    public void Without_regulations_the_tsv_alone_still_gives_vanilla_models()
    {
        var models = Ds2ItemModels.Read([Path.Combine(Path.GetTempPath(), "no-such-regulation.bnd")], Defs, Tsv);
        Assert.Equal(0, models.FromParams);
        Assert.Equal(new Ds2ItemModel(1000, "-"), models.Of(1000000));      // Dagger
        Assert.Equal(new Ds2ItemModel(1080, "chest"), models.Of(21080101)); // Brigand Armor
        Assert.Null(models.Of(24028103));
    }

    [Theory]
    [InlineData(24028103, 4028, "legs")]   // Eastern Leggings (DS1)
    [InlineData(24036100, 4036, "head")]   // Wanderer Hood (DS1)
    [InlineData(7354000, 6354, "-")]       // Dragon Greatsword (DS1): not the 7354 its id carries
    [InlineData(18507000, 8107, "shield")] // Greatshield of Artorias (DS1): a shield, though not numbered as DS2's are
    [InlineData(9145000, 7945, "-")]       // Storyteller's Staff (DS3, GearPort)
    [InlineData(1000000, 1000, "-")]       // Dagger (vanilla)
    [InlineData(11290000, 1290, "shield")] // Loyce Shield (vanilla): sd_1290, not the sword's wp_1290
    public void The_live_pack_gives_ported_items_their_own_models(int item, int model, string slot)
    {
        string reg = Ds2ParamTables.DefaultRegulations[0];
        if (!File.Exists(reg)) return;  // the Collection's DS2 pack is not on this machine
        var models = Ds2ItemModels.Read([reg], Defs, Tsv);
        Assert.True(models.FromParams > 1000, $"{models.FromParams} items from the pack");
        Assert.Equal(new Ds2ItemModel(model, slot), models.Of(item));
    }
}
