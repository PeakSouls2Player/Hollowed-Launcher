using DSCollection.Cli;
using DSCollection.Core.Model;
using DSCollection.Core.Tests.Migration;
using DSCollection.Core.Tests.ModMount;
using DSCollection.Launcher.Model;

namespace DSCollection.Core.Tests.Cli;

/// <summary>
/// The polish audit's dsc findings (src/dsc: CharacterCommands, ModsCommand, BootCommand, DifficultyCommand). Everything
/// runs in temp folders: a copy of data/saves/DS30000.sl2 (never the original), a fake DSR install, a temp --dir and --data.
/// No game is started: every dsc boot call here stops at a usage error, before the mount.
/// </summary>
public sealed class PolishAuditCliTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-polish-").FullName;

    public void Dispose()
    {
        try { TestTree.Delete(_dir); } catch (IOException) { }
    }

    string P(params string[] parts) => Path.Combine([_dir, .. parts]);

    static (int Code, string Out, string Err) Run(Func<string[], TextWriter, TextWriter, int> command, params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        int code = command(args, o, e);
        return (code, o.ToString(), e.ToString());
    }

    /// <summary>A DS3 save of <paramref name="name"/> in a temp account folder: a copy of Michael's DS30000.sl2 when
    /// data/saves is there (only the copy is read), else a stand-in (the Collection-save rule looks at the name only).</summary>
    string Ds3Save(string name)
    {
        string path = P("DarkSoulsIII", "0110000100bc614e", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (TestData.SavesDir is { } saves) File.Copy(Path.Combine(saves, "DS30000.sl2"), path);
        else File.WriteAllText(path, "not a save");
        return path;
    }

    // ------------------------------------------------------------------ dsc character create

    [Fact]
    public void Character_create_on_classics_ds30000_refuses_instead_of_listing_slots_it_would_refuse()
    {
        string classic = Ds3Save("DS30000.sl2");
        var r = Run(CharacterCommands.Run, "character", "create", classic, "--dir", P("launcher"));

        Assert.Equal(ExitCodes.Refused, r.Code);
        Assert.DoesNotContain("--slot", r.Out, StringComparison.Ordinal);
        Assert.Contains("Collection save only", r.Err, StringComparison.Ordinal);
        Assert.Contains("BonfireCollection.sl2", r.Err, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(P("launcher"), "character.json")));
    }

    [Fact]
    public void Character_usage_names_the_collection_save_and_dsc_data_dir()
    {
        Assert.Contains("BonfireCollection.sl2", CharacterCommands.Usage, StringComparison.Ordinal);
        Assert.Contains("DS30000.sl2 is Classic's", CharacterCommands.Usage, StringComparison.Ordinal);
        Assert.Contains("DSC_DATA_DIR", CharacterCommands.Usage, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ dsc mods status

    string ModsSettings(MountFixture f)
    {
        string path = P("launcher.json");
        new LauncherSettings { ModSources = new() { [Game.Dsr] = f.DsrSource } }.Save(path);
        return path;
    }

    [Fact]
    public void Mods_status_exits_5_for_a_missing_folder()
    {
        var r = Run(ModsCommand.Run, "mods", "status", "ds2", "--install", P("no-such-install"), "--data", P("data"), "--settings", P("none.json"));
        Assert.Contains("folder not found", r.Out, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Refused, r.Code);
    }

    [GameAtRestFact(Game.Dsr)]
    public void Mods_status_exits_5_while_dsr_is_mounted_and_0_once_it_is_at_rest_again()
    {
        using var f = new MountFixture();
        string settings = ModsSettings(f);
        string[] common = ["--install", f.DsrInstall, "--data", f.DataDir, "--settings", settings];

        Assert.Equal(ExitCodes.Ok, Run(ModsCommand.Run, ["mods", "status", "dsr", .. common]).Code);
        var mount = Run(ModsCommand.Run, ["mods", "mount", "dsr", .. common]);
        Assert.True(mount.Code == ExitCodes.Ok, mount.Out + mount.Err);
        try
        {
            var status = Run(ModsCommand.Run, ["mods", "status", "dsr", .. common]);
            Assert.Contains("NOT clean", status.Out, StringComparison.Ordinal);
            Assert.Equal(ExitCodes.Refused, status.Code);
        }
        finally
        {
            var un = Run(ModsCommand.Run, ["mods", "unmount", "dsr", .. common]);
            Assert.True(un.Code == ExitCodes.Ok, un.Out + un.Err);
        }
        Assert.Equal(ExitCodes.Ok, Run(ModsCommand.Run, ["mods", "status", "dsr", .. common]).Code);
    }

    // ------------------------------------------------------------------ dsc boot and dsc difficulty: usage errors

#pragma warning disable CA1416 // BootCommand is Windows-only for the boot; these calls stop at the argument check
    static (int Code, string Err) Boot(params string[] args)
    {
        var e = new StringWriter();
        int code = BootCommand.Run(args, e);
        return (code, e.ToString());
    }

    [Theory]
    [InlineData("unknown option '--bogus'", "boot", "dsr", "--bogus")]
    [InlineData("unknown game 'dsx'", "boot", "dsx")]
    [InlineData("--interval", "boot", "dsr", "--interval", "abc")]
    [InlineData("--hold needs a value", "boot", "dsr", "--hold")]
    [InlineData("do not go together", "boot", "dsr", "--classic", "--no-mods")]
    [InlineData("--early-inject only applies to --start direct", "boot", "dsr", "--early-inject", "on")]
    [InlineData("--early-inject is on or off, not 'yes'", "boot", "dsr", "--start", "direct", "--early-inject", "yes")]
    public void Boot_usage_errors_are_one_line_and_exit_1(string why, params string[] args)
    {
        var r = Boot(args);
        Assert.Equal(1, r.Code);
        Assert.StartsWith("dsc boot: ", r.Err, StringComparison.Ordinal);
        if (why != "--interval") Assert.Contains(why, r.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Boot_ds3_with_start_direct_is_refused_before_anything_happens()
    {
        var r = Boot("boot", "ds3", "--start", "direct", "--offline");
        Assert.Equal(1, r.Code);
        Assert.Contains("--start direct is for DSR and DS2", r.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("Ds3 is not started directly", r.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Boot_usage_lists_and_explains_every_option()
    {
        // A CRLF checkout turns the raw string's line breaks into \r\n: compare on \n.
        string u = BootCommand.Usage.ReplaceLineEndings("\n");
        string synopsis = u[..u.IndexOf("\n\n", StringComparison.Ordinal)];
        Assert.Contains("[--classic|--no-mods|--skip-mods]", synopsis, StringComparison.Ordinal);
        foreach (var opt in new[] { "--no-autoload", "--input", "--buttons", "--keys", "--hide", "--reveal-delay", "--classic", "--no-mods", "--skip-mods", "--early-inject" })
            Assert.Matches($@"\n\s+{opt}\s{{2,}}\S", u[synopsis.Length..]);
        Assert.Contains("DSR and DS2 only", u, StringComparison.Ordinal);
        Assert.DoesNotContain(@"%LOCALAPPDATA%\DSCollection\autoboot", u, StringComparison.Ordinal);
        Assert.Contains("DSC_DATA_DIR", u, StringComparison.Ordinal);
        Assert.Contains("DSC_DATA_DIR", ModsCommand.Usage, StringComparison.Ordinal);
    }
#pragma warning restore CA1416

    [Theory]
    [InlineData("difficulty", "dsr", "scaled", "--tier")]
    [InlineData("difficulty", "dsr", "scaled", "--tier", "high")]
    public void Difficulty_tier_without_a_number_is_a_usage_error(params string[] args)
    {
        var r = Run(DifficultyCommand.Run, args);
        Assert.Equal(1, r.Code);
        Assert.Contains("--tier needs a number", r.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("files:", r.Out, StringComparison.Ordinal);   // nothing was written
    }
}
