using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.Model.Tests.ModMount;

namespace DSCollection.Launcher.Model.Tests.Round5;

/// <summary>Runs only when DSC_E2E_ROOT names a layout made by scratch/round5/e2e/make_layout.py.</summary>
public sealed class StagedFactAttribute : FactAttribute
{
    public StagedFactAttribute()
    {
        if (StagedLayoutTests.Root == null) Skip = "DSC_E2E_ROOT is not set (scratch/round5/e2e/run.sh sets it)";
    }
}

/// <summary>
/// Round 5 end-to-end through the launcher's own pipeline (PlayModeStep, the mount step, the post-exit unmount) on fake Steam
/// installs with the PC's mod layouts (docs/round5-results.md 2). A Collection launch serves the mod at the start; after the
/// exit the folder is byte-identical to vanilla; Classic's guard then passes on the clean folder. Starts nothing real.
/// </summary>
public sealed class StagedLayoutTests
{
    public static string? Root => Environment.GetEnvironmentVariable("DSC_E2E_ROOT") is { Length: > 0 } r && Directory.Exists(r) ? r : null;

    static string P(params string[] parts) => Path.Combine([Root!, .. parts]);

    static (ModMountWiring Mods, LauncherSettings Settings) Wiring()
    {
        var settings = LauncherSettings.Load(P("data", "launcher.json"));
        var mods = new ModMountWiring(settings, P("data"), _ => false)
        {
            ExitSettle = TimeSpan.Zero,
            Ds3SaveRoot = P("appdata", "DarkSoulsIII"),
            IsSteamRunning = () => true,
        };
        mods.IsPackaged = () => false;
        return (mods, settings);
    }

    static GameLauncher Launcher(ModMountWiring mods, LauncherSettings settings, FakeStarter starter)
    {
        var launcher = new GameLauncher(settings) { Me3DataDirectory = P("data") };
        launcher.StarterOverride = (_, _) => Task.FromResult<IGameStarter?>(starter);
        launcher.AddStep(new PlayModeStep(new ProfileSwitch(P("data", "profiles"), _ => false), g => ClassicFiles.For(g, settings, null), mods));
        launcher.AddStep(mods.Step);
        return launcher;
    }

    [StagedFact]
    public async Task Each_game_serves_the_mod_at_the_start_and_rests_vanilla_after_the_exit_and_classic_finds_it_clean()
    {
        var (mods, settings) = Wiring();
        foreach (var game in new[] { Game.Dsr, Game.Ds2, Game.Ds3 })
        {
            string folder = mods.FolderOf(game);
            // The resting state: Classic's own preparation (recover, DSR's one-time baseline from .before-spells).
            Assert.True(mods.BeforePlayMode(game, PlayMode.Classic).Ok, $"{game}: {mods.BeforePlayMode(game, PlayMode.Classic).Message}");
            var vanilla = WiringFixture.Snapshot(folder);

            var starter = new FakeStarter();
            string? atStart = null;
            starter.OnStart = g => atStart = g switch
            {
                Game.Dsr => new FileInfo(Path.Combine(folder, "param", "GameParam", "GameParam.parambnd.dcx")).Length + " bytes GameParam, "
                    + Directory.GetFiles(Path.Combine(folder, "parts")).Length + " parts",
                Game.Ds2 => File.ReadAllText(Path.Combine(folder, "lordran", "lordran.ini")),
                _ => mods.Me3().ProfileText(),
            };
            var launcher = Launcher(mods, settings, starter);
            var outcome = await launcher.LaunchAsync(new LaunchRequest(game, null, null, null));
            Assert.True(outcome.Started, string.Join("\n", outcome.Log));
            Assert.NotNull(atStart);
            if (game == Game.Dsr)
            {
                Assert.True(mods.Status(game).Mounted);
                Assert.Contains("2177 parts", atStart);    // 3 stock + 2174 GearPort parts
            }
            if (game == Game.Ds2) Assert.Contains("pack=" + settings.Ds2Pack, atStart);
            if (game == Game.Ds3)
            {
                // The fields Michael's working bonfire-ds3.me3 sets (observed reaching the world), plus the live build last.
                foreach (var line in new[] { "profileVersion = \"v1\"", "start_online = false", "disable_arxan = true", "savefile = \"BonfireCollection.sl2\"", "game = \"darksouls3\"" })
                    Assert.Contains(line, atStart);
                Assert.True(atStart.IndexOf("package/bonfire", StringComparison.Ordinal) < atStart.LastIndexOf("ds3-build\"", StringComparison.Ordinal), atStart);
            }

            await mods.RunAfterExitAsync(new LaunchRequest(game, null, null, null), outcome, [], DateTime.UtcNow, findTimeout: TimeSpan.FromMilliseconds(50));
            Assert.Equal(vanilla, WiringFixture.Snapshot(folder));
            Assert.True(mods.Status(game).Clean, string.Join("; ", mods.Status(game).Notes));

            // Classic's guard on the same folder (GameLauncher starts Classic through Steam itself, so only the guard runs here).
            var pre = mods.BeforePlayMode(game, PlayMode.Classic);
            Assert.True(pre.Ok, pre.Message);
            Assert.Equal(vanilla, WiringFixture.Snapshot(folder));
        }
    }
}
