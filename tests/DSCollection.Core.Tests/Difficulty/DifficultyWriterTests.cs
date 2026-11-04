using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Core.Tests.Difficulty;

public class DifficultyWriterTests
{
    [Theory]
    [InlineData(1.0, 1)]
    [InlineData(1.2, 2)]
    [InlineData(1.8, 5)]
    [InlineData(2.7, 8)]
    public void Dsr_row_tiers_follow_the_kiln_curve(double hp, int tier) => Assert.Equal(tier, AreaScalingRules.RowTier(hp, 2.7));

    [Fact]
    public void Factors_are_harder_only()
    {
        Assert.Equal(1, AreaScalingRules.Factor(2.7, 5, 5));
        Assert.Equal(1, AreaScalingRules.Factor(2.7, 6, 3));
        Assert.Equal(2.7, AreaScalingRules.Factor(2.7, 1, 8), 6);
        Assert.Equal(1, AreaScalingRules.Factor(1.0, 1, 8)); // a field the Kiln does not raise stays as it is
    }

    [Fact]
    public void Place_names_compare_without_the_and_punctuation()
    {
        Assert.Equal(DifficultyWriter.Normalize("Duke's Archives"), DifficultyWriter.Normalize("The Duke's Archives"));
        Assert.Equal("high wall of lothric", DifficultyWriter.Normalize("  High Wall of Lothric "));
    }

    [Fact]
    public void Banner_line_is_stripped_back_to_the_name()
    {
        Assert.Equal("Undead Burg", DifficultyWriter.StripBanner("Undead Burg\nDIFFICULTY LEVEL II ZONE"));
        Assert.Equal("Undead Burg", DifficultyWriter.StripBanner("Undead Burg\n<font color=\"#9CCB7A\">DIFFICULTY LEVEL II ZONE</font>"));
        Assert.Equal("Undead Burg", DifficultyWriter.StripBanner("Undead Burg"));
    }

    // ---------------------------------------------------------------- on copies of the installed files (data/saves/gamefiles, gitignored)

    sealed class Sandbox : IDisposable
    {
        public string Dir { get; } = Directory.CreateTempSubdirectory("dsc-difficulty-").FullName;
        public string Ledger => Path.Combine(Dir, "ledger");
        public string Copy(string source) { string p = Path.Combine(Dir, Path.GetFileName(source)); File.Copy(source, p); return p; }
        public void Dispose() { try { Directory.Delete(Dir, true); } catch (IOException) { } }
    }

    static DifficultyWriter Writer(Sandbox box) =>
        new(box.Ledger, TierTable.Load(), DataDir("data/ref/paramdefs"));

    static string DataDir(string rel)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, rel))) return Path.Combine(d.FullName, rel);
        throw new DirectoryNotFoundException(rel);
    }

    static (PARAM Param, byte[] Bytes, IBinder Bnd) SpEffect(Game game, string path)
    {
        IBinder bnd = game == Game.Ds3 ? SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(path) : BND3.Read(path);
        var f = bnd.Files.First(x => DifficultyWriter.EntryName(x.Name) == "SpEffectParam.param");
        var p = PARAM.Read(f.Bytes);
        p.ApplyParamdef(PARAMDEF.XmlDeserialize(Path.Combine(DataDir("data/ref/paramdefs"), game == Game.Ds3 ? "DS3/SpEffectParam.xml" : "DS1R/SpEffect.xml")));
        return (p, f.Bytes, bnd);
    }

    static Dictionary<string, string> PlaceNames(Game game, string path)
    {
        IBinder bnd = game == Game.Ds3 ? BND4.Read(path) : BND3.Read(path);
        var d = new Dictionary<string, string>();
        foreach (var f in bnd.Files)
        {
            string n = DifficultyWriter.EntryName(f.Name);
            if (!(n.StartsWith("地名") || n.Contains("Place_name", StringComparison.OrdinalIgnoreCase))) continue;
            foreach (var e in FMG.Read(f.Bytes).Entries) if (e.Text != null) d[$"{n}:{e.ID}"] = e.Text;
        }
        return d;
    }

    static float Hp(PARAM p, int row) => (float)p.Rows.First(r => r.ID == row)["maxHpRate"]!.Value;

    [RealSaveFact("gamefiles/dsr/GameParam.parambnd.dcx")]
    public void Dsr_hard_raises_area_rows_and_off_puts_every_byte_back() =>
        RoundTrip(Game.Dsr, "gamefiles/dsr/GameParam.parambnd.dcx", "gamefiles/dsr/item.msgbnd.dcx", "Undead Burg");

    [RealSaveFact("gamefiles/ds3/Data0.bdt")]
    public void Ds3_hard_raises_area_rows_and_off_puts_every_byte_back() =>
        RoundTrip(Game.Ds3, "gamefiles/ds3/Data0.bdt", "gamefiles/ds3/item_dlc2.msgbnd.dcx", "High Wall of Lothric");

    static void RoundTrip(Game game, string paramRel, string msgRel, string area)
    {
        using var box = new Sandbox();
        string gp = box.Copy(RealSaveFactAttribute.PathOf(paramRel)!);
        string mb = box.Copy(RealSaveFactAttribute.PathOf(msgRel)!);
        var files = new DifficultyFiles(gp, mb);
        var rules = AreaScalingRules.For(game)!;
        var (before, beforeBytes, beforeBnd) = SpEffect(game, gp);
        var namesBefore = PlaceNames(game, mb);
        var writer = Writer(box);

        // Hard at tier 10: every area row ends up near the Kiln's HP raised by two more tiers.
        writer.Apply(game, files, new DifficultyRequest(DifficultyPreset.Hard, 10, Online: false));
        var (hard, _, hardBnd) = SpEffect(game, gp);
        double kiln = Hp(before, rules.KilnRow), top = Math.Pow(kiln, 9 / 7.0);
        foreach (int row in rules.AreaRows)
        {
            Assert.True(Hp(hard, row) >= Hp(before, row), $"row {row} was lowered");
            Assert.InRange(Hp(hard, row), top * 0.85, top * 1.15);
        }
        // Rows and files the writer does not manage are untouched.
        foreach (var r in before.Rows.Where(r => !rules.AreaRows.Contains(r.ID)))
            Assert.Equal(r.Cells.Select(c => c.Value), hard.Rows.First(h => h.ID == r.ID).Cells.Select(c => c.Value));
        foreach (var f in beforeBnd.Files.Where(f => DifficultyWriter.EntryName(f.Name) != "SpEffectParam.param"))
            Assert.Equal(f.Bytes, hardBnd.Files.First(h => h.Name == f.Name).Bytes);
        var namesHard = PlaceNames(game, mb);
        Assert.Contains(namesHard.Values, t => t == $"{area}\nDIFFICULTY LEVEL 10 ZONE");
        Assert.True(File.Exists(gp + DifficultyWriter.BackupSuffix));

        // Again: nothing to write, and nothing is scaled twice.
        var again = writer.Apply(game, files, new DifficultyRequest(DifficultyPreset.Hard, 10, Online: false));
        Assert.All(again, l => Assert.Contains("already in place", l));

        // A reinstall puts the stock file back over the scaled one: its values become the originals, not scaled twice.
        File.Copy(RealSaveFactAttribute.PathOf(paramRel)!, gp, overwrite: true);
        writer.Apply(game, files, new DifficultyRequest(DifficultyPreset.Hard, 10, Online: false));
        Assert.Equal(Hp(hard, rules.KilnRow), Hp(SpEffect(game, gp).Param, rules.KilnRow));

        // Online uses the areas' own tiers: no row raised, banners show each area's own tier.
        writer.Apply(game, files, new DifficultyRequest(DifficultyPreset.Hard, 10, Online: true));
        Assert.Equal(beforeBytes, SpEffect(game, gp).Bytes);
        Assert.DoesNotContain(PlaceNames(game, mb).Values, t => t == $"{area}\nDIFFICULTY LEVEL 10 ZONE");

        // Off: the param is byte for byte what it was, the names as shipped, and the ledger empty.
        writer.Apply(game, files, DifficultyRequest.Vanilla);
        Assert.Equal(beforeBytes, SpEffect(game, gp).Bytes);
        Assert.Equal(namesBefore, PlaceNames(game, mb));
        Assert.DoesNotContain("param:", File.ReadAllText(Path.Combine(box.Ledger, game.ToString().ToLowerInvariant() + ".json")));
    }
}
