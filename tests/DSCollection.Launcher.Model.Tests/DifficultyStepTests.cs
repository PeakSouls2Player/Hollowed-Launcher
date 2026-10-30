using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Tests;

public class DifficultyStepTests
{
    [Fact]
    public void Ds3_files_come_from_mod_engines_override_folder()
    {
        var dir = Directory.CreateTempSubdirectory("dsc-ds3-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "Game"));
            File.WriteAllLines(Path.Combine(dir, "Game", "modengine.ini"),
                ["[files]", "loadLooseParams=1", "useModOverrideDirectory=1", "modOverrideDirectory=\"\\bonfire\" ; Bonfire Collection"]);
            var settings = new LauncherSettings();
            settings.For(Game.Ds3).InstallDir = dir;
            var files = DifficultyStep.FilesFor(Game.Ds3, settings);
            Assert.Equal(Path.Combine(dir, "Game", "bonfire", "Data0.bdt"), files.GameParam);
            Assert.Equal(Path.Combine(dir, "Game", "bonfire", "msg", "engus", "item_dlc2.msgbnd.dcx"), files.Msgbnd);

            File.WriteAllLines(Path.Combine(dir, "Game", "modengine.ini"), ["useModOverrideDirectory=0", "modOverrideDirectory=\"\\bonfire\""]);
            Assert.Null(DifficultyStep.FilesFor(Game.Ds3, settings).GameParam); // stock Data0.bdt is never edited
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
