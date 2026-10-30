using System.Buffers.Binary;
using DSCollection.Core.Games;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using static DSCollection.Core.Tests.Migration.TestData;
using SavesFact = DSCollection.Core.Tests.Migration.SavesFactAttribute;

namespace DSCollection.Core.Tests.Provision;

/// <summary>
/// Regression tests from the adversarial check of the provisioning work (docs/research/provision.md, "Verification"):
/// a save that does not read is an ask, never an exception; an output that fails its checks is never left in place; a DSR
/// Continue move that nobody asked for is reported; a DS3 restore never captures its own source silently. Copies only
/// (in a temp folder); data/saves is never written.
/// </summary>
public class ProvisionVerifyTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "dsc-provverify-" + Guid.NewGuid().ToString("N"));

    public ProvisionVerifyTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    string Copy(string f) { var p = Path.Combine(_dir, f); File.Copy(Save(f), p, overwrite: true); return p; }

    static LauncherCharacter Ds3Master(Migrator m, string ds3) =>
        m.Import(MigrationSaves.Read(Game.Ds3, ds3).Single(c => c.Slot == 1), Game.Ds3, MigrationSaves.StartingClass(Game.Ds3, ds3, 1)!);

    [Fact]
    public void A_save_that_does_not_read_asks_to_start_the_game_even_with_capture()
    {
        var bad = Path.Combine(_dir, "DRAKS0005.sl2");
        File.WriteAllBytes(bad, new byte[1000]);
        var w = new NewSlotWriter(M);
        string o = Path.Combine(_dir, "out.sl2");
        foreach (bool capture in new[] { false, true })
        {
            var r = w.Write(new LauncherCharacter { Name = "M" }, Game.Dsr, bad, null, o, new NewSlotOptions { CaptureTemplateFromSave = capture });
            Assert.False(r.Ok);
            Assert.Equal(ProvisionAsk.StartGameOnce, r.Ask);
            Assert.False(File.Exists(o));
        }
        var store = new SlotTemplateStore(Path.Combine(_dir, "store"));
        var s = store.Provision(Game.Dsr, bad, o, captureFromSave: true);
        Assert.False(s.Ok);
        Assert.Equal(ProvisionAsk.StartGameOnce, s.Ask);
        Assert.False(File.Exists(o));
        Assert.False(File.Exists(store.PathFor(Game.Dsr)));
    }

    [Fact]
    public void The_ds3_free_slot_ask_does_not_tell_the_player_to_delete_a_character()
    {
        Assert.DoesNotContain("Delete one character", SlotProvisioners.AskText(ProvisionAsk.FreeSlot, Game.Ds3));
        Assert.Contains("Delete one character", SlotProvisioners.AskText(ProvisionAsk.FreeSlot, Game.Dsr));
    }

    sealed class Corrupting(ISaveWriter inner, Action<string> after) : ISaveWriter
    {
        public Game Game => inner.Game;
        public WriteResult Write(string i, string o, WritePlan p) { var r = inner.Write(i, o, p); if (r.Ok) after(o); return r; }
    }

    /// <summary>A writer whose output does not survive the final check (header, size, entry table): the output never stays.</summary>
    [SavesFact]
    public void An_output_that_fails_the_final_check_is_never_left_in_place()
    {
        var dsr = Copy("DRAKS0005.sl2"); var ds3 = Copy("DS30000.sl2");
        var m = M;
        var master = Ds3Master(m, ds3);
        var t = SlotProvisioners.For(Game.Dsr).Capture(dsr, 5);
        var cases = new (string Name, Action<string> Corrupt)[]
        {
            ("entry count", p => { var b = File.ReadAllBytes(p); BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(0x0C), 5000); File.WriteAllBytes(p, b); }),
            ("truncated", p => File.WriteAllBytes(p, File.ReadAllBytes(p)[..0x300])),
            ("entry offset", p => { var b = File.ReadAllBytes(p); BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(0x50), 0x7FFFFFF0); File.WriteAllBytes(p, b); }),
            ("other entry", p => { var b = File.ReadAllBytes(p); b[^1] ^= 0xFF; File.WriteAllBytes(p, b); }),
        };
        foreach (var (name, corrupt) in cases)
        {
            string o = Path.Combine(_dir, $"out-{name.Replace(' ', '-')}.sl2");
            var r = new NewSlotWriter(m, g => new Corrupting(NewSlotWriter.DefaultWriter(g), corrupt)).Write(master, Game.Dsr, dsr, t, o);
            Assert.False(r.Ok, name);
            Assert.False(File.Exists(o), $"{name}: an unverified output was left at the output path");
            Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        }
    }

    /// <summary>DSR slot 6 (the next one): Continue moves to the new slot even without MakeLastPlayed; the result says so.</summary>
    [SavesFact]
    public void A_dsr_continue_move_nobody_asked_for_is_reported()
    {
        var dsr = Copy("DRAKS0005.sl2"); var ds3 = Copy("DS30000.sl2");
        var m = M;
        var t = SlotProvisioners.For(Game.Dsr).Capture(dsr, 5);
        string o = Path.Combine(_dir, "no-lastplayed.sl2");
        var r = new NewSlotWriter(m).Write(Ds3Master(m, ds3), Game.Dsr, dsr, t, o, new NewSlotOptions { Migration = new MigrationOptions { MakeLastPlayed = false } });
        Assert.True(r.Ok, string.Join(" | ", r.Problems));
        Assert.Equal(6, r.Slot);
        Assert.False(r.Plan!.MakeLastPlayed);
        Assert.Equal(4, DsrSaveFile.Open(dsr).Menu![DsrSaveLayout.MenuLastSlot]);
        Assert.Equal(5, DsrSaveFile.Open(o).Menu![DsrSaveLayout.MenuLastSlot]);
        Assert.Contains(r.Warnings, x => x.Contains("MakeLastPlayed was not asked for", StringComparison.Ordinal));
    }

    /// <summary>A DS3 restore with no source never copies a character of the target file into a new slot by itself.</summary>
    [SavesFact]
    public void A_ds3_restore_without_a_source_asks_instead_of_capturing()
    {
        var ds3 = Copy("DS30000.sl2"); var dsr = Copy("DRAKS0005.sl2");
        var m = M;
        var master = m.Import(MigrationSaves.Read(Game.Dsr, dsr).Single(c => c.Slot == 4), Game.Dsr, MigrationSaves.StartingClass(Game.Dsr, dsr, 4)!);
        string o = Path.Combine(_dir, "ds3.sl2");
        var r = new NewSlotWriter(m).Write(master, Game.Ds3, ds3, null, o, new NewSlotOptions { AllowDs3Restore = true, CaptureTemplateFromSave = true });
        Assert.False(r.Ok);
        Assert.Null(r.CapturedTemplate);
        Assert.Equal(ProvisionAsk.CreateCharacterInDs3, r.Ask);
        Assert.False(File.Exists(o));
    }
}
