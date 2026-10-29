using DSCollection.Core.Model;
using DSCollection.Core.Online;
using Xunit;

namespace DSCollection.Core.Tests.Online;

public sealed class IniFileTests
{
    private const string Ds3Sample =
        "[GAMEPLAY]\r\n\r\n; Invaders ...\r\nallow_invaders = 1\r\n\r\n[PASSWORD]\r\n\r\n; Session password\r\ncooppassword = \r\n\r\n" +
        "[SAVE]\r\n\r\n;Your save file extension\r\nsave_file_extension = co2\r\n\r\n[LANGUAGE]\r\n\r\nmod_language_override =";

    [Fact]
    public void Set_ReplacesValueAndKeepsComments()
    {
        var ini = IniFile.Parse(Ds3Sample);
        ini.Set("PASSWORD", "cooppassword", "DSCollection-1-abc");
        ini.Set("SAVE", "save_file_extension", "dscol");

        var text = ini.ToString();
        Assert.Contains("; Session password", text);
        Assert.Contains("cooppassword = DSCollection-1-abc", text);
        Assert.Contains("save_file_extension = dscol", text);
        Assert.Equal("1", ini.Get("GAMEPLAY", "allow_invaders"));
        Assert.Equal("", ini.Get("LANGUAGE", "mod_language_override"));
    }

    [Fact]
    public void Get_DoesNotReadKeysFromOtherSections()
    {
        var ini = IniFile.Parse("[A]\nkey = 1\n[B]\nother = 2");
        Assert.Null(ini.Get("B", "key"));
    }

    [Fact]
    public void Set_AddsMissingKeyInsideSectionAndMissingSectionAtEnd()
    {
        var ini = IniFile.Parse("[PASSWORD]\n; comment\n\n[SAVE]\nx = 1");
        ini.Set("PASSWORD", "cooppassword", "p");
        ini.Set("NEW", "k", "v");

        var lines = ini.ToString().Split("\r\n");
        Assert.Equal("cooppassword = p", lines[2]);
        Assert.Equal("[NEW]", lines[^2]);
        Assert.Equal("v", ini.Get("NEW", "k"));
    }

    [Fact]
    public void Set_RejectsLineBreaks() =>
        Assert.Throws<ArgumentException>(() => IniFile.Parse("[A]").Set("A", "k", "a\nb"));
}

public sealed class CollectionPasswordTests
{
    [Fact]
    public void SameFilesGiveSamePassword_ChangedFileChangesIt()
    {
        var a = TempDir();
        var b = TempDir();
        File.WriteAllText(Path.Combine(a, "regulation.bin"), "x");
        File.WriteAllText(Path.Combine(b, "regulation.bin"), "x");

        var pa = CollectionPassword.FromModFiles("0.1.0", a);
        Assert.Equal(pa, CollectionPassword.FromModFiles("0.1.0", b));
        Assert.StartsWith("DSCollection-010-", pa);

        File.WriteAllText(Path.Combine(b, "regulation.bin"), "y");
        Assert.NotEqual(pa, CollectionPassword.FromModFiles("0.1.0", b));
        Assert.NotEqual(pa, CollectionPassword.FromModFiles("0.2.0", a));
    }

    internal static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dsc-online-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}

public sealed class SeamlessCoopSessionTests
{
    [Fact]
    public void Detect_RequiresLauncherDllAndIni()
    {
        var dir = CollectionPasswordTests.TempDir();
        Assert.Null(SeamlessCoopInstall.Detect(Game.Ds3, dir));

        var install = FakeInstall(dir, Game.Ds3);
        Assert.NotNull(install);
        Assert.EndsWith("ds3sc_launcher.exe", install.LauncherPath);
    }

    [Fact]
    public void Configure_WritesPasswordAndExtension()
    {
        var install = FakeInstall(CollectionPasswordTests.TempDir(), Game.Ds2);
        var session = new SeamlessCoopSession(install, "DSCollection-010-aabbccddeeff");

        Assert.False(session.IsConfigured());
        session.Configure();
        Assert.True(session.IsConfigured());
    }

    [Fact]
    public void RejectsPasswordsNotFromTheCollection() =>
        Assert.Throws<ArgumentException>(() =>
            new SeamlessCoopSession(FakeInstall(CollectionPasswordTests.TempDir(), Game.Dsr), ""));

    [Fact]
    public void CoopSavePath_SwapsExtension() =>
        Assert.Equal(Path.Combine("saves", "DS30000.dscol"), SeamlessCoopSession.CoopSavePath(Path.Combine("saves", "DS30000.sl2")));

    private static SeamlessCoopInstall FakeInstall(string dir, Game game)
    {
        var mod = SeamlessCoopGame.For(game);
        Directory.CreateDirectory(Path.Combine(dir, mod.ModFolder));
        File.WriteAllText(Path.Combine(dir, mod.LauncherExe), "");
        File.WriteAllText(Path.Combine(dir, mod.ModFolder, mod.DllName), "");
        File.WriteAllText(Path.Combine(dir, mod.ModFolder, mod.SettingsIni),
            "[PASSWORD]\r\ncooppassword = \r\n\r\n[SAVE]\r\nsave_file_extension = co2\r\n");
        return SeamlessCoopInstall.Detect(game, dir)!;
    }
}

public sealed class PartyCodeTests
{
    [Fact]
    public void New_IsValidAndNormalizesToItself()
    {
        var code = PartyCode.New();
        Assert.Equal(PartyCode.Length, code.Length);
        Assert.Equal(code, PartyCode.Normalize(code));
    }

    [Theory]
    [InlineData("abc-234", "ABC234")]
    [InlineData(" k7m p2q ", "K7MP2Q")]
    [InlineData("ABCDE0", null)]
    [InlineData("ABC", null)]
    [InlineData(null, null)]
    public void Normalize(string? input, string? expected) =>
        Assert.Equal(expected, PartyCode.Normalize(input));

    [Fact]
    public void Apply_AppendsCodeOrKeepsOpenPool()
    {
        Assert.Equal("DSCollection-010-aabbccddeeff", PartyCode.Apply("DSCollection-010-aabbccddeeff", null));
        Assert.Equal("DSCollection-010-aabbccddeeff-ABC234", PartyCode.Apply("DSCollection-010-aabbccddeeff", "abc-234"));
        Assert.Throws<ArgumentException>(() => PartyCode.Apply("DSCollection-010-aabbccddeeff", "bad"));
    }
}
