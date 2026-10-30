using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// Mount audit (2026-10-30): DS30000.sl2 is Classic's; DS3 Cross Mode plays only BonfireCollection.sl2 (me3's savefile).
/// Before the fix, with DS30000.sl2 newer than the Bonfire save (or a record / SavePath naming it), Classic switched it:
/// after the session the pre-session copy went back over it and that night's progress went into the launcher's store
/// (observed: the first test failed).
/// </summary>
public sealed class ClassicDs3SaveTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-classic-ds3-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void A_classic_ds3_session_leaves_its_progress_in_DS30000_sl2()
    {
        // The game's save folder (test-redirected %APPDATA%), with the Bonfire save older than DS30000.sl2 (DS3 was last
        // played from Steam / Classic). No sync-ds3.json, no SavePath in launcher.json.
        string account = Path.Combine(KnownFolders.RoamingAppData(), "DarkSoulsIII", "0110000100000a17");
        Directory.CreateDirectory(account);
        string bonfire = Path.Combine(account, "BonfireCollection.sl2");
        string ds3 = Path.Combine(account, "DS30000.sl2");
        try
        {
            File.WriteAllText(bonfire, "cross save");
            File.SetLastWriteTimeUtc(bonfire, DateTime.UtcNow.AddDays(-1));
            File.WriteAllText(ds3, "classic save before the session");

            var settings = new LauncherSettings { SteamRoot = Path.Combine(_dir, "steam") };
            string? collectionSave = ClassicFiles.CollectionSaveOf(Game.Ds3, settings, launcherDirectory: Path.Combine(_dir, "launcher"));
            Assert.Equal("BonfireCollection.sl2", Path.GetFileName(collectionSave));
            var entries = ClassicFiles.For(Game.Ds3, settings, collectionSave);
            Assert.DoesNotContain(entries, e => e.Id.StartsWith("save/"));

            var sw = new ProfileSwitch(Path.Combine(_dir, "profiles"), _ => false);
            Assert.True(sw.ToClassic(Game.Ds3, entries).Ok);
            File.WriteAllText(ds3, "classic progress made tonight"); // played normally
            Assert.True(sw.ToCollection(Game.Ds3).Ok);                 // SwitchBackStep after the exit

            Assert.Equal("classic progress made tonight", File.ReadAllText(ds3));
            Assert.Equal("cross save", File.ReadAllText(bonfire));
        }
        finally { Directory.Delete(account, true); }
    }

    [Fact]
    public void DS30000_sl2_is_never_a_classic_entry_whatever_names_it()
    {
        var settings = new LauncherSettings { SteamRoot = Path.Combine(_dir, "steam") };
        string account = Path.Combine(_dir, "appdata", "DarkSoulsIII", "0110000100000a17");
        // A sync record or SavePath naming DS30000.sl2 (the round-6 incident state) still switches nothing for DS3.
        Assert.DoesNotContain(ClassicFiles.For(Game.Ds3, settings, Path.Combine(account, "DS30000.sl2")), e => e.Id.StartsWith("save/"));

        // CollectionSaveOf maps it to the account folder's me3 save, honouring a custom Ds3Savefile.
        Directory.CreateDirectory(account);
        File.WriteAllText(Path.Combine(account, "DS30000.sl2"), "classic");
        settings.For(Game.Ds3).SavePath = Path.Combine(account, "DS30000.sl2");
        Assert.Equal(Path.Combine(account, "BonfireCollection.sl2"), ClassicFiles.CollectionSaveOf(Game.Ds3, settings, Path.Combine(_dir, "launcher")));
        settings.Ds3Savefile = "MyCross.sl2";
        Assert.Equal(Path.Combine(account, "MyCross.sl2"), ClassicFiles.CollectionSaveOf(Game.Ds3, settings, Path.Combine(_dir, "launcher")));

        // DSR and DS2 still switch their own save (their Cross save is the game's own file).
        Assert.Contains(ClassicFiles.For(Game.Dsr, settings, Path.Combine(_dir, "nbgi", "DRAKS0005.sl2")), e => e.Id == "save/DRAKS0005.sl2");
        Assert.Contains(ClassicFiles.For(Game.Ds2, settings, Path.Combine(_dir, "ds2", "DS2SOFS0000.sl2")), e => e.Id == "save/DS2SOFS0000.sl2");
    }
}
