using System.Diagnostics;
using System.Security.Cryptography;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Core.Tests.Migration;
using Xunit.Abstractions;

namespace DSCollection.Core.Tests.Saves;

/// <summary>
/// SaveFiles.Detect, StartingClasses, CharacterIndex and SaveReaders. The real-save facts read Michael's saves in data/saves
/// (read-only; their SHA-256 is checked before and after) and skip when the folder is absent; renamed copies go to a temp folder.
/// </summary>
public sealed class SaveFilesTests(ITestOutputHelper output) : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dsc-savefiles-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    public static TheoryData<string, Game> RealSaves => new()
    {
        { "DRAKS0005.sl2", Game.Dsr },
        { "DS2SOFS0000.sl2", Game.Ds2 },
        { "DS30000.sl2", Game.Ds3 },
        { "BonfireCollection.sl2", Game.Ds3 },
    };

    static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    // ------------------------------------------------------------ no real saves needed

    [Fact]
    public void Name_guess()
    {
        Assert.Equal(Game.Dsr, SaveFiles.GuessFromName(Path.Combine("x", "DRAKS0005.sl2")));
        Assert.Equal(Game.Ds2, SaveFiles.GuessFromName("ds2sofs0000.sl2"));
        Assert.Equal(Game.Ds3, SaveFiles.GuessFromName("DS30000.dscol"));
        Assert.Null(SaveFiles.GuessFromName("BonfireCollection.sl2"));
    }

    [Fact]
    public void Game_names_parse_the_command_line_spellings()
    {
        Assert.Equal(Game.Dsr, GameNames.Parse("DS1R"));
        Assert.Equal(Game.Ds2, GameNames.Parse("sotfs"));
        Assert.Equal(Game.Ds3, GameNames.Parse("ds3"));
        Assert.Null(GameNames.Parse("ds4"));
        Assert.Null(GameNames.Parse(null));
        Assert.Equal(("dsr", "DS2", "Dark Souls III"), (GameNames.Arg(Game.Dsr), GameNames.Short(Game.Ds2), GameNames.Full(Game.Ds3)));
    }

    [Fact]
    public void A_file_that_is_no_save_is_refused_with_every_reason()
    {
        string p = Path.Combine(_dir, "junk.sl2");
        File.WriteAllText(p, "not a save");
        var ex = Assert.Throws<InvalidDataException>(() => SaveFiles.Detect(p));
        Assert.StartsWith($"{p}: not recognised as a DSR, DS2 SotFS or DS3 save (DS3: ", ex.Message);
        Assert.Contains("; DS2: ", ex.Message);
        Assert.Contains("; DSR: ", ex.Message);
        Assert.False(SaveFiles.TryDetect(p, out var save, out string? error));
        Assert.Null(save);
        Assert.Equal(ex.Message, error);
        Assert.False(SaveFiles.TryDetect(Path.Combine(_dir, "missing.sl2"), out _, out error));
        Assert.NotNull(error);
    }

    /// <summary>A synthetic DSR save (DsrSyntheticSave), renamed so the name gives no hint: DS3 and DS2 are tried first.</summary>
    [Fact]
    public void Synthetic_dsr_save_is_detected_indexed_and_classed()
    {
        var mike = new DsrSyntheticCharacter("MIKE", [11, 8, 12, 13, 13, 11, 9, 9], 4, 1234, 0, 0, 0, 0, 3723,
            [(0x00000000, 1100000, 1)], [-1, 1100000, -1, -1, -1, -1, -1, -1, -1, -1], [], Shift: 8);
        var pyro = mike with { Name = "PYRO", ClassId = 7, SoulLevel = 1, Stats = [10, 12, 11, 12, 9, 12, 10, 8], PlayTimeSeconds = 59, Shift = 0 };
        string p = Path.Combine(_dir, "renamed.sl2");
        File.WriteAllBytes(p, DsrSyntheticSave.Build(new Dictionary<int, DsrSyntheticCharacter> { [2] = mike, [7] = pyro }));

        var save = SaveFiles.Detect(p);
        Assert.Equal(Game.Dsr, save.Game);
        Assert.Null(save.Detection.NameGuess);
        Assert.Equal([Game.Ds3, Game.Ds2], save.Detection.RejectedFirst.Select(r => r.Game));
        Assert.StartsWith("decrypts with the DSR key (file name gives no hint); rejected first: DS3: 11 entries have an impossible length prefix (wrong key); DS2: ", save.HowDetected);

        var index = CharacterIndex.Read(save);
        Assert.Equal([(2, "MIKE", 4, "Warrior", (int?)3723), (7, "PYRO", 1, "Pyromancer", (int?)59)],
            index.Characters.Select(c => (c.Slot, c.Name, c.SoulLevel, c.StartingClass, c.PlayTimeSeconds)));
        Assert.Equal("1:02:03", index[2]!.PlayTime);
        Assert.Equal("MIKE (SL 4, slot 2)", index[2]!.Label);
        Assert.Equal(new StartingClassInfo("Pyromancer", 7, "class byte +0x11E (id 7)"), StartingClasses.Of(save, 7));
        Assert.Equal(new StartingClassInfo(null, null, "slot details not readable"), StartingClasses.Of(save, 1));
        Assert.Null(CharacterIndex.Summarize(save, 0));
        Assert.Null(CharacterIndex.Summarize(save, 3));

        var full = new SaveReaders().ReadEach(save);
        Assert.Empty(full.Errors);
        Assert.Equal(full.Characters.Select(c => (c.Slot, c.Name, c.SoulLevel, c.PlayTimeSeconds)),
            index.Characters.Select(c => (c.Slot, c.Name, c.SoulLevel, c.PlayTimeSeconds)));

        var forced = SaveFiles.Detect(p, Game.Dsr);
        Assert.Equal("forced with --game dsr", forced.HowDetected);
        Assert.Equal("forced with --source-game dsr", forced.Detection.Describe("--source-game"));
        Assert.Throws<InvalidDataException>(() => SaveFiles.Detect(p, Game.Ds3));
    }

    /// <summary>
    /// A DSR slot whose data is noise (no anchor with sane stats): DsrSaveReader reports it unreadable (InvalidDataException;
    /// it was an OverflowException from its checked attribute sum before round 4). ReadEach reports that slot and still
    /// returns the others; the index flags the slot.
    /// </summary>
    [Fact]
    public void A_dsr_slot_that_overflows_the_reader_does_not_hide_the_others()
    {
        var good = new DsrSyntheticCharacter("GOOD", [11, 8, 12, 13, 13, 11, 9, 9], 4, 0, 0, 0, 0, 0, 60,
            [], [-1, -1, -1, -1, -1, -1, -1, -1, -1, -1], []);
        var noise = good with { Name = "NOISE", Stats = [int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue] };
        string p = Path.Combine(_dir, "DRAKS0005.sl2");
        File.WriteAllBytes(p, DsrSyntheticSave.Build(new Dictionary<int, DsrSyntheticCharacter> { [1] = good, [2] = noise, [3] = good }));
        var save = SaveFiles.Detect(p);

        Assert.Throws<InvalidDataException>(() => new SaveReaders().ReadSlot(save, 2));
        var read = new SaveReaders().ReadEach(save);
        Assert.Equal([1, 3], read.Characters.Select(c => c.Slot));
        Assert.Equal([2], read.Errors.Select(e => e.Slot));

        var index = CharacterIndex.Read(save);
        Assert.Equal([1, 2, 3], index.Characters.Select(c => c.Slot));
        Assert.Null(index[1]!.Problem);
        Assert.Contains("anchor pattern not found", index[2]!.Problem);
    }

    // ------------------------------------------------------------ Michael's saves

    [SavesFact]
    public void Detects_each_real_save_and_renamed_copies()
    {
        string[] expected =
        [
            "DRAKS0005.sl2|Dsr|decrypts with the DSR key (file name agrees)",
            "DS2SOFS0000.sl2|Ds2|decrypts with the DS2 key (file name agrees)",
            "DS30000.sl2|Ds3|decrypts with the DS3 key (file name agrees)",
            "BonfireCollection.sl2|Ds3|decrypts with the DS3 key (file name gives no hint)",
        ];
        var before = expected.Select(e => Sha(TestData.Save(e.Split('|')[0]))).ToList();
        foreach (var e in expected)
        {
            var parts = e.Split('|');
            var s = SaveFiles.Detect(TestData.Save(parts[0]));
            Assert.Equal(parts[1], s.Game.ToString());
            Assert.Equal(parts[2], s.HowDetected);
            Assert.Empty(s.Problems);
        }

        // A DS3 save named like a DS2 save: the DS2 key is tried first and refused.
        string fake = Path.Combine(_dir, "DS2SOFS-fake.sl2");
        File.Copy(TestData.Save("DS30000.sl2"), fake);
        var f = SaveFiles.Detect(fake);
        Assert.Equal((Game.Ds3, (Game?)Game.Ds2), (f.Game, f.Detection.NameGuess));
        Assert.StartsWith("decrypts with the DS3 key (file name suggested DS2); rejected first: DS2: ", f.HowDetected);
        Assert.Contains("USER_DATA000 does not decrypt with the DS2 SotFS key", f.HowDetected);

        Assert.Equal(before, expected.Select(e => Sha(TestData.Save(e.Split('|')[0]))));
    }

    /// <summary>The index lists the same slots with the same name, SL and play time as the full readers, and the same class as MigrationSaves.</summary>
    [SavesTheory]
    [MemberData(nameof(RealSaves))]
    public void Index_matches_the_full_read(string file, Game game)
    {
        string path = TestData.Save(file);
        string sha = Sha(path);
        var save = SaveFiles.Detect(path);
        Assert.Equal(game, save.Game);

        var sw = Stopwatch.StartNew();
        var index = CharacterIndex.Read(save);
        long indexMs = sw.ElapsedMilliseconds;
        sw.Restart();
        var full = new SaveReaders().ReadEach(save);
        long fullMs = sw.ElapsedMilliseconds;
        output.WriteLine($"{file}: index {indexMs} ms, full read {fullMs} ms (file already decrypted)");

        Assert.Empty(full.Errors);
        Assert.Equal(full.Characters.Select(c => (c.Slot, c.Name, c.SoulLevel, c.PlayTimeSeconds)),
            index.Characters.Select(c => (c.Slot, c.Name, c.SoulLevel, c.PlayTimeSeconds)));
        Assert.All(index.Characters, c => Assert.Null(c.Problem));
        foreach (var c in index.Characters)
        {
            Assert.Equal(MigrationSaves.StartingClass(game, path, c.Slot), c.StartingClass);
            Assert.NotNull(c.StartingClass);
            output.WriteLine($"  slot {c.Slot} (#{c.MenuPosition}) {c.Name} SL {c.SoulLevel} {c.StartingClass} {c.PlayTime}  [{c.Class.Source}]");
        }
        Assert.Equal(MigrationSaves.Read(game, path).Select(c => c.Slot), full.Characters.Select(c => c.Slot));
        Assert.Equal(full.Characters.Select(c => c.Slot), new SaveReaders().ReadAll(save).Select(c => c.Slot));
        Assert.Equal(sha, Sha(path));
    }

    /// <summary>Observed values (dsc show, docs/milestone2-results.md): the throwaway target slots and MIKEBTC.</summary>
    [SavesFact]
    public void Index_of_the_real_saves_shows_the_known_characters()
    {
        var dsr = CharacterIndex.Read(TestData.Save("DRAKS0005.sl2"));
        Assert.Equal(("MIKEBTC", 4), (dsr[4]!.Name, dsr[4]!.MenuPosition));
        Assert.Equal(("HAVAL", "Warrior", 4, "0:00:11"), (dsr[5]!.Name, dsr[5]!.StartingClass, dsr[5]!.SoulLevel, dsr[5]!.PlayTime));
        var ds2 = CharacterIndex.Read(TestData.Save("DS2SOFS0000.sl2"));
        Assert.Equal(("test", "Sorcerer", 11, "0:10:55"), (ds2[3]!.Name, ds2[3]!.StartingClass, ds2[3]!.SoulLevel, ds2[3]!.PlayTime));
        var ds3 = CharacterIndex.Read(TestData.Save("DS30000.sl2"));
        Assert.Equal([0, 1, 2], ds3.Characters.Select(c => c.Slot));
        Assert.Equal(["MP", "MWP", "MP"], ds3.Characters.Select(c => c.Name));
        Assert.Equal(("Knight", 9, 3, "0:03:40"), (ds3[2]!.StartingClass, ds3[2]!.SoulLevel, ds3[2]!.MenuPosition, ds3[2]!.PlayTime));
        var bc = CharacterIndex.Read(TestData.Save("BonfireCollection.sl2"));
        Assert.Equal("0:06:37", bc[2]!.PlayTime);
    }
}

/// <summary>A theory that runs only when Michael's saves are present in data/saves.</summary>
public sealed class SavesTheoryAttribute : TheoryAttribute
{
    public SavesTheoryAttribute()
    {
        if (TestData.SavesDir == null) Skip = "data/saves (Michael's real saves) is not present";
    }
}
