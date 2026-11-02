using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Tests;

public class SteamLibrariesTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("steam-libraries-test").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    const string CurrentFormat = """
        "libraryfolders"
        {
        	"0"
        	{
        		"path"		"C:\\Program Files (x86)\\Steam"
        		"label"		""
        		"contentid"		"-123456789"
        		"totalsize"		"0"
        		"apps"
        		{
        			"228980"		"512"
        		}
        	}
        	"1"
        	{
        		"path"		"D:\\SteamLibrary"
        		"label"		"Games \"big\""
        		"apps"
        		{
        			"374320"		"25000000000"
        			"335300"		"12345"
        		}
        	}
        }
        """;

    const string OldFormat = """
        "LibraryFolders"
        {
        	"TimeNextStatsReport"		"1600000000"
        	"ContentStatsID"		"-42"
        	"1"		"D:\\SteamLibrary"
        	"2"		"E:\\Games\\Steam"
        }
        """;

    [Fact]
    public void ParsesEveryPathOfTheCurrentFormat()
    {
        Assert.Equal([@"C:\Program Files (x86)\Steam", @"D:\SteamLibrary"], SteamLibraries.ParseLibraryFolders(CurrentFormat));
    }

    [Fact]
    public void ParsesTheOldNumberedFormat()
    {
        Assert.Equal([@"D:\SteamLibrary", @"E:\Games\Steam"], SteamLibraries.ParseLibraryFolders(OldFormat));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a vdf")]
    [InlineData("\"libraryfolders\" { \"0\" { \"path\" ")]
    [InlineData("}}}{")]
    public void ToleratesEmptyOrBrokenFiles(string vdf)
    {
        Assert.Empty(SteamLibraries.ParseLibraryFolders(vdf));
    }

    [Fact]
    public void FindsAGameInASecondLibrary()
    {
        string steam = Path.Combine(_dir, "Steam"), second = Path.Combine(_dir, "SteamLibrary");
        Directory.CreateDirectory(Path.Combine(steam, "steamapps"));
        string ds3 = Directory.CreateDirectory(Path.Combine(second, "steamapps", "common", "DARK SOULS III")).FullName;
        File.WriteAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"),
            $"\"libraryfolders\"\n{{\n\t\"0\"\n\t{{\n\t\t\"path\"\t\t\"{steam.Replace("\\", "\\\\")}\"\n\t}}\n\t\"1\"\n\t{{\n\t\t\"path\"\t\t\"{second.Replace("\\", "\\\\")}\"\n\t}}\n}}\n");

        var libraries = SteamLibraries.Find(steam, useRegistry: false);
        Assert.Equal([steam, second], libraries);
        Assert.Equal(ds3, SteamLibraries.FindGame(libraries, "DARK SOULS III"));
        Assert.Null(SteamLibraries.FindGame(libraries, "DARK SOULS REMASTERED"));

        var settings = new LauncherSettings { SteamRoot = steam };
        Assert.Equal(ds3, settings.InstallDirOf(Game.Ds3));
        // A game in no library keeps the old default under SteamRoot.
        Assert.Equal(Path.Combine(steam, "steamapps", "common", GameInfo.Of(Game.Dsr).SteamFolder), settings.InstallDirOf(Game.Dsr));
        // An install folder the player set wins over any library.
        settings.For(Game.Ds3).InstallDir = Path.Combine(_dir, "mine");
        Assert.Equal(Path.Combine(_dir, "mine"), settings.InstallDirOf(Game.Ds3));
    }
}
