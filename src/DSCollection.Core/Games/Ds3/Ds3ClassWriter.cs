using DSCollection.Core.Common;
using DSCollection.Core.Games.Looks;
using DSCollection.Core.Model;

namespace DSCollection.Core.Games.Ds3;

/// <summary>
/// Sets a DS3 character's starting class, the one byte the save writer never writes: PlayerGameData +0x9E in the slot
/// (<see cref="Ds3SlotLayout.RelClass"/>) and its load-screen copy USER_DATA010 entry +0x21F (<see cref="Ds3Summary.EntClass"/>).
/// Only for a character the launcher is making from a fresh template, before its stats are written: the class is the
/// baseline the writer and the game's rebirth (Rosaria) measure the stats from. Like <see cref="LookWriter"/> it writes a
/// NEW file, proves that only those two bytes changed, and re-reads the output.
/// </summary>
public static class Ds3ClassWriter
{
    /// <param name="hp">When set: HP, max HP and base max HP (PlayerGameData +0x08/+0x0C/+0x10) for the class's Vigor. DS3 keeps
    /// the saved values until a level-up, and the writer does not recompute them.</param>
    /// <param name="stamina">When set: stamina, max and base max (+0x24/+0x28/+0x2C) for the class's Endurance.</param>
    public static LookWriteResult Write(string inputPath, string outputPath, int slot, int classId, int? hp = null, int? stamina = null)
    {
        var checks = new List<string>(); var problems = new List<string>();
        LookWriteResult Done(bool ok) => new(ok, Game.Ds3, slot, outputPath, checks, problems);
        try
        {
            if (classId < 0 || classId >= Ds3Summary.ClassNames.Count) { problems.Add($"class id {classId} is not one of DS3's 0-{Ds3Summary.ClassNames.Count - 1}"); return Done(false); }
            if (ProvisionIo.SamePathProblem(inputPath, outputPath) is { } same) { problems.Add(same); return Done(false); }
            byte[] raw = Sl2Io.ReadAllShared(inputPath);
            var file = Ds3SaveFile.Parse(raw, inputPath);
            if (file.Problems.Count > 0) { problems.AddRange(file.Problems); return Done(false); }
            if (slot is < 0 or >= Ds3SaveFile.SlotCount || !Ds3SaveReader.IsSlotOccupied(file, slot)) { problems.Add($"DS3 slot {slot} holds no character"); return Done(false); }
            byte[] s0 = file.Slot(slot)!, m0 = file.SummaryData!;
            var l = Ds3SlotLayout.Parse(s0);
            int at = l.GaitemEnd + Ds3SlotLayout.RelClass, ent = Ds3Summary.EntryBase + Ds3Summary.EntryStride * slot + Ds3Summary.EntClass;
            if (s0[at] != m0[ent]) { problems.Add($"the slot's class byte ({s0[at]}) and its load-screen copy ({m0[ent]}) differ; the map does not fit this slot"); return Done(false); }
            checks.Add($"slot {slot}: class byte at +0x{at:X} = {s0[at]} ({Name(s0[at])}), load-screen copy agrees");

            byte[] s1 = (byte[])s0.Clone(), m1 = (byte[])m0.Clone();
            s1[at] = (byte)classId; m1[ent] = (byte)classId;
            var allowed = new List<(int, int)> { (at, at + 1) };
            void Triple(int rel, int? v, string what)
            {
                if (v is not int n) return;
                int o = l.GaitemEnd + rel;
                for (int k = 0; k < 3; k++) System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(s1.AsSpan(o + 4 * k), n);
                allowed.Add((o, o + 12));
                checks.Add($"{what} {System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(s0.AsSpan(o + 8))} -> {n} (current, max, base max)");
            }
            Triple(Ds3SlotLayout.RelHp, hp, "HP");
            Triple(Ds3SlotLayout.RelStamina, stamina, "stamina");
            byte[] outRaw = (byte[])raw.Clone();
            foreach (var (name, plain) in new[] { (Ds3SaveFile.SlotEntry(slot), s1), (Ds3SaveFile.SummaryEntry, m1) })
            {
                var loc = file.EntryLocation(name) ?? throw new InvalidDataException($"{name} not located");
                byte[] enc = Ds3SaveFile.EncryptEntry(plain, raw.AsSpan((int)loc.Offset + 16, 16));
                if (enc.Length != loc.Size) { problems.Add($"internal: {name} re-encrypts to {enc.Length} bytes, not {loc.Size}"); return Done(false); }
                enc.CopyTo(outRaw, (int)loc.Offset);
            }
            ProvisionIo.WriteNew(outputPath, outRaw);

            var back = Ds3SaveFile.Open(outputPath);
            var b = back.Slot(slot)!;
            if (back.Problems.Count > 0 || b[at] != classId || new Ds3Summary(back.SummaryData!).StartingClass(slot) != classId)
            { problems.Add("the written file does not read back with the new class"); ProvisionIo.Reject(outputPath); return Done(false); }
            if (!ProvisionIo.OnlyInside(s0, b, allowed, out var f1) || !ProvisionIo.OnlyInside(m0, back.SummaryData!, [(ent, ent + 1)], out f1))
            { problems.Add($"a byte outside the class changed (at {f1})"); ProvisionIo.Reject(outputPath); return Done(false); }
            for (int s = 0; s < Ds3SaveFile.SlotCount; s++)
                if (s != slot && !(back.Slot(s) ?? []).AsSpan().SequenceEqual(file.Slot(s) ?? [])) { problems.Add($"slot {s} changed"); ProvisionIo.Reject(outputPath); return Done(false); }
            checks.Add($"class set to {classId} ({Name(classId)}); output re-read, only the two class bytes changed");
            return Done(true);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or UnauthorizedAccessException)
        { problems.Add(ex.Message); return Done(false); }
    }

    static string Name(int id) => id >= 0 && id < Ds3Summary.ClassNames.Count ? Ds3Summary.ClassNames[id] : "?";
}
