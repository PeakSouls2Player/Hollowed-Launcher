using DSCollection.Core.Launch;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Tests.ModMount;

/// <summary>The launcher's me3 profile and command line for DS3 Collection starts (docs/research/mod-mount-ds3.md).</summary>
public sealed class Me3LaunchTests : IDisposable
{
    readonly WiringFixture _f = new();

    public void Dispose() => _f.Dispose();

    Me3Launch Launch(Me3Options? o = null) =>
        new(new ModSources(_f.Settings.ModSourceRoots(), _f.DataDir),
            o ?? new Me3Options { Me3Exe = _f.Me3Exe, SaveRoot = _f.Ds3SaveRoot, IsSteamRunning = () => true, GameExe = _f.Settings.ExePathOf(Game.Ds3) },
            _f.DataDir);

    [Fact]
    public void The_profile_lists_both_packages_in_load_order_offline_with_the_collection_save()
    {
        var me3 = Launch();
        string text = me3.ProfileText();
        Assert.StartsWith("profileVersion = \"v1\"\n", text);
        Assert.Contains("start_online = false\n", text);
        Assert.Contains("disable_arxan = true\n", text);
        Assert.Contains("savefile = \"BonfireCollection.sl2\"\n", text);
        Assert.Contains("[[supports]]\ngame = \"darksouls3\"\n", text);
        Assert.Equal(["p1-bonfire", "p2-ds3-build"], me3.PackageIds());
        // TOML basic strings: a Windows path's backslashes are written doubled.
        static string Toml(string path) => "path = \"" + path.Replace(@"\", @"\\") + "\"";
        int first = text.IndexOf(Toml(_f.Ds3Bonfire), StringComparison.Ordinal);
        int second = text.IndexOf(Toml(_f.Ds3Build), StringComparison.Ordinal);
        Assert.True(first > 0 && second > first, text);
        Assert.Contains("load_after = [{ id = \"p1-bonfire\", optional = true }]", text);
        Assert.DoesNotContain("natives", text);
        Assert.Null(me3.Problem());
    }

    [Fact]
    public void Windows_paths_and_quotes_are_written_as_toml_basic_strings()
    {
        var src = new ModSources(new ModSourceRoots { Ds3Packages = [@"C:\Modding\Bonfire ""Q""\ds3-build"] }, _f.DataDir);
        string text = new Me3Launch(src, new Me3Options(), _f.DataDir).ProfileText();
        Assert.Contains(@"path = ""C:\\Modding\\Bonfire \""Q\""\\ds3-build""", text);
    }

    [Fact]
    public void The_command_line_is_launch_with_the_profile_the_game_the_exe_and_offline()
    {
        var me3 = Launch();
        var si = me3.StartInfo();
        Assert.Equal(_f.Me3Exe, si.FileName);
        Assert.Equal(["launch", "--profile", me3.ProfilePath, "--game", "darksouls3", "--exe", _f.Settings.ExePathOf(Game.Ds3), "--online=false"], si.ArgumentList);
        Assert.False(si.UseShellExecute);
        Assert.True(si.CreateNoWindow);
        Assert.True(si.RedirectStandardError);
        Assert.Equal(Path.Combine(_f.DataDir, "me3", "collection-ds3.me3"), me3.ProfilePath);
    }

    [Fact]
    public void Writing_the_profile_is_atomic_and_only_when_it_changed()
    {
        var me3 = Launch();
        string p = me3.WriteProfile();
        Assert.Equal(me3.ProfileText(), File.ReadAllText(p));
        var t = File.GetLastWriteTimeUtc(p);
        File.SetLastWriteTimeUtc(p, t.AddHours(-1));
        me3.WriteProfile();
        Assert.Equal(t.AddHours(-1), File.GetLastWriteTimeUtc(p));
        Assert.False(File.Exists(p + ".tmp"));
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("a/b.sl2", "refuses")]
    [InlineData("Bonfire", ".sl2")]
    [InlineData("DS30000.sl2", "Classic's save")]
    public void Bad_save_names_are_refused(string name, string why) =>
        Assert.Contains(why, Me3Launch.SavefileNameProblem(name));

    [Fact]
    public void Missing_prerequisites_are_problems()
    {
        Assert.Contains("Steam is not running", Launch(new Me3Options { Me3Exe = _f.Me3Exe, SaveRoot = _f.Ds3SaveRoot, IsSteamRunning = () => false }).Problem());
        Assert.Contains("not at", Launch(new Me3Options { Me3Exe = _f.P("nope.exe"), SaveRoot = _f.Ds3SaveRoot, IsSteamRunning = () => true }).Problem());
        Assert.Contains("is not in any folder", Launch(new Me3Options { Me3Exe = _f.Me3Exe, SaveRoot = _f.P("empty"), IsSteamRunning = () => true }).Problem());
        Directory.Delete(_f.Ds3Bonfire, true);
        Assert.Contains("does not exist", Launch().Problem());
        // A second account with only Classic's save is reported (me3 would copy it there if that account played).
        WiringFixture.Write(Path.Combine(_f.Ds3SaveRoot, "0110000100000001"), "DS30000.sl2", "x");
        Assert.Single(Launch().FoldersWithoutSavefile());
    }

    /// <summary>Polish audit: a missing Collection save said "Put the Collection's save there first", and nothing says how.
    /// Both refusals now name the copy to make (the files are only looked at).</summary>
    [Fact]
    public void A_missing_collection_save_says_how_to_make_it()
    {
        string account = Path.Combine(_f.P("fresh-root"), "0110000100bc614e");
        WiringFixture.Write(account, "DS30000.sl2", "classic");
        var me3 = Launch(new Me3Options { Me3Exe = _f.Me3Exe, SaveRoot = _f.P("fresh-root"), IsSteamRunning = () => true });
        string p = me3.Problem()!;
        Assert.DoesNotContain("there first", p, StringComparison.Ordinal);
        Assert.Contains($"copy {Path.Combine(account, "DS30000.sl2")} to {Path.Combine(account, "BonfireCollection.sl2")}", p, StringComparison.Ordinal);
        Assert.Contains("Classic's save stays as it is", p, StringComparison.Ordinal);

        string classic = Path.Combine(account, "DS30000.sl2");
        string why = DSCollection.Launcher.Model.Launch.CollectionSave.Problem(Game.Ds3, classic, DSCollection.Launcher.Model.Launch.SaveWriteStep.DefaultCollectionSaveName)!;
        Assert.DoesNotContain("there first", why, StringComparison.Ordinal);
        Assert.Contains($"copy {classic} (Classic's save) to {Path.Combine(account, "BonfireCollection.sl2")}", why, StringComparison.Ordinal);
        Assert.Equal("classic", File.ReadAllText(classic));
        Assert.False(File.Exists(Path.Combine(account, "BonfireCollection.sl2")));
    }

    [Fact]
    public void Start_refuses_with_the_problem_and_starts_nothing()
    {
        var me3 = Launch(new Me3Options { Me3Exe = _f.Me3Exe, SaveRoot = _f.P("empty"), IsSteamRunning = () => true });
        var ex = Assert.Throws<InvalidOperationException>(() => me3.Start());
        Assert.Contains("BonfireCollection.sl2", ex.Message);
        Assert.False(File.Exists(me3.ProfilePath));
    }

    [Fact]
    public async Task Start_drains_me3s_output_into_the_log_and_hands_back_a_separate_handle()
    {
        if (OperatingSystem.IsWindows()) return;
        File.WriteAllText(_f.Me3Exe, "#!/bin/sh\necho \"args: $*\"\necho 'ERROR fake me3 line' 1>&2\nsleep 0.2\n");
        File.SetUnixFileMode(_f.Me3Exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var me3 = Launch();
        var lines = new List<string>();
        using (var p = me3.Start(l => { lock (lines) lines.Add(l); }))
        {
            if (p != null) await p.WaitForExitAsync();
        }
        for (int i = 0; i < 50 && !(File.Exists(me3.LogPath) && File.ReadAllText(me3.LogPath).Contains("me3 exited")); i++) await Task.Delay(100);
        string log = File.ReadAllText(me3.LogPath);
        Assert.Contains("ERROR fake me3 line", log);
        Assert.Contains("args: launch --profile " + me3.ProfilePath + " --game darksouls3", log);
        Assert.Contains("--online=false", log);
        Assert.Contains("me3 exited", log);
        Assert.True(File.Exists(me3.ProfilePath));
    }

    [Fact]
    public async Task EndLeftovers_ends_only_an_me3_started_before_the_game_exited()
    {
        if (OperatingSystem.IsWindows()) return;
        File.WriteAllText(_f.Me3Exe, "#!/bin/sh\nsleep 30\n");
        File.SetUnixFileMode(_f.Me3Exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var p = Launch().Start();
        Assert.NotNull(p);
        // Started after the given time: a newer launch's me3, left alone.
        Assert.Empty(Me3Launch.EndLeftovers(DateTime.Now.AddMinutes(-1), TimeSpan.FromMilliseconds(100)));
        Assert.False(p.HasExited);
        var ended = Me3Launch.EndLeftovers(DateTime.Now.AddSeconds(1), TimeSpan.FromMilliseconds(100));
        Assert.Contains($"pid {p.Id}", Assert.Single(ended));
        await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(p.HasExited);
    }

    [Fact]
    public void Refusal_is_me3s_last_error_lines_without_terminal_colours()
    {
        // As me3 v0.13.0 printed it on the PC (2026-11-03), colours and the window-title sequence included.
        string[] output =
        [
            "\x1B[32m INFO\x1B[0m \x1B[1mrun\x1B[0m\x1B[2m:\x1B[0m \x1B[2mme3_launcher\x1B[0m\x1B[2m:\x1B[0m Launcher started",
            "\x1B[31mERROR\x1B[0m \x1B[1mrun\x1B[0m\x1B[2m:\x1B[0m\x1B[1mrequire_steam\x1B[0m\x1B[2m:\x1B[0m \x1B[2mme3_launcher::steam\x1B[0m\x1B[2m:\x1B[0m \x1B[3merror\x1B[0m\x1B[2m=\x1B[0mSteam is required to run this game",
            "\x1B]0;me3 - collection-ds3\x07",
        ];
        Assert.Equal("me3 refused to start DS3: ERROR run:require_steam: me3_launcher::steam: error=Steam is required to run this game",
            Me3Launch.Refusal(output));
        Assert.Null(Me3Launch.Refusal(["\x1B[32m INFO\x1B[0m me3: version=\"0.13.0\""]));
        Assert.Null(Me3Launch.Refusal([]));
    }
}
