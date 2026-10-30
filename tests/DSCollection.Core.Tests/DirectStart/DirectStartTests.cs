using System.Diagnostics;
using System.Security.Cryptography;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using Starter = DSCollection.Core.Launch.DirectStart;

namespace DSCollection.Core.Tests.DirectStart;

/// <summary>
/// The direct start of DSR / DS2 (docs/research/direct-start.md): the start info, the refusals, the never-write rule for the
/// game folder, and the early-injection gate. Everything runs on temp folders; no game and no Steam are involved.
/// </summary>
public sealed class DirectStartTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-direct-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    string FakeInstall(Game game, string content = "EXE")
    {
        string exe = game == Game.Dsr
            ? Path.Combine(_dir, "DARK SOULS REMASTERED", "DarkSoulsRemastered.exe")
            : Path.Combine(_dir, "Dark Souls II Scholar of the First Sin", "Game", "DarkSoulsII.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, content);
        return exe;
    }

    /// <summary>Every file under a folder with its SHA-256 (links not followed), to prove nothing was written.</summary>
    static SortedDictionary<string, string> Manifest(string folder)
    {
        var m = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories))
            m[Path.GetRelativePath(folder, f)] = File.Exists(f) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))) : "dir";
        return m;
    }

    [Theory]
    [InlineData(Game.Dsr, "570940")]
    [InlineData(Game.Ds2, "335300")]
    public void The_start_is_the_exe_in_its_own_folder_with_the_app_id_in_the_environment_and_no_shell(Game game, string id)
    {
        string exe = FakeInstall(game);
        var si = new Starter(game, exe, () => true).StartInfo();

        Assert.Equal(Path.GetFullPath(exe), si.FileName);
        Assert.Equal(Path.GetDirectoryName(Path.GetFullPath(exe)), si.WorkingDirectory);
        Assert.False(si.UseShellExecute);
        Assert.Equal("", si.Arguments);
        Assert.Equal(id, si.Environment["SteamAppId"]);
        Assert.Equal(id, si.Environment["SteamGameId"]);
        Assert.Equal(id, si.Environment["SteamOverlayGameId"]);
        Assert.Equal(int.Parse(id), Starter.SteamAppIdOf(game));
    }

    [Fact]
    public void Ds2_starts_in_its_Game_folder_where_the_mounted_loader_is()
    {
        string exe = FakeInstall(Game.Ds2);
        Assert.Equal("Game", Path.GetFileName(new Starter(Game.Ds2, exe, () => true).WorkingDirectory));
    }

    [Fact]
    public void Ds3_and_a_missing_exe_are_refused()
    {
        Assert.Contains("me3", new Starter(Game.Ds3, FakeInstall(Game.Ds2), () => true).Problem());
        string missing = Path.Combine(_dir, "nope", "DarkSoulsRemastered.exe");
        var p = new Starter(Game.Dsr, missing, () => true).Problem();
        Assert.Contains("is not at", p);
        Assert.Contains(missing, p);
    }

    [Fact]
    public void Steam_not_running_is_refused_clearly_and_nothing_starts()
    {
        string exe = FakeInstall(Game.Dsr);
        var before = Manifest(_dir);
        var d = new Starter(Game.Dsr, exe, () => false);
        Assert.StartsWith("Steam is not running.", d.Problem());
        Assert.Contains("offline mode", d.Problem());
        var ex = Assert.Throws<InvalidOperationException>(() => d.Start());
        Assert.StartsWith("Steam is not running.", ex.Message);
        Assert.Equal(before, Manifest(_dir));

        // a probe that throws counts as not running (fail closed)
        Assert.StartsWith("Steam is not running.", new Starter(Game.Dsr, exe, () => throw new InvalidOperationException("no")).Problem());
    }

    [Fact]
    public void A_steam_appid_txt_for_another_game_is_refused_and_one_for_this_game_is_only_noted()
    {
        string exe = FakeInstall(Game.Ds2);
        string txt = Path.Combine(Path.GetDirectoryName(exe)!, "steam_appid.txt");
        var d = new Starter(Game.Ds2, exe, () => true);
        Assert.Null(d.Problem());
        Assert.Null(d.Note());

        File.WriteAllText(txt, "374320\n");
        Assert.Contains("names app 374320", d.Problem());

        File.WriteAllText(txt, "335300"); // what the ds3os loader leaves (Ds3osLauncher writes it)
        Assert.Null(d.Problem());
        Assert.Contains("already in", d.Note());
        Assert.Equal("335300", File.ReadAllText(txt)); // read, never rewritten
    }

    /// <summary>
    /// Adversarial pass: an empty exe path (an unset InstallDir handed through by a caller) is refused by Problem(); Note(),
    /// AppIdFileId() and Describe() must not throw on it either (Path.GetFullPath("") throws ArgumentException).
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_exe_path_is_refused_and_nothing_throws(string exe)
    {
        var d = new Starter(Game.Dsr, exe, () => true);
        Assert.Contains("is not at", d.Problem());
        Assert.Null(d.AppIdFileId());
        Assert.Null(d.Note());
        Assert.Contains("SteamAppId=570940", d.Describe());
        Assert.StartsWith("The DSR exe is not at", Assert.Throws<InvalidOperationException>(() => d.Start()).Message);
    }

    [Fact]
    public void Describe_names_the_exe_the_app_id_and_that_steam_must_run()
    {
        string exe = FakeInstall(Game.Dsr);
        string line = new Starter(Game.Dsr, exe, () => true).Describe();
        Assert.Contains(exe, line);
        Assert.Contains("SteamAppId=570940", line);
        Assert.Contains("Steam running", line);
    }

    /// <summary>
    /// Off Windows a shell script stands in for the exe: it records its environment and working directory outside the game
    /// folder. The game folder is byte-identical afterwards (no steam_appid.txt, nothing else), observed here on Linux.
    /// </summary>
    [Fact]
    public void A_real_start_passes_the_environment_and_folder_and_writes_nothing_into_the_game_folder()
    {
        if (OperatingSystem.IsWindows()) return; // the stand-in is a POSIX script
        string outFile = Path.Combine(_dir, "out", "seen.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
        string exe = FakeInstall(Game.Ds2,
            $"#!/bin/sh\necho \"$SteamAppId $SteamGameId $SteamOverlayGameId\" > '{outFile}.tmp'\npwd >> '{outFile}.tmp'\nmv '{outFile}.tmp' '{outFile}'\n");
        File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string install = Path.Combine(_dir, "Dark Souls II Scholar of the First Sin");
        var before = Manifest(install);

        using var p = new Starter(Game.Ds2, exe, () => true).Start();
        Assert.True(p.WaitForExit(10_000));
        var lines = File.ReadAllLines(outFile);
        Assert.Equal("335300 335300 335300", lines[0]);
        Assert.Equal(Path.GetDirectoryName(Path.GetFullPath(exe)), lines[1]);
        Assert.Equal(before, Manifest(install));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "steam_appid.txt")));
    }

    // ---------------------------------------------------------------- the early-injection gate

    static Func<Starter.GateProbe> Sequence(params Starter.GateProbe[] looks)
    {
        int i = 0;
        return () => looks[Math.Min(i++, looks.Length - 1)];
    }

    static readonly Starter.GateProbe NotYet = new(false, false, false);

    [Fact]
    public async Task The_gate_opens_when_kernel32_and_user32_are_listed()
    {
        var g = await Starter.WaitUntilInjectableAsync(Sequence(NotYet, NotYet, new(false, true, false)), TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(1), default);
        Assert.Equal("loader", g.Reason);
        Assert.False(g.Exited);
    }

    [Fact]
    public async Task The_gate_opens_when_the_game_is_input_idle()
    {
        var g = await Starter.WaitUntilInjectableAsync(Sequence(NotYet, new(false, false, true)), TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(1), default);
        Assert.Equal("input idle", g.Reason);
    }

    [Fact]
    public async Task The_gate_gives_up_waiting_at_the_cap_and_reports_an_exit()
    {
        var capped = await Starter.WaitUntilInjectableAsync(Sequence(NotYet), TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(5), default);
        Assert.Equal("cap", capped.Reason);
        Assert.InRange(capped.Waited.TotalMilliseconds, 150, 2000);

        var exited = await Starter.WaitUntilInjectableAsync(Sequence(NotYet, new(true, false, false)), TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(1), default);
        Assert.True(exited.Exited);
    }

    [Fact]
    public async Task The_gate_on_a_real_process_without_kernel32_waits_for_the_cap_and_sees_an_exit()
    {
        if (OperatingSystem.IsWindows()) return; // a Windows process always lists kernel32 and user32 at once
        using var sleeper = Process.Start(new ProcessStartInfo("sleep", "30") { UseShellExecute = false })!;
        try
        {
            var g = await Starter.WaitUntilInjectableAsync(sleeper, TimeSpan.FromMilliseconds(200));
            Assert.Equal("cap", g.Reason);
        }
        finally { sleeper.Kill(); sleeper.WaitForExit(); }
        Assert.True((await Starter.WaitUntilInjectableAsync(sleeper, TimeSpan.FromSeconds(2))).Exited);
    }

    [Fact]
    public void Options_default_to_direct_start_on_and_early_injection_off()
    {
        Assert.True(DirectStartOptions.Default.Enabled);
        // Early injection is the booter's alone (GameBooter.EarlyInjection, off by default): the options' dead copy of it,
        // which LauncherSettings filled and nothing read, is gone (polish audit).
        Assert.Null(typeof(DirectStartOptions).GetProperty("EarlyInjection"));
#pragma warning disable CA1416 // only a property is read: no Windows call
        Assert.False(new GameBooter("dscboot.dll", Path.GetTempPath()).EarlyInjection);
#pragma warning restore CA1416
        Assert.False(DirectStartOptions.Off.Enabled);
        Assert.True(Starter.Supports(Game.Dsr));
        Assert.True(Starter.Supports(Game.Ds2));
        Assert.False(Starter.Supports(Game.Ds3));
    }
}
