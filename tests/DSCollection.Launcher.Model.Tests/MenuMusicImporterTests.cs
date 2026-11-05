using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Themes;

namespace DSCollection.Launcher.Model.Tests;

public class MenuMusicImporterTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("menu-music-test").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    string Exe(Game g) => Path.Combine(_dir, "games", g.ToString());
    string Theme(Game g) => Path.Combine(_dir, "themes", g.ToString());

    /// <summary>A fake vgmstream: -m answers with <paramref name="streamName"/>, a decode writes a small WAV at -o.</summary>
    MenuMusicImporter Importer(List<string[]> calls, string streamName = "m000000001") => new(Exe, Theme)
    {
        Vgmstream = Path.Combine(_dir, "vgmstream-cli.exe"),
        Run = (_, args, _, _) =>
        {
            calls.Add(args.ToArray());
            if (args[0] == "-m") return (0, $"sample rate: 48000 Hz\nstream name: {streamName}\n");
            string o = args[args.ToList().IndexOf("-o") + 1];
            File.WriteAllBytes(o, [.. "RIFF"u8, 0, 0, 0, 0, .. "WAVE"u8, .. new byte[100]]);
            return (0, "");
        },
    };

    void Bank(Game g)
    {
        string path = Path.Combine(Exe(g), MenuMusicImporter.SourceOf(g).RelativeToExeDir);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(_dir, "vgmstream-cli.exe"), []);
    }

    [Fact]
    public void Source_table_names_each_games_menu_theme()
    {
        Assert.Equal([Game.Ds3, Game.Ds2, Game.Dsr], MenuMusicImporter.Sources.Select(s => s.Game));
        Assert.Equal(new MenuMusicSource(Game.Ds3, @"sound\fdp_smain.fsb", 4, "m000000001"), MenuMusicImporter.SourceOf(Game.Ds3));
        Assert.Equal(new MenuMusicSource(Game.Ds2, @"sound\frpg2_smain.fsb", 4, "m000000002"), MenuMusicImporter.SourceOf(Game.Ds2));
        Assert.Equal(new MenuMusicSource(Game.Dsr, @"sound\frpg_smain.fsb", 2, "config"), MenuMusicImporter.SourceOf(Game.Dsr));
    }

    [Theory]
    [InlineData("music.ogg")]
    [InlineData("music.mp3")]
    [InlineData("music.wav")]
    public void Existing_music_is_never_touched(string name)
    {
        Bank(Game.Ds3);
        Directory.CreateDirectory(Theme(Game.Ds3));
        string mine = Path.Combine(Theme(Game.Ds3), name);
        File.WriteAllText(mine, "the player's own");
        var calls = new List<string[]>();

        var r = Importer(calls).Import(Game.Ds3);

        Assert.Equal(MenuMusicState.AlreadyThere, r.State);
        Assert.Empty(calls);
        Assert.Equal("the player's own", File.ReadAllText(mine));
        Assert.Single(Directory.GetFiles(Theme(Game.Ds3)));
    }

    [Fact]
    public void Missing_music_is_decoded_into_music_wav()
    {
        Bank(Game.Ds2);
        var calls = new List<string[]>();

        var r = Importer(calls, "m000000002").Import(Game.Ds2);

        Assert.Equal(MenuMusicState.Imported, r.State);
        Assert.Equal(["music.wav"], Directory.GetFiles(Theme(Game.Ds2)).Select(Path.GetFileName));
        Assert.Equal(["-m", "-s", "4"], calls[0][..3]);
        Assert.Equal(["-i", "-s", "4", "-o"], calls[1][..4]);
        Assert.EndsWith(@"sound\frpg2_smain.fsb", calls[1][^1]);
    }

    [Fact]
    public void An_fsb4_stream_path_matches_by_its_name()
    {
        Bank(Game.Dsr);
        var calls = new List<string[]>();

        var r = Importer(calls, "bank/frpg_smain/config.wav").Import(Game.Dsr);

        Assert.Equal(MenuMusicState.Imported, r.State);
        Assert.Equal(["-i", "-s", "2", "-o"], calls[1][..4]);
    }

    [Fact]
    public void A_bank_whose_stream_is_not_the_menu_theme_is_left_alone()
    {
        Bank(Game.Dsr);
        var calls = new List<string[]>();

        var r = Importer(calls, "proto-opening").Import(Game.Dsr);

        Assert.Equal(MenuMusicState.NoSource, r.State);
        Assert.Single(calls);
        Assert.False(Directory.Exists(Theme(Game.Dsr)) && Directory.EnumerateFileSystemEntries(Theme(Game.Dsr)).Any());
    }

    [Fact]
    public void Games_that_are_not_installed_are_a_status_not_an_error()
    {
        var calls = new List<string[]>();

        var results = Importer(calls).ImportMissing();

        Assert.All(results, r => Assert.Equal(MenuMusicState.NotInstalled, r.State));
        Assert.Empty(calls);
    }

    [Fact]
    public void A_failed_decode_leaves_no_file()
    {
        Bank(Game.Ds3);
        var importer = new MenuMusicImporter(Exe, Theme)
        {
            Vgmstream = Path.Combine(_dir, "vgmstream-cli.exe"),
            Run = (_, args, _, _) => args[0] == "-m" ? (0, "stream name: m000000001") : (1, "error"),
        };

        var r = importer.Import(Game.Ds3);

        Assert.Equal(MenuMusicState.Failed, r.State);
        Assert.Empty(Directory.GetFiles(Theme(Game.Ds3)));
    }
}
