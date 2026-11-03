using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Tests.OfflineGuard;

/// <summary>The Steam probe with fake loginusers.vdf text and fake registry / process values. No Steam needed.</summary>
public sealed class SteamOnlineStateTests
{
    // SteamID64 = 76561197960265728 + account id.
    const uint MikeId = 12345678;
    const uint OtherId = 87654321;
    static readonly ulong Mike64 = SteamOnlineState.SteamId64Base + MikeId;
    static readonly ulong Other64 = SteamOnlineState.SteamId64Base + OtherId;

    static string Vdf(string mikeOffline, string otherOffline = "0", bool mikeMostRecent = true, string extra = "") => $$"""
        "users"
        {
        	"{{Mike64}}"
        	{
        		"AccountName"		"player"
        		"PersonaName"		"Michael"
        		"RememberPassword"		"1"
        		"WantsOfflineMode"		"{{mikeOffline}}"
        		"SkipOfflineModeWarning"		"0"
        		"AllowAutoLogin"		"1"
        		"MostRecent"		"{{(mikeMostRecent ? 1 : 0)}}"
        		"Timestamp"		"1792000000"
        		{{extra}}
        	}
        	"{{Other64}}"
        	{
        		"AccountName"		"family"
        		"WantsOfflineMode"		"{{otherOffline}}"
        		"MostRecent"		"{{(mikeMostRecent ? 0 : 1)}}"
        	}
        }
        """;

    static SteamProbeInputs Running(string vdf, uint activeUser = MikeId) => new()
    {
        SteamRoot = @"C:\Program Files (x86)\Steam",
        LoginUsersVdf = vdf,
        RegistryAvailable = true,
        AutoLoginUser = "player",
        ActiveProcessPid = 4242,
        ActiveUser = activeUser,
        SteamProcessRunning = true,
    };

    [Fact]
    public void Running_Steam_with_the_signed_in_user_in_offline_mode_is_offline()
    {
        var s = SteamOnlineState.Evaluate(Running(Vdf("1")));
        Assert.Equal(SteamMode.Offline, s.Mode);
        Assert.True(s.IsOffline);
        Assert.Equal("player", s.AccountName);
        Assert.Contains("offline mode", s.Summary);
        Assert.Contains(s.Signals, x => x.Source.Contains("ActiveUser"));
    }

    [Fact]
    public void A_healed_record_counts_the_client_as_up_and_is_logged()
    {
        // The probe pointed a stale record (Claude app's private copy) at the live steam.exe and read it again.
        var s = SteamOnlineState.Evaluate(Running(Vdf("1")) with { ActiveProcessPid = 1832, HealedRecord = "pid 30444 -> 1832" });
        Assert.Equal(SteamMode.Offline, s.Mode);
        Assert.Contains("runs", s.Summary);
        Assert.Contains(s.Signals, x => x.Observed == "pid 30444 -> 1832");
    }

    [Fact]
    public void Offline_mode_off_is_online()
    {
        var s = SteamOnlineState.Evaluate(Running(Vdf("0")));
        Assert.Equal(SteamMode.Online, s.Mode);
        Assert.False(s.IsOffline);
    }

    [Fact]
    public void A_missing_WantsOfflineMode_is_online_and_SkipOfflineModeWarning_alone_is_not_offline()
    {
        string vdf = Vdf("0").Replace("\"WantsOfflineMode\"\t\t\"0\"", "").Replace("\"SkipOfflineModeWarning\"\t\t\"0\"", "\"SkipOfflineModeWarning\"\t\t\"1\"");
        var mike = SteamOnlineState.LoginUser.Parse(vdf).Single(u => u.SteamId64 == Mike64);
        Assert.Null(mike.WantsOfflineRaw);
        Assert.Equal("1", mike.SkipOfflineModeWarningRaw);
        var s = SteamOnlineState.Evaluate(Running(vdf));
        Assert.Equal(SteamMode.Online, s.Mode);
    }

    [Fact]
    public void The_signed_in_account_decides_not_MostRecent()
    {
        // The other account is MostRecent and offline, but Steam runs signed in as Mike, who is online.
        var s = SteamOnlineState.Evaluate(Running(Vdf("0", otherOffline: "1", mikeMostRecent: false)));
        Assert.Equal(SteamMode.Online, s.Mode);
        Assert.Equal("player", s.AccountName);
        // And the other way round.
        Assert.Equal(SteamMode.Offline, SteamOnlineState.Evaluate(Running(Vdf("0", otherOffline: "1"), activeUser: OtherId)).Mode);
    }

    [Fact]
    public void Steam_at_its_sign_in_window_is_unknown()
    {
        var s = SteamOnlineState.Evaluate(Running(Vdf("1"), activeUser: 0));
        Assert.Equal(SteamMode.Unknown, s.Mode);
        Assert.Contains("nobody is signed in", s.Summary);
    }

    [Fact]
    public void A_signed_in_account_missing_from_the_file_is_unknown()
    {
        var s = SteamOnlineState.Evaluate(Running(Vdf("1"), activeUser: 999));
        Assert.Equal(SteamMode.Unknown, s.Mode);
    }

    [Fact]
    public void Steam_not_running_is_unknown_even_when_it_would_start_offline()
    {
        var inputs = Running(Vdf("1")) with { SteamProcessRunning = false, ActiveProcessPid = 0, ActiveUser = 0 };
        var s = SteamOnlineState.Evaluate(inputs);
        Assert.Equal(SteamMode.Unknown, s.Mode);
        Assert.Contains("not running", s.Summary);
        Assert.Contains("start Steam first", s.Summary);
        // Only for a settings screen: what Steam will do when it starts (AutoLoginUser picks the account).
        var startup = SteamOnlineState.Evaluate(inputs, new SteamProbeOptions { RequireRunningClient = false });
        Assert.Equal(SteamMode.Offline, startup.Mode);
        Assert.Contains("will start", startup.Summary);
    }

    [Fact]
    public void A_stale_pid_with_no_steam_process_counts_as_not_running()
    {
        var s = SteamOnlineState.Evaluate(Running(Vdf("1")) with { SteamProcessRunning = false });
        Assert.Equal(SteamMode.Unknown, s.Mode);
    }

    [Fact]
    public void A_missed_pid_lookup_whose_pid_the_by_name_list_shows_is_offline()
    {
        // Michael's PC 2026-10-30: Steam ran offline the whole time, the registry pid named it, yet the launcher's
        // lookup said "not running". The by-name process list showing that very pid as this session's steam.exe is enough.
        var s = SteamOnlineState.Evaluate(Running(Vdf("1")) with { SteamProcessRunning = false, RecordedPidProcess = "(not running)", RecordedPidListed = true });
        Assert.Equal(SteamMode.Offline, s.Mode);
        Assert.Contains(s.Signals, x => x.Observed.Contains("the pid lookup missed the recorded pid"));
        // A lookup that could not open the process (null) is decided the same way.
        Assert.Equal(SteamMode.Offline, SteamOnlineState.Evaluate(Running(Vdf("1")) with { SteamProcessRunning = null, RecordedPidListed = true }).Mode);
        Assert.Equal(SteamMode.Online, SteamOnlineState.Evaluate(Running(Vdf("0")) with { SteamProcessRunning = false, RecordedPidListed = true }).Mode);
    }

    [Fact]
    public void A_stale_record_is_never_vouched_for_by_some_other_steam_exe()
    {
        // After a crash the record (pid and ActiveUser) is stale while a new client starts: the recorded pid is not
        // listed, so it stays "not running" whatever other steam.exe runs.
        var stale = Running(Vdf("1")) with { SteamProcessRunning = false, RecordedPidListed = false };
        var s = SteamOnlineState.Evaluate(stale);
        Assert.Equal(SteamMode.Unknown, s.Mode);
        Assert.Contains("Steam is not running", s.Summary);
        Assert.Equal(SteamMode.Unknown, SteamOnlineState.Evaluate(stale with { RecordedPidListed = null }).Mode);
        Assert.Equal(SteamMode.Unknown, SteamOnlineState.Evaluate(stale with { SteamProcessRunning = null }).Mode);
        Assert.Equal(SteamMode.Unknown, SteamOnlineState.Evaluate(stale with { RecordedPidListed = true, ActiveProcessPid = 0 }).Mode);
        Assert.Equal(SteamMode.Unknown, SteamOnlineState.Evaluate(stale with { RecordedPidListed = true, ActiveUser = 0 }).Mode);
        Assert.Equal(SteamMode.Unknown, SteamOnlineState.Evaluate(stale with { RecordedPidListed = true, ActiveUser = 999 }).Mode);
    }

    [Fact]
    public void The_recorded_pid_name_and_the_first_look_are_in_the_signals()
    {
        var s = SteamOnlineState.Evaluate(Running(Vdf("1")) with { SteamProcessRunning = false, RecordedPidProcess = "chrome", RecordedPidListed = false, FirstLook = "pid 4242: steam.exe not running" });
        Assert.Equal(SteamMode.Unknown, s.Mode);
        Assert.Contains(s.Signals, x => x.Observed.Contains("the recorded pid is chrome"));
        Assert.Contains(s.Signals, x => x.Source == "first look" && x.Observed.Contains("4242"));
    }

    [Fact]
    public void A_steam_exe_this_user_has_no_pid_for_does_not_vouch_for_a_stale_ActiveUser()
    {
        // Verify pass: e.g. another Windows user's Steam runs; this user's ActiveProcess holds pid 0 and an old ActiveUser.
        var s = SteamOnlineState.Evaluate(Running(Vdf("1")) with { ActiveProcessPid = 0, SteamProcessRunning = true });
        Assert.Equal(SteamMode.Unknown, s.Mode);
        Assert.Contains("records no running client", s.Summary);
        Assert.Equal(SteamMode.Unknown, SteamOnlineState.Evaluate(Running(Vdf("1")) with { ActiveProcessPid = null }).Mode);
    }

    [Fact]
    public void No_registry_is_unknown()
    {
        var s = SteamOnlineState.Evaluate(new SteamProbeInputs { LoginUsersVdf = Vdf("1"), RegistryError = "not Windows" });
        Assert.Equal(SteamMode.Unknown, s.Mode);
    }

    [Fact]
    public void Missing_unreadable_or_broken_files_are_unknown()
    {
        Assert.Equal(SteamMode.Unknown, SteamOnlineState.Evaluate(Running(Vdf("1")) with { LoginUsersVdf = null }).Mode);
        Assert.Equal(SteamMode.Unknown, SteamOnlineState.Evaluate(Running(Vdf("1")) with { LoginUsersError = "access denied" }).Mode);
        Assert.Equal(SteamMode.Unknown, SteamOnlineState.Evaluate(Running("\"users\" { \"1\" { \"WantsOfflineMode\" \"1\" ")).Mode);
        Assert.Equal(SteamMode.Unknown, SteamOnlineState.Evaluate(Running("\"config\" { }")).Mode);
        Assert.Equal(SteamMode.Unknown, SteamOnlineState.Evaluate(Running("\"users\" { }")).Mode);
    }

    [Fact]
    public void An_odd_flag_value_is_unknown()
    {
        Assert.Equal(SteamMode.Unknown, SteamOnlineState.Evaluate(Running(Vdf("yes"))).Mode);
    }

    [Fact]
    public void Older_lower_case_keys_comments_and_escapes_parse()
    {
        string vdf = $$"""
            // written by an older client
            "users"
            {
            	"{{Mike64}}"
            	{
            		"accountname"		"play\"er"
            		"wantsofflinemode"		"1"
            		"mostrecent"		"1"
            	}
            }
            """;
        var users = SteamOnlineState.LoginUser.Parse(vdf);
        Assert.Single(users);
        Assert.Equal("play\"er", users[0].AccountName);
        Assert.True(users[0].WantsOffline);
        Assert.True(users[0].MostRecent);
        Assert.Equal(SteamMode.Offline, SteamOnlineState.Evaluate(Running(vdf)).Mode);
    }

    [Fact]
    public void The_real_probe_never_throws_and_fails_closed_without_Steam()
    {
        string dir = Directory.CreateTempSubdirectory("dsc-steam-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "config"));
            File.WriteAllText(Path.Combine(dir, "config", "loginusers.vdf"), Vdf("1"));
            var inputs = SteamSources.Read(dir);
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(dir, inputs.SteamRoot);
                Assert.NotNull(inputs.LoginUsersVdf);
                Assert.False(inputs.RegistryAvailable);
            }
            var s = SteamOnlineState.Probe(dir);
            if (!OperatingSystem.IsWindows()) Assert.Equal(SteamMode.Unknown, s.Mode);
            // Every real probe is logged with what it saw (here into the test host's DSC_DATA_DIR temp folder).
            Assert.Contains(s.Summary, File.ReadAllText(SteamOnlineState.LogPath));
            if (!OperatingSystem.IsWindows()) Assert.Equal(SteamMode.Unknown, SteamOnlineState.Probe(Path.Combine(dir, "nope")).Mode);
        }
        finally { Directory.Delete(dir, true); }
    }
}
