using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.OneCharacter;

namespace DSCollection.Launcher.Model.Tests.OneCharacter;

/// <summary>Michael's rule: a launcher-written character never reaches FromSoftware's servers. No saves needed.</summary>
public sealed class OnlineGuardTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-guard-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    CharacterStore Store => new(_dir);

    static LaunchRequest Req(Game g) => new(g, null, null, null);

    void SaveMaster() => Store.Save(new LauncherCharacter { Name = "MWP" });

    [Fact]
    public async Task No_master_and_no_launcher_write_starts_normally()
    {
        var g = new OnlineGuardStep(Store, _ => LaunchRoute.Retail, _ => false);
        var r = await g.RunAsync(Req(Game.Ds3), default);
        Assert.True(r.Ok, r.Message);
    }

    [Fact]
    public async Task With_a_master_a_retail_start_needs_offline()
    {
        SaveMaster();
        var refused = await new OnlineGuardStep(Store, _ => LaunchRoute.Retail, _ => false).RunAsync(Req(Game.Dsr), default);
        Assert.False(refused.Ok);
        Assert.Contains("FromSoftware's servers", refused.Message);
        Assert.True((await new OnlineGuardStep(Store, _ => LaunchRoute.Retail, _ => true).RunAsync(Req(Game.Dsr), default)).Ok);
        Assert.True((await new OnlineGuardStep(Store, _ => LaunchRoute.SeamlessCoop, _ => false).RunAsync(Req(Game.Ds3), default)).Ok);
        Assert.True((await new OnlineGuardStep(Store, _ => LaunchRoute.PrivateServer, _ => false).RunAsync(Req(Game.Ds2), default)).Ok);
        // A broken offline probe counts as online.
        Assert.False((await new OnlineGuardStep(Store, _ => LaunchRoute.Retail, _ => throw new IOException("x")).RunAsync(Req(Game.Ds3), default)).Ok);
    }

    [Fact]
    public async Task A_save_the_launcher_wrote_is_guarded_even_after_the_master_is_gone()
    {
        new SaveSyncRecord { Game = Game.Ds2, SavePath = Path.Combine(_dir, "DS2SOFS0000.sl2"), OriginalSha256 = "aa", WrittenSha256 = "bb" }.Save(_dir);
        Assert.False((await new OnlineGuardStep(Store, _ => LaunchRoute.Retail, _ => false).RunAsync(Req(Game.Ds2), default)).Ok);
        Assert.True((await new OnlineGuardStep(Store, _ => LaunchRoute.Retail, _ => false).RunAsync(Req(Game.Dsr), default)).Ok);
        // A record that cannot be read may stand for a write (verify pass): guarded.
        File.WriteAllText(SaveSyncRecord.PathFor(_dir, Game.Dsr), "{ broken");
        var broken = await new OnlineGuardStep(Store, _ => LaunchRoute.Retail, _ => false).RunAsync(Req(Game.Dsr), default);
        Assert.False(broken.Ok);
        Assert.Contains("cannot be read", broken.Message);
    }

    [Fact]
    public async Task The_guard_runs_before_the_save_write_so_a_refused_launch_writes_nothing()
    {
        SaveMaster();
        // Isolation (round 6): a fake starter and no save search, so a guard regression can neither start DS3 nor reach
        // the real DS3 save folder.
        var starter = new NeverStarter();
        var launcher = new GameLauncher(new LauncherSettings()) { StarterOverride = (_, _) => Task.FromResult<IGameStarter?>(starter) };
        launcher.AddStep(new PendingLoadoutStep(_dir));
        var svc = new OneCharacterService(Store, NoSlotProvisioner.Instance) { IsGameRunning = _ => false, FindSave = _ => null };
        svc.AddLaunchSteps(launcher, _ => LaunchRoute.Retail, _ => false);
        Assert.IsType<OnlineGuardStep>(launcher.Steps[1]);
        Assert.IsType<SaveWriteStep>(launcher.Steps[2]);
        var outcome = await launcher.LaunchAsync(Req(Game.Ds3));
        Assert.False(outcome.Started);
        Assert.Contains(outcome.Log, l => l.StartsWith("Online guard:", StringComparison.Ordinal));
        Assert.DoesNotContain(outcome.Log, l => l.StartsWith("Save sync:", StringComparison.Ordinal));
        Assert.Equal(0, starter.Starts);
    }

    sealed class NeverStarter : IGameStarter
    {
        public int Starts { get; private set; }
        public string Describe(Game game) => "test starter";
        public System.Diagnostics.Process? Start(Game game) { Starts++; return null; }
    }

    [Fact]
    public void Steam_offline_mode_is_read_from_the_most_recent_user()
    {
        const string vdf = """
            "users"
            {
                "76561197972611406"
                {
                    "AccountName"		"player"
                    "PersonaName"		"Michael"
                    "RememberPassword"		"1"
                    "WantsOfflineMode"		"1"
                    "SkipOfflineModeWarning"		"0"
                    "MostRecent"		"1"
                    "Timestamp"		"1761800000"
                }
                "76561198000000001"
                {
                    "AccountName"		"other"
                    "WantsOfflineMode"		"0"
                    "MostRecent"		"0"
                }
            }
            """;
        Assert.True(SteamOfflineMode.Parse(vdf));
        Assert.False(SteamOfflineMode.Parse(vdf.Replace("\"WantsOfflineMode\"\t\t\"1\"", "\"WantsOfflineMode\"\t\t\"0\"")));
        Assert.False(SteamOfflineMode.Parse(""));
        Assert.False(SteamOfflineMode.IsOffline(_dir));
    }
}
