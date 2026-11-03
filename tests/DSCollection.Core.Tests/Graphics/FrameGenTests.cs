using DSCollection.Core.Graphics;
using DSCollection.Core.Model;
using Xunit;

namespace DSCollection.Core.Tests.Graphics;

public sealed class FrameGenTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dsc-framegen-").FullName;
    private string RestorePath => Path.Combine(_dir, "framegen-restore.json");

    public void Dispose() => Directory.Delete(_dir, true);

    /// <summary>Driver profiles in memory: profile -> exes, and (profile, id) -> the profile's own value.</summary>
    private sealed class FakeDrs : IDrsSession
    {
        public readonly Dictionary<string, string> Apps = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<(string, uint), uint> Values = [];
        /// <summary>Ids SetSetting refuses, as driver 617 refuses 0xB0D384C0 (-160) and a normal process every Smooth Motion id (-137).</summary>
        public readonly HashSet<uint> Refused = [];
        public bool Saved;

        public string? FindAppProfile(string exe) => Apps.TryGetValue(exe, out var p) ? p : null;
        public bool CreateAppProfile(string profile, string exe) { Apps[exe] = profile; return true; }
        public bool DeleteProfile(string profile)
        {
            foreach (var k in Apps.Where(a => a.Value == profile).Select(a => a.Key).ToList()) Apps.Remove(k);
            foreach (var k in Values.Keys.Where(k => k.Item1 == profile).ToList()) Values.Remove(k);
            return true;
        }
        public DrsValue? Get(string profile, uint id) => Values.TryGetValue((profile, id), out var v) ? new DrsValue(v, true) : null;
        public bool Set(string profile, uint id, uint value)
        {
            if (Refused.Contains(id)) return false;
            Values[(profile, id)] = value;
            return true;
        }
        public bool Delete(string profile, uint id) { Values.Remove((profile, id)); return true; }
        public bool Save() => Saved = true;
        public void Dispose() { }
    }

    [Fact]
    public void On_then_restore_puts_an_existing_profile_back_exactly()
    {
        var drs = new FakeDrs();
        drs.Apps["DarkSoulsIII.exe"] = "Dark Souls III";
        drs.Values[("Dark Souls III", FrameGen.SmoothMotionApis)] = 0x1;

        var token = FrameGen.ApplyForBoot(Game.Ds3, true, () => drs, RestorePath);
        Assert.True(token.Applied, token.Message);
        Assert.Equal(2u, drs.Values[("Dark Souls III", FrameGen.SmoothMotion)]);
        Assert.False(drs.Values.ContainsKey(("Dark Souls III", FrameGen.SmoothMotionEnable)));
        Assert.Contains("[{\"id\":390467", File.ReadAllText(RestorePath).Replace(" ", "").Replace("\n", "").Replace("\r", ""));

        token.Restore();
        Assert.False(drs.Values.ContainsKey(("Dark Souls III", FrameGen.SmoothMotion)));
        Assert.Equal(0x1u, drs.Values[("Dark Souls III", FrameGen.SmoothMotionApis)]);
        Assert.False(File.Exists(RestorePath));
    }

    [Fact]
    public void A_value_nvidia_app_set_before_the_boot_is_put_back_not_deleted()
    {
        var drs = new FakeDrs();
        drs.Apps["DarkSoulsIII.exe"] = "Dark Souls III";
        drs.Values[("Dark Souls III", FrameGen.SmoothMotion)] = 1;
        FrameGen.ApplyForBoot(Game.Ds3, true, () => drs, RestorePath).Restore();
        Assert.Equal(1u, drs.Values[("Dark Souls III", FrameGen.SmoothMotion)]);
    }

    [Fact]
    public void A_refused_candidate_is_undone_and_the_next_one_is_kept_and_restored()
    {
        var drs = new FakeDrs();
        drs.Apps["DarkSoulsII.exe"] = "Dark Souls II";
        drs.Values[("Dark Souls II", FrameGen.SmoothMotionApis)] = 0x1;
        drs.Refused.Add(FrameGen.SmoothMotion);

        var token = FrameGen.ApplyForBoot(Game.Ds2, true, () => drs, RestorePath);
        Assert.True(token.Applied, token.Message);
        Assert.False(drs.Values.ContainsKey(("Dark Souls II", FrameGen.SmoothMotion)));
        Assert.Equal(1u, drs.Values[("Dark Souls II", FrameGen.SmoothMotionEnable)]);
        Assert.Equal(0x3u, drs.Values[("Dark Souls II", FrameGen.SmoothMotionApis)]);
        Assert.Equal([Game.Ds2], FrameGen.PendingRestores(RestorePath));

        token.Restore();
        Assert.Equal([(("Dark Souls II", FrameGen.SmoothMotionApis), 0x1u)], drs.Values.Select(kv => (kv.Key, kv.Value)));
        Assert.False(File.Exists(RestorePath));
    }

    [Fact]
    public void When_every_candidate_is_refused_the_profile_is_untouched_and_the_answer_is_unavailable()
    {
        var drs = new FakeDrs();
        drs.Apps["DarkSoulsIII.exe"] = "Dark Souls III";
        drs.Values[("Dark Souls III", FrameGen.SmoothMotionApis)] = 0x1;
        drs.Refused.UnionWith([FrameGen.SmoothMotion, FrameGen.SmoothMotionApis]); // the enable goes in, its APIs do not

        var token = FrameGen.ApplyForBoot(Game.Ds3, true, () => drs, RestorePath);
        Assert.False(token.Applied);
        Assert.True(FrameGen.IsUnavailable(token.Message), token.Message);
        Assert.StartsWith("unavailable: turn on Smooth Motion for this game in NVIDIA App", token.Message);
        Assert.Equal([(("Dark Souls III", FrameGen.SmoothMotionApis), 0x1u)], drs.Values.Select(kv => (kv.Key, kv.Value)));
        Assert.False(File.Exists(RestorePath));

        // A profile made for the boot goes again too.
        var none = new FakeDrs();
        none.Refused.UnionWith([FrameGen.SmoothMotion, FrameGen.SmoothMotionEnable]);
        Assert.False(FrameGen.ApplyForBoot(Game.Dsr, true, () => none, RestorePath).Applied);
        Assert.Empty(none.Apps);
        Assert.False(File.Exists(RestorePath));
    }

    [Fact]
    public void A_profile_created_for_the_boot_is_deleted_again()
    {
        var drs = new FakeDrs();
        var token = FrameGen.ApplyForBoot(Game.Dsr, true, () => drs, RestorePath);
        Assert.Equal(FrameGen.OwnProfileName(Game.Dsr), drs.FindAppProfile("DarkSoulsRemastered.exe"));
        Assert.Equal(2u, drs.Values[(FrameGen.OwnProfileName(Game.Dsr), FrameGen.SmoothMotion)]);

        token.Restore();
        Assert.Empty(drs.Apps);
        Assert.Empty(drs.Values);
    }

    [Fact]
    public void Leftovers_from_a_crashed_session_are_restored_at_startup_and_before_the_next_boot()
    {
        var drs = new FakeDrs();
        drs.Apps["DarkSoulsII.exe"] = "Dark Souls II";
        FrameGen.ApplyForBoot(Game.Ds2, true, () => drs, RestorePath); // never restored
        FrameGen.ApplyForBoot(Game.Ds2, true, () => drs, RestorePath).Restore();
        Assert.Empty(drs.Values);

        FrameGen.ApplyForBoot(Game.Ds2, true, () => drs, RestorePath);
        FrameGen.RestoreLeftovers(() => drs, RestorePath);
        Assert.Empty(drs.Values);
        Assert.False(File.Exists(RestorePath));
    }

    [Fact]
    public void Off_and_no_driver_leave_the_profile_alone()
    {
        var drs = new FakeDrs();
        Assert.False(FrameGen.ApplyForBoot(Game.Ds3, false, () => drs, RestorePath).Applied);
        Assert.False(FrameGen.ApplyForBoot(Game.Ds3, true, () => null, RestorePath).Applied);
        Assert.Empty(drs.Apps);
        Assert.False(drs.Saved);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 4070 Ti SUPER", true)]
    [InlineData("NVIDIA GeForce RTX 5090", true)]
    [InlineData("NVIDIA GeForce RTX 3080", false)]
    [InlineData("NVIDIA GeForce GTX 1080", false)]
    public void Supported_gpus_are_rtx_40_and_50(string name, bool supported) => Assert.Equal(supported, FrameGen.IsSupportedGpu(name));

    [Theory]
    [InlineData("""{"game":"ds3","action":"apply","nonce":"abcd1234"}""", true)]
    [InlineData("""{"game":"dsr","action":"restore","nonce":"0f3c-11aa"}""", true)]
    [InlineData("""{"game":"ds4","action":"apply","nonce":"abcd1234"}""", false)]
    [InlineData("""{"game":"DS3","action":"apply","nonce":"abcd1234"}""", false)]
    [InlineData("""{"game":"ds3","action":"set","nonce":"abcd1234"}""", false)]
    [InlineData("""{"game":"ds3","action":"apply","nonce":"short"}""", false)]
    [InlineData("""{"game":"ds3","action":"apply","nonce":"..\\..\\x1234"}""", false)]
    [InlineData("""{"game":"ds3","action":"apply"}""", false)]
    [InlineData("not json", false)]
    public void Requests_name_only_a_game_an_action_and_a_nonce(string json, bool valid) =>
        Assert.Equal(valid, FrameGenSync.Parse(json, out _) != null);

    [Fact]
    public void Sync_applies_a_request_and_answers_with_its_nonce_and_the_read_back()
    {
        var drs = new FakeDrs();
        drs.Apps["DarkSoulsIII.exe"] = "Dark Souls III";
        File.WriteAllText(Path.Combine(_dir, FrameGenSync.RequestFile), FrameGenSync.RequestJson(Game.Ds3, true, "nonce-0001"));

        var r = FrameGenSync.Run(_dir, () => drs);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(new FrameGenResult("nonce-0001", true, r.Message, "Dark Souls III", 2, null, FrameGen.SmoothMotion), FrameGenSync.ReadResult(_dir));
        Assert.False(File.Exists(Path.Combine(_dir, FrameGenSync.RequestFile)));

        File.WriteAllText(Path.Combine(_dir, FrameGenSync.RequestFile), FrameGenSync.RequestJson(Game.Ds3, false, "nonce-0002"));
        Assert.True(FrameGenSync.Run(_dir, () => drs).Ok);
        Assert.Empty(drs.Values);
    }

    [Fact]
    public void A_tampered_restore_file_never_reaches_other_profiles_or_settings()
    {
        // 2966652096 = Smooth Motion Enable, 2966161525 = Enabled APIs. One wrong thing per entry: another exe, a profile
        // that is not the exe's own, another setting id, a value out of range; 390467 = 0x5F543 out of range, mixed with
        // the legacy APIs, and twice.
        var drs = new FakeDrs();
        drs.Apps["DarkSoulsIII.exe"] = "Dark Souls III";
        drs.Apps["explorer.exe"] = "Windows Explorer";
        File.WriteAllText(RestorePath, """
            [
              {"exe":"explorer.exe","profile":"Windows Explorer","createdProfile":false,"values":[{"id":2966652096,"value":1},{"id":2966161525,"value":7}]},
              {"exe":"DarkSoulsIII.exe","profile":"Windows Explorer","createdProfile":true,"values":[{"id":2966652096,"value":1},{"id":2966161525,"value":7}]},
              {"exe":"DarkSoulsIII.exe","profile":"Dark Souls III","createdProfile":false,"values":[{"id":11037647,"value":1},{"id":2966161525,"value":7}]},
              {"exe":"DarkSoulsIII.exe","profile":"Dark Souls III","createdProfile":false,"values":[{"id":2966652096,"value":4096},{"id":2966161525,"value":7}]},
              {"exe":"DarkSoulsIII.exe","profile":"Dark Souls III","createdProfile":false,"values":[{"id":390467,"value":16}]},
              {"exe":"DarkSoulsIII.exe","profile":"Dark Souls III","createdProfile":false,"values":[{"id":390467,"value":2},{"id":2966161525,"value":7}]},
              {"exe":"DarkSoulsIII.exe","profile":"Dark Souls III","createdProfile":false,"values":[{"id":390467,"value":2},{"id":390467,"value":2}]}
            ]
            """);
        FrameGen.RestoreLeftovers(() => drs, RestorePath);
        Assert.Empty(drs.Values);
        Assert.Equal(2, drs.Apps.Count);
        Assert.False(File.Exists(RestorePath));
    }

    [Fact]
    public void The_client_gives_up_without_blocking_when_the_task_is_missing_or_silent()
    {
        Assert.Null(FrameGenTask.Request(Game.Ds3, true, TimeSpan.FromSeconds(5), () => false, _dir));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(FrameGenTask.Request(Game.Ds3, true, TimeSpan.FromMilliseconds(300), () => true, _dir));
        Assert.InRange(clock.ElapsedMilliseconds, 250, 3000);

        // An answer to an older request does not count.
        File.WriteAllText(Path.Combine(_dir, FrameGenSync.ResultFile), """{"nonce":"old-request-1","ok":true,"message":"on"}""");
        Assert.Null(FrameGenTask.Request(Game.Ds3, true, TimeSpan.FromMilliseconds(300), () => true, _dir));
    }

    [Fact]
    public void The_client_returns_the_tasks_answer()
    {
        var drs = new FakeDrs();
        var r = FrameGenTask.Request(Game.Ds2, true, TimeSpan.FromSeconds(5), () => { FrameGenSync.Run(_dir, () => drs); return true; }, _dir);
        Assert.True(r is { Ok: true, Enable: 2u, EnableId: FrameGen.SmoothMotion });
        Assert.Equal(FrameGen.OwnProfileName(Game.Ds2), r!.Profile);
    }

    [Fact]
    public void The_task_runs_the_helper_from_program_files_for_the_given_account()
    {
        string xml = FrameGenTask.TaskXml("S-1-5-21-1-2-3-1001", FrameGenTask.InstalledHelper);
        Assert.Contains("<UserId>S-1-5-21-1-2-3-1001</UserId>", xml);
        Assert.Contains("<RunLevel>HighestAvailable</RunLevel>", xml);
        Assert.DoesNotContain("<Triggers>", xml);
        Assert.Contains($"<Command>\"{FrameGenTask.InstalledHelper}\"</Command>", xml);
        Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), FrameGenTask.InstalledHelper);
    }
}