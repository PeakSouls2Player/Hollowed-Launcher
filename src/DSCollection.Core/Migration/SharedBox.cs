using DSCollection.Core.Model;

namespace DSCollection.Core.Migration;

/// <summary>What a box move did: Ok with the entry that moved (a new uid when part of a stack was split off), or why not.</summary>
public sealed record BoxMove(bool Ok, string Message, int? Uid = null);

/// <summary>
/// The shared Bottomless Box (Michael 2026-11-18: "a master bottomless box shared between all games, accessed via the
/// launcher and the overlay"). It is part of the one character: an entry with <see cref="LauncherItem.InBox"/> set is
/// carried in every game but never written to a held inventory, so what goes in while playing one game comes out in any
/// other.
/// <para>
/// Each game's own storage box (DSR Bottomless Box, DS2 item box, DS3 storage, all decoded 2026-11-18 from in-game deposits,
/// docs/shared-box.md) IS the shared box there (<see cref="NativeBox"/>): <see cref="Migrator.Plan"/> writes the boxed entries
/// into it, and a read-back takes what the player put in or took out of the game's box as a move of the shared box. The
/// slot's own box records from before (another character's) stay in that box and are not the master's (the vault's Storage).
/// </para>
/// <para>
/// A move in the launcher or the overlay changes only the master file and no revision: the launch that follows reads the
/// played slot back first (the entry is still matched where it was written, so nothing is lost or doubled), then writes the
/// slot with the entry in its new place. A stack split by a partial move takes its share of every link's written snapshot
/// with it, so a read-back sees the slot unchanged.
/// </para>
/// </summary>
public static class SharedBox
{
    /// <summary>Whether the writers put the shared box into <paramref name="game"/>'s own storage box (all three since
    /// 2026-11-18).</summary>
    public static bool NativeBox(Game game) => game is Game.Dsr or Game.Ds2 or Game.Ds3;

    /// <summary>Where boxed items are in <paramref name="game"/>, for notes.</summary>
    public static string Where(Game game) => NativeBox(game) ? $"they are in {game}'s own box" : "the launcher keeps them until they are taken out";

    /// <summary>Entries in the box, in the order they went in.</summary>
    public static IReadOnlyList<LauncherItem> Contents(LauncherCharacter ch) =>
        ch.Inventory.Where(i => i.InBox).OrderBy(i => i.BoxedUtc ?? DateTimeOffset.MinValue).ThenBy(i => i.Uid).ToList();

    /// <summary>Puts <paramref name="units"/> of entry <paramref name="uid"/> (all of it when null) in the box. It comes off the loadout.</summary>
    public static BoxMove Deposit(LauncherCharacter ch, int uid, int? units = null, DateTimeOffset? now = null) =>
        Move(ch, uid, units, toBox: true, now ?? DateTimeOffset.UtcNow);

    /// <summary>Takes <paramref name="units"/> of boxed entry <paramref name="uid"/> (all of it when null) out of the box.</summary>
    public static BoxMove Withdraw(LauncherCharacter ch, int uid, int? units = null) =>
        Move(ch, uid, units, toBox: false, DateTimeOffset.UtcNow);

    static BoxMove Move(LauncherCharacter ch, int uid, int? units, bool toBox, DateTimeOffset now)
    {
        var e = ch.Item(uid);
        if (e == null) return new(false, $"item {uid} is not on the character");
        if (e.InBox == toBox) return new(false, toBox ? "already in the Bottomless Box" : "not in the Bottomless Box");
        int n = units ?? e.Quantity;
        if (n < 1) return new(false, $"cannot move {n}");
        if (n > e.Quantity) return new(false, $"the character holds {e.Quantity}, not {n}");
        var moving = e;
        if (n < e.Quantity)
        {
            if (ch.Links.Values.SelectMany(l => l.WrittenItems).Any(w => w.Uid == uid && w.Units != 1))
                return new(false, "this stack counts several units per item in a game; move all of it");
            moving = Split(ch, e, n);
        }
        moving.InBox = toBox;
        moving.BoxedUtc = toBox ? now : null;
        if (toBox) ch.Loadout.Remove(moving.Uid);
        ch.Validate();
        return new(true, toBox ? "put in the Bottomless Box" : "taken out of the Bottomless Box", moving.Uid);
    }

    /// <summary>
    /// Splits <paramref name="n"/> units off <paramref name="e"/> as a new entry (same key and native state, same place).
    /// Each link's written record of <paramref name="e"/> gives the new entry its share: written items first, then held-back
    /// units, so a read-back finds the same total and leaves both entries as they are.
    /// </summary>
    static LauncherItem Split(LauncherCharacter ch, LauncherItem e, int n)
    {
        var part = new LauncherItem
        {
            Uid = ch.NextUid++, Key = e.Key, Quantity = n, InBox = e.InBox, BoxedUtc = e.BoxedUtc,
            Native = new NativeState { Game = e.Native.Game, Id = e.Native.Id, Level = e.Native.Level, Infusion = e.Native.Infusion },
        };
        e.Quantity -= n;
        ch.Inventory.Insert(ch.Inventory.IndexOf(e) + 1, part);
        foreach (var link in ch.Links.Values)
        {
            var w = link.WrittenItems.FirstOrDefault(x => x.Uid == e.Uid);
            if (w == null) continue;
            int fromWritten = Math.Min(n, w.Quantity), fromHeld = n - fromWritten;
            w.Quantity -= fromWritten;
            w.HeldBack = Math.Max(0, w.HeldBack - fromHeld);
            link.WrittenItems.Insert(link.WrittenItems.IndexOf(w) + 1, new WrittenItem
            {
                Uid = part.Uid, Key = w.Key, Category = w.Category, Id = w.Id, Upgrade = w.Upgrade, Infusion = w.Infusion,
                Quantity = fromWritten, Units = w.Units, HeldBack = fromHeld,
            });
        }
        return part;
    }

    /// <summary>
    /// The master entry a record of <paramref name="game"/>'s save stands for, through the link's written snapshot: the exact
    /// record first, then the same (category, id). Entries in <paramref name="taken"/> are skipped (pass one set per listing,
    /// so two identical copies map to two entries). Null for game-bound, unknown or unsynced records.
    /// </summary>
    public static int? UidOf(LauncherCharacter ch, Game game, InventoryItem record, ISet<int>? taken = null)
    {
        if (record.InStorage || !ch.Links.TryGetValue(game, out var link)) return null;
        bool Free(WrittenItem w) => (taken == null || !taken.Contains(w.Uid)) && ch.Item(w.Uid) is { InBox: false };
        var w = link.WrittenItems.FirstOrDefault(x => Free(x) && x.Category == record.Category && x.Id == record.Id && x.Upgrade == record.Upgrade
                    && string.Equals(x.Infusion, record.Infusion, StringComparison.OrdinalIgnoreCase))
                ?? link.WrittenItems.FirstOrDefault(x => Free(x) && x.Category == record.Category && x.Id == record.Id);
        if (w == null) return null;
        taken?.Add(w.Uid);
        return w.Uid;
    }

    /// <summary>
    /// Puts <paramref name="count"/> of a record of <paramref name="game"/>'s save (all of it when null) in the box: the
    /// master entries the slot's record stands for, through the link's snapshot. A stack the plan merged from several entries
    /// (the same item read in two games) gives from each in turn. Fails for records that are not the shared character's.
    /// </summary>
    public static BoxMove DepositRecord(LauncherCharacter ch, Game game, InventoryItem record, int? count = null, DateTimeOffset? now = null)
    {
        if (record.InStorage) return new(false, "already in the game's own box");
        if (!ch.Links.TryGetValue(game, out var link)) return new(false, $"the shared character is not in {game} yet");
        bool stack = record.Category is ItemCategory.Goods or ItemCategory.Ammo;
        if (!stack)
        {
            var uid = UidOf(ch, game, record);
            return uid == null ? new(false, "not one of the shared character's items (kept in its own world)") : Deposit(ch, uid.Value, null, now);
        }
        int left = count ?? record.Quantity;
        BoxMove? last = null;
        foreach (var w in link.WrittenItems.Where(w => !w.InBox && w.Category == record.Category && w.Id == record.Id && w.Quantity > 0).ToList())
        {
            if (left <= 0) break;
            var e = ch.Item(w.Uid);
            if (e == null || e.InBox) continue;
            int take = Math.Min(left, w.Units == 1 ? Math.Min(e.Quantity, w.Quantity) : e.Quantity);
            if (w.Units != 1 && take < e.Quantity) continue;
            var r = Deposit(ch, e.Uid, take, now);
            if (!r.Ok) return r;
            left -= w.Units == 1 ? take : w.Quantity;
            last = r;
        }
        return last ?? new(false, "not one of the shared character's items (kept in its own world)");
    }

    /// <summary>
    /// Boxed entries <paramref name="game"/>'s slot still holds in its bag (put in the box since that slot was last written):
    /// (category, id, upgrade, infusion, count) as the slot holds them, so a view of the save can leave them out until the
    /// next write moves them into the game's box.
    /// </summary>
    public static IReadOnlyList<(ItemCategory Category, int Id, int Upgrade, string? Infusion, int Count)> StillInSlot(LauncherCharacter ch, Game game)
    {
        if (!ch.Links.TryGetValue(game, out var link)) return [];
        return link.WrittenItems.Where(w => w.Quantity > 0 && !w.InBox && ch.Item(w.Uid) is { InBox: true })
            .Select(w => (w.Category, w.Id, w.Upgrade, w.Infusion, w.Quantity)).ToList();
    }

    /// <summary>Boxed entries no slot holds now, i.e. that will appear in a bag only when taken out. Information for the UI.</summary>
    public static int Count(LauncherCharacter ch) => ch.Inventory.Count(i => i.InBox);
}
