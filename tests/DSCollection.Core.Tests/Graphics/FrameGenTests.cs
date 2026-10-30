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
        public bool Set(string profile, uint id, uint value) { Values[(profile, id)] = value; return true; }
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
        Assert.True(token.Applied);
        Assert.Equal(1u, drs.Values[("Dark Souls III", FrameGen.SmoothMotionEnable)]);
        Assert.Equal(0x3u, drs.Values[("Dark Souls III", FrameGen.SmoothMotionApis)]);
        Assert.True(File.Exists(RestorePath));

        token.Restore();
        Assert.False(drs.Values.ContainsKey(("Dark Souls III", FrameGen.SmoothMotionEnable)));
        Assert.Equal(0x1u, drs.Values[("Dark Souls III", FrameGen.SmoothMotionApis)]);
        Assert.False(File.Exists(RestorePath));
    }

    [Fact]
    public void A_profile_created_for_the_boot_is_deleted_again()
    {
        var drs = new FakeDrs();
        var token = FrameGen.ApplyForBoot(Game.Dsr, true, () => drs, RestorePath);
        Assert.Equal(FrameGen.OwnProfileName(Game.Dsr), drs.FindAppProfile("DarkSoulsRemastered.exe"));
        Assert.Equal(FrameGen.AllApis, drs.Values[(FrameGen.OwnProfileName(Game.Dsr), FrameGen.SmoothMotionApis)]);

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
}
