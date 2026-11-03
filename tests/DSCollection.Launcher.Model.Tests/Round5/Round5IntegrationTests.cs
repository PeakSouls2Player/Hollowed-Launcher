using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.Model.Tests.ModMount;

namespace DSCollection.Launcher.Model.Tests.Round5;

/// <summary>
/// Round 5 integration (docs/round5-results.md 1): the difficulty writer edits the mod SOURCE, never the vanilla install;
/// a Collection launch with mods wired counts as launcher-written for the offline guard.
/// </summary>
public sealed class Round5IntegrationTests : IDisposable
{
    readonly WiringFixture _f = new();

    public void Dispose() => _f.Dispose();

    static LaunchRequest Collection(Game g) => new(g, null, null, null);
    static LaunchRequest Classic(Game g) => new(g, null, null, null, PlayMode.Classic);

    [Fact]
    public void Difficulty_files_from_the_mount_are_the_mod_sources_never_the_install()
    {
        var sources = _f.Mods().Sources();
        var dsr = DifficultyStep.FilesFrom(sources, Game.Dsr);
        Assert.Equal(Path.Combine(_f.DsrSource, "param", "GameParam", "GameParam.parambnd.dcx"), dsr.GameParam);
        Assert.Equal(Path.Combine(_f.DsrSource, "msg", "ENGLISH", "item.msgbnd.dcx"), dsr.Msgbnd);

        // DS3: the last package that has the file (ds3-build), the one me3 serves; a missing file gives its expected path.
        var ds3 = DifficultyStep.FilesFrom(sources, Game.Ds3);
        Assert.Equal(Path.Combine(_f.Ds3Build, "Data0.bdt"), ds3.GameParam);
        Assert.Equal(Path.Combine(_f.Ds3Build, "msg", "engus", "item_dlc2.msgbnd.dcx"), ds3.Msgbnd);

        // DS2: the regulation and the area-name text in the pack the boot DLL serves.
        var ds2 = DifficultyStep.FilesFrom(sources, Game.Ds2);
        Assert.Equal(Path.Combine(sources.Roots.Ds2Pack, "title", "enc_regulation.bnd.dcx"), ds2.GameParam);
        Assert.Equal(Path.Combine(sources.Roots.Ds2Pack, "gamedata", "menu", "text", "english", "mapname.fmg"), ds2.Msgbnd);

        foreach (var f in new[] { dsr.GameParam, dsr.Msgbnd, ds3.GameParam, ds3.Msgbnd, ds2.GameParam, ds2.Msgbnd })
            foreach (var g in Enum.GetValues<Game>())
                Assert.False(f!.StartsWith(_f.Settings.InstallDirOf(g), StringComparison.Ordinal), $"{f} is inside the {g} install");
    }

    [Fact]
    public async Task A_difficulty_edit_of_the_source_before_the_mount_reaches_the_game_and_the_install_rests_vanilla()
    {
        string folder = _f.Folder(Game.Dsr);
        var before = WiringFixture.Snapshot(folder);
        var mods = _f.Mods();
        var launcher = new GameLauncher(_f.Settings) { Me3DataDirectory = _f.DataDir };
        var starter = new FakeStarter();
        launcher.StarterOverride = (_, _) => Task.FromResult<IGameStarter?>(starter);
        launcher.AddStep(new PlayModeStep(_f.Profiles(), g => ClassicFiles.For(g, _f.Settings, null), mods));
        // The round-5 order: difficulty (on the sources, temp + rename like DifficultyWriter.Save), then the mount.
        launcher.AddStep(new ProbeStep("Difficulty", r =>
        {
            string src = DifficultyStep.FilesFrom(mods.Sources(), r.Game).GameParam!;
            File.WriteAllText(src + ".dsc-tmp", "MOD GAMEPARAM + HARD");
            File.Move(src + ".dsc-tmp", src, overwrite: true);
            return StepResult.Done("Hard");
        }));
        launcher.AddStep(mods.Step);
        string? seen = null;
        starter.OnStart = g => seen = _f.Read(g, @"param\GameParam\GameParam.parambnd.dcx");

        var outcome = await launcher.LaunchAsync(Collection(Game.Dsr));
        Assert.True(outcome.Started, string.Join("\n", outcome.Log));
        Assert.Equal("MOD GAMEPARAM + HARD", seen);

        await mods.RunAfterExitAsync(Collection(Game.Dsr), outcome, [], DateTime.UtcNow, findTimeout: TimeSpan.FromMilliseconds(50));
        Assert.Equal(before, WiringFixture.Snapshot(folder));
        Assert.True(mods.Status(Game.Dsr).Clean, string.Join("; ", mods.Status(Game.Dsr).Notes));
        Assert.Equal("MOD GAMEPARAM + HARD", File.ReadAllText(Path.Combine(_f.DsrSource, "param", "GameParam", "GameParam.parambnd.dcx")));
    }

    [Fact]
    public void With_mods_wired_every_collection_launch_counts_as_launcher_written()
    {
        Func<LaunchRequest, string?> plain = _ => null;
        var mods = _f.Mods();
        Assert.Contains("mounted for this launch", LauncherWiring.WrittenOrModded(plain, mods)(Collection(Game.Dsr)));
        Assert.Null(LauncherWiring.WrittenOrModded(plain, mods)(Classic(Game.Dsr)));
        Assert.Null(LauncherWiring.WrittenOrModded(plain, null)(Collection(Game.Dsr)));
        Assert.Equal("written", LauncherWiring.WrittenOrModded(_ => "written", mods)(Collection(Game.Ds2)));
    }

    [Fact]
    public async Task A_collection_launch_without_a_character_is_refused_online_and_leaves_the_folder_vanilla()
    {
        foreach (var game in new[] { Game.Dsr, Game.Ds2 })
        {
            string folder = _f.Folder(game);
            var before = WiringFixture.Snapshot(folder);
            var mods = _f.Mods();
            var launcher = new GameLauncher(_f.Settings) { Me3DataDirectory = _f.DataDir };
            var svc = new OneCharacterService(new CharacterStore(_f.P("store-" + game))) { FindSave = _ => null };   // isolation: never scan the real save folders
            // Steam's state unknown counts as online (fail closed); no character, no loadout, no sync record.
            LauncherWiring.Install(launcher, svc, () => SteamOnlineState.Failed("test: online"), mods: mods);

            var outcome = await launcher.LaunchAsync(Collection(game));
            Assert.False(outcome.Started, string.Join("\n", outcome.Log));
            Assert.Contains(outcome.Log, l => l.Contains("mounted for this launch"));
            Assert.Equal(before, WiringFixture.Snapshot(folder));
            Assert.True(mods.Status(game).Clean, string.Join("; ", mods.Status(game).Notes));
        }
    }
}
