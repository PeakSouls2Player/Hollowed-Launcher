using System.Security.Cryptography;
using DSCollection.Cli;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Tests.Migration;

namespace DSCollection.Core.Tests.Cli;

/// <summary>
/// dsc import / write / migrate (src/dsc/MigrateCommands.cs). The safety rules run on dummy files; the real runs use
/// copies of Michael's saves in a temp folder (skipped when data/saves is absent) and check that data/saves is unchanged.
/// </summary>
public sealed class DscCommandTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-cli-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    string P(string name) => Path.Combine(_dir, name);

    static (int Code, string Out, string Err) Run(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        int code = MigrateCommands.Run(args, o, e);
        return (code, o.ToString(), e.ToString());
    }

    static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    string Dummy(string name, string text = "not a save")
    {
        File.WriteAllText(P(name), text);
        return P(name);
    }

    // ------------------------------------------------------------ safety rules (no saves needed)

    [Fact]
    public void OutputThatIsAnInputIsRefusedBeforeAnythingIsOpened()
    {
        var ch = Dummy("c.json");
        var target = Dummy("DS30000.sl2");
        string before = Sha(target);
        var r = Run("write", ch, "--to", target, "--target-slot", "2", "--out", target);
        Assert.Equal(ExitCodes.OutputConflict, r.Code);
        Assert.Contains("same file as the --to", r.Err);
        Assert.Equal(before, Sha(target));

        // The launcher file is an input too, and so is the --character-out path when it names one.
        r = Run("write", ch, "--to", target, "--target-slot", "2", "--out", P("out.sl2"), "--character-out", ch);
        Assert.Equal(ExitCodes.OutputConflict, r.Code);
        Assert.False(File.Exists(P("out.sl2")));

        // Another spelling of the same path.
        r = Run("migrate", target, "--slot", "1", "--to", Dummy("DRAKS0005.sl2"), "--target-slot", "5",
            "--out", Path.Combine(_dir, ".", "DS30000.sl2"));
        Assert.Equal(ExitCodes.OutputConflict, r.Code);
    }

    [Fact]
    public void ExistingOutputsAreNeverReplacedWithoutForce()
    {
        var ch = Dummy("c.json");
        var target = Dummy("DS30000.sl2");
        var existing = Dummy("out.sl2", "keep me");
        var r = Run("write", ch, "--to", target, "--target-slot", "2", "--out", existing);
        Assert.Equal(ExitCodes.OutputConflict, r.Code);
        Assert.Contains("--force", r.Err);
        Assert.Equal("keep me", File.ReadAllText(existing));

        // The default launcher sidecar next to the output counts too.
        Dummy("new.launcher.json", "keep me too");
        r = Run("write", ch, "--to", target, "--target-slot", "2", "--out", P("new.sl2"));
        Assert.Equal(ExitCodes.OutputConflict, r.Code);
        Assert.Equal("keep me too", File.ReadAllText(P("new.launcher.json")));

        // And <out>.rejected, which a failing writer would replace.
        Dummy("x.sl2.rejected", "old rejected");
        r = Run("write", ch, "--to", target, "--target-slot", "2", "--out", P("x.sl2"));
        Assert.Equal(ExitCodes.OutputConflict, r.Code);

        var imp = Run("import", target, "--slot", "0", "--out", ch);
        Assert.Equal(ExitCodes.OutputConflict, imp.Code);
        Assert.Equal("not a save", File.ReadAllText(ch));
    }

    [Fact]
    public void UsageErrors()
    {
        Assert.Equal(ExitCodes.Usage, Run("write", "a.json").Code);
        Assert.Equal(ExitCodes.Usage, Run("migrate", "a.sl2", "--to", "b.sl2", "--target-slot", "x", "--slot", "1", "--out", "c.sl2").Code);
        Assert.Equal(ExitCodes.Usage, Run("import", "a.sl2", "--slot", "1", "--out", "o.json", "--bogus").Code);
        Assert.Equal(ExitCodes.NotFound, Run("import", P("missing.sl2"), "--slot", "1", "--out", P("o.json")).Code);
        Assert.Equal(ExitCodes.Ok, Run("write", "--help").Code);
    }

    [Fact]
    public void ANonSaveIsRefusedAndNothingIsWritten()
    {
        var r = Run("import", Dummy("junk.sl2"), "--slot", "1", "--out", P("o.json"));
        Assert.Equal(ExitCodes.CannotOpen, r.Code);
        Assert.False(File.Exists(P("o.json")));
    }

    // ------------------------------------------------------------ Michael's saves (copies)

    string CopySave(string name)
    {
        string dst = P(name);
        File.Copy(TestData.Save(name), dst);
        return dst;
    }

    [SavesFact]
    public void ImportWriteAndMigrateOnTheRealSaves()
    {
        var originals = new[] { "DRAKS0005.sl2", "DS2SOFS0000.sl2", "DS30000.sl2", "BonfireCollection.sl2" }
            .ToDictionary(n => n, n => Sha(TestData.Save(n)));
        string dsr = CopySave("DRAKS0005.sl2"), ds2 = CopySave("DS2SOFS0000.sl2"), ds3 = CopySave("DS30000.sl2"), bc = CopySave("BonfireCollection.sl2");

        // import MIKEBTC (Michael: SL 25, Battle Axe +3)
        var imp = Run("import", dsr, "--slot", "4", "--out", P("mikebtc.json"));
        Assert.True(imp.Code == 0, imp.Out + imp.Err);
        var master = LauncherCharacter.Load(P("mikebtc.json"));
        Assert.Equal("MIKEBTC", master.Name);
        Assert.Equal(25, master.Links[Game.Dsr].WrittenSoulLevel);
        Assert.Contains(master.Inventory, i => i.Key == "battle-axe" && i.Native.Level == 3);
        Assert.DoesNotContain("FAIL", imp.Out);

        // dry run: the plan and lossy report are printed, nothing is written
        var dry = Run("write", P("mikebtc.json"), "--to", ds3, "--target-slot", "2", "--dry-run", "--out", P("dry.sl2"));
        Assert.True(dry.Code == 0, dry.Out + dry.Err);
        Assert.Contains("Lossy report", dry.Out);
        Assert.Contains("Battle Axe +3/15 (Dsr) -> +2/10 (Ds3)", dry.Out);
        Assert.False(File.Exists(P("dry.sl2")));
        Assert.False(File.Exists(P("dry.launcher.json")));

        // write into DS3 slot 2: every self-check passes, the sidecar launcher file is written, inputs unchanged
        var w = Run("write", P("mikebtc.json"), "--to", ds3, "--target-slot", "2", "--last-played", "--out", P("ds3.sl2"));
        Assert.True(w.Code == 0, w.Out + w.Err);
        Assert.Contains("dsc self-check (13 of 13 pass)", w.Out);
        Assert.DoesNotContain("FAIL", w.Out);
        Assert.True(File.Exists(P("ds3.launcher.json")));
        Assert.Equal(originals["DS30000.sl2"], Sha(ds3));

        // the same output again: refused without --force, accepted with it, same bytes (the writers are deterministic)
        string first = Sha(P("ds3.sl2"));
        Assert.Equal(ExitCodes.OutputConflict, Run("write", P("mikebtc.json"), "--to", ds3, "--target-slot", "2", "--last-played", "--out", P("ds3.sl2")).Code);
        var again = Run("write", P("mikebtc.json"), "--to", ds3, "--target-slot", "2", "--last-played", "--out", P("ds3.sl2"), "--force");
        Assert.True(again.Code == 0, again.Out + again.Err);
        Assert.Equal(first, Sha(P("ds3.sl2")));

        // migrate in one step into the mod save (Bonfire Collection rows allowed there)
        var mbc = Run("migrate", dsr, "--slot", "4", "--to", bc, "--target-slot", "2", "--last-played", "--out", P("bc.sl2"));
        Assert.True(mbc.Code == 0, mbc.Out + mbc.Err);
        Assert.Contains("Hollow Soldier Shield  [Weapon 56390000]", mbc.Out);

        // chain with the launcher file: DS3 output -> DS2, then home to DSR: the home file equals the original DSR save
        var chain = Run("migrate", P("ds3.sl2"), "--slot", "2", "--character", P("ds3.launcher.json"), "--to", ds2, "--target-slot", "3", "--out", P("ds2.sl2"));
        Assert.True(chain.Code == 0, chain.Out + chain.Err);
        Assert.Contains("no changes since the launcher last wrote or read it", chain.Out);
        var home = Run("write", P("ds2.launcher.json"), "--to", dsr, "--target-slot", "4", "--out", P("home.sl2"));
        Assert.True(home.Code == 0, home.Out + home.Err);
        Assert.Equal(originals["DRAKS0005.sl2"], Sha(P("home.sl2")));

        // refusals: DS2 slot 4 does not add up; DSR last-played is unconfirmed for slot 4; an empty slot; a wrong link
        Assert.Equal(ExitCodes.Refused, Run("import", ds2, "--slot", "4", "--out", P("ds2-4.json")).Code);
        Assert.False(File.Exists(P("ds2-4.json")));
        var lp = Run("write", P("ds2.launcher.json"), "--to", dsr, "--target-slot", "4", "--last-played", "--out", P("lp.sl2"));
        Assert.Equal(ExitCodes.Refused, lp.Code);
        Assert.Contains("MakeLastPlayed", lp.Out);
        Assert.False(File.Exists(P("lp.sl2")));
        Assert.False(File.Exists(P("lp.launcher.json")));
        Assert.Equal(ExitCodes.NoSuchSlot, Run("write", P("mikebtc.json"), "--to", ds3, "--target-slot", "5", "--out", P("e.sl2")).Code);
        Assert.Equal(ExitCodes.Refused, Run("migrate", dsr, "--slot", "1", "--character", P("mikebtc.json"), "--to", ds3, "--target-slot", "2", "--dry-run").Code);
        Assert.Equal(ExitCodes.Refused, Run("migrate", ds3, "--slot", "0", "--to", bc, "--target-slot", "2", "--dry-run").Code);

        // the copies and Michael's saves are unchanged
        foreach (var (n, sha) in originals)
        {
            Assert.Equal(sha, Sha(P(n)));
            Assert.Equal(sha, Sha(TestData.Save(n)));
        }
    }
}
