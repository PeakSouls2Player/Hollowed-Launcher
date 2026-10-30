using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.Model.Tests.OneCharacter;
using DSCollection.Launcher.Model.Tests.SaveSync;
using Xunit.Abstractions;

namespace DSCollection.Launcher.Model.Tests.Ds3SaveGuard;

/// <summary>
/// The adversarial pass over the DS3 save-name rule (round 6). Each test was written failing first, on copies of
/// Michael's saves in a temp folder (never %LocalAppData%\DSCollection):
/// 1. the rule held only for a request whose Mode was Collection, so a bare step handed a Classic request (the mode is
///    a field of the request, not of the step) still wrote and read DS30000.sl2;
/// 2. after the incident (the master linked to DS30000.sl2), choosing BonfireCollection.sl2 was answered with "select that
///    save again" (DS30000.sl2), which is itself refused: each message sent Michael to the other file, with no way out.
/// </summary>
public sealed class Ds3SaveGuardVerifyTests(ITestOutputHelper output)
{
    /// <summary>The state the incident left, rebuilt on the copies with the rules of before: ACHILLES (from DS2 slot 2)
    /// written over MP in DS30000.sl2 slot 2, linked there, sync-ds3.json naming DS30000.sl2 with a read-back pending.</summary>
    static async Task AfterTheIncident(SaveSyncFixture f)
    {
        var old = new SaveWriteStep(f.Store, f.M) { CollectionSaveName = _ => null, WriteOverOtherCharactersForTests = true, IsGameRunning = _ => false, UtcNow = f.Now };
        Assert.True((await old.RunAsync(new LaunchRequest(Game.Ds2, f.Ds2, 2, null), default)).Ok);
        Assert.True((await old.RunAsync(new LaunchRequest(Game.Ds3, f.Ds3Vanilla, 2, null), default)).Ok);
        Assert.Equal("ACHILLES", f.Slot(Game.Ds3, f.Ds3Vanilla, 2).Name);
        Assert.Equal(Path.GetFullPath(f.Ds3Vanilla), SaveSyncRecord.Load(f.AppData, Game.Ds3)!.SavePath);
    }

    [SavesFact]
    public async Task A_request_marked_classic_does_not_get_past_the_rule_on_a_bare_step()
    {
        using var f = new SaveSyncFixture();
        await AfterTheIncident(f);
        string sha = SaveSyncFixture.Sha(f.Ds3Vanilla);
        string json = File.ReadAllText(f.Store.Path);

        // Dry run first: before the fix this said "would write 'ACHILLES' into DS3 slot 3 of DS30000.sl2".
        var dry = new SaveWriteStep(f.Store, f.M) { DryRun = true, IsGameRunning = _ => false, UtcNow = f.Now };
        var r = await dry.RunAsync(new LaunchRequest(Game.Ds3, null, null, null, PlayMode.Classic), default);
        output.WriteLine($"dry run, Classic request: {r.Message}");
        Assert.False(r.Ok);
        Assert.Contains("Classic's DS3 save", r.Message);

        var bare = new SaveWriteStep(f.Store, f.M) { IsGameRunning = _ => false, UtcNow = f.Now };
        r = await bare.RunAsync(new LaunchRequest(Game.Ds3, f.Ds3Vanilla, 2, null, PlayMode.Classic), default);
        output.WriteLine($"bare, Classic request: {r.Message}");
        Assert.False(r.Ok);
        Assert.Contains("Classic's DS3 save", r.Message);

        var rb = await new ReadBackStep(f.Store, f.M).RunAsync(new LaunchRequest(Game.Ds3, null, null, null, PlayMode.Classic), default);
        output.WriteLine($"read-back, Classic request: {rb.Message}");
        Assert.False(rb.Ok);
        Assert.Contains("Classic's DS3 save", rb.Message);

        Assert.Equal(sha, SaveSyncFixture.Sha(f.Ds3Vanilla));
        Assert.Equal(json, File.ReadAllText(f.Store.Path));
        Assert.Empty(SaveSyncFixture.Strays(f.Ds3Vanilla));
        f.AssertRealSavesUnchanged();
    }

    [SavesFact]
    public async Task After_the_incident_choosing_the_collection_save_says_how_out_and_that_way_works()
    {
        using var f = new SaveSyncFixture();
        await AfterTheIncident(f);
        string shaV = SaveSyncFixture.Sha(f.Ds3Vanilla);
        string shaB = SaveSyncFixture.Sha(f.Ds3);
        var svc = new OneCharacterService(f.Store, new CloneProvisioner(), f.M) { IsGameRunning = _ => false, UtcNow = f.Now, FindSave = _ => null };

        // Michael follows the first refusal's advice and chooses BonfireCollection.sl2 (the one-character step, and bare).
        var w = svc.WriteStep();
        var r = await w.RunAsync(new LaunchRequest(Game.Ds3, f.Ds3, 2, null), default);
        output.WriteLine($"one-character, BonfireCollection.sl2: {r.Message}");
        Assert.False(r.Ok);
        Assert.DoesNotContain("select that save again", r.Message);   // that save is DS30000.sl2, refused itself
        Assert.Contains("Classic's DS3 save", r.Message);
        Assert.Contains("--replace", r.Message);
        Assert.Contains(Path.GetFullPath(f.Ds3), r.Message);

        var bare = new SaveWriteStep(f.Store, f.M) { IsGameRunning = _ => false, UtcNow = f.Now };
        r = await bare.RunAsync(new LaunchRequest(Game.Ds3, f.Ds3, 2, null), default);
        output.WriteLine($"bare, BonfireCollection.sl2: {r.Message}");
        Assert.False(r.Ok);
        Assert.DoesNotContain("select that save again", r.Message);
        Assert.Contains("Classic's DS3 save", r.Message);
        Assert.Equal(shaB, SaveSyncFixture.Sha(f.Ds3));

        // The way out the message names: the character chosen again from the Collection save (MP, slot 2 of it).
        var c = svc.Create(f.Ds3, 2, replace: true);
        output.WriteLine(c.Message);
        Assert.True(c.Ok, c.Message);
        r = await w.RunAsync(new LaunchRequest(Game.Ds3, f.Ds3, 2, null), default);
        output.WriteLine($"after create --replace: {r.Message}");
        Assert.True(r.Ok, r.Message);
        Assert.Equal(Path.GetFullPath(f.Ds3), SaveSyncRecord.Load(f.AppData, Game.Ds3)!.SavePath);

        Assert.Equal(shaV, SaveSyncFixture.Sha(f.Ds3Vanilla));   // Classic's save as the incident left it
        Assert.Empty(SaveSyncFixture.Strays(f.Ds3Vanilla));
        f.AssertRealSavesUnchanged();
    }
}
