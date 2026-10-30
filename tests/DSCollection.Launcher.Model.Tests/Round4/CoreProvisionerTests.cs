using DSCollection.Core.Games;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.Model.Tests.SaveSync;
using Xunit.Abstractions;
using ISlotProvisioner = DSCollection.Launcher.Model.OneCharacter.ISlotProvisioner;
using SlotProvisioners = DSCollection.Launcher.Model.OneCharacter.SlotProvisioners;

namespace DSCollection.Launcher.Model.Tests.Round4;

/// <summary>
/// Round 4: Core's real slot provisioners (DsrSlotProvisioner, Ds2SlotProvisioner) connected to the one-character flow through
/// <see cref="CoreSlotProvisioner"/>, on copies of Michael's saves. Every test ends by checking the four real saves.
/// </summary>
public sealed class CoreProvisionerTests(ITestOutputHelper output) : IDisposable
{
    readonly SaveSyncFixture _f = new();

    public void Dispose() => _f.Dispose();

    OneCharacterService Service(ISlotProvisioner? p = null) => new(_f.Store, p, _f.M)
    {
        IsGameRunning = _ => false,
        UtcNow = _f.Now,
        FindSave = _ => null,   // never the real save folders of the machine running the tests
    };

    void Log(string what, StepResult r, SaveWriteReport? rep = null)
    {
        output.WriteLine($"{what}: {(r.Ok ? "OK" : "ABORT")} {r.Message}");
        if (rep == null) return;
        foreach (var n in rep.Notes) output.WriteLine($"   note: {n}");
        foreach (var n in rep.Problems) output.WriteLine($"   problem: {n}");
        foreach (var c in rep.Checks.Where(c => !c.StartsWith("PASS", StringComparison.Ordinal) && !c.StartsWith("provision: PASS", StringComparison.Ordinal))) output.WriteLine($"   check: {c}");
    }

    [Fact]
    public void Without_an_override_every_caller_gets_cores_provisioner_with_templates_in_the_launcher_folder()
    {
        var store = new CharacterStore(Path.Combine(_f.Root, "app"));
        var p = Assert.IsType<CoreSlotProvisioner>(SlotProvisioners.For(store));
        Assert.Equal(Path.Combine(store.Directory, "templates", "dsr", "slot-template.json"), p.Templates.PathFor(Game.Dsr));
        Assert.True(p.Supports(Game.Dsr));
        Assert.True(p.Supports(Game.Ds2));
        Assert.False(p.Supports(Game.Ds3));                                   // DS3 is created by the player
        Assert.IsType<CoreSlotProvisioner>(new OneCharacterService(store).Provisioner);
        var none = p.Provision(new ProvisionRequest(Game.Ds3, "x.sl2", "y.sl2", "MWP"));
        Assert.False(none.Ok);
        Assert.Contains("Create your character in Dark Souls III", none.Problems[0]);
    }

    [SavesFact]
    public async Task The_first_dsr_and_ds2_copies_ask_once_then_get_the_same_bytes_as_cores_new_slot_writer()
    {
        var svc = Service();
        Assert.IsType<CoreSlotProvisioner>(svc.Provisioner);
        Assert.True(svc.Create(_f.Ds3Vanilla, 1).Ok);
        var master0 = _f.Store.Load()!;
        var w = svc.WriteStep();

        foreach (var (game, save, slot, tname, tslot) in new[] { (Game.Dsr, _f.Dsr, 6, "HAVAL", 5), (Game.Ds2, _f.Ds2, 5, "test", 3) })
        {
            string gs = GameInfo.Of(game).Short;
            string sha0 = SaveSyncFixture.Sha(save);
            var names0 = MigrationSaves.Read(game, save).ToDictionary(c => c.Slot, c => c.Name);

            // 1. No template yet: the launch is refused with the one question, and nothing is written.
            var r = await w.RunAsync(new LaunchRequest(game, save, null, null), default);
            Log($"{gs} without a template", r, w.LastReport);
            Assert.False(r.Ok);
            var q = w.LastReport!.ProvisionQuestion;
            Assert.NotNull(q);
            Assert.Equal(ProvisionAsk.ConfirmTemplate, q!.Ask);
            Assert.Equal(tslot, q.CandidateSlot);
            Assert.Equal(tname, q.CandidateName);
            Assert.Contains($"'{tname}'", q.Text);
            Assert.Contains(q.Text, r.Message);
            Assert.Equal(sha0, SaveSyncFixture.Sha(save));
            Assert.Empty(SaveSyncFixture.Strays(save));
            Assert.Null(SaveSyncRecord.Load(_f.AppData, game));
            var st = svc.TemplateStatus(game, save)!;
            Assert.False(st.Ready);
            Assert.Equal(ProvisionAsk.ConfirmTemplate, st.Question!.Ask);

            // 2. Michael says yes: the template is captured (the save is only read) and stored in the launcher folder.
            var (ok, msg) = svc.ConfirmTemplate(game, save);
            output.WriteLine($"{gs} confirm: {msg}");
            Assert.True(ok, msg);
            Assert.Equal(sha0, SaveSyncFixture.Sha(save));
            Assert.True(svc.TemplateStatus(game, save)!.Ready);
            Assert.StartsWith(Path.Combine(_f.AppData, "templates"), svc.TemplateStatus(game, save)!.Path);

            // The reference: Core's NewSlotWriter with the same master and template into a copy of the same save.
            string copy = Path.Combine(_f.Root, $"ref-in-{gs}.sl2"), expected = Path.Combine(_f.Root, $"ref-out-{gs}.sl2");
            File.Copy(save, copy, overwrite: true);
            var template = SlotTemplate.Load(svc.TemplateStatus(game, save)!.Path);
            var nsw = new NewSlotWriter(_f.M).Write(_f.Store.Load()!, game, copy, template, expected);
            Assert.True(nsw.Ok, string.Join("; ", nsw.Problems));

            // 3. The launch again: the slot is created by Core's provisioner, the master is written into it, the save is
            //    replaced once. The result is byte for byte what NewSlotWriter makes.
            r = await w.RunAsync(new LaunchRequest(game, save, null, null), default);
            Log($"{gs} with the template", r, w.LastReport);
            Assert.True(r.Ok, r.Message);
            Assert.True(w.LastReport!.Provisioned);
            Assert.Equal(slot, w.LastReport.Slot);
            Assert.Null(w.LastReport.ProvisionQuestion);
            Assert.Contains(w.LastReport.Warnings, x => x.Contains("launcher-written (modded)", StringComparison.Ordinal));
            Assert.Equal(SaveSyncFixture.Sha(expected), SaveSyncFixture.Sha(save));
            Assert.Equal(LastPlayedStatus.SetUnconfirmed, w.LastReport.LastPlayed);
            var after = MigrationSaves.Read(game, save).ToDictionary(c => c.Slot, c => c.Name);
            Assert.Equal("MWP", after[slot]);
            foreach (var (s, n) in names0) Assert.Equal(n, after[s]);                // every other character as it was
            var rec = SaveSyncRecord.Load(_f.AppData, game)!;
            Assert.True(rec.Provisioned);
            Assert.Equal(template.Id, rec.TemplateId);
            Assert.Equal(slot, _f.Store.Load()!.Links[game].Slot);
            Assert.Empty(SaveSyncFixture.Strays(save));

            // 4. A second launch writes the same slot: nothing is provisioned again.
            var again = await w.RunAsync(new LaunchRequest(game, null, null, null), default);
            Assert.True(again.Ok, again.Message);
            Assert.False(w.LastReport!.Provisioned);
            Assert.Equal(slot, w.LastReport.Slot);
        }
        Assert.Equal(master0.Name, _f.Store.Load()!.Name);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task With_capture_allowed_the_first_launch_takes_the_template_without_asking()
    {
        var store = _f.Store;
        var svc = Service(new CoreSlotProvisioner(CoreSlotProvisioner.TemplateRootFor(store.Directory), captureFromSave: _ => true));
        Assert.True(svc.Create(_f.Ds3Vanilla, 1).Ok);
        var w = svc.WriteStep();
        var r = await w.RunAsync(new LaunchRequest(Game.Dsr, _f.Dsr, null, null), default);
        Log("DSR", r, w.LastReport);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(6, w.LastReport!.Slot);
        Assert.True(svc.TemplateStatus(Game.Dsr, _f.Dsr)!.Ready);
        Assert.Contains("HAVAL", svc.TemplateStatus(Game.Dsr, _f.Dsr)!.StoredId);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task A_damaged_template_asks_to_replace_it_and_writes_nothing()
    {
        var svc = Service();
        Assert.True(svc.Create(_f.Ds3Vanilla, 1).Ok);
        Assert.True(svc.ConfirmTemplate(Game.Ds2, _f.Ds2).Ok);
        string path = svc.TemplateStatus(Game.Ds2, _f.Ds2)!.Path;
        File.WriteAllText(path, File.ReadAllText(path)[..2000]);              // truncated
        Assert.Equal(ProvisionAsk.ReplaceTemplate, svc.TemplateStatus(Game.Ds2, _f.Ds2)!.Question!.Ask);
        string sha0 = SaveSyncFixture.Sha(_f.Ds2);
        var w = svc.WriteStep();
        var r = await w.RunAsync(new LaunchRequest(Game.Ds2, _f.Ds2, null, null), default);
        Log("DS2", r, w.LastReport);
        Assert.False(r.Ok);
        Assert.Equal(ProvisionAsk.ReplaceTemplate, w.LastReport!.ProvisionQuestion!.Ask);
        Assert.Equal(sha0, SaveSyncFixture.Sha(_f.Ds2));
        Assert.Empty(SaveSyncFixture.Strays(_f.Ds2));
        // Confirming again replaces the damaged file.
        Assert.True(svc.ConfirmTemplate(Game.Ds2, _f.Ds2).Ok);
        Assert.True(svc.TemplateStatus(Game.Ds2, _f.Ds2)!.Ready);
        _f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public void A_played_character_cannot_be_confirmed_as_the_template()
    {
        var svc = Service();
        var (ok, msg) = svc.ConfirmTemplate(Game.Dsr, _f.Dsr, slot: 4);          // MIKEBTC: played, bosses, deaths
        output.WriteLine(msg);
        Assert.False(ok);
        Assert.Contains("not a fresh character", msg);
        Assert.False(svc.TemplateStatus(Game.Dsr, _f.Dsr)!.Ready);
        Assert.False(svc.ConfirmTemplate(Game.Dsr, _f.Dsr, slot: 8).Ok);         // empty
        Assert.False(svc.ConfirmTemplate(Game.Ds3, _f.Ds3Vanilla).Ok);           // DS3 is created by the player
        _f.AssertRealSavesUnchanged();
    }
}
