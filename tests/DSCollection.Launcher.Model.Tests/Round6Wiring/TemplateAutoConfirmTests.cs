using System.Diagnostics;
using DSCollection.Core.Games;
using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Launch;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Online;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.Model.Tests.SaveSync;
using Xunit.Abstractions;
using CoreProvisioners = DSCollection.Core.Games.SlotProvisioners;
using ProvisionRequest = DSCollection.Launcher.Model.OneCharacter.ProvisionRequest;

namespace DSCollection.Launcher.Model.Tests.Round6Wiring;

/// <summary>
/// Round 6: the first DSR / DS2 copy of a new master no longer stops at the "starting point" question the Godot launcher
/// never shows. Through <see cref="LauncherWiring.Install"/> on a real <see cref="GameLauncher"/> (fake Steam, fake start),
/// on copies of Michael's saves (data/saves, never written), in a temp launcher folder (never %LocalAppData%\DSCollection).
/// Observed on those saves: DS2SOFS0000.sl2 holds one fresh character ("test", slot 3); DRAKS0005.sl2 holds two (HAVAL
/// slot 5, Achilles slot 2), so the decided rule (exactly one, else the question) still asks for DSR, and the opt-in
/// <see cref="TemplateAutoConfirm.YoungestFreshCharacter"/> takes HAVAL, the one the question names.
/// </summary>
public sealed class TemplateAutoConfirmTests(ITestOutputHelper output) : IDisposable
{
    readonly SaveSyncFixture _f = new();

    public void Dispose() => _f.Dispose();

    static readonly SteamOnlineState Offline = new(SteamMode.Offline, "Steam runs in offline mode for player", []);

    sealed class FakeStarter : IGameStarter
    {
        public List<Game> Started { get; } = [];
        public string Describe(Game game) => "steam://rungameid (fake)";
        public Process? Start(Game game) { Started.Add(game); return null; }
    }

    sealed record Rig(GameLauncher Launcher, LauncherWiring Wiring, FakeStarter Retail);

    string SaveOf(Game g) => g switch { Game.Dsr => _f.Dsr, Game.Ds2 => _f.Ds2, _ => _f.Ds3 };

    Rig Wire(TemplateAutoConfirm auto = TemplateAutoConfirm.OnlyFreshCharacter, Func<Game, string?>? findSave = null)
    {
        var launcher = new GameLauncher(new LauncherSettings());
        var retail = new FakeStarter();
        // FindSave: the copies (never the machine's own save folders). The store is the fixture's temp launcher folder.
        var svc = new OneCharacterService(_f.Store, null, _f.M) { IsGameRunning = _ => false, UtcNow = _f.Now, FindSave = findSave ?? SaveOf };
        var w = LauncherWiring.Install(launcher, svc, () => Offline, (_, _) => Task.FromResult<IGameStarter?>(retail), autoConfirmTemplates: auto);
        w.UseBooter(launcher, (game, start, boot, ct) => { start(); return Task.FromResult("Boot: fake"); });
        return new Rig(launcher, w, retail);
    }

    void CreateMaster(Rig rig)
    {
        // Michael's MWP, DS3 slot 2 on the load screen of the Collection save (BonfireCollection.sl2, never DS30000.sl2).
        var created = rig.Wiring.OneCharacter.Create(_f.Ds3, 1);
        output.WriteLine($"create: {created.Message}");
        Assert.True(created.Ok, created.Message);
    }

    async Task<(LaunchOutcome Outcome, SaveWriteReport Report)> Launch(Rig rig, Game game, string? savePath = null)
    {
        var o = await rig.Launcher.LaunchAsync(new LaunchRequest(game, savePath, null, null));
        var rep = rig.Wiring.SaveWrite.LastReport!;
        output.WriteLine($"## {GameInfo.Of(game).Short}: {(o.Started ? "STARTED" : "NOT STARTED")}");
        foreach (var l in o.Log) output.WriteLine($"   {l}");
        foreach (var n in rep.Notes) output.WriteLine($"   note: {n}");
        foreach (var n in rep.ProvisionChecks.Where(c => c.StartsWith("template:", StringComparison.Ordinal))) output.WriteLine($"   provisioner: {n}");
        foreach (var n in rep.Problems) output.WriteLine($"   problem: {n}");
        if (rep.ProvisionQuestion is { } q) output.WriteLine($"   ask ({q.Ask}): {q.Text}");
        return (o, rep);
    }

    /// <summary>Every decrypted entry of the save.</summary>
    static Dictionary<string, byte[]> Entries(Game game, string path)
    {
        if (game == Game.Dsr) { var f = DsrSaveFile.Open(path); return f.EntryNames.ToDictionary(n => n, n => f.Entry(n)!); }
        var d = Ds2SaveFile.Open(path);
        return d.EntryNames.ToDictionary(n => n, n => d.Entry(n)!);
    }

    /// <summary>
    /// Michael's other slots are byte-identical: every entry except the new slot's own (decrypted, byte for byte, which
    /// covers every other character and world entry), and the shared menu entries changed only inside the new slot's part.
    /// </summary>
    static void AssertOtherSlotsByteIdentical(Game game, string before, string after, int newSlot)
    {
        var a = Entries(game, before);
        var b = Entries(game, after);
        Assert.Equal(a.Keys.Order(StringComparer.Ordinal), b.Keys.Order(StringComparer.Ordinal));
        var allowed = ProvisionChecks.AllowedEntries(game, newSlot);
        var shared = ProvisionChecks.SlotRanges(game, newSlot).Select(r => r.Entry).ToHashSet();
        foreach (var (name, bytes) in a)
        {
            if (allowed.Contains(name)) continue;
            Assert.True(bytes.AsSpan().SequenceEqual(b[name]), $"{game} {name} changed (it is not slot {newSlot}'s)");
        }
        // The shared menu entries: only the new slot's part changes, plus the save-wide "last played" field the writer marks
        // (DS2: the u32 at Data List block + 0x20 in USER_DATA000 and USER_DATA022, Ds2SaveWriter.ApplyLastPlayed; DSR's
        // last-played byte is inside the slot's ranges already). Nothing of another slot's record.
        foreach (var (entry, ranges) in ProvisionChecks.SlotRanges(game, newSlot))
        {
            var ok = ranges.ToList();
            if (game == Game.Ds2)
            {
                int at = (entry == Ds2SaveLayout.HeaderEntry ? Ds2SaveLayout.SummaryBlock : Ds2SaveLayout.Summary2Block) + Ds2SaveLayout.SummaryBlockLastSlot;
                ok.Add((at, at + 4));
                Assert.Equal((uint)(newSlot - 1), BitConverter.ToUInt32(b[entry], at));   // Continue loads the new slot (inferred location)
            }
            byte[] x = a[entry], y = b[entry];
            Assert.Equal(x.Length, y.Length);
            var outside = Enumerable.Range(0, x.Length).Where(k => x[k] != y[k] && !ok.Any(r => k >= r.Start && k < r.End)).ToList();
            Assert.True(outside.Count == 0, $"{game} {entry} changed outside slot {newSlot}'s part: {outside.Count} byte(s), first at +0x{(outside.Count > 0 ? outside[0] : 0):X}");
        }
        Assert.Equal(shared, allowed.Where(n => shared.Contains(n)).ToHashSet());
    }

    string Keep(string save, string name)
    {
        string copy = Path.Combine(_f.Root, name);
        File.Copy(save, copy, overwrite: true);
        return copy;
    }

    [SavesFact]
    public async Task The_first_ds2_launch_of_a_new_master_starts_without_a_question_and_michaels_other_slots_stay_byte_identical()
    {
        var rig = Wire();
        CreateMaster(rig);
        var names0 = MigrationSaves.Read(Game.Ds2, _f.Ds2).ToDictionary(c => c.Slot, c => c.Name);
        string before = Keep(_f.Ds2, "ds2-before.sl2");

        var (o, rep) = await Launch(rig, Game.Ds2);

        Assert.True(o.Started, string.Join("\n", o.Log));
        Assert.Equal([Game.Ds2], rig.Retail.Started);
        Assert.True(rep.Provisioned);
        Assert.Null(rep.ProvisionQuestion);
        Assert.Equal(5, rep.Slot);
        // What was chosen: in the report's notes (through the template id), the provisioner's checks, the sync record (the
        // provisioning record) and the stored template's own notes.
        Assert.Contains(rep.Notes, n => n.Contains("created a DS2 slot for 'MWP'", StringComparison.Ordinal)
            && n.Contains("chosen automatically: slot 3 'test', the only fresh DS2 character of DS2SOFS0000.sl2", StringComparison.Ordinal));
        Assert.Contains(rep.ProvisionChecks, c => c.StartsWith("template: starting point chosen automatically: DS2 slot 3 'test'", StringComparison.Ordinal));
        var rec = SaveSyncRecord.Load(_f.AppData, Game.Ds2)!;
        Assert.True(rec.Provisioned);
        Assert.Contains("chosen automatically: slot 3 'test'", rec.TemplateId);
        var st = rig.Wiring.OneCharacter.TemplateStatus(Game.Ds2, _f.Ds2)!;
        Assert.True(st.Ready);
        Assert.StartsWith(Path.Combine(_f.AppData, "templates"), st.Path);
        Assert.StartsWith(st.StoredId!, rec.TemplateId);
        Assert.Contains(SlotTemplate.Load(st.Path).Notes, n => n.Contains("chosen automatically", StringComparison.Ordinal) && n.Contains("slot 3 'test'", StringComparison.Ordinal));

        // The copy is the master; the template's own character "test" and every other character are as they were.
        var after = MigrationSaves.Read(Game.Ds2, _f.Ds2).ToDictionary(c => c.Slot, c => c.Name);
        Assert.Equal("MWP", after[5]);
        foreach (var (s, n) in names0) Assert.Equal(n, after[s]);
        AssertOtherSlotsByteIdentical(Game.Ds2, before, _f.Ds2, 5);
        Assert.Empty(SaveSyncFixture.Strays(_f.Ds2));

        // The second launch writes the same slot; nothing is provisioned or chosen again.
        var (o2, rep2) = await Launch(rig, Game.Ds2);
        Assert.True(o2.Started);
        Assert.False(rep2.Provisioned);
        Assert.Equal(5, rep2.Slot);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task The_first_dsr_launch_asks_by_default_because_michaels_dsr_save_holds_two_fresh_characters()
    {
        var rig = Wire();
        CreateMaster(rig);
        string sha0 = SaveSyncFixture.Sha(_f.Dsr);
        var fresh = CoreProvisioners.For(Game.Dsr).FindTemplates(_f.Dsr).Where(c => c.Usable).Select(c => (c.Slot, c.Name)).ToList();
        Assert.Equal([(5, "HAVAL"), (2, "Achilles")], fresh);                    // observed on data/saves

        var (o, rep) = await Launch(rig, Game.Dsr);

        Assert.False(o.Started);
        Assert.Empty(rig.Retail.Started);
        Assert.Equal(ProvisionAsk.ConfirmTemplate, rep.ProvisionQuestion!.Ask);
        Assert.Contains(rep.Problems, p => p.Contains("2 fresh DSR characters (slot 5 'HAVAL', slot 2 'Achilles')", StringComparison.Ordinal));
        Assert.Equal(sha0, SaveSyncFixture.Sha(_f.Dsr));
        Assert.Empty(SaveSyncFixture.Strays(_f.Dsr));
        Assert.False(rig.Wiring.OneCharacter.TemplateStatus(Game.Dsr, _f.Dsr)!.Ready);   // nothing chosen, nothing stored
        Assert.Null(SaveSyncRecord.Load(_f.AppData, Game.Dsr));
        _f.AssertRealSavesUnchanged();
    }

    /// <summary>
    /// Polish audit: the Godot launcher shows only <c>question.Text</c> (LauncherRoot.cs, <c>_launchFailure = question.Text</c>;
    /// no Yes button). Before the fix it named HAVAL only, did not say there are two fresh characters or how to answer, and
    /// the step's message read "...world.; the starting point...".
    /// </summary>
    [SavesFact]
    public async Task The_first_dsr_question_names_both_fresh_characters_and_says_how_to_answer_it()
    {
        var rig = Wire();
        CreateMaster(rig);

        var (o, rep) = await Launch(rig, Game.Dsr);

        Assert.False(o.Started);
        string text = rep.ProvisionQuestion!.Text;
        Assert.Contains("slot 5 'HAVAL'", text, StringComparison.Ordinal);
        Assert.Contains("2 fresh DSR characters (slot 5 'HAVAL', slot 2 'Achilles')", text, StringComparison.Ordinal);
        Assert.Contains($"dsc character template --game dsr --save \"{_f.Dsr}\" --accept", text, StringComparison.Ordinal);
        Assert.Contains("--slot N", text, StringComparison.Ordinal);
        Assert.Contains("load menu", text, StringComparison.Ordinal);
        Assert.Single(rep.Problems, p => p.Contains("2 fresh DSR characters", StringComparison.Ordinal));   // said once
        Assert.DoesNotContain(o.Log, l => l.Contains(".;", StringComparison.Ordinal));
        Assert.DoesNotContain(".;", rep.Message, StringComparison.Ordinal);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task With_youngest_fresh_character_the_first_dsr_launch_starts_from_haval_and_the_other_slots_stay_byte_identical()
    {
        var rig = Wire(TemplateAutoConfirm.YoungestFreshCharacter);
        CreateMaster(rig);
        var names0 = MigrationSaves.Read(Game.Dsr, _f.Dsr).ToDictionary(c => c.Slot, c => c.Name);
        string before = Keep(_f.Dsr, "dsr-before.sl2");

        var (o, rep) = await Launch(rig, Game.Dsr);

        Assert.True(o.Started, string.Join("\n", o.Log));
        Assert.True(rep.Provisioned);
        Assert.Equal(6, rep.Slot);
        Assert.Contains(rep.Notes, n => n.Contains("chosen automatically: slot 5 'HAVAL', the youngest of 2 fresh DSR characters (slot 5 'HAVAL', slot 2 'Achilles') of DRAKS0005.sl2", StringComparison.Ordinal));
        Assert.Contains("slot 5 'HAVAL'", SaveSyncRecord.Load(_f.AppData, Game.Dsr)!.TemplateId);
        var after = MigrationSaves.Read(Game.Dsr, _f.Dsr).ToDictionary(c => c.Slot, c => c.Name);
        Assert.Equal("MWP", after[6]);
        foreach (var (s, n) in names0) Assert.Equal(n, after[s]);
        AssertOtherSlotsByteIdentical(Game.Dsr, before, _f.Dsr, 6);

        // DS2 in the same session: one fresh character, so the same answer as the default.
        string ds2Before = Keep(_f.Ds2, "ds2-before.sl2");
        var (o2, rep2) = await Launch(rig, Game.Ds2);
        Assert.True(o2.Started, string.Join("\n", o2.Log));
        Assert.Equal(5, rep2.Slot);
        Assert.Contains(rep2.Notes, n => n.Contains("the only fresh DS2 character", StringComparison.Ordinal));
        AssertOtherSlotsByteIdentical(Game.Ds2, ds2Before, _f.Ds2, 5);
        Assert.Equal([Game.Dsr, Game.Ds2], rig.Retail.Started);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task Turned_off_the_first_ds2_launch_asks_as_before_and_writes_nothing()
    {
        var rig = Wire(TemplateAutoConfirm.Off);
        Assert.Null(Assert.IsType<CoreSlotProvisioner>(rig.Wiring.OneCharacter.Provisioner).AutoConfirm);
        CreateMaster(rig);
        string sha0 = SaveSyncFixture.Sha(_f.Ds2);
        var (o, rep) = await Launch(rig, Game.Ds2);
        Assert.False(o.Started);
        Assert.Equal(ProvisionAsk.ConfirmTemplate, rep.ProvisionQuestion!.Ask);
        Assert.Equal(3, rep.ProvisionQuestion.CandidateSlot);
        Assert.DoesNotContain(rep.Problems, p => p.Contains("chosen automatically", StringComparison.Ordinal));
        Assert.Equal(sha0, SaveSyncFixture.Sha(_f.Ds2));
        Assert.False(rig.Wiring.OneCharacter.TemplateStatus(Game.Ds2, _f.Ds2)!.Ready);
        // Michael's yes (dsc character template --accept) still works, and then the launch starts.
        Assert.True(rig.Wiring.OneCharacter.ConfirmTemplate(Game.Ds2).Ok);
        Assert.True((await Launch(rig, Game.Ds2)).Outcome.Started);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_save_named_only_by_the_launch_request_is_not_the_players_own_and_is_not_chosen_from()
    {
        // The launcher found the DS2 save at its usual place; the request names a copy elsewhere (e.g. a stale setting).
        string other = Path.Combine(_f.Root, "elsewhere", "DS2SOFS0000.sl2");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.Copy(_f.Ds2, other);
        var rig = Wire();
        CreateMaster(rig);
        string sha0 = SaveSyncFixture.Sha(other);
        var (o, rep) = await Launch(rig, Game.Ds2, savePath: other);
        Assert.False(o.Started);
        Assert.Equal(ProvisionAsk.ConfirmTemplate, rep.ProvisionQuestion!.Ask);
        Assert.Contains(rep.Problems, p => p.Contains("is not the DS2 save the launcher found as yours", StringComparison.Ordinal));
        Assert.Equal(sha0, SaveSyncFixture.Sha(other));
        Assert.False(rig.Wiring.OneCharacter.TemplateStatus(Game.Ds2, _f.Ds2)!.Ready);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_stored_template_is_used_as_it_is_and_nothing_is_chosen()
    {
        var rig = Wire();
        CreateMaster(rig);
        Assert.True(rig.Wiring.OneCharacter.ConfirmTemplate(Game.Ds2).Ok);          // Michael (or dsc) said yes before
        string id = rig.Wiring.OneCharacter.TemplateStatus(Game.Ds2, _f.Ds2)!.StoredId!;
        var (o, rep) = await Launch(rig, Game.Ds2);
        Assert.True(o.Started);
        Assert.Equal(id, SaveSyncRecord.Load(_f.AppData, Game.Ds2)!.TemplateId);   // no "chosen automatically"
        Assert.DoesNotContain(rep.ProvisionChecks, c => c.Contains("chosen automatically", StringComparison.Ordinal));
        Assert.Null(Assert.IsType<CoreSlotProvisioner>(rig.Wiring.OneCharacter.Provisioner).LastAutoConfirm);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public void Two_fresh_characters_in_a_ds2_save_are_never_chosen_between_by_default()
    {
        // A DS2 save with a second fresh character: Core clones "test" into slot 5 of a copy (the copy only).
        var p = new CoreSlotProvisioner(Path.Combine(_f.Root, "t1"));
        Assert.True(p.ConfirmTemplate(Game.Ds2, _f.Ds2).Ok);
        string two = Path.Combine(_f.Root, "two", "DS2SOFS0000.sl2");
        Directory.CreateDirectory(Path.GetDirectoryName(two)!);
        var made = p.Provision(new ProvisionRequest(Game.Ds2, _f.Ds2, two, "MWP"));
        Assert.True(made.Ok, string.Join("; ", made.Problems));
        int fresh = CoreProvisioners.For(Game.Ds2).FindTemplates(two).Count(c => c.Usable);
        output.WriteLine($"fresh DS2 characters in the copy: {fresh}");
        Assert.Equal(2, fresh);

        var q = new CoreSlotProvisioner(Path.Combine(_f.Root, "t2")) { AutoConfirm = (_, _) => true };
        var r = q.Provision(new ProvisionRequest(Game.Ds2, two, two + ".out", "MWP"));
        Assert.False(r.Ok);
        Assert.Equal(ProvisionAsk.ConfirmTemplate, r.Question!.Ask);
        Assert.Contains(r.Problems, x => x.Contains("holds 2 fresh DS2 characters", StringComparison.Ordinal));
        Assert.False(File.Exists(q.Templates.PathFor(Game.Ds2)));
        Assert.False(File.Exists(two + ".out"));
        // A policy that throws counts as "not the player's own save".
        var t = new CoreSlotProvisioner(Path.Combine(_f.Root, "t3")) { AutoConfirm = (_, _) => throw new IOException("boom") };
        var r3 = t.Provision(new ProvisionRequest(Game.Ds2, _f.Ds2, _f.Ds2 + ".out", "MWP"));
        Assert.False(r3.Ok);
        Assert.Equal(ProvisionAsk.ConfirmTemplate, r3.Question!.Ask);
        Assert.Contains(r3.Problems, x => x.Contains("is not the DS2 save the launcher found as yours", StringComparison.Ordinal));   // the policy's "no", not another reason
        Assert.False(File.Exists(t.Templates.PathFor(Game.Ds2)));
        Assert.False(File.Exists(_f.Ds2 + ".out"));
        _f.AssertRealSavesUnchanged();
    }
}
