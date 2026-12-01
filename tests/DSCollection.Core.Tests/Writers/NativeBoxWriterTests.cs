using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using Xunit;

namespace DSCollection.Core.Tests.Writers;

/// <summary>
/// Each game's own storage box written as the shared Bottomless Box (docs/shared-box.md): on copies of the real saves in
/// data/saves, every occupied slot is written with its own items (held and boxed, ReplaceStorage) and must read back the
/// same; then a weapon and part of a stack go into the box, read back there, and come out again.
/// </summary>
public class NativeBoxWriterTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "dsc-nativebox-" + Guid.NewGuid().ToString("N"));

    public NativeBoxWriterTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch (IOException) { } }

    static string? Save(string name) =>
        Ds3W.RepoRoot is { } r && File.Exists(Path.Combine(r, "data", "saves", name)) ? Path.Combine(r, "data", "saves", name) : null;

    sealed record GameIo(Game Game, string File, ISaveWriter Writer, Func<string, IReadOnlyList<GameCharacter>> Read);

    static IEnumerable<GameIo> Games()
    {
        if (Save("DRAKS0005.sl2") is { } dsr)
            yield return new(Game.Dsr, dsr, new DsrSaveWriter(options: new DsrWriterOptions { AllowModIds = true }), p => new DsrSaveReader().Read(p));
        if (Save("DS2SOFS0000.sl2") is { } ds2)
            yield return new(Game.Ds2, ds2, new Ds2SaveWriter(), p => new Ds2SaveReader().Read(p));
        foreach (var n in new[] { "DS30000.sl2", "BonfireCollection.sl2" })
            if (Save(n) is { } ds3)
                yield return new(Game.Ds3, ds3, new Ds3SaveWriter(), p => new Ds3SaveReader().Read(p));
    }

    static string Sig(ItemCategory c, int id, int q, int up, string? inf, bool box) =>
        $"{(box ? "box " : "")}{c}:{id}:x{q}:+{up}:{(string.IsNullOrEmpty(inf) || inf == "Normal" ? "" : inf)}";

    static List<string> Sigs(IEnumerable<PlannedItem> items, WriteResult? r = null) =>
        items.Where((_, k) => r == null || !r.NotWritten.Contains(k)).Select(i => Sig(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion, i.InStorage)).OrderBy(x => x, StringComparer.Ordinal).ToList();

    static List<string> Sigs(GameCharacter ch) =>
        ch.Inventory.Select(i => Sig(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion, i.InStorage)).OrderBy(x => x, StringComparer.Ordinal).ToList();

    static List<PlannedItem> PlanOf(GameCharacter ch) =>
        ch.Inventory.Select(i => new PlannedItem(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion, null, i.InStorage)).ToList();

    (WriteResult Result, GameCharacter? After) Write(GameIo io, string input, int slot, List<PlannedItem> items, string name)
    {
        string output = Path.Combine(_tmp, $"{io.Game}-{slot}-{name}-{Path.GetFileName(input)}");
        var r = io.Writer.Write(input, output, new WritePlan { Game = io.Game, Slot = slot, Items = items, ReplaceStorage = true });
        return (r, r.Ok ? io.Read(output).FirstOrDefault(c => c.Slot == slot) : null);
    }

    [Fact]
    public void Every_slot_writes_its_own_bag_and_box_unchanged_and_items_go_in_and_out_of_the_box()
    {
        var games = Games().ToList();
        if (games.Count == 0) return;   // data/saves (Michael's real saves) are not present
        var fails = new List<string>();
        int slots = 0, moves = 0;
        var movedIn = new HashSet<Game>();
        foreach (var io in games)
            foreach (var ch in io.Read(io.File))
            {
                string where = $"{io.Game} {Path.GetFileName(io.File)} slot {ch.Slot} {ch.Name}";
                var plan = PlanOf(ch);
                var (r, after) = Write(io, io.File, ch.Slot, plan, "identity");
                // A slot over a list's capacity (DS2's main list) is refused as before the box; not a box matter.
                if (!r.Ok && r.Problems.Any(p => p.Contains("main inventory list, which holds"))) continue;
                if (!r.Ok) { fails.Add($"{where} identity: {string.Join(" | ", r.Problems.Take(3))}"); continue; }
                // Items the writer leaves out (DS2's type guard, DS3's full held list) are reported in NotWritten.
                if (!Sigs(plan, r).SequenceEqual(Sigs(after!))) { fails.Add($"{where} identity reads back differently: {Diff(Sigs(plan, r), Sigs(after!))}"); continue; }
                plan = plan.Where((_, k) => !r.NotWritten.Contains(k)).ToList();
                slots++;

                // Into the box: a weapon nobody holds in a hand, and one of a stack of goods (split off the held stack).
                var eq = ch.Equipped;
                var hands = (eq?.RightHand ?? []).Concat(eq?.LeftHand ?? []).Where(x => x != null).Select(x => x!.Value).ToHashSet();
                int wi = plan.FindIndex(p => !p.InStorage && p.Category == ItemCategory.Weapon && !hands.Contains(p.Id) && p.Id is not (900000 or 110000 or 3400000));
                int gi = plan.FindIndex(p => !p.InStorage && p.Category == ItemCategory.Goods && p.Quantity >= 3 && p.Quantity < 99);
                if (wi < 0 || gi < 0) continue;
                var moved = plan.ToList();
                moved[wi] = moved[wi] with { InStorage = true };
                moved[gi] = moved[gi] with { Quantity = moved[gi].Quantity - 1 };
                int boxed = moved.FindIndex(p => p.InStorage && p.Category == ItemCategory.Goods && p.Id == plan[gi].Id);
                if (boxed >= 0) moved[boxed] = moved[boxed] with { Quantity = moved[boxed].Quantity + 1 };
                else moved.Add(plan[gi] with { Quantity = 1, InStorage = true });
                string written = Path.Combine(_tmp, $"{io.Game}-{ch.Slot}-in-{Path.GetFileName(io.File)}");
                var (r2, after2) = Write(io, io.File, ch.Slot, moved, "in");
                if (!r2.Ok) { fails.Add($"{where} into the box: {string.Join(" | ", r2.Problems.Take(3))}"); continue; }
                if (!Sigs(moved, r2).SequenceEqual(Sigs(after2!))) { fails.Add($"{where} into the box reads back differently: {Diff(Sigs(moved, r2), Sigs(after2!))}"); continue; }

                // And out again, from the written file.
                var (r3, after3) = Write(io, written, ch.Slot, plan, "out");
                if (!r3.Ok) { fails.Add($"{where} out of the box: {string.Join(" | ", r3.Problems.Take(3))}"); continue; }
                if (!Sigs(plan, r3).SequenceEqual(Sigs(after3!))) { fails.Add($"{where} out of the box reads back differently: {Diff(Sigs(plan, r3), Sigs(after3!))}"); continue; }
                moves++;
                movedIn.Add(io.Game);
            }
        Assert.True(fails.Count == 0, $"{fails.Count} failure(s) ({slots} slot(s) written, {moves} moved in and out):\n{string.Join("\n", fails)}");
        foreach (var g in games.Select(x => x.Game).Distinct())
            Assert.True(movedIn.Contains(g), $"no {g} slot had a weapon and a stack to move");
    }

    static string Diff(List<string> want, List<string> got)
    {
        var w = want.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var g2 = got.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var missing = w.Where(kv => g2.GetValueOrDefault(kv.Key) < kv.Value).Select(kv => kv.Key).Take(5);
        var extra = g2.Where(kv => w.GetValueOrDefault(kv.Key) < kv.Value).Select(kv => kv.Key).Take(5);
        return $"missing [{string.Join(", ", missing)}] extra [{string.Join(", ", extra)}]";
    }
}
