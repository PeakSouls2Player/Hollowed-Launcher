using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using Xunit;

namespace DSCollection.Core.Tests.Launch;

public sealed class AutoBootSettingsTests
{
    [Fact]
    public void ToIni_WritesEveryKeyTheDllReads()
    {
        var ini = AutoBootSettings.DefaultFor(Game.Ds2).ToIni();

        Assert.Contains("[autoboot]\r\n", ini);
        Assert.Contains("buttons = START,A\r\n", ini);
        Assert.Contains("keys = RETURN\r\n", ini);
        Assert.Contains("hide = alpha\r\n", ini);
        foreach (var key in new[] { "enabled", "skip_logos", "autoload", "input", "interval_ms", "hold_ms", "start_delay_ms", "timeout_ms", "settle_ms", "hide", "mute" })
            Assert.Contains($"\r\n{key} = ", ini);
    }

    [Fact]
    public void ToIni_PatchesLogosOnlyWhenOfflineIsConfirmed()
    {
        Assert.Contains("skip_logos = 0\r\n", new AutoBootSettings().ToIni());
        Assert.Contains("skip_logos = 1\r\n", new AutoBootSettings { OfflineConfirmed = true }.ToIni());
        Assert.Contains("skip_logos = 0\r\n", new AutoBootSettings { OfflineConfirmed = true, SkipLogos = false }.ToIni());
    }

    [Fact]
    public void Embed_writes_its_own_section_only_when_on()
    {
        Assert.DoesNotContain("[embed]", new AutoBootSettings().ToIni());
        Assert.Contains("[embed]\r\nenabled = 1\r\n", new AutoBootSettings { Embed = true }.ToIni());
    }

    [Fact]
    public void ExtraIni_is_appended_last_with_crlf_and_absent_by_default()
    {
        Assert.Equal(new AutoBootSettings().ToIni(), new AutoBootSettings { ExtraIni = " \n" }.ToIni());
        var ini = new AutoBootSettings { ExtraIni = "[save]\nredirect = C:\\kit.sl2\n[test]\r\nafter_world = RB" }.ToIni();
        Assert.EndsWith("[serverblock]\r\nmode = all\r\nrequired = 1\r\n[save]\r\nredirect = C:\\kit.sl2\r\n[test]\r\nafter_world = RB\r\n", ini);
    }

    [Fact]
    public void ToIni_TurnsOnDs3CastsOnlyForDs3()
    {
        Assert.Contains("[casts]\r\nenabled = 1\r\n", AutoBootSettings.DefaultFor(Game.Ds3).ToIni());
        Assert.DoesNotContain("[casts]", AutoBootSettings.DefaultFor(Game.Ds2).ToIni());
        Assert.DoesNotContain("[casts]", AutoBootSettings.DefaultFor(Game.Dsr).ToIni());
    }

    [Fact]
    public void ToIni_TurnsOnTheAttunePageOnlyForDsr()
    {
        Assert.Contains("[attune]\r\npage = 1\r\n", AutoBootSettings.DefaultFor(Game.Dsr).ToIni());
        Assert.DoesNotContain("[attune]", AutoBootSettings.DefaultFor(Game.Ds2).ToIni());
        Assert.DoesNotContain("[attune]", AutoBootSettings.DefaultFor(Game.Ds3).ToIni());
    }

    [Fact]
    public void ToIni_WritesTheWarpOnlyWhenABonfireIsSet()
    {
        Assert.DoesNotContain("warp_bonfire", AutoBootSettings.DefaultFor(Game.Ds3).ToIni());
        var ini = BonfireBoot.Ds3(AutoBootSettings.DefaultFor(Game.Ds3), 14000000).ToIni();
        Assert.Contains("warp_bonfire = 4002950\r\n", ini);
        Assert.Contains("warp_flag = 14000000\r\n", ini);
        Assert.Contains("reveal_delay_ms = 1500\r\n", ini);
        Assert.DoesNotContain("warp_raw", ini);
    }

    [Fact]
    public void ToIni_RawWarpSkipsTheFlag()
    {
        var ini = BonfireBoot.Raw(AutoBootSettings.DefaultFor(Game.Ds3), 4001950).ToIni();
        Assert.Contains("warp_bonfire = 4001950\r\nwarp_raw = 1\r\n", ini);
        Assert.DoesNotContain("warp_flag", ini);
    }

    [Theory]
    [InlineData(Game.Ds2, 4650, 4650)]       // The Far Fire, Majula
    [InlineData(Game.Dsr, 1022960, 1021960)] // Firelink Shrine: the save's id is the entity + 1000
    public void ToIni_LitFromSaveWarpsWithNoLitCheck(Game game, int saveId, int warp)
    {
        var ini = BonfireBoot.LitFromSave(AutoBootSettings.DefaultFor(game), game, saveId).ToIni();
        Assert.Contains($"warp_bonfire = {warp}\r\nwarp_raw = 1\r\n", ini);
        Assert.DoesNotContain("warp_flag", ini);
    }

    [Fact]
    public void LitFromSave_RefusesDs3AndBadIds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => BonfireBoot.LitFromSave(AutoBootSettings.DefaultFor(Game.Ds3), Game.Ds3, 4002950));
        Assert.Throws<ArgumentOutOfRangeException>(() => BonfireBoot.LitFromSave(AutoBootSettings.DefaultFor(Game.Dsr), Game.Dsr, 4650));
    }

    [Theory]
    [InlineData(14000000u, 4002950)] // Firelink Shrine
    [InlineData(13000005u, 3002955)] // Tower on the Wall
    [InlineData(13000009u, 3002950)] // High Wall of Lothric, the one exception
    [InlineData(13010000u, 3012950)] // Lothric Castle
    [InlineData(15110001u, 5112951)] // Filianore's Rest
    public void Ds3EntityFromLitFlag_MatchesTheGamesBonfireIds(uint flag, int entity) =>
        Assert.Equal(entity, BonfireBoot.Ds3EntityFromLitFlag(flag));

    [Fact]
    public void SaveRedirectIni_MatchesWhatTheBootConfigures()
    {
        // DS3: me3's savefile, whatever launcher.json names (the 2026-11-05 incident: -master was opened, not matched)
        Assert.Contains("match = BonfireCollection-master.sl2\r\n",
            SaveRedirectIni.Section(Game.Ds3, @"C:\run\saves\ds3\copy.sl2", "BonfireCollection-master.sl2"));
        Assert.Contains("match = BonfireCollection.sl2\r\n", SaveRedirectIni.Section(Game.Ds3, @"C:\run\c.sl2", null));
        Assert.Contains("match = DS2SOFS0000.sl2\r\n", SaveRedirectIni.Section(Game.Ds2, @"C:\run\c.sl2", "ignored.sl2"));
        Assert.Contains("match = DRAKS0005.sl2\r\n", SaveRedirectIni.Section(Game.Dsr, @"C:\run\c.sl2", null));
        // extras are added once, the configured name always stays
        var ini = SaveRedirectIni.Section(Game.Ds3, @"C:\run\c.sl2", "BonfireCollection-master.sl2", ["BonfireCollection.sl2", "bonfirecollection-master.sl2"]);
        Assert.Contains("match = BonfireCollection-master.sl2, BonfireCollection.sl2\r\n", ini);
        Assert.StartsWith("[save]\r\nredirect = C:\\run\\c.sl2\r\n", ini);
        Assert.EndsWith("required = 1\r\n", ini);
    }

    [Theory]
    [InlineData(@"C:\saves\x.sl2")]   // a path, not a name
    [InlineData("a.sl2, b.sl2")]      // a list hidden in one name
    [InlineData("a.sl2\r\nrequired = 0")]
    public void SaveRedirectIni_RefusesNamesThatAreNotOneFileName(string bad) =>
        Assert.Throws<ArgumentException>(() => SaveRedirectIni.Section(Game.Ds3, @"C:\run\c.sl2", null, [bad]));

    [Fact]
    public void ToIni_RejectsLineBreaks()
    {
        var settings = new AutoBootSettings { Input = "auto\r\nenabled = 0" };
        Assert.Throws<ArgumentException>(() => settings.ToIni());
    }
}

public sealed class BootLogTests
{
    private const string Log =
        "2026-10-29 19:00:00.000 pid=111 start game=ds3 skip_logos=1\r\n" +
        "2026-10-29 19:00:01.000 pid=222 RESULT timeout after 120000ms, 0 presses\r\n" +
        "2026-10-29 19:00:20.000 pid=111 RESULT ok after 19870ms, 6 presses\r\n" +
        "2026-10-29 19:01:00.000 pid=333 RESULT no-state after 20001ms, 0 presses\r\n";

    [Fact]
    public void FindResult_ReadsOnlyThatProcess()
    {
        Assert.Equal(BootOutcome.Ok, BootLog.FindResult(Log, 111)!.Outcome);
        Assert.Equal(BootOutcome.Timeout, BootLog.FindResult(Log, 222)!.Outcome);
        Assert.Equal(BootOutcome.NoState, BootLog.FindResult(Log, 333)!.Outcome);
        Assert.Null(BootLog.FindResult(Log, 11));
    }

    [Fact]
    public void FindResult_ParsesUnsupportedWithColon()
    {
        var result = BootLog.FindResult("x pid=5 RESULT unsupported: host is not a game\n", 5);
        Assert.Equal(BootOutcome.Unsupported, result!.Outcome);
    }

    [Fact]
    public void FindStage_ReturnsThatProcessLatestStage()
    {
        const string log = "t pid=7 STAGE boot\r\nt pid=8 STAGE world\r\nt pid=7 STAGE menus\r\nt pid=7 STAGE loading\r\n";
        Assert.Equal("loading", BootLog.FindStage(log, 7));
        Assert.Equal("world", BootLog.FindStage(log, 8));
        Assert.Null(BootLog.FindStage(log, 9));
    }

    [Fact]
    public void StageTimes_TakesEachStageFirstStampForThatProcess()
    {
        const string log =
            "2026-10-30 00:00:40.421 pid=7 STAGE boot\r\n" +
            "2026-10-30 00:00:40.758 pid=7 STAGE menus\r\n" +
            "2026-10-30 00:00:41.000 pid=8 STAGE world\r\n" +
            "2026-10-30 00:00:47.383 pid=7 STAGE loading\r\n" +
            "2026-10-30 00:01:01.150 pid=7 STAGE world\r\n";
        var times = BootLog.StageTimes(log, 7);
        Assert.Equal(4, times.Count);
        Assert.Equal(new DateTime(2026, 10, 30, 0, 0, 47, 383), times["loading"]);
        Assert.Equal(new DateTime(2026, 10, 30, 0, 1, 1, 150), times["world"]);
        Assert.Empty(BootLog.StageTimes("t pid=7 STAGE boot\n", 7));
    }
}

public sealed class BootTimelineTests
{
    [Fact]
    public void Tsv_and_description_measure_from_the_request()
    {
        var at = new DateTime(2026, 10, 30, 0, 0, 40);
        var t = new BootTimeline(Game.Ds3, at)
        {
            ProcessSeen = at.AddMilliseconds(800),
            DllLoaded = at.AddMilliseconds(1000),
            Stages = new Dictionary<string, DateTime> { ["menus"] = at.AddMilliseconds(1100), ["world"] = at.AddMilliseconds(21600) },
            Finished = at.AddMilliseconds(21700),
            Outcome = "Ok",
        };
        Assert.Equal("2026-10-30 00:00:40\tDs3\tOk\t800\t1000\t1100\t\t21600\t21700", t.ToTsv());
        Assert.Equal(BootTimeline.Header.Split('\t').Length, t.ToTsv().Split('\t').Length);
        Assert.Equal("Boot timing: process 0.8 s, DLL 1.0 s, menus 1.1 s, world 21.6 s, done 21.7 s (Ok)", t.Describe());
    }

    [Fact]
    public void AppendTo_writes_the_header_once()
    {
        var path = Path.Combine(Path.GetTempPath(), $"boot-times-{Guid.NewGuid():N}.tsv");
        try
        {
            var t = new BootTimeline(Game.Dsr, DateTime.Now) { Outcome = "Timeout" };
            t.AppendTo(path);
            t.AppendTo(path);
            var lines = File.ReadAllLines(path);
            Assert.Equal(3, lines.Length);
            Assert.Equal(BootTimeline.Header, lines[0]);
        }
        finally { File.Delete(path); }
    }
}

public sealed class KeyScriptTests
{
    [Fact]
    public void Parse_ReadsWaitsKeysAndComments()
    {
        var steps = KeyScript.Parse("# title\nwait 9000\nkey return  # confirm\n\nkey e\n");
        Assert.Equal(3, steps.Count);
        Assert.Equal(new KeyStep.Wait(9000), steps[0]);
        Assert.Equal(new KeyStep.Tap("RETURN", 0x0D), steps[1]);
        Assert.Equal(new KeyStep.Tap("E", (ushort)'E'), steps[2]);
    }

    [Theory]
    [InlineData("wait")]
    [InlineData("wait -5")]
    [InlineData("key F13")]
    [InlineData("press E")]
    public void Parse_RejectsBadLines(string script) =>
        Assert.Throws<FormatException>(() => KeyScript.Parse(script));

    [Theory]
    [InlineData(Game.Dsr)]
    [InlineData(Game.Ds2)]
    [InlineData(Game.Ds3)]
    public void DefaultScripts_Parse(Game game) => Assert.NotEmpty(KeyScript.Parse(KeyScript.DefaultFor(game)));

    [Fact]
    public void ProcessNames_MatchTheGameExecutables()
    {
        Assert.Equal("DarkSoulsRemastered", GameProcesses.ProcessName(Game.Dsr));
        Assert.Equal("DarkSoulsII", GameProcesses.ProcessName(Game.Ds2));
        Assert.Equal("DarkSoulsIII", GameProcesses.ProcessName(Game.Ds3));
    }
}
