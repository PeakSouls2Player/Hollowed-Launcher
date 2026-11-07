using DSCollection.Core.Common;
using DSCollection.Launcher.Model.Themes;

namespace DSCollection.Launcher.Model.Tests;

public class MenuSoundImporterTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("menu-sound-test").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    string Game => Path.Combine(_dir, "DS3", "Game");
    string Common => Path.Combine(_dir, "themes", "common");

    /// <summary>What DS3's fdp_main.fsb, read out of Data1 on its own, answers to -m per subsong (vgmstream r2168, 2026-11-07).</summary>
    static readonly Dictionary<string, string> RealNames = new()
    {
        ["3"] = "GAMESTART",
        ["209"] = "CURSOL_MOVE",
        ["210"] = "CURSOL_OK",
    };

    /// <summary>The same with fdp_main.fev beside the bank (an unpacked install): the event file's names, a shared stream's all listed.</summary>
    static readonly Dictionary<string, string> NamesWithFev = new()
    {
        ["3"] = "bank/fdp_main/GAMESTART.wav",
        ["209"] = "bank/fdp_main/cursol/CURSOL_CANCEL.wav; bank/fdp_main/cursol/CURSOL_MOVE.wav",
        ["210"] = "bank/fdp_main/cursol/CURSOL_OK.wav",
    };

    /// <summary>
    /// A fake vgmstream: -m answers with <paramref name="names"/> (the real bank's by default), a decode writes a small
    /// WAV at -o. <paramref name="extracted"/> counts reads out of the archive (which writes a fake bank).
    /// </summary>
    MenuSoundImporter Importer(List<string[]> calls, Dictionary<string, string>? names = null, List<string>? extracted = null, bool inArchive = true) =>
        new(() => Game, () => Common)
        {
            Vgmstream = Path.Combine(_dir, "vgmstream-cli.exe"),
            Run = (_, args, _, _) =>
            {
                calls.Add(args.ToArray());
                if (args[0] == "-m")
                    return (names ?? RealNames).TryGetValue(args[2], out var n) ? (0, $"sample rate: 48000 Hz\nstream name: {n}\n") : (1, "");
                string o = args[args.ToList().IndexOf("-o") + 1];
                File.WriteAllBytes(o, [.. "RIFF"u8, 0, 0, 0, 0, .. "WAVE"u8, .. new byte[100]]);
                return (0, "");
            },
            ExtractFromArchive = (exeDir, target) =>
            {
                extracted?.Add(target);
                if (!inArchive) return false;
                File.WriteAllBytes(target, [1, 2, 3]);
                return true;
            },
        };

    void Install()
    {
        Directory.CreateDirectory(Game);
        File.WriteAllBytes(Path.Combine(_dir, "vgmstream-cli.exe"), []);
    }

    static string[] Files(string dir) => Directory.Exists(dir) ? Directory.GetFiles(dir).Select(Path.GetFileName).Order().ToArray()! : [];

    [Fact]
    public void Source_table_maps_ds3s_cursor_decide_cancel_and_start()
    {
        Assert.Equal(
        [
            new("ui_move", 209, "CURSOL_MOVE"),
            new("ui_confirm", 210, "CURSOL_OK"),
            new("ui_back", 209, "CURSOL_MOVE"),
            new MenuSoundSource("ui_start", 3, "GAMESTART"),
        ], MenuSoundImporter.Sources);
        Assert.Equal("/sound/fdp_main.fsb", MenuSoundImporter.BankArchivePath);
    }

    [Fact]
    public void Stream_names_are_bare_with_or_without_the_event_file()
    {
        Assert.Equal(["CURSOL_CANCEL", "CURSOL_MOVE"], MenuSoundImporter.StreamNames(NamesWithFev["209"]));
        Assert.Equal(["CURSOL_MOVE"], MenuSoundImporter.StreamNames("CURSOL_MOVE"));
        Assert.Equal(["GAMESTART"], MenuSoundImporter.StreamNames(" bank/fdp_main/GAMESTART.wav "));
    }

    [Fact]
    public void Missing_sounds_are_decoded_from_data1_and_the_temp_bank_is_removed()
    {
        Install();
        var calls = new List<string[]>();
        var extracted = new List<string>();

        var r = Importer(calls, extracted: extracted).Import();

        Assert.Equal(MenuSoundState.Imported, r.State);
        Assert.Equal(["ui_back.wav", "ui_confirm.wav", "ui_move.wav", "ui_start.wav"], Files(Common));
        Assert.Equal(["ui_move.wav", "ui_confirm.wav", "ui_back.wav", "ui_start.wav"], r.Files);
        Assert.Contains("Data1.bdt", r.Message);
        Assert.Single(extracted);
        // Names first (one -m per distinct subsong), then one -i decode per sound, all from the extracted bank.
        Assert.Equal([["-m", "-s", "209"], ["-m", "-s", "210"], ["-m", "-s", "3"]], calls.Take(3).Select(c => c[..3]));
        Assert.Equal(["209", "210", "209", "3"], calls.Skip(3).Select(c => c[2]));
        Assert.All(calls.Skip(3), c => Assert.Equal(["-i", "-s"], c[..2]));
        Assert.All(calls, c => Assert.Equal(extracted[0], c[^1]));
        Assert.False(File.Exists(extracted[0]));
    }

    [Fact]
    public void An_unpacked_install_is_read_from_its_loose_bank()
    {
        Install();
        string loose = Path.Combine(Game, MenuSoundImporter.BankRelativeToExeDir);
        Directory.CreateDirectory(Path.GetDirectoryName(loose)!);
        File.WriteAllBytes(loose, [1, 2, 3]);
        var calls = new List<string[]>();
        var extracted = new List<string>();

        var r = Importer(calls, NamesWithFev, extracted).Import();

        Assert.Equal(MenuSoundState.Imported, r.State);
        Assert.Empty(extracted);
        Assert.All(calls, c => Assert.Equal(loose, c[^1]));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(loose));
    }

    [Theory]
    [InlineData("ui_move.wav")]
    [InlineData("ui_back.ogg")]
    public void A_sound_that_is_already_there_is_never_touched(string name)
    {
        Install();
        Directory.CreateDirectory(Common);
        string mine = Path.Combine(Common, name);
        File.WriteAllText(mine, "the player's own");
        var calls = new List<string[]>();

        var r = Importer(calls).Import();

        Assert.Equal(MenuSoundState.Imported, r.State);
        Assert.Equal("the player's own", File.ReadAllText(mine));
        Assert.DoesNotContain(Path.GetFileNameWithoutExtension(name) + ".wav", r.Files);
        Assert.Equal(3, r.Files.Count);
        Assert.Equal(3, calls.Count(c => c[0] == "-i"));
    }

    [Fact]
    public void Every_sound_there_runs_nothing()
    {
        Install();
        Directory.CreateDirectory(Common);
        foreach (var s in MenuSoundImporter.Sources) File.WriteAllText(Path.Combine(Common, s.Name + ".wav"), "x");
        var calls = new List<string[]>();
        var extracted = new List<string>();

        var r = Importer(calls, extracted: extracted).Import();

        Assert.Equal(MenuSoundState.AlreadyThere, r.State);
        Assert.Empty(calls);
        Assert.Empty(extracted);
    }

    [Fact]
    public void A_bank_from_another_version_is_left_alone_as_a_whole()
    {
        Install();
        var names = new Dictionary<string, string>(RealNames) { ["210"] = "ITEMGET" };
        var calls = new List<string[]>();

        var r = Importer(calls, names).Import();

        Assert.Equal(MenuSoundState.NoSource, r.State);
        Assert.Contains("ITEMGET", r.Message);
        Assert.DoesNotContain(calls, c => c[0] == "-i");
        Assert.Empty(Files(Common));
    }

    [Fact]
    public void No_game_no_archive_or_no_tool_is_a_status()
    {
        var calls = new List<string[]>();
        Assert.Equal(MenuSoundState.NotInstalled, Importer(calls).Import().State);

        Directory.CreateDirectory(Game);
        Assert.Equal(MenuSoundState.NoTool, Importer(calls).Import().State);

        Install();
        var r = Importer(calls, inArchive: false).Import();
        Assert.Equal(MenuSoundState.NoSource, r.State);
        Assert.Empty(calls);
        Assert.Empty(Files(Common));
    }

    [Fact]
    public void A_failed_decode_leaves_no_file()
    {
        Install();
        var importer = new MenuSoundImporter(() => Game, () => Common)
        {
            Vgmstream = Path.Combine(_dir, "vgmstream-cli.exe"),
            Run = (_, args, _, _) => args[0] == "-m" ? (0, $"stream name: {RealNames[args[2]]}\n") : (1, "error: bad stream"),
            ExtractFromArchive = (_, target) =>
            {
                File.WriteAllBytes(target, [1]);
                return true;
            },
        };

        var r = importer.Import();

        Assert.Equal(MenuSoundState.Failed, r.State);
        Assert.Contains("bad stream", r.Message);
        Assert.Empty(Files(Common));
    }

    /// <summary>The real thing, when this PC has DS3: Data1 opens with the kept key and holds the bank.</summary>
    [Fact]
    public void Data1_of_a_real_install_holds_the_bank()
    {
        const string game = @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS III\Game";
        if (!File.Exists(Path.Combine(game, "Data1.bhd"))) return;
        var archive = Ds3GameArchive.OpenData1(game)!;
        Assert.True(archive.Contains(MenuSoundImporter.BankArchivePath));
    }

    /// <summary>
    /// The whole import on this PC's real DS3 with the real vgmstream, when both are here: four WAVs of the expected
    /// lengths, no temp file left. (The bank's temp file once had a .tmp name, which vgmstream refuses to read.)
    /// </summary>
    [Fact]
    public void A_real_install_gives_the_four_sounds()
    {
        const string game = @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS III\Game";
        if (!File.Exists(Path.Combine(game, "Data1.bhd")) || MenuMusicImporter.FindVgmstream() == null) return;

        var r = new MenuSoundImporter(() => game, () => Common).Import();

        Assert.True(r.State == MenuSoundState.Imported, r.Message);
        Assert.Equal(["ui_back.wav", "ui_confirm.wav", "ui_move.wav", "ui_start.wav"], Files(Common));
        // 16-bit mono: 2 bytes a sample plus the header. CURSOL_MOVE/CANCEL 32760, CURSOL_OK 105672, GAMESTART 48455 samples.
        static long Samples(string f) => (new FileInfo(f).Length - 44) / 2;
        Assert.InRange(Samples(Path.Combine(Common, "ui_move.wav")), 32700, 32800);
        Assert.Equal(Samples(Path.Combine(Common, "ui_move.wav")), Samples(Path.Combine(Common, "ui_back.wav")));
        Assert.InRange(Samples(Path.Combine(Common, "ui_confirm.wav")), 105600, 105700);
        Assert.InRange(Samples(Path.Combine(Common, "ui_start.wav")), 48400, 48500);
    }
}
