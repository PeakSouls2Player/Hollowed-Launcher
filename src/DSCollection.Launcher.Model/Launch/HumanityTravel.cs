using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.Saves;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// Travel's part of Cross Mode's living/hollow rule (docs/hollowing.md): before <see cref="SaveWriteStep"/> writes the
/// master into a game's slot, the state read from the game played last (the newest read-back after play,
/// <see cref="SaveSyncRecord.LastReadUtc"/>) is carried into that game (<see cref="HumanityCarry.Carry"/>) and put on the
/// plan, so the writer writes it inside the same backed-up, checked write. Read-only itself.
/// DSR is left alone while <see cref="HumanityReader.DsrHumanityWriteConfirmed"/> is false, and any game whose slot's form
/// cannot be read (<see cref="HumanityState.FormKnown"/>) is too.
/// </summary>
public static class HumanityTravel
{
    static readonly SaveReaders Readers = new();

    /// <summary>
    /// <paramref name="plan"/> with <see cref="WritePlan.Humanity"/> set when the carried state differs from what
    /// <paramref name="current"/> (the target slot, read from <paramref name="sourcePath"/>) holds; otherwise the plan as is.
    /// <paramref name="fresher"/>: records updated during this launch (catch-up read-backs) that are not saved yet.
    /// </summary>
    public static WritePlan Apply(WritePlan plan, string sourcePath, GameCharacter current, string storeDirectory,
        IEnumerable<SaveSyncRecord> fresher, DateTime nowUtc, List<string> notes)
    {
        var game = plan.Game;
        if (game == Game.Dsr && !HumanityReader.DsrHumanityWriteConfirmed) return plan;
        var targetNow = Read(sourcePath, current);
        if (targetNow is not { FormKnown: true }) return plan;

        var fresh = fresher.ToDictionary(r => r.Game);
        var read = new List<(HumanityState, DateTime)>();
        foreach (var g in Enum.GetValues<Game>())
        {
            var rec = fresh.GetValueOrDefault(g) ?? SaveSyncRecord.Load(storeDirectory, g);
            if (rec?.LastReadUtc is not DateTime when) continue;
            if (g == game) { read.Add((targetNow, when)); continue; }
            if (ReadSlot(rec.SavePath, g, rec.Slot) is { } other) read.Add((other, fresh.ContainsKey(g) ? nowUtc : when));
        }
        var canonical = HumanityCarry.Canonical(read);
        if (canonical == null || canonical.Game == game) return plan;
        var want = HumanityCarry.Carry(canonical, game, targetNow);
        if (want.IsHuman == targetNow.IsHuman && (game == Game.Ds3 || want.HollowLevel == targetNow.HollowLevel)) return plan;
        notes.Add($"{GameInfo.Of(game).Short}: {targetNow.Label} -> {want.Label} (carried from {GameInfo.Of(canonical.Game).Short}, played last: {canonical.Label})");
        return plan with { Humanity = want };
    }

    static HumanityState? Read(string path, GameCharacter character)
    {
        try { return SaveFiles.TryDetect(path, out var save, out _, character.Game) ? HumanityReader.Read(save!, character) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException || SaveReaders.IsSlotFailure(ex)) { return null; }
    }

    static HumanityState? ReadSlot(string path, Game game, int slot)
    {
        try
        {
            if (!File.Exists(path) || !SaveFiles.TryDetect(path, out var save, out _, game) || save!.Game != game) return null;
            return Readers.ReadSlot(save, slot) is { } c ? HumanityReader.Read(save, c) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EndOfStreamException or ArithmeticException || SaveReaders.IsSlotFailure(ex)) { return null; }
    }
}
