using System.Security.Cryptography;
using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Core.Tests.Difficulty;

public class Ds2ScalingTests
{
    const string Rel = "gamefiles/ds2/enc_regulation.bnd.dcx";

    static string DataDir(string rel)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, rel))) return Path.Combine(d.FullName, rel);
        throw new DirectoryNotFoundException(rel);
    }

    [Fact]
    public void Enemy_tier_table_loads()
    {
        var t = Ds2EnemyTiers.Load();
        Assert.True(t.Count > 500);
        Assert.All(t.Values, v => Assert.InRange(v, 1, 10));
    }

    [Fact]
    public void Map_name_table_loads_and_every_ds2_area_has_a_name()
    {
        var names = Ds2MapNames.Load();
        Assert.Equal(56, names.Count);
        Assert.Equal("Majula", names[10040000]);
        var tiers = TierTable.Load();
        var named = names.Values.Where(v => v != null).Select(v => DifficultyWriter.AreaTier(tiers, Game.Ds2, v!)).Where(t => t != null).Count();
        Assert.True(named >= 40, $"{named} area names matched a tier");
        Assert.Equal(tiers.TierOf(Game.Ds2, "Brightstone Cove Tseldora"), DifficultyWriter.AreaTier(tiers, Game.Ds2, "Lord's Private Chamber"));
    }

    [RealSaveFact("gamefiles/ds2/mapname.fmg")]
    public void Shipped_mapname_round_trips_byte_for_byte_and_matches_the_table()
    {
        byte[] orig = File.ReadAllBytes(RealSaveFactAttribute.PathOf("gamefiles/ds2/mapname.fmg")!);
        var d = Ds2Fmg.Read(orig);
        Assert.Equal(orig, Ds2Fmg.Write(d));
        Assert.Equal(d, Ds2MapNames.Load());
        Assert.Equal(orig, Ds2Fmg.Write(Ds2MapNames.Load()));
    }

    [RealSaveFact(Rel)]
    public void Pack_regulation_tag_matches_and_an_unchanged_bnd_round_trips()
    {
        byte[] file = File.ReadAllBytes(RealSaveFactAttribute.PathOf(Rel)!);
        Assert.True(Ds2Regulation.TagMatches(file));
        var bnd = Ds2Regulation.Read(file, out var iv);
        Assert.Contains(bnd.Files, f => DifficultyWriter.EntryName(f.Name) == "EnemyParam.param");
        byte[] again = Ds2Regulation.Write(bnd, iv);
        Assert.True(Ds2Regulation.TagMatches(again));
        var back = Ds2Regulation.Read(again, out _);
        Assert.Equal(bnd.Files.Select(f => f.Bytes), back.Files.Select(f => f.Bytes));
    }

    static PARAM Enemies(string path)
    {
        var bnd = Ds2Regulation.Read(File.ReadAllBytes(path), out _);
        var p = PARAM.Read(bnd.Files.First(f => DifficultyWriter.EntryName(f.Name) == "EnemyParam.param").Bytes);
        p.ApplyParamdef(PARAMDEF.XmlDeserialize(Path.Combine(DataDir("data/ref/paramdefs"), "DS2S", "CHR_PARAM.xml")));
        return p;
    }

    static Ds2DifficultyWriter Writer(string dir) =>
        new(Path.Combine(dir, "ledger"), Ds2EnemyTiers.Load(), DataDir("data/ref/paramdefs"), TierTable.Load(), Ds2MapNames.Load());

    [RealSaveFact(Rel)]
    public void Hard_raises_low_tier_hp_and_damage_adds_the_banner_and_restore_puts_every_byte_back()
    {
        var dir = Directory.CreateTempSubdirectory("dsc-ds2-").FullName;
        try
        {
            string reg = Path.Combine(dir, "title", "enc_regulation.bnd.dcx");
            string names = Path.Combine(dir, "gamedata", "menu", "text", "english", "mapname.fmg");
            Directory.CreateDirectory(Path.GetDirectoryName(reg)!);
            File.Copy(RealSaveFactAttribute.PathOf(Rel)!, reg);
            var files = new DifficultyFiles(reg, names);
            byte[] original = File.ReadAllBytes(reg);
            var tiers = Ds2EnemyTiers.Load();
            var w = Writer(dir);
            var before = Enemies(reg);
            var hard = new DifficultyRequest(DifficultyPreset.Hard, 10, Online: false);

            var log = w.Apply(files, hard);
            Assert.Contains("enemy rows raised", log);
            Assert.Contains("area names with a tier line", log);
            byte[] scaled = File.ReadAllBytes(reg);
            Assert.True(Ds2Regulation.TagMatches(scaled));
            var after = Enemies(reg);
            int raised = 0;
            foreach (var row in before.Rows)
            {
                var a = after.Rows.First(r => r.ID == row.ID);
                int hb = Convert.ToInt32(row["hitPoint"]!.Value), ha = Convert.ToInt32(a["hitPoint"]!.Value);
                float db = Convert.ToSingle(row["damageAdjustRate"]!.Value), da = Convert.ToSingle(a["damageAdjustRate"]!.Value);
                if (tiers.TryGetValue(row.ID, out int t) && t < 10)
                {
                    if (hb > 1) Assert.True(ha > hb, $"row {row.ID} HP");
                    if (db > 0.01f) Assert.InRange(da / db, Math.Pow(2.5, (10 - t) / 7.0) * 0.999, Math.Pow(2.5, (10 - t) / 7.0) * 1.001);
                    else Assert.Equal(db, da);
                    raised++;
                }
                else Assert.Equal(row.Cells.Select(c => c.Value), a.Cells.Select(c => c.Value));
            }
            Assert.True(raised > 100);
            var shown = Ds2Fmg.Read(File.ReadAllBytes(names));
            Assert.Equal("Majula\nDIFFICULTY LEVEL 10 ZONE", shown[10040000]);
            Assert.Equal("Shulva, Sanctum City\nDIFFICULTY LEVEL 10 ZONE", shown[50350000]);

            // The one-line form, and it strips back to the name.
            w.Restore();
            var inline = new Ds2DifficultyWriter(Path.Combine(dir, "ledger"), Ds2EnemyTiers.Load(), DataDir("data/ref/paramdefs"), TierTable.Load(), Ds2MapNames.Load()) { InlineBanner = true };
            inline.Apply(files, hard);
            Assert.Equal("Majula  ·  DIFFICULTY LEVEL 10 ZONE", Ds2Fmg.Read(File.ReadAllBytes(names))[10040000]);
            Assert.Equal("Majula", DifficultyWriter.StripBanner("Majula  ·  DIFFICULTY LEVEL X ZONE"));
            inline.Restore();
            w.Apply(files, hard);

            // Re-apply restores first, so nothing is scaled twice.
            w.Apply(files, hard);
            Assert.Equal(scaled, File.ReadAllBytes(reg));

            // After the game exits: the pack's own bytes, and the banner file the pack never had is gone.
            Assert.Contains("put back byte for byte", w.Restore());
            Assert.Equal(original, File.ReadAllBytes(reg));
            Assert.False(File.Exists(names));
            Assert.Null(w.Restore());

            // Tiered: banner at the areas' own tiers, enemies as shipped.
            w.Apply(files, new DifficultyRequest(DifficultyPreset.Tiered, 10, Online: false));
            Assert.Equal(original, File.ReadAllBytes(reg));
            Assert.Equal("Majula\nDIFFICULTY LEVEL 1 ZONE", Ds2Fmg.Read(File.ReadAllBytes(names))[10040000]);
            w.Restore();

            // A pack that ships its own mapname.fmg gets it back byte for byte.
            Directory.CreateDirectory(Path.GetDirectoryName(names)!);
            byte[] packNames = Ds2Fmg.Write(Ds2MapNames.Load());
            File.WriteAllBytes(names, packNames);
            w.Apply(files, hard);
            Assert.NotEqual(packNames, File.ReadAllBytes(names));
            w.Restore();
            Assert.Equal(packNames, File.ReadAllBytes(names));
            File.Delete(names);

            // A rebuild while scaled is left alone.
            w.Apply(files, hard);
            File.WriteAllBytes(reg, original.Concat(new byte[] { 1 }).ToArray());
            Assert.Contains("rebuilt", w.Restore());
            Assert.Equal(original.Length + 1, new FileInfo(reg).Length);

            // Off and online never touch the regulation; Off writes nothing at all.
            File.WriteAllBytes(reg, original);
            w.Apply(files, DifficultyRequest.Vanilla);
            Assert.False(File.Exists(names));
            w.Apply(files, new DifficultyRequest(DifficultyPreset.Hard, 10, Online: true));
            Assert.Equal(original, File.ReadAllBytes(reg));
            w.Restore();
        }
        finally { Directory.Delete(dir, true); }
    }
}
