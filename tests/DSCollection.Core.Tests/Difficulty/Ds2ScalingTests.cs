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

    [RealSaveFact(Rel)]
    public void Hard_raises_low_tier_hp_and_restore_puts_every_byte_back()
    {
        var dir = Directory.CreateTempSubdirectory("dsc-ds2-").FullName;
        try
        {
            string reg = Path.Combine(dir, "enc_regulation.bnd.dcx");
            File.Copy(RealSaveFactAttribute.PathOf(Rel)!, reg);
            byte[] original = File.ReadAllBytes(reg);
            var tiers = Ds2EnemyTiers.Load();
            var w = new Ds2DifficultyWriter(Path.Combine(dir, "ledger"), tiers, DataDir("data/ref/paramdefs"));
            var before = Enemies(reg);

            var log = w.Apply(reg, new DifficultyRequest(DifficultyPreset.Hard, 10, Online: false));
            Assert.Contains("enemy rows raised", log);
            byte[] scaled = File.ReadAllBytes(reg);
            Assert.True(Ds2Regulation.TagMatches(scaled));
            var after = Enemies(reg);
            int raised = 0;
            foreach (var row in before.Rows)
            {
                var a = after.Rows.First(r => r.ID == row.ID);
                int hb = Convert.ToInt32(row["hitPoint"]!.Value), ha = Convert.ToInt32(a["hitPoint"]!.Value);
                if (tiers.TryGetValue(row.ID, out int t) && t < 10 && hb > 1) { Assert.True(ha > hb, $"row {row.ID}"); raised++; }
                else Assert.Equal(row.Cells.Select(c => c.Value), a.Cells.Select(c => c.Value));
            }
            Assert.True(raised > 100);

            // Re-apply restores first, so nothing is scaled twice.
            w.Apply(reg, new DifficultyRequest(DifficultyPreset.Hard, 10, Online: false));
            Assert.Equal(scaled, File.ReadAllBytes(reg));

            // After the game exits: the pack's own bytes.
            Assert.Equal("pack regulation put back byte for byte", w.Restore());
            Assert.Equal(original, File.ReadAllBytes(reg));
            Assert.Null(w.Restore());

            // A rebuild while scaled is left alone.
            w.Apply(reg, new DifficultyRequest(DifficultyPreset.Hard, 10, Online: false));
            File.WriteAllBytes(reg, original.Concat(new byte[] { 1 }).ToArray());
            Assert.Contains("rebuilt", w.Restore());
            Assert.Equal(original.Length + 1, new FileInfo(reg).Length);

            // Off and online never write.
            File.WriteAllBytes(reg, original);
            w.Apply(reg, DifficultyRequest.Vanilla);
            w.Apply(reg, new DifficultyRequest(DifficultyPreset.Hard, 10, Online: true));
            Assert.Equal(original, File.ReadAllBytes(reg));
        }
        finally { Directory.Delete(dir, true); }
    }
}
