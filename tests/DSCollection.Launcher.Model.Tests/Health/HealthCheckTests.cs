using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Health;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Tests.Health;

public sealed class HealthCheckTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("dsc-health-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    string P(params string[] parts) => Path.Combine([_root, .. parts]);

    static string Touch(string path, byte[]? bytes = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes ?? [1]);
        return path;
    }

    /// <summary>A minimal x64 PE: one section at RVA 0x1000, an export table naming <paramref name="exports"/> (all at RVA 0x1000).</summary>
    internal static byte[] FakeDll(ushort machine = 0x8664, params string[] exports)
    {
        var d = new byte[0x600];
        d[0] = (byte)'M'; d[1] = (byte)'Z';
        const int pe = 0x80;
        BitConverter.GetBytes(pe).CopyTo(d, 0x3C);
        BitConverter.GetBytes(0x00004550).CopyTo(d, pe);
        BitConverter.GetBytes(machine).CopyTo(d, pe + 4);
        BitConverter.GetBytes((ushort)1).CopyTo(d, pe + 6);
        BitConverter.GetBytes((ushort)240).CopyTo(d, pe + 20);
        int opt = pe + 24;
        BitConverter.GetBytes((ushort)0x20B).CopyTo(d, opt);
        BitConverter.GetBytes(0x1000).CopyTo(d, opt + 32);  // section alignment
        BitConverter.GetBytes(0x200).CopyTo(d, opt + 36);   // file alignment
        BitConverter.GetBytes(0x2000).CopyTo(d, opt + 56);  // size of image
        BitConverter.GetBytes(0x200).CopyTo(d, opt + 60);   // size of headers
        BitConverter.GetBytes(16).CopyTo(d, opt + 108);     // data directories
        int sec = opt + 240;
        ".text\0\0\0"u8.CopyTo(d.AsSpan(sec));
        BitConverter.GetBytes(0x400).CopyTo(d, sec + 8);   // virtual size
        BitConverter.GetBytes(0x1000).CopyTo(d, sec + 12); // RVA
        BitConverter.GetBytes(0x400).CopyTo(d, sec + 16);  // raw size
        BitConverter.GetBytes(0x200).CopyTo(d, sec + 20);  // raw offset
        if (exports.Length == 0) return d;
        BitConverter.GetBytes(0x1000).CopyTo(d, opt + 112);
        BitConverter.GetBytes(0x100).CopyTo(d, opt + 116);
        int dir = 0x200;
        BitConverter.GetBytes(exports.Length).CopyTo(d, dir + 24);
        BitConverter.GetBytes(exports.Length).CopyTo(d, dir + 20);
        BitConverter.GetBytes(0x1100).CopyTo(d, dir + 28);  // functions
        BitConverter.GetBytes(0x1140).CopyTo(d, dir + 32);  // names
        BitConverter.GetBytes(0x1160).CopyTo(d, dir + 36);  // ordinals
        for (int i = 0; i < exports.Length; i++)
        {
            BitConverter.GetBytes(0x1000).CopyTo(d, 0x300 + 4 * i);
            BitConverter.GetBytes((ushort)i).CopyTo(d, 0x360 + 2 * i);
        }
        int str = 0x1180;
        for (int i = 0; i < exports.Length; i++)
        {
            BitConverter.GetBytes(str).CopyTo(d, 0x340 + 4 * i);
            System.Text.Encoding.ASCII.GetBytes(exports[i]).CopyTo(d, str - 0x1000 + 0x200);
            str += exports[i].Length + 1;
        }
        return d;
    }

    internal static byte[] FakeRegulation(long decompressed)
    {
        var iv = Enumerable.Range(1, 16).Select(i => (byte)(i * 7)).ToArray();
        var plain = new byte[48];
        "DCX\0"u8.CopyTo(plain);
        "DCS\0"u8.CopyTo(plain.AsSpan(0x18));
        plain[0x1C] = (byte)(decompressed >> 24); plain[0x1D] = (byte)(decompressed >> 16);
        plain[0x1E] = (byte)(decompressed >> 8); plain[0x1F] = (byte)decompressed;
        var file = new byte[32 + 48 + 16];
        iv.CopyTo(file, 0);
        Ds2RegulationSize.Crypt(iv, plain).CopyTo(file, 32);
        return file;
    }

    [Fact]
    public void Ds2_regulation_size_comes_from_the_encrypted_dcx_header()
    {
        string f = Touch(P("reg.dcx"), FakeRegulation(0x9CF47C));
        Assert.Equal(0x9CF47C, Ds2RegulationSize.Read(f));
        Assert.Throws<InvalidDataException>(() => Ds2RegulationSize.Read(Touch(P("junk.dcx"), new byte[200])));
    }

    /// <summary>Everything in place: three installs, the mods, me3, a dscboot.dll with the block, saves, Steam offline.</summary>
    (HealthCheckOptions Options, LauncherSettings Settings) Healthy()
    {
        var s = new LauncherSettings { SteamRoot = P("steam") };
        foreach (var info in GameInfo.All)
        {
            s.For(info.Game).InstallDir = P("games", info.Short);
            Touch(s.ExePathOf(info.Game));
        }
        string dsr = Touch(P("gearport", "dsr", ModSources_DsrFile())) is var _ ? P("gearport", "dsr") : "";
        string loader = Path.GetDirectoryName(Touch(P("echoes", "loader", "dinput8.dll")))!;
        string pack = P("echoes", "pack");
        Touch(Path.Combine(pack, "loader.ini"));
        Touch(Path.Combine(pack, "title", "enc_regulation.bnd.dcx"), FakeRegulation(0x900000));
        s.ModSources = new() { [Game.Dsr] = dsr, [Game.Ds2] = loader };
        s.Ds2Pack = pack;
        s.Ds3Packages = [Directory.CreateDirectory(P("bonfire", "ds3-build")).FullName];
        s.Me3Exe = Touch(P("me3", "me3.exe"));
        var roots = new SaveRoots(P("docs"), P("appdata"));
        Touch(Path.Combine(SaveLocations.Root(Game.Dsr, roots), "12345678", "DRAKS0005.sl2"));
        Touch(Path.Combine(SaveLocations.Root(Game.Ds2, roots), "0110000100bc614e", "DS2SOFS0000.sl2"));
        Touch(Path.Combine(SaveLocations.Root(Game.Ds3, roots), "0110000100bc614e", "BonfireCollection.sl2"));
        string data = Directory.CreateDirectory(P("data")).FullName;
        Touch(Path.Combine(data, "character.json"));
        string dll = Touch(P("data", "dscboot.dll"), FakeDll(0x8664, HealthCheck.ServerBlockExport));
        var steam = new SteamOnlineState(SteamMode.Offline, "Steam is offline", []);
        return (new HealthCheckOptions
        {
            Settings = s, BootDll = dll, DataDirectory = data, SaveRoots = roots,
            Steam = () => steam, IsRunning = _ => false,
        }, s);
    }

    static string ModSources_DsrFile() => DSCollection.Core.Launch.ModSources.DsrReplacesStock[0].Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);

    [Fact]
    public void A_healthy_layout_passes_every_check()
    {
        var r = HealthCheck.Run(Healthy().Options);
        Assert.All(r.Items, i => Assert.True(i.Status == HealthStatus.Ok, $"{i.Title}: {i.Detail}"));
        Assert.Equal(HealthStatus.Ok, r.Worst);
        Assert.Contains("Server block in dscboot.dll", r.Items.Select(i => i.Title));
        Assert.Contains("DS2 regulation size", r.Items.Select(i => i.Title));
    }

    [Fact]
    public void A_boot_dll_without_the_server_block_fails_every_travel()
    {
        var (o, _) = Healthy();
        File.WriteAllBytes(o.BootDll!, FakeDll(0x8664, "SomethingElse"));
        var r = HealthCheck.Run(o);
        var row = Assert.Single(r.Items, i => i.Title == "Server block in dscboot.dll");
        Assert.Equal(HealthStatus.Fail, row.Status);
        Assert.Null(row.Game);
        Assert.NotNull(row.Fix);
        foreach (var g in new[] { Game.Dsr, Game.Ds2, Game.Ds3 }) Assert.Contains(row, r.FailuresFor(g));

        Assert.Equal(HealthStatus.Fail, HealthCheck.Run(o with { BootDll = null }).Items.Single(i => i.Title == row.Title).Status);
        File.WriteAllBytes(o.BootDll!, new byte[100]);
        Assert.Equal(HealthStatus.Fail, HealthCheck.Run(o).Items.Single(i => i.Title == row.Title).Status);
    }

    [Fact]
    public void Ds2_regulation_over_the_buffer_fails_and_near_it_warns()
    {
        var (o, s) = Healthy();
        string reg = Path.Combine(s.Ds2Pack!, "title", "enc_regulation.bnd.dcx");
        File.WriteAllBytes(reg, FakeRegulation(Ds2RegulationSize.Limit + 1));
        var row = HealthCheck.Run(o).Items.Single(i => i.Title == "DS2 regulation size");
        Assert.Equal((HealthStatus.Fail, Game.Ds2), (row.Status, row.Game));
        File.WriteAllBytes(reg, FakeRegulation(Ds2RegulationSize.Limit - 1000));
        Assert.Equal(HealthStatus.Warn, HealthCheck.Run(o).Items.Single(i => i.Title == "DS2 regulation size").Status);
    }

    [Fact]
    public void Ds2_regulation_limit_follows_the_packs_regulation_heap()
    {
        var (o, s) = Healthy();
        string pack = s.Ds2Pack!;
        string reg = Path.Combine(pack, "title", "enc_regulation.bnd.dcx");
        string ini = Path.Combine(pack, "loader.ini");
        Assert.Equal(Ds2RegulationSize.Limit, Ds2RegulationSize.LimitFor(pack));
        File.WriteAllText(ini, "[loader]\r\n; regulation_heap_mb=20\r\nregulation_heap_mb = 14\r\n");
        Assert.Equal(0xDFFFE0, Ds2RegulationSize.LimitFor(pack));
        File.WriteAllBytes(reg, FakeRegulation(10_927_160)); // GearPort's full merge (2026-10-30)
        Assert.Equal(HealthStatus.Ok, HealthCheck.Run(o).Items.Single(i => i.Title == "DS2 regulation size").Status);
        File.WriteAllText(ini, "[loader]\r\nregulation_heap_mb=10\r\n");
        Assert.Equal(HealthStatus.Fail, HealthCheck.Run(o).Items.Single(i => i.Title == "DS2 regulation size").Status);
        File.WriteAllText(ini, "[loader]\r\nregulation_heap_mb=99\r\n");
        Assert.Equal(0x1FFFFE0, Ds2RegulationSize.LimitFor(pack));
    }

    [Fact]
    public void Cross_mode_refuses_classics_ds3_save_and_a_stray_ds3_loader()
    {
        var (o, s) = Healthy();
        s.For(Game.Ds3).SavePath = Touch(Path.Combine(SaveLocations.Root(Game.Ds3, o.SaveRoots!), "0110000100bc614e", "DS30000.sl2"));
        Touch(Path.Combine(s.ExeDirOf(Game.Ds3), "dinput8.dll"));
        var r = HealthCheck.Run(o);
        Assert.Equal(HealthStatus.Fail, r.Items.Single(i => i.Title == "DS3 save").Status);
        Assert.Equal(HealthStatus.Fail, r.Items.Single(i => i.Title == "DS3 game files").Status);
        Assert.Empty(r.FailuresFor(Game.Dsr));
    }

    [Fact]
    public void Missing_things_fail_with_a_fix_and_steam_online_is_fine_in_cross_mode()
    {
        var (o, s) = Healthy();
        File.Delete(s.ExePathOf(Game.Dsr));
        File.Delete(Path.Combine(SaveLocations.Root(Game.Ds3, o.SaveRoots!), "0110000100bc614e", "BonfireCollection.sl2"));
        var r = HealthCheck.Run(o with { Steam = () => new SteamOnlineState(SteamMode.Online, "Steam is online", []), IsRunning = g => g == Game.Ds2 });
        Assert.Equal(HealthStatus.Fail, r.Items.Single(i => i.Title == "DSR game files").Status);
        Assert.Equal(HealthStatus.Fail, r.Items.Single(i => i.Title == "DS3 save").Status);
        Assert.Equal(HealthStatus.Warn, r.Items.Single(i => i.Title == "DS2 game files").Status);
        Assert.Equal(HealthStatus.Ok, r.Items.Single(i => i.Title == "Steam offline mode").Status); // the server block covers it (e7f9b44)
        Assert.All(r.Items.Where(i => i.Status != HealthStatus.Ok), i => Assert.False(string.IsNullOrWhiteSpace(i.Fix), i.Title));
        Assert.Contains("FAIL", HealthCheck.Format(r));
    }
}
