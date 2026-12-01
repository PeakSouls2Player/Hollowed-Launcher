using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Stats;

namespace DSCollection.Cli;

/// <summary>One self-check line: what was checked and whether it held.</summary>
public sealed record SelfCheck(string Name, bool Pass, string Detail)
{
    public override string ToString() => $"{(Pass ? "PASS" : "FAIL")}  {Name}{(Detail.Length > 0 ? ": " + Detail : "")}";
}

/// <summary>
/// dsc's own checks of a written save, on top of the writer's: they use the readers and a BND4 walk written here, not
/// writer code. The same checks as tests/DSCollection.Core.Tests/Migration/EndToEndMigrationTests.cs (VerifyAgainstPlan,
/// OtherSlotsUnchanged, ContainerCheck). BND4 layout from docs/research/save-*.md: u32 entry count at 0x0C, 0x20-byte
/// entry headers from 0x40 (+0x08 i64 size, +0x10 u32 data offset, +0x14 u32 UTF-16 name offset); each entry starts
/// with MD5(rest of the entry).
/// </summary>
public static class WriteVerifier
{
    public static string Sha256(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    /// <summary>The entries a write into <paramref name="slot"/> may change (writers' docs, docs/research/write-*.md).</summary>
    public static IReadOnlySet<string> AllowedEntries(Game g, int slot) => g switch
    {
        Game.Dsr => new HashSet<string> { $"USER_DATA{slot - 1:000}", "USER_DATA010" },
        Game.Ds2 => new HashSet<string> { $"USER_DATA{slot:000}", "USER_DATA000", "USER_DATA022" },
        _ => new HashSet<string> { $"USER_DATA{slot:000}", "USER_DATA010" },
    };

    public static List<SelfCheck> Verify(Game game, string inputPath, string outputPath, WritePlan plan, WriteResult result,
        IReadOnlyList<GameCharacter> before)
    {
        var checks = new List<SelfCheck>();
        checks.Add(Container(inputPath, outputPath, result.ChangedEntries, AllowedEntries(game, plan.Slot)));

        IReadOnlyList<GameCharacter> after;
        try { after = MigrationSaves.Read(game, outputPath); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or EndOfStreamException or InvalidOperationException)
        {
            checks.Add(new("re-read the output with the game's reader", false, ex.Message));
            return checks;
        }
        var slotBefore = before.Single(c => c.Slot == plan.Slot);
        var slotAfter = after.SingleOrDefault(c => c.Slot == plan.Slot);
        if (slotAfter == null) { checks.Add(new("re-read the written slot", false, $"slot {plan.Slot} is missing in the output")); return checks; }
        checks.Add(new("re-read the written slot", true, $"slot {plan.Slot} '{slotAfter.Name}' SL {slotAfter.SoulLevel}"));
        checks.AddRange(AgainstPlan(plan, slotBefore, slotAfter, result.NotWritten));
        var others = OtherSlotsUnchanged(before, after, plan.Slot);
        checks.Add(new("every other slot reads exactly as before", others.Count == 0,
            others.Count == 0 ? $"{before.Count - 1} other character(s)" : string.Join("; ", others)));
        return checks;
    }

    static string Canon(string? infusion) => infusion == null ? "" : infusion.ToLowerInvariant();
    static string Sig(ItemCategory c, int id, int q, int u, string? inf) => $"{c}:{id}x{q}+{u}{(inf == null ? "" : "/" + Canon(inf))}";
    static List<string> Held(GameCharacter c) =>
        c.Inventory.Where(i => !i.InStorage).Select(i => Sig(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion)).Order(StringComparer.Ordinal).ToList();
    static List<string> Stored(GameCharacter c) =>
        c.Inventory.Where(i => i.InStorage).Select(i => Sig(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion)).Order(StringComparer.Ordinal).ToList();

    static List<string> Diff(IReadOnlyList<string> want, IReadOnlyList<string> got)
    {
        var w = want.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var h = got.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var lines = new List<string>();
        foreach (var k in w.Keys.Union(h.Keys).Order(StringComparer.Ordinal))
        {
            int a = w.GetValueOrDefault(k), b = h.GetValueOrDefault(k);
            if (a != b) lines.Add($"{k}: expected {a}, found {b}");
        }
        return lines;
    }

    static string Eq(Loadout? l) => l == null ? "null" :
        $"R[{string.Join(",", l.RightHand)}] L[{string.Join(",", l.LeftHand)}] H{l.Head} C{l.Chest} A{l.Hands} G{l.Legs} Rings[{string.Join(",", l.Rings)}]";

    static Loadout? PlannedEquip(WritePlan plan, GameCharacter existing)
    {
        if (plan.Equipped is not { } pe || plan.Items == null) return existing.Equipped;
        int? Id(int? k) => k is int i ? plan.Items[i].Id : null;
        return new Loadout(pe.RightHand.Select(Id).ToArray(), pe.LeftHand.Select(Id).ToArray(), Id(pe.Head), Id(pe.Chest), Id(pe.Hands), Id(pe.Legs),
            pe.Rings.Select(Id).ToArray(), []);
    }

    static string Short(List<string> d, int n) => string.Join("; ", d.Take(n)) + (d.Count > n ? $"; {d.Count - n} more" : "");

    static IEnumerable<SelfCheck> AgainstPlan(WritePlan plan, GameCharacter before, GameCharacter after, IReadOnlyList<int> notWritten)
    {
        if (plan.Name != null) yield return new("name", plan.Name == after.Name, $"planned '{plan.Name}', read '{after.Name}'");
        if (plan.Stats != null)
        {
            var read = StatTranslator.StatsOf(after);
            yield return new("stats (native order)", plan.Stats.SequenceEqual(read), $"planned [{string.Join(" ", plan.Stats)}], read [{string.Join(" ", read)}]");
        }
        if (plan.SoulLevel is int sl) yield return new("soul level", sl == after.SoulLevel, $"planned {sl}, read {after.SoulLevel}");
        if (plan.Souls is long s) yield return new("souls", s == after.Souls, $"planned {s}, read {after.Souls}");
        if (plan.Items != null)
        {
            var want = plan.Items.Where((p, k) => !notWritten.Contains(k) && !p.InStorage).Select(i => Sig(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion)).Order(StringComparer.Ordinal).ToList();
            var d = Diff(want, Held(after));
            yield return new("held inventory equals the plan (category, id, quantity, upgrade, infusion)", d.Count == 0,
                d.Count == 0 ? $"{want.Count} entries" : Short(d, 12));
        }
        else
        {
            var d = Diff(Held(before), Held(after));
            yield return new("held inventory unchanged (items not planned)", d.Count == 0, d.Count == 0 ? $"{Held(after).Count} entries" : Short(d, 12));
        }
        if (plan.Items != null && plan.ReplaceStorage)
        {
            var boxWant = plan.Items.Where((p, k) => !notWritten.Contains(k) && p.InStorage).Select(i => Sig(i.Category, i.Id, i.Quantity, i.Upgrade, i.Infusion)).Order(StringComparer.Ordinal).ToList();
            var sb = Diff(boxWant, Stored(after));
            yield return new("storage box equals the plan (the shared Bottomless Box)", sb.Count == 0, sb.Count == 0 ? $"{boxWant.Count} entries" : Short(sb, 6));
        }
        else
        {
        var se = Diff(Stored(before), Stored(after));
        yield return new("storage box unchanged", se.Count == 0, se.Count == 0 ? $"{Stored(after).Count} entries" : Short(se, 6));
        }
        var eq = PlannedEquip(plan, before);
        yield return new("equipped hands, armor and rings", Eq(eq) == Eq(after.Equipped), Eq(eq) == Eq(after.Equipped) ? Eq(after.Equipped) : $"planned {Eq(eq)}, read {Eq(after.Equipped)}");
    }

    static string Json(object o) => JsonSerializer.Serialize(o);

    static List<string> OtherSlotsUnchanged(IReadOnlyList<GameCharacter> before, IReadOnlyList<GameCharacter> after, int slot)
    {
        var p = new List<string>();
        var b = before.Where(c => c.Slot != slot).ToDictionary(c => c.Slot);
        var a = after.Where(c => c.Slot != slot).ToDictionary(c => c.Slot);
        if (!b.Keys.Order().SequenceEqual(a.Keys.Order())) p.Add($"occupied slots changed: [{string.Join(",", b.Keys.Order())}] -> [{string.Join(",", a.Keys.Order())}]");
        foreach (var (k, c) in b)
            // Warnings are left out: the DS3 reader adds "file is not named DS30000.sl2" for any other file name (observed).
            if (a.TryGetValue(k, out var c2) && Json(c with { Warnings = [] }) != Json(c2 with { Warnings = [] })) p.Add($"slot {k} reads differently after the write");
        return p;
    }

    /// <summary>Same length, valid MD5 in every entry, no byte outside the entries changed, the entries that differ equal the
    /// writer's ChangedEntries and lie within the allowed set.</summary>
    public static SelfCheck Container(string inputPath, string outputPath, IReadOnlyList<string> changedEntries, IReadOnlySet<string> allowed)
    {
        const string name = "container (independent BND4 walk): same length, every MD5 valid, only the expected entries differ";
        byte[] a = File.ReadAllBytes(inputPath), b = File.ReadAllBytes(outputPath);
        if (a.Length != b.Length) return new(name, false, $"length {a.Length} -> {b.Length}");
        if (b.Length < 0x40 || !b.AsSpan(0, 4).SequenceEqual("BND4"u8)) return new(name, false, "output is not BND4");
        int n = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(0x0C));
        if (n < 1 || n > 64 || 0x40 + 0x20L * n > b.Length) return new(name, false, $"implausible entry count {n}");
        var inside = new bool[b.Length];
        var differ = new List<string>();
        var problems = new List<string>();
        for (int i = 0; i < n; i++)
        {
            int h = 0x40 + 0x20 * i;
            long size = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(h + 8));
            int off = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(h + 0x10));
            int nameOff = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(h + 0x14));
            if (size < 16 || off < 0 || off + size > b.Length || nameOff < 0 || nameOff >= b.Length) return new(name, false, $"entry {i} header out of range");
            int e = nameOff;
            while (e + 1 < b.Length && (b[e] != 0 || b[e + 1] != 0)) e += 2;
            string entry = Encoding.Unicode.GetString(b, nameOff, e - nameOff);
            var blob = b.AsSpan(off, (int)size);
            if (!MD5.HashData(blob[16..]).AsSpan().SequenceEqual(blob[..16])) problems.Add($"{entry}: MD5 invalid");
            if (!a.AsSpan(off, (int)size).SequenceEqual(blob)) differ.Add(entry);
            Array.Fill(inside, true, off, (int)size);
        }
        for (int k = 0; k < b.Length; k++)
            if (!inside[k] && a[k] != b[k]) { problems.Add($"byte 0x{k:X} outside every entry changed"); break; }
        if (!differ.Order().SequenceEqual(changedEntries.Order()))
            problems.Add($"entries that differ [{string.Join(",", differ)}] != the writer's ChangedEntries [{string.Join(",", changedEntries)}]");
        foreach (var d in differ) if (!allowed.Contains(d)) problems.Add($"entry {d} changed but should not");
        return problems.Count == 0
            ? new(name, true, $"{n} entries, changed: {(differ.Count == 0 ? "none (byte-identical)" : string.Join(", ", differ))}")
            : new(name, false, string.Join("; ", problems));
    }
}
