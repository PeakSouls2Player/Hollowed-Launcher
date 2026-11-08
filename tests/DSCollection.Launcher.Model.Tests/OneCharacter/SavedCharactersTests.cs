using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.OneCharacter;

namespace DSCollection.Launcher.Model.Tests.OneCharacter;

/// <summary>Switching between shared characters (<see cref="SavedCharacters"/>) in a temp launcher folder; no save is read.</summary>
public sealed class SavedCharactersTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "dsc-saved-chars-" + Guid.NewGuid().ToString("N"));
    readonly CharacterStore _store;
    readonly SavedCharacters _saved;

    public SavedCharactersTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new CharacterStore(_dir) { OtherProcessWait = TimeSpan.FromSeconds(5) };
        _saved = new SavedCharacters(_store, () => new DateTime(2026, 11, 8, 23, 50, 0, DateTimeKind.Utc));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    static string Character(string name, int revision = 1) =>
        $$"""{"format":"dscollection-launcher-character","formatVersion":2,"name":"{{name}}","points":[0,0,0,0,0,0,0,0,0,0],"souls":0,"revision":{{revision}},"nextUid":1,"inventory":[]}""";

    static string Origin(string name, int slot) =>
        $$"""{"format":"dscollection-one-character","formatVersion":1,"homeGame":"Ds3","name":"{{name}}","savePath":"C:\\saves\\BonfireCollection.sl2","slot":{{slot}},"className":"Knight","createdUtc":"2026-11-08T00:00:00Z"}""";

    static string Record(string game, int slot, string name, bool pending = false) =>
        $$"""{"format":"dscollection-save-sync","formatVersion":1,"game":"{{game}}","savePath":"C:\\saves\\x.sl2","slot":{{slot}},"characterName":"{{name}}","masterRevision":1,"writtenUtc":"2026-11-08T00:00:00Z","originalSha256":"","writtenSha256":"","backupPath":"","lastPlayed":"NotRequested","readBackPending":{{(pending ? "true" : "false")}}}""";

    void Write(string dir, string file, string text) { Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, file), text); }

    void ActiveMp(bool pendingDs2 = false)
    {
        Write(_dir, "character.json", Character("MP"));
        Write(_dir, "one-character.json", Origin("MP", 0));
        Write(_dir, "sync-ds2.json", Record("Ds2", 5, "MP", pendingDs2));
        Write(_dir, "sync-dsr.json", Record("Dsr", 6, "MP"));
        Write(_dir, "loadouts.json", "{\"mp\":true}");
    }

    void SavedMaster()
    {
        string d = Path.Combine(_dir, "characters", "master");
        Write(d, "character.json", Character("MASTER", 3));
        Write(d, "one-character.json", Origin("MASTER", 4));
        Write(d, "sync-ds2.json", Record("Ds2", 6, "MASTER"));
        Write(d, "sync-ds3.json", Record("Ds3", 4, "MASTER"));
    }

    [Fact]
    public void Lists_the_active_character_first_then_the_saved_ones()
    {
        ActiveMp();
        SavedMaster();
        var list = _saved.List();
        Assert.Equal(["MP", "MASTER"], list.Select(c => c.Name));
        Assert.True(list[0].Active);
        Assert.Equal("mp", list[0].Id);
        Assert.False(list[1].Active);
        Assert.Equal("master", list[1].Id);
        Assert.Equal(4, list[1].Ds3Slot);
    }

    [Fact]
    public void Switching_sets_the_active_one_aside_with_all_its_files_and_puts_the_other_in_play()
    {
        ActiveMp();
        SavedMaster();
        var r = _saved.SwitchTo("master");
        Assert.True(r.Ok, r.Message);
        Assert.Equal(4, r.Origin!.Slot);
        Assert.Equal("MASTER", _store.Load()!.Name);
        Assert.Equal(6, SaveSyncRecord.Load(_dir, Game.Ds2)!.Slot);
        Assert.Equal(4, SaveSyncRecord.Load(_dir, Game.Ds3)!.Slot);
        Assert.False(File.Exists(Path.Combine(_dir, "sync-dsr.json")));     // MASTER has no DSR slot yet: MP's is not left behind
        Assert.False(File.Exists(Path.Combine(_dir, "loadouts.json")));
        string mp = Path.Combine(_dir, "characters", "mp");
        Assert.Equal(Character("MP"), File.ReadAllText(Path.Combine(mp, "character.json")));
        Assert.True(File.Exists(Path.Combine(mp, "sync-dsr.json")));
        Assert.True(File.Exists(Path.Combine(mp, "loadouts.json")));
        Assert.False(Directory.Exists(Path.Combine(_dir, "characters", "master")));
        Assert.Single(Directory.GetDirectories(_saved.RestoredDirectory));
        Assert.Equal(["MASTER", "MP"], _saved.List().Select(c => c.Name));

        // and back: MP's own slots come back exactly
        var back = _saved.SwitchTo("mp");
        Assert.True(back.Ok, back.Message);
        Assert.Equal("MP", _store.Load()!.Name);
        Assert.Equal(5, SaveSyncRecord.Load(_dir, Game.Ds2)!.Slot);
        Assert.Equal(6, SaveSyncRecord.Load(_dir, Game.Dsr)!.Slot);
        Assert.Null(SaveSyncRecord.Load(_dir, Game.Ds3));
        Assert.True(File.Exists(Path.Combine(_dir, "characters", "master", "character.json")));
    }

    [Fact]
    public void A_session_not_read_back_yet_blocks_the_switch_and_nothing_moves()
    {
        ActiveMp(pendingDs2: true);
        SavedMaster();
        var before = Directory.GetFiles(_dir, "*", SearchOption.AllDirectories).Order().ToList();
        var r = _saved.SwitchTo("master");
        Assert.False(r.Ok);
        Assert.Contains("DS2", r.Message);
        Assert.Equal(before, Directory.GetFiles(_dir, "*", SearchOption.AllDirectories).Order().ToList());
    }

    [Fact]
    public void An_unfinished_save_write_blocks_the_switch()
    {
        ActiveMp();
        SavedMaster();
        Write(_dir, "sync-ds3.writing.json", "{}");
        Assert.False(_saved.SwitchTo("master").Ok);
        Assert.Equal("MP", _store.Load()!.Name);
    }

    [Fact]
    public void An_unknown_or_unsafe_id_is_refused()
    {
        ActiveMp();
        Assert.False(_saved.SwitchTo("nobody").Ok);
        Assert.False(_saved.SwitchTo("..").Ok);
        Assert.False(_saved.SwitchTo("../x").Ok);
        Assert.Equal("MP", _store.Load()!.Name);
    }

    [Fact]
    public void Two_characters_with_the_same_name_do_not_overwrite_each_other_when_set_aside()
    {
        ActiveMp();
        string d = Path.Combine(_dir, "characters", "mp");
        Write(d, "character.json", Character("MP", 7));
        Write(d, "one-character.json", Origin("MP", 2));
        var r = _saved.SwitchTo("mp");
        Assert.True(r.Ok, r.Message);
        Assert.Equal(7, _store.Load()!.Revision);
        Assert.Equal(Character("MP"), File.ReadAllText(Path.Combine(_dir, "characters", "mp-2", "character.json")));
    }

    [Fact]
    public void With_no_active_character_the_saved_one_just_comes_in()
    {
        SavedMaster();
        var r = _saved.SwitchTo("master");
        Assert.True(r.Ok, r.Message);
        Assert.Equal("MASTER", _store.Load()!.Name);
        Assert.Empty(Directory.GetDirectories(_saved.Directory));
    }

    [Theory]
    [InlineData("MASTER", "master")]
    [InlineData("Mike the Knight", "mike-the-knight")]
    [InlineData("??", "character")]
    public void Slugs(string name, string slug) => Assert.Equal(slug, SavedCharacters.Slug(name));
}
