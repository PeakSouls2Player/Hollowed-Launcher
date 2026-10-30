using System.Text;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Core.Tests.ModMount;

public sealed class BaselineTests : IDisposable
{
    readonly MountFixture f = new(dsrPatchedInPlace: true);
    public void Dispose() => f.Dispose();

    string Gp => Path.Combine(f.DsrInstall, "param", "GameParam", "GameParam.parambnd.dcx");
    string Msg => Path.Combine(f.DsrInstall, "msg", "ENGLISH", "item.msgbnd.dcx");

    [Fact]
    public void First_run_restores_stock_from_before_spells_and_keeps_the_patched_files_as_checked_backups()
    {
        var m = f.NewMount();
        var r = m.EnsureBaseline(Game.Dsr, f.DsrInstall);
        Assert.True(r.Ok, r.Message);
        Assert.Equal("STOCK GAMEPARAM", File.ReadAllText(Gp));
        Assert.Equal("STOCK ITEM MSG", File.ReadAllText(Msg));
        // The .before-* files stay; the patched files are backed up outside the install.
        Assert.True(File.Exists(Gp + ".before-spells"));
        Assert.True(File.Exists(Gp + ".before-items"));
        var backups = Directory.GetFiles(Path.Combine(f.DataDir, "mount", "first-run", "dsr"), "*", SearchOption.AllDirectories);
        Assert.Contains(backups, b => b.EndsWith("GameParam.parambnd.dcx") && File.ReadAllText(b) == "PATCHED GAMEPARAM (spells+items)");
        Assert.Contains(backups, b => b.EndsWith("item.msgbnd.dcx") && File.ReadAllText(b) == "PATCHED ITEM MSG");
        Assert.True(File.Exists(Path.Combine(f.DataDir, "mount", "baseline-dsr.json")));
        Assert.False(Directory.Exists(Path.Combine(f.DsrInstall, "_dsc-mount")));

        // Second run: already stock, nothing changes.
        var snap = MountFixture.Snapshot(f.DsrInstall);
        var again = m.EnsureBaseline(Game.Dsr, f.DsrInstall);
        Assert.True(again.Ok);
        Assert.Equal(snap, MountFixture.Snapshot(f.DsrInstall));
        Assert.Contains(again.Log, l => l.Contains("already stock"));
    }

    [Fact]
    public void Mount_runs_the_first_run_and_unmount_leaves_the_install_at_stock()
    {
        var m = f.NewMount();
        Assert.Equal(MountOutcome.Mounted, m.Mount(Game.Dsr, f.DsrInstall).Outcome);
        Assert.Equal("MOD GAMEPARAM", File.ReadAllText(Gp));
        Assert.True(m.Unmount(Game.Dsr, f.DsrInstall).Ok);
        Assert.Equal("STOCK GAMEPARAM", File.ReadAllText(Gp));
        Assert.Equal("STOCK ITEM MSG", File.ReadAllText(Msg));
    }

    [Fact]
    public void A_stock_candidate_that_is_a_known_patched_file_refuses()
    {
        // Only .before-items is left: that is the spells-only file, not stock.
        File.Delete(Gp + ".before-spells");
        var patchedPrefix = DSCollection.Core.Launch.ModMount.KnownPatchedDsr[1];
        var m = f.NewMount();
        var check = new DSCollection.Core.Launch.ModMount(f.Sources, f.DataDir, null, _ => false)
        {
            StockCheck = (rel, path) => File.ReadAllText(path).StartsWith("SPELLS-ONLY") ? "Magic has 141 patched rows" : null,
        };
        var snap = MountFixture.Snapshot(f.DsrInstall);
        var r = check.EnsureBaseline(Game.Dsr, f.DsrInstall);
        Assert.False(r.Ok);
        Assert.Contains("Verify integrity", r.Message);
        Assert.Equal(snap, MountFixture.Snapshot(f.DsrInstall));
        Assert.Equal(16, patchedPrefix.Length);
    }

    [Fact]
    public void A_stock_candidate_equal_to_the_mod_file_refuses()
    {
        File.WriteAllText(Gp + ".before-spells", "MOD GAMEPARAM");
        var r = f.NewMount().EnsureBaseline(Game.Dsr, f.DsrInstall);
        Assert.False(r.Ok);
        Assert.Contains("mod's own file", r.Message);
        Assert.Equal("PATCHED GAMEPARAM (spells+items)", File.ReadAllText(Gp));
    }

    [Fact]
    public void Baseline_refuses_while_DSR_runs()
    {
        f.Running = true;
        Assert.False(f.NewMount().EnsureBaseline(Game.Dsr, f.DsrInstall).Ok);
        Assert.Equal("PATCHED GAMEPARAM (spells+items)", File.ReadAllText(Gp));
    }

    [Fact]
    public void Without_backups_the_live_file_is_taken_as_stock()
    {
        File.Delete(Gp + ".before-spells");
        File.Delete(Gp + ".before-items");
        File.WriteAllText(Gp, "STOCK GAMEPARAM");
        var r = f.NewMount().EnsureBaseline(Game.Dsr, f.DsrInstall);
        Assert.True(r.Ok, r.Message);
        Assert.Contains(r.Log, l => l.Contains("taken as stock"));
    }

    [Fact]
    public void Other_games_need_no_baseline()
    {
        Assert.True(f.NewMount().EnsureBaseline(Game.Ds2, f.Ds2Game).Ok);
        Assert.True(f.NewMount().EnsureBaseline(Game.Ds3, f.Ds3Game).Ok);
    }
}

public sealed class ModSourcesTests : IDisposable
{
    readonly MountFixture f = new();
    public void Dispose() => f.Dispose();

    [Fact]
    public void Defaults_point_at_the_producers_folders_on_Michaels_PC()
    {
        var r = new ModSourceRoots();
        Assert.Equal(@"C:\Modding\GearPort\out\dsr", r.DsrSource);
        Assert.Equal(@"C:\Modding\EchoesOfLordran\game-folder-files\DS2-Game", r.Ds2LoaderDir);
        Assert.Equal(@"C:\Modding\EchoesOfLordran\workspace\data\sandbox\wall12\pack", r.Ds2Pack);
        Assert.Equal(@"C:\Modding\BonfireCollection\data\ds3-build", r.Ds3Packages[^1]);
        Assert.Equal(Path.Combine("D", "mods", "ds2", "lordran"), new ModSources(r, "D").Ds2LordranDir);
    }

    [Fact]
    public void Dsr_plan_is_the_allowlist_only()
    {
        var plan = f.Sources.Plan(Game.Dsr);
        Assert.Equal(7, plan.Count);
        Assert.All(plan, e => Assert.Equal(MountKind.HardLink, e.Kind));
        Assert.DoesNotContain(plan, e => e.Target.EndsWith(".tsv") || e.Target.StartsWith("movesets"));
        Assert.Equal(@"param\GameParam\GameParam.parambnd.dcx", plan[0].Target);
    }

    [Fact]
    public void SourceOf_resolves_mounted_paths_only()
    {
        Assert.Equal(Path.Combine(f.DsrSource, "param", "GameParam", "GameParam.parambnd.dcx"), f.Sources.SourceOf(Game.Dsr, @"param\GameParam\GameParam.parambnd.dcx"));
        Assert.Equal(Path.Combine(f.DsrSource, "msg", "ENGLISH", "item.msgbnd.dcx"), f.Sources.SourceOf(Game.Dsr, "msg/ENGLISH/item.msgbnd.dcx"));
        Assert.Equal(Path.Combine(f.DsrSource, "parts", "WP_A_3000.partsbnd.dcx"), f.Sources.SourceOf(Game.Dsr, @"parts\WP_A_3000.partsbnd.dcx"));
        Assert.Null(f.Sources.SourceOf(Game.Dsr, "weapons.tsv"));
        Assert.Null(f.Sources.SourceOf(Game.Dsr, @"movesets\report.txt"));
        Assert.Null(f.Sources.SourceOf(Game.Dsr, @"parts\WP_A_9999.partsbnd.dcx"));
        Assert.Equal(Path.Combine(f.Ds2Loader, "dinput8.dll"), f.Sources.SourceOf(Game.Ds2, "dinput8.dll"));
        Assert.Null(f.Sources.SourceOf(Game.Ds2, "userconfig.properties"));
    }

    [Fact]
    public void Lordran_ini_is_ascii_or_utf16_with_a_bom()
    {
        f.Sources.PrepareDs2();
        byte[] ascii = File.ReadAllBytes(Path.Combine(f.Sources.Ds2LordranDir, "lordran.ini"));
        Assert.True(ascii.All(b => b < 128));

        var s = new ModSources(f.Sources.Roots with { Ds2Pack = f.P("pâck"), Ds2LordranDir = f.P("lr2") }, f.DataDir);
        s.PrepareDs2();
        byte[] wide = File.ReadAllBytes(Path.Combine(f.P("lr2"), "lordran.ini"));
        Assert.Equal(new byte[] { 0xFF, 0xFE }, wide[..2]);
        Assert.Contains("pack=" + f.P("pâck"), Encoding.Unicode.GetString(wide, 2, wide.Length - 2));
    }
}
