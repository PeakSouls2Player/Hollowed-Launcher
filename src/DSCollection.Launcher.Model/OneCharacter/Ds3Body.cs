using DSCollection.Core.Games;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.OneCharacter;

/// <summary>Outcome of <see cref="Ds3Body.Make"/>.</summary>
/// <param name="Committed">The character after the write, its DS3 link included (save it as the master).</param>
/// <param name="Souls">Souls written into the DS3 slot.</param>
public sealed record Ds3BodyMade(bool Ok, int? Slot, LauncherCharacter? Committed, long Souls, IReadOnlyList<string> Checks, IReadOnlyList<string> Problems, IReadOnlyList<string> Warnings);

/// <summary>
/// A DS3 slot for a character that comes from DSR or DS2 (<see cref="CrossGameConverter"/>): DS3 is the home game and keeps
/// a character's world in its slot, so the slot is cloned from the just-created starting slot the character creator uses,
/// set to <paramref name="cls"/>, and the character (already imported from its own game) is written into it by the
/// unchanged <see cref="Migrator"/> and the launcher's DS3 writer (<see cref="Launch.SaveWriteStep.DefaultWriter"/>, the
/// Collection's mod rows allowed), exactly as the first write into a new DSR or DS2 copy.
/// The starting slot's own class gear does not come along (its Estus, Darksign and other goods stay). Then every other
/// character of the save must read exactly as before. The input is never written; the caller backs it up and swaps.
/// </summary>
public static class Ds3Body
{
    public static Ds3BodyMade Make(string inputPath, string outputPath, SlotTemplate fresh, LauncherCharacter character, Ds3ClassStart cls, Migrator migrator, ISaveWriter? writer = null)
    {
        var checks = new List<string>(); var problems = new List<string>(); var warnings = new List<string>();
        int? slot = null; LauncherCharacter? committed = null; long souls = 0;
        Ds3BodyMade Done(bool ok) => new(ok, slot, ok ? committed : null, souls, checks, problems, warnings.Distinct().ToList());

        if (fresh.Game != Game.Ds3 || fresh.Kind != Ds3SlotProvisioner.KindFresh) { problems.Add($"the starting slot is a {fresh.Game} '{fresh.Kind}' template, not a just-created DS3 character"); return Done(false); }
        string inFull = Path.GetFullPath(inputPath), outFull = Path.GetFullPath(outputPath);
        if (string.Equals(inFull, outFull, StringComparison.OrdinalIgnoreCase)) { problems.Add("output path is the input path; the input is never written"); return Done(false); }
        if (character.Name.Length is 0 or > NewCharacterSpec.MaxNameLength) { problems.Add($"DS3 names are 1-{NewCharacterSpec.MaxNameLength} characters; '{character.Name}' is not"); return Done(false); }

        string stem = outFull + $".body-{Guid.NewGuid():N}";
        string t1 = stem + ".1.tmp", t2 = stem + ".2.tmp";
        try
        {
            byte[] input0 = File.ReadAllBytes(inFull);

            // ---- 1. a new slot from the starting slot
            var pr = new Ds3SlotProvisioner().Provision(inFull, t1, fresh);
            checks.AddRange(pr.Checks.Select(c => "provision: " + c));
            if (!pr.Ok) { problems.AddRange(pr.Problems.Select(p => "provision: " + p)); return Done(false); }
            int d = pr.Slot!.Value; slot = d;

            // ---- 2. class
            var cw = Ds3ClassWriter.Write(t1, t2, d, cls.Id, cls.Hp, cls.Stamina);
            checks.AddRange(cw.Checks.Select(c => "class: " + c));
            if (!cw.Ok) { problems.AddRange(cw.Problems.Select(p => "class: " + p)); return Done(false); }

            // ---- 3. the character, as on any first write into a new slot (the start's class gear left out)
            var start = MigrationSaves.Read(Game.Ds3, t2).SingleOrDefault(c => c.Slot == d);
            if (start == null) { problems.Add($"the new slot {d} does not read"); return Done(false); }
            static bool Gear(InventoryItem i) => i.Category is ItemCategory.Weapon or ItemCategory.Armor or ItemCategory.Ring or ItemCategory.Spell or ItemCategory.Ammo;
            var bare = start with { Inventory = start.Inventory.Where(i => i.InStorage || !Gear(i)).ToList() };
            var (plan, report) = migrator.Plan(character, Game.Ds3, d, bare, new MigrationOptions { TargetClass = cls.Name, MakeLastPlayed = false, DiscardUnsyncedTargetChanges = true });
            if (!report.Ok || report.Committed == null) { problems.AddRange(report.Problems.Select(p => "plan: " + p)); return Done(false); }
            warnings.AddRange(report.Lossy.Select(l => l.ToString()));
            var wr = (writer ?? Launch.SaveWriteStep.DefaultWriter(Game.Ds3, true)).Write(t2, outFull, plan);
            checks.AddRange(wr.Checks.Select(c => "writer: " + c));
            warnings.AddRange(wr.Warnings);
            if (!wr.Ok) { problems.AddRange(wr.Problems.Select(p => "writer: " + p)); return Done(false); }
            Migrator.VaultNotWritten(report, wr);
            committed = report.Committed;
            souls = plan.Souls ?? start.Souls;

            // ---- 4. against the original input
            var fails = new List<string>();
            if (!File.ReadAllBytes(inFull).AsSpan().SequenceEqual(input0)) fails.Add("the input changed while it was being written from");
            static string Sig(GameCharacter c) => System.Text.Json.JsonSerializer.Serialize(c with { Warnings = [] });
            var before = MigrationSaves.Read(Game.Ds3, inFull);
            var after = MigrationSaves.Read(Game.Ds3, outFull);
            if (!before.Select(Sig).SequenceEqual(after.Where(c => c.Slot != d).Select(Sig))) fails.Add("another character reads differently");
            var ch = after.SingleOrDefault(c => c.Slot == d);
            if (ch == null) fails.Add($"slot {d} does not read");
            else
            {
                if (ch.Name != character.Name) fails.Add($"name reads '{ch.Name}', not '{character.Name}'");
                if (MigrationSaves.StartingClass(Game.Ds3, outFull, d) is not { } k || !string.Equals(k, cls.Name, StringComparison.OrdinalIgnoreCase)) fails.Add($"class does not read as {cls.Name}");
                if (ch.Souls != souls) fails.Add($"souls read {ch.Souls}, not {souls}");
            }
            if (fails.Count > 0)
            {
                problems.AddRange(fails.Select(f => "final check: " + f));
                try { File.Move(outFull, outFull + ".rejected", overwrite: true); } catch (IOException) { }
                return Done(false);
            }
            checks.Add($"final check: '{character.Name}' {cls.Name} SL {ch!.SoulLevel} in slot {d}; every other character reads exactly as before");
            return Done(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            problems.Add($"{ex.GetType().Name}: {ex.Message}");
            return Done(false);
        }
        finally
        {
            foreach (var f in new[] { t1, t2 }) try { if (File.Exists(f)) File.Delete(f); } catch (IOException) { }
        }
    }
}
