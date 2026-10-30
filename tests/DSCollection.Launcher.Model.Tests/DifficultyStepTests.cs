using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Tests;

public class DifficultyStepTests
{
    [Fact]
    public void Files_are_the_mod_sources_never_the_install()
    {
        var dir = Directory.CreateTempSubdirectory("dsc-sources-").FullName;
        try
        {
            string dsr = Path.Combine(dir, "gearport-dsr"), pkgA = Path.Combine(dir, "bonfire-package"), pkgB = Path.Combine(dir, "ds3-build");
            Directory.CreateDirectory(pkgB);
            File.WriteAllText(Path.Combine(pkgB, "Data0.bdt"), "");
            var sources = new DSCollection.Core.Launch.ModSources(
                new DSCollection.Core.Launch.ModSourceRoots { DsrSource = dsr, Ds3Packages = [pkgA, pkgB] }, dir);
            var d = DifficultyStep.FilesFrom(sources, Game.Dsr);
            Assert.StartsWith(dsr, d.GameParam);
            Assert.StartsWith(dsr, d.Msgbnd);
            Assert.Equal(Path.Combine(pkgB, "Data0.bdt"), DifficultyStep.FilesFrom(sources, Game.Ds3).GameParam); // the package that serves it
            Assert.Null(DifficultyStep.FilesFrom(sources, Game.Ds2).GameParam);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Ds2_is_skipped_and_classic_never_runs_it()
    {
        var step = new DifficultyStep(new LauncherSettings { Difficulty = DifficultyPreset.Hard }, () => 9, _ => false);
        var r = await step.RunAsync(new LaunchRequest(Game.Ds2, null, null, null), default);
        Assert.True(r.Ok);
        Assert.Contains("no area rows", r.Message);
        Assert.False(((IPreLaunchStep)step).RunsIn(PlayMode.Classic));
    }
}
