using DSCollection.Core.Model;
using DSCollection.Core.Saves;

namespace DSCollection.Core.Tests.Saves;

/// <summary>SaveLocations on a fake user profile in a temp folder (empty files; nothing is opened).</summary>
public sealed class SaveLocationsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-saveloc-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    /// <summary>Michael's account id: the DSR folder name in his save path (observed).</summary>
    const uint Michael = 12345678;
    const uint Other = 12345;

    string Touch(string relative, DateTime? when = null)
    {
        string p = Path.Combine(_dir, relative.Replace('\\', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, "x");
        if (when is DateTime w) File.SetLastWriteTimeUtc(p, w);
        return p;
    }

    /// <summary>C:\Users\player with Documents redirected to OneDrive, as on Michael's PC.</summary>
    SaveRoots MichaelsProfile() => new(Path.Combine(_dir, "Users", "player", "OneDrive", "Documents"), Path.Combine(_dir, "Users", "player", "AppData", "Roaming"));

    [Fact]
    public void Steam_folder_names_convert_both_ways()
    {
        Assert.Equal("12345678", SaveLocations.AccountFolderName(Game.Dsr, Michael));
        Assert.Equal("0110000100bc614e", SaveLocations.AccountFolderName(Game.Ds3, Michael));
        Assert.Equal("0110000100bc614e", SaveLocations.AccountFolderName(Game.Ds2, Michael));
        Assert.Equal(Michael, SaveLocations.SteamAccountIdFromFolder(Game.Dsr, "12345678"));
        Assert.Equal(Michael, SaveLocations.SteamAccountIdFromFolder(Game.Ds3, "0110000100BC614E"));
        Assert.Equal(Michael, SaveLocations.SteamAccountIdFromFolder(Game.Ds2, "0110000100bc614e"));
        Assert.Null(SaveLocations.SteamAccountIdFromFolder(Game.Dsr, "0110000100bc614e"));
        Assert.Null(SaveLocations.SteamAccountIdFromFolder(Game.Dsr, "99999999999"));
        Assert.Null(SaveLocations.SteamAccountIdFromFolder(Game.Ds3, "12345678"));
        Assert.Null(SaveLocations.SteamAccountIdFromFolder(Game.Ds3, "021000010639e9f7"));
        Assert.Null(SaveLocations.SteamAccountIdFromFolder(Game.Ds3, "backup"));
        Assert.Equal(76561197972611406UL, new SaveAccountFolder(Game.Ds3, "", "", Michael).SteamId64);
    }

    [Fact]
    public void Roots_and_expected_paths_follow_the_documented_layout()
    {
        var r = new SaveRoots(@"C:\Users\player\OneDrive\Documents", @"C:\Users\player\AppData\Roaming");
        string S(string p) => p.Replace('\\', Path.DirectorySeparatorChar);
        Assert.Equal(Path.Combine(r.Documents, "NBGI", "DARK SOULS REMASTERED", "12345678", "DRAKS0005.sl2"), SaveLocations.ExpectedPath(Game.Dsr, Michael, r));
        Assert.Equal(Path.Combine(r.AppData, "DarkSoulsII", "0110000100bc614e", "DS2SOFS0000.sl2"), SaveLocations.ExpectedPath(Game.Ds2, Michael, r));
        Assert.Equal(Path.Combine(r.AppData, "DarkSoulsIII", "0110000100bc614e", "DS30000.sl2"), SaveLocations.ExpectedPath(Game.Ds3, Michael, r));
        Assert.EndsWith(S(@"OneDrive\Documents") + Path.DirectorySeparatorChar + Path.Combine("NBGI", "DARK SOULS REMASTERED"), SaveLocations.Root(Game.Dsr, r).Replace('\\', Path.DirectorySeparatorChar));
    }

    [Fact]
    public void Scan_lists_every_account_and_keeps_mod_and_coop_saves_apart()
    {
        var roots = MichaelsProfile();
        var t0 = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        string dsr = Touch(@"Users\player\OneDrive\Documents\NBGI\DARK SOULS REMASTERED\12345678\DRAKS0005.sl2", t0);
        string ds2a = Touch(@"Users\player\AppData\Roaming\DarkSoulsII\0110000100bc614e\DS2SOFS0000.sl2", t0.AddDays(1));
        string ds2b = Touch(@"Users\player\AppData\Roaming\DarkSoulsII\0110000100003039\DS2SOFS0000.sl2", t0.AddDays(2));
        string ds3 = Touch(@"Users\player\AppData\Roaming\DarkSoulsIII\0110000100bc614e\DS30000.sl2", t0.AddDays(3));
        string bc = Touch(@"Users\player\AppData\Roaming\DarkSoulsIII\0110000100bc614e\BonfireCollection.sl2", t0.AddDays(5));
        string bc2 = Touch(@"Users\player\AppData\Roaming\DarkSoulsIII\0110000100bc614e\BonfireCollection2.sl2", t0.AddDays(4));
        string co2 = Touch(@"Users\player\AppData\Roaming\DarkSoulsIII\0110000100bc614e\DS30000.co2", t0);
        string dscol = Touch(@"Users\player\AppData\Roaming\DarkSoulsIII\0110000100bc614e\DS30000.dscol", t0);
        Touch(@"Users\player\AppData\Roaming\DarkSoulsIII\0110000100bc614e\DS30000.sl2.bak", t0);
        Touch(@"Users\player\AppData\Roaming\DarkSoulsIII\0110000100bc614e\notes.txt", t0);
        string odd = Touch(@"Users\player\AppData\Roaming\DarkSoulsIII\old copy\DS30000.sl2", t0);

        var scan = SaveLocations.ScanAll(roots);

        Assert.Equal([dsr], scan.SavesOf(Game.Dsr).Select(s => s.Path));
        Assert.Equal([ds2b, ds2a], scan.SavesOf(Game.Ds2).Select(s => s.Path)); // newest first
        Assert.Equal([ds3, odd], scan.SavesOf(Game.Ds3).Select(s => s.Path));
        Assert.Equal([bc, bc2], scan.ModSaves.Select(s => s.Path));
        Assert.All(scan.ModSaves, s => Assert.Equal((Game.Ds3, SaveKind.Mod, (uint?)Michael), (s.Game, s.Kind, s.SteamAccountId)));
        Assert.Equal(new[] { co2, dscol }.Order(), scan.CoopSaves.Select(s => s.Path).Order());
        Assert.Equal([Other, Michael], scan.SteamAccountIds);
        Assert.Equal(Michael, scan.SavesOf(Game.Dsr)[0].SteamAccountId);
        Assert.Null(scan.SavesOf(Game.Ds3)[1].SteamAccountId);
        Assert.Contains(scan.Notes, n => n.Contains("'old copy'") && n.Contains("not named like a Steam id"));
        Assert.Equal(ds2a, scan.Newest(Game.Ds2, Michael)!.Path);
        Assert.Equal(ds2b, scan.Newest(Game.Ds2)!.Path);
        Assert.Equal(1, scan.SavesOf(Game.Dsr)[0].Length);
    }

    [Fact]
    public void Scan_of_a_user_without_saves_is_empty_with_notes()
    {
        var scan = SaveLocations.ScanAll(new SaveRoots(Path.Combine(_dir, "docs"), Path.Combine(_dir, "appdata")));
        Assert.Empty(scan.Saves);
        Assert.Empty(scan.ModSaves);
        Assert.Empty(scan.Folders);
        Assert.Equal(3, scan.Notes.Count);
        Assert.Null(SaveLocations.Pick(Game.Ds3, null, scan));
    }

    [Fact]
    public void Pick_prefers_an_existing_configured_save_then_the_newest()
    {
        var roots = MichaelsProfile();
        var t0 = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        string ds3 = Touch(@"Users\player\AppData\Roaming\DarkSoulsIII\0110000100bc614e\DS30000.sl2", t0);
        string bc = Touch(@"Users\player\AppData\Roaming\DarkSoulsIII\0110000100bc614e\BonfireCollection.sl2", t0.AddDays(1));
        string elsewhere = Touch(@"elsewhere\BonfireCollection.sl2", t0);
        var scan = SaveLocations.Scan(Game.Ds3, roots);

        Assert.Equal(ds3, SaveLocations.Pick(Game.Ds3, null, scan)!.Path); // the newest GAME save; a newer mod save is not picked by default
        Assert.Equal(ds3, SaveLocations.Pick(Game.Ds3, Path.Combine(_dir, "gone.sl2"), scan)!.Path);
        Assert.Equal(bc, SaveLocations.Pick(Game.Ds3, Path.Combine(_dir, "gone.sl2"), scan, includeModSaves: true)!.Path); // SaveLocator.Pick's rule
        var picked = SaveLocations.Pick(Game.Ds3, bc, scan)!;
        Assert.Equal((bc, SaveKind.Mod, (uint?)Michael), (picked.Path, picked.Kind, picked.SteamAccountId));
        var other = SaveLocations.Pick(Game.Ds3, elsewhere, scan)!;
        Assert.Equal((elsewhere, SaveKind.Mod, (uint?)null), (other.Path, other.Kind, other.SteamAccountId));
    }

    [Fact]
    public void ForProfile_finds_a_OneDrive_Documents_that_holds_NBGI()
    {
        string profile = Path.Combine(_dir, "Users", "player");
        Assert.Equal(Path.Combine(profile, "Documents"), SaveRoots.ForProfile(profile).Documents);
        Directory.CreateDirectory(Path.Combine(profile, "OneDrive", "Documents", "NBGI"));
        var r = SaveRoots.ForProfile(profile);
        Assert.Equal(Path.Combine(profile, "OneDrive", "Documents"), r.Documents);
        Assert.Equal(Path.Combine(profile, "AppData", "Roaming"), r.AppData);
    }

    [Fact]
    public void Current_user_folders_resolve()
    {
        // Round 6 isolation: in a test host the user folders are the run's own (under DSC_DATA_DIR), never the real ones.
        var r = SaveRoots.Current();
        Assert.False(string.IsNullOrEmpty(r.AppData));
        Assert.StartsWith(TestDataIsolation.DataDirectory, r.AppData);
        Assert.StartsWith(TestDataIsolation.DataDirectory, r.Documents);
        Assert.Equal(r.AppData, KnownFolders.RoamingAppData());
        if (OperatingSystem.IsWindows())   // the shell's answer itself is a string only and still the real folder
            Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), KnownFolders.Get(KnownFolders.RoamingAppDataId));
        else Assert.Null(KnownFolders.Get(KnownFolders.DocumentsId));
    }
}
