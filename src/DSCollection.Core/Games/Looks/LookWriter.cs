using DSCollection.Core.Common;
using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Model;

namespace DSCollection.Core.Games.Looks;

/// <summary>What a look write did: Ok with the checks that passed, or the problems that stopped it (nothing written then).</summary>
public sealed record LookWriteResult(bool Ok, Game Game, int Slot, string OutputPath, IReadOnlyList<string> Checks, IReadOnlyList<string> Problems);

/// <summary>
/// Reads and writes one character's look in a game's save, and nothing else. Like the provisioners it never writes its
/// input: it builds a NEW file at the output path, proves that only the look's bytes changed (in the slot and in its
/// load-screen copy), re-reads the output and checks the look reads back. The caller backs up and swaps the file.
/// It refuses a slot whose load-screen copy does not mirror the slot, because then the byte map does not fit that save.
/// </summary>
public static class LookWriter
{
    // ------------------------------------------------------------------ reads

    public static Ds3Look? ReadDs3(string path, int slot)
    {
        var f = Ds3SaveFile.Open(path);
        return f.Slot(slot) is { } d && Ds3SaveReader.IsSlotOccupied(f, slot) ? Ds3Look.Read(d) : null;
    }

    /// <summary>DSR slot 1-10 as the load menu counts.</summary>
    public static DsrLook? ReadDsr(string path, int slot) => ReadDsr(DsrSaveFile.Open(path), slot);

    /// <summary>DSR slot 1-10 of a save already open.</summary>
    public static DsrLook? ReadDsr(DsrSaveFile f, int slot)
    {
        var e = f.Character(slot); var m = f.Menu;
        if (e == null || m == null || e.All(b => b == 0)) return null;
        return DsrLook.Problem(e, m.AsSpan(DsrRecord(slot))) == null ? DsrLook.Read(e) : null;
    }

    /// <summary>DS2 slot 1-10.</summary>
    public static Ds2Look? ReadDs2(string path, int slot)
    {
        var f = Ds2SaveFile.Open(path);
        var c = f.Character(slot);
        if (c == null || f.Header is not { } h0 || f.Entry(Ds2SaveLayout.Header2Entry) is not { } h22) return null;
        return Ds2Look.Problem(c, h0.AsSpan(Ds2Rec000(slot)), h22.AsSpan(Ds2Rec022(slot))) == null ? Ds2Look.Read(c) : null;
    }

    static int DsrRecord(int slot) => DsrSaveLayout.MenuRecordBase + DsrSaveLayout.MenuRecordStride * (slot - 1);
    static int Ds2Rec000(int slot) => Ds2SlotProvisioner.Record000Base + Ds2SlotProvisioner.RecordSize * (slot - 1);
    static int Ds2Rec022(int slot) => Ds2SlotProvisioner.Record022Base + Ds2SlotProvisioner.RecordSize * (slot - 1);
    static int Ds3Entry(int slot) => Ds3Summary.EntryBase + Ds3Summary.EntryStride * slot;
    const int Ds3EntFace = 0x3A;

    // ------------------------------------------------------------------ writes

    public static LookWriteResult WriteDs3(string inputPath, string outputPath, int slot, Ds3Look look)
    {
        var checks = new List<string>(); var problems = new List<string>();
        LookWriteResult Done(bool ok) => new(ok, Game.Ds3, slot, outputPath, checks, problems);
        try
        {
            if (ProvisionIo.SamePathProblem(inputPath, outputPath) is { } same) { problems.Add(same); return Done(false); }
            byte[] raw = Sl2Io.ReadAllShared(inputPath);
            var file = Ds3SaveFile.Parse(raw, inputPath);
            if (file.Problems.Count > 0) { problems.AddRange(file.Problems); return Done(false); }
            if (slot is < 0 or >= Ds3SaveFile.SlotCount || !Ds3SaveReader.IsSlotOccupied(file, slot)) { problems.Add($"DS3 slot {slot} holds no character"); return Done(false); }
            byte[] s0 = file.Slot(slot)!, m0 = file.SummaryData!;
            var l = Ds3SlotLayout.Parse(s0);
            int ent = Ds3Entry(slot), body = l.GaitemEnd + Ds3SlotLayout.RelBodyType;
            if (!m0.AsSpan(ent + Ds3EntFace, Ds3Look.FaceSize).SequenceEqual(s0.AsSpan(l.Face, Ds3Look.FaceSize)))
            { problems.Add("the load-screen FACE copy does not equal the slot's FACE block; the game has not saved this slot since its last change, so the launcher leaves it alone"); return Done(false); }
            if (m0[ent + Ds3Summary.EntBodyType] != s0[body]) { problems.Add("the load-screen body type does not equal the slot's"); return Done(false); }
            checks.Add($"slot {slot}: FACE block at +0x{l.Face:X} and its load-screen copy agree; body type {s0[body]}");

            byte[] s1 = (byte[])s0.Clone(), m1 = (byte[])m0.Clone();
            look.Face.CopyTo(s1, l.Face); s1[body] = look.BodyType;
            look.Face.CopyTo(m1, ent + Ds3EntFace); m1[ent + Ds3Summary.EntBodyType] = look.BodyType;
            if (!ProvisionIo.OnlyInside(s0, s1, [(l.Face, l.Face + Ds3Look.FaceSize), (body, body + 1)], out var f1)
                || !ProvisionIo.OnlyInside(m0, m1, [(ent + Ds3EntFace, ent + Ds3EntFace + Ds3Look.FaceSize), (ent + Ds3Summary.EntBodyType, ent + Ds3Summary.EntBodyType + 1)], out f1))
            { problems.Add($"internal: a byte outside the look changed (at {f1})"); return Done(false); }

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
            var got = Ds3Look.Read(back.Slot(slot)!);
            if (back.Problems.Count > 0 || !got.SameAs(look)) { problems.Add("the written file does not read back with the new look"); ProvisionIo.Reject(outputPath); return Done(false); }
            for (int s = 0; s < Ds3SaveFile.SlotCount; s++)
                if (s != slot && !(back.Slot(s) ?? []).AsSpan().SequenceEqual(file.Slot(s) ?? [])) { problems.Add($"slot {s} changed"); ProvisionIo.Reject(outputPath); return Done(false); }
            checks.Add("output re-read: container valid, the look reads back, every other slot unchanged");
            return Done(true);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or UnauthorizedAccessException)
        { problems.Add(ex.Message); return Done(false); }
    }

    public static LookWriteResult WriteDsr(string inputPath, string outputPath, int slot, DsrLook look)
    {
        var checks = new List<string>(); var problems = new List<string>();
        LookWriteResult Done(bool ok) => new(ok, Game.Dsr, slot, outputPath, checks, problems);
        try
        {
            if (ProvisionIo.SamePathProblem(inputPath, outputPath) is { } same) { problems.Add(same); return Done(false); }
            byte[] raw = Sl2Io.ReadAllShared(inputPath);
            var file = DsrSaveFile.Parse(raw, inputPath); var box = DsrSaveContainer.Parse(raw);
            if (file.Problems.Count > 0) { problems.AddRange(file.Problems); return Done(false); }
            if (slot is < 1 or > DsrSaveLayout.SlotCount) { problems.Add($"DSR slot {slot} is outside 1-10"); return Done(false); }
            byte[]? e0 = file.Character(slot), m0 = file.Menu;
            if (e0 == null || m0 == null || e0.All(b => b == 0)) { problems.Add($"DSR slot {slot} holds no character"); return Done(false); }
            int rec = DsrRecord(slot);
            if (DsrLook.Problem(e0, m0.AsSpan(rec)) is { } p) { problems.Add(p); return Done(false); }
            if (look.Sex > 1 || DsrLook.HairIndex(look.Sex, look.Hair) < 0) { problems.Add("the new look's hair is not one of the creator's for its sex"); return Done(false); }
            checks.Add($"slot {slot}: gender, hair, colours and face read as mapped; the load-menu record mirrors them");

            byte[] e1 = (byte[])e0.Clone(), m1 = (byte[])m0.Clone();
            look.WriteTo(e1, m1.AsSpan(rec));
            (int, int) R(int a, int n) => (a, a + n);
            if (!ProvisionIo.OnlyInside(e0, e1, [R(DsrLook.Gender, 1), R(DsrLook.Physique, 1), R(DsrLook.HairId, 4), R(DsrLook.HairMenuIndex, 1), R(DsrLook.HairColor, 0x52 + 50)], out var f1)
                || !ProvisionIo.OnlyInside(m0, m1, [R(rec + DsrLook.RecHair, 0x52 + 50)], out f1))
            { problems.Add($"internal: a byte outside the look changed (at {f1})"); return Done(false); }

            byte[] outRaw = (byte[])raw.Clone();
            foreach (var (name, plain) in new[] { (DsrSaveLayout.CharacterEntry(slot), e1), (DsrSaveLayout.MenuEntry, m1) })
            {
                var e = box.Find(name) ?? throw new InvalidDataException($"{name} not located");
                byte[] enc = DsrSaveContainer.Encrypt(plain, box.Iv(e));
                if (enc.Length != e.Size) { problems.Add($"internal: {name} re-encrypts to {enc.Length} bytes, not {e.Size}"); return Done(false); }
                enc.CopyTo(outRaw, e.Offset);
            }
            ProvisionIo.WriteNew(outputPath, outRaw);

            var back = DsrSaveFile.Open(outputPath);
            var be = back.Character(slot)!;
            if (back.Problems.Count > 0 || DsrLook.Problem(be, back.Menu!.AsSpan(rec)) is { } bp) { problems.Add("the written file does not read back cleanly"); ProvisionIo.Reject(outputPath); return Done(false); }
            var got = DsrLook.Read(be);
            if (!got.SameAs(look)) { problems.Add("the written file does not read back with the new look"); ProvisionIo.Reject(outputPath); return Done(false); }
            for (int s = 1; s <= DsrSaveLayout.SlotCount; s++)
                if (s != slot && !(back.Character(s) ?? []).AsSpan().SequenceEqual(file.Character(s) ?? [])) { problems.Add($"slot {s} changed"); ProvisionIo.Reject(outputPath); return Done(false); }
            checks.Add("output re-read: container valid, the look reads back, every other slot unchanged");
            return Done(true);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or UnauthorizedAccessException)
        { problems.Add(ex.Message); return Done(false); }
    }

    public static LookWriteResult WriteDs2(string inputPath, string outputPath, int slot, Ds2Look look)
    {
        var checks = new List<string>(); var problems = new List<string>();
        LookWriteResult Done(bool ok) => new(ok, Game.Ds2, slot, outputPath, checks, problems);
        try
        {
            if (ProvisionIo.SamePathProblem(inputPath, outputPath) is { } same) { problems.Add(same); return Done(false); }
            byte[] raw = Sl2Io.ReadAllShared(inputPath);
            var file = Ds2SaveFile.Parse(raw, inputPath); var box = Ds2SaveContainer.Locate(raw);
            if (file.Problems.Count > 0 || box.Problems.Count > 0) { problems.AddRange(file.Problems.Concat(box.Problems)); return Done(false); }
            if (slot is < 1 or > Ds2SaveLayout.SlotCount) { problems.Add($"DS2 slot {slot} is outside 1-10"); return Done(false); }
            byte[]? c0 = file.Character(slot), h0 = file.Header, g0 = file.Entry(Ds2SaveLayout.Header2Entry);
            if (c0 == null || h0 == null || g0 == null) { problems.Add($"DS2 slot {slot} or its records are missing"); return Done(false); }
            int r0 = Ds2Rec000(slot), r22 = Ds2Rec022(slot);
            if (Ds2Look.Problem(c0, h0.AsSpan(r0), g0.AsSpan(r22)) is { } p) { problems.Add(p); return Done(false); }
            if (look.Data[Ds2Look.GenderAt] > 1 || Array.IndexOf(Ds2Look.HairsFor(look.IsMale), look.Hair) < 0) { problems.Add("the new look's hairstyle is not one of the creator's for its gender"); return Done(false); }
            checks.Add($"slot {slot}: appearance block at +0x{Ds2Look.Block:X} and both load-screen copies agree");

            byte[] c1 = (byte[])c0.Clone(), h1 = (byte[])h0.Clone(), g1 = (byte[])g0.Clone();
            look.Data.CopyTo(c1, Ds2Look.Block); look.Data.CopyTo(h1, r0); look.Data.CopyTo(g1, r22);
            if (!ProvisionIo.OnlyInside(c0, c1, [(Ds2Look.Block, Ds2Look.Block + Ds2Look.Size)], out var f1)
                || !ProvisionIo.OnlyInside(h0, h1, [(r0, r0 + Ds2Look.Size)], out f1) || !ProvisionIo.OnlyInside(g0, g1, [(r22, r22 + Ds2Look.Size)], out f1))
            { problems.Add($"internal: a byte outside the look changed (at {f1})"); return Done(false); }

            byte[] outRaw = (byte[])raw.Clone();
            foreach (var (name, plain) in new[] { (Ds2SaveLayout.CharacterEntry(slot), c1), (Ds2SaveLayout.HeaderEntry, h1), (Ds2SaveLayout.Header2Entry, g1) })
            {
                if (!box.Blobs.TryGetValue(name, out var blob)) { problems.Add($"{name} not located"); return Done(false); }
                byte[] enc = Ds2SaveContainer.Encrypt(raw, blob.Offset, blob.Length, plain);
                if (enc.Length != blob.Length) { problems.Add($"internal: {name} re-encrypts to {enc.Length} bytes, not {blob.Length}"); return Done(false); }
                enc.CopyTo(outRaw, blob.Offset);
            }
            ProvisionIo.WriteNew(outputPath, outRaw);

            var back = Ds2SaveFile.Open(outputPath);
            var bc = back.Character(slot)!;
            if (back.Problems.Count > 0 || Ds2Look.Problem(bc, back.Header!.AsSpan(r0), back.Entry(Ds2SaveLayout.Header2Entry)!.AsSpan(r22)) != null || !Ds2Look.Read(bc).SameAs(look))
            { problems.Add("the written file does not read back with the new look"); ProvisionIo.Reject(outputPath); return Done(false); }
            for (int s = 1; s <= Ds2SaveLayout.SlotCount; s++)
                if (s != slot && !(back.Character(s) ?? []).AsSpan().SequenceEqual(file.Character(s) ?? [])) { problems.Add($"slot {s} changed"); ProvisionIo.Reject(outputPath); return Done(false); }
            checks.Add("output re-read: container valid, the look reads back, every other slot unchanged");
            return Done(true);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or UnauthorizedAccessException)
        { problems.Add(ex.Message); return Done(false); }
    }
}
