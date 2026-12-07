using SoulsFormats;

namespace GearPort;

/// <summary>
/// "Award on use" goods (2026-11-16): a goods row whose use applies a 1 s no-effect SpEffect, plus a common event that
/// waits for the player to have that SpEffect, awards an item lot and restarts. DS3 does this in vanilla (Forked Pale
/// Tongue 368: SpEffect 3740, lot 4500, common event 9570 started in event 0 with 2000[0](slot, 9570, lot, speffect));
/// DSR has no such event, so it gets one built from the same vanilla instructions (DS1's 4-argument 4[5]).
/// The common.emevd is rebuilt from the game's stock file on every run, and the lines and event this step adds are
/// stripped first, so a run over an already-built file (e.g. a mounted install) gives the same result.
/// </summary>
public static class GoodsAward
{
    public sealed record Award(int ToId, int Lot, int SpEffect);

    /// <summary>The award event in both games (DS3: vanilla's own; DSR: new, id checked free in every vanilla DSR emevd).</summary>
    public const int EventId = 9570;
    /// <summary>DS3 vanilla starts 9570 in slots 0 and 1: GearPort's slots start here.</summary>
    const int Ds3FirstSlot = 10;

    static byte[] Ints(params int[] v) { var b = new byte[v.Length * 4]; for (int i = 0; i < v.Length; i++) BitConverter.GetBytes(v[i]).CopyTo(b, i * 4); return b; }
    static bool StartsAward(EMEVD.Instruction i, Func<int, bool> slot) =>
        i.Bank == 2000 && i.ID == 0 && i.ArgData.Length >= 8 && BitConverter.ToInt32(i.ArgData, 4) == EventId && slot(BitConverter.ToInt32(i.ArgData, 0));
    static EMEVD.Instruction Start(int slot, Award a) => new(2000, 0, Ints(slot, EventId, a.Lot, a.SpEffect));

    /// <summary>DSR common.emevd: stock + event 9570 + one start line per award at the end of event 0 (slots 0..).</summary>
    public static string Dsr(string stock, string output, IReadOnlyList<Award> awards)
    {
        var e = EMEVD.Read(stock);
        var ev0 = e.Events.FirstOrDefault(x => x.ID == 0) ?? throw new InvalidDataException($"{stock}: no event 0");
        e.Events.RemoveAll(x => x.ID == EventId);
        ev0.Instructions.RemoveAll(i => StartsAward(i, _ => true));
        var ev = new EMEVD.Event(EventId, EMEVD.Event.RestBehaviorType.Default);
        ev.Instructions.Add(new EMEVD.Instruction(2000, 2, Ints(0)));                                        // Set Network Sync State (as vanilla 750, DS3 9570)
        ev.Instructions.Add(new EMEVD.Instruction(4, 5, new byte[] { 0, 0, 0, 0, 0x10, 0x27, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 1, 0, 0, 0 }));   // IF player 10000 has SpEffect X (MAIN)
        ev.Instructions.Add(new EMEVD.Instruction(2003, 36, Ints(0)));                                      // Award Items (Including Clients): lot X
        ev.Instructions.Add(new EMEVD.Instruction(1001, 0, BitConverter.GetBytes(1.5f)));                   // wait 1.5 s (the SpEffect lasts 1 s)
        ev.Instructions.Add(new EMEVD.Instruction(1000, 4, Ints(1)));                                       // END: restart
        ev.Parameters.Add(new EMEVD.Parameter(2, 0, 0, 4));   // lot      -> 2003[36] byte 0
        ev.Parameters.Add(new EMEVD.Parameter(1, 8, 4, 4));   // SpEffect -> 4[5] byte 8
        e.Events.Add(ev);
        for (int k = 0; k < awards.Count; k++) ev0.Instructions.Add(Start(k, awards[k]));
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        AtomicFile.Save(output, t => e.Write(t));
        return $"{output}: event {EventId} + {awards.Count} start lines in event 0 (slots 0-{awards.Count - 1})";
    }

    /// <summary>DS3 common.emevd: stock + one start line of vanilla event 9570 per award, after vanilla's own (slots 10..).</summary>
    public static string Ds3(string stock, string output, IReadOnlyList<Award> awards)
    {
        var e = EMEVD.Read(stock);
        var ev0 = e.Events.FirstOrDefault(x => x.ID == 0) ?? throw new InvalidDataException($"{stock}: no event 0");
        var tmpl = e.Events.FirstOrDefault(x => x.ID == EventId) ?? throw new InvalidDataException($"{stock}: no event {EventId}");
        if (!tmpl.Instructions.Any(i => i.Bank == 2003 && i.ID == 36) || tmpl.Parameters.Count != 2)
            throw new InvalidDataException($"{stock}: event {EventId} is not vanilla's award-on-SpEffect event");
        ev0.Instructions.RemoveAll(i => StartsAward(i, s => s >= Ds3FirstSlot));
        int at = ev0.Instructions.FindLastIndex(i => StartsAward(i, _ => true));
        if (at < 0) throw new InvalidDataException($"{stock}: event 0 never starts {EventId}");
        ev0.Instructions.InsertRange(at + 1, awards.Select((a, k) => Start(Ds3FirstSlot + k, a)));
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        AtomicFile.Save(output, t => e.Write(t));
        return $"{output}: {awards.Count} start lines of event {EventId} in event 0 (slots {Ds3FirstSlot}-{Ds3FirstSlot + awards.Count - 1})";
    }
}
