using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Inventory;

/// <summary>One entry of the shared Bottomless Box as the page shows it.</summary>
/// <param name="Uid">The master entry.</param>
/// <param name="Key">Catalog key.</param>
/// <param name="Name">Display name (the catalog's), or the key.</param>
/// <param name="Item">The item in its native game's terms, for icons and details (<see cref="Native"/>).</param>
/// <param name="Native">The game the item is native to (where it was last read or changed).</param>
/// <param name="Quantity">Copies, or the stack's size in standard units.</param>
/// <param name="Stackable">Whether part of it can be moved.</param>
/// <param name="InSlot">Games whose save still holds it in the bag (put in the box since that game was last written).</param>
public sealed record BoxEntry(int Uid, string Key, string Name, InventoryItem Item, Game Native, int Quantity, bool Stackable, IReadOnlyList<Game> InSlot);

/// <summary>What the Bottomless Box page shows: the box, or why there is none, and why moves are held back now.</summary>
public sealed record BoxState(IReadOnlyList<BoxEntry> Items, LauncherCharacter? Master, string? Missing, string? Blocked);

/// <summary>
/// Character &gt; Inventory &gt; Bottomless Box: the shared box of the one character (Core <see cref="SharedBox"/>). Moves
/// change only character.json, under the store's lock; every game gets them on its next launch (the launch reads the
/// played slot back first, then writes the slot without the boxed items). Held back while a Collection game runs when
/// <see cref="RunningGame"/> is set (the launcher sets it; the game's own box is live there). Without it: a move
/// made then is newer than that slot's loadout, so the read-back after the session keeps it. Also held back while a cut
/// short save write is waiting to be finished, since finishing or undoing it replaces character.json.
/// </summary>
public sealed class SharedBoxService(CharacterStore store, ItemCatalog? catalog = null) : IBoxMoves
{
    ItemCatalog? Catalog => catalog ?? ItemCatalog.Default;

    /// <summary>
    /// The Collection game running now, if any. While one runs, moves wait (stage 1 of live sync, 2026-12-01: the game
    /// holds its save and its own box, and what it does there shows here live; a launcher move would only land after it
    /// closes). Set by the root; null = never.
    /// </summary>
    public Func<Game?>? RunningGame { get; set; }

    /// <summary>
    /// While a game runs: the master as the running game has it right now (its live items folded in, in memory only, see
    /// <see cref="LiveMaster"/>), so the box shows what was put in or taken out in game at once. Null = the file as is.
    /// </summary>
    public Func<LauncherCharacter, LauncherCharacter>? LiveView { get; set; }

    public BoxState Load()
    {
        LauncherCharacter? master;
        try { master = store.Load(); }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        { return new([], null, $"The character file cannot be read ({ex.Message}). Restore it on the Saves page.", null); }
        if (master == null) return new([], null, "No shared character yet. Create your character on Home; then the box is theirs, in every world.", null);
        if (LiveView != null) master = LiveView(master);
        return new(Entries(master), master, null, Blocked());
    }

    /// <summary>The note a launcher change gets while <paramref name="game"/> runs.</summary>
    public static string WaitsFor(Game game) => $"Changes wait for {GameInfo.Of(game).Name} to close.";

    /// <summary>The box's entries, oldest first.</summary>
    public IReadOnlyList<BoxEntry> Entries(LauncherCharacter master)
    {
        var cat = Catalog;
        var list = new List<BoxEntry>();
        foreach (var e in SharedBox.Contents(master))
        {
            var item = cat?[e.Key];
            var n = e.Native;
            var category = item?.ModelCategory ?? ItemCategory.Other;
            // Standard items (goods, rings, ammo) read their category from the native row.
            if (item?.Standard?.Native(n.Game, n.Id) is { } sn) category = sn.ReaderCategory;
            var inSlot = master.Links.Where(l => l.Value.WrittenItems.Any(w => w.Uid == e.Uid && w.Quantity > 0 && !w.InBox)).Select(l => l.Key).ToList();
            list.Add(new BoxEntry(e.Uid, e.Key, item?.Name ?? e.Key,
                new InventoryItem(category, n.Id, e.Quantity, n.Level, n.Infusion, item?.Name),
                n.Game, e.Quantity, item?.Stackable ?? e.Quantity > 1, inSlot));
        }
        return list;
    }

    /// <summary>
    /// Whether box moves for <paramref name="game"/> apply inside it while it runs (its DLL offers them: dscboot
    /// inv_apply.h; DSR so far). Set by the root; null = never.
    /// </summary>
    public Func<Game, bool>? MovesInGame { get; set; }

    /// <summary>
    /// Applies a move inside the running <paramref name="game"/> and waits for the game to confirm it (its answer, then its
    /// inventory batch): the item (in that game's reader terms), true = into its box, how many. Nothing is written to
    /// character.json: the game holds the change, the live view shows it at once and the read-back after the game exits
    /// records it, as a move made in the game's own box menu. Set by the root.
    /// </summary>
    public Func<Game, InventoryItem, bool, int, (bool Ok, string Message)>? MoveInGame { get; set; }

    bool InGame(Game running) => MoveInGame != null && MovesInGame?.Invoke(running) == true;

    (bool Ok, string Message) MoveLive(Game running, InventoryItem item, bool toBox, int count, string name)
    {
        var (ok, message) = MoveInGame!(running, item, toBox, count);
        string what = count > 1 ? $"{name} x{count}" : name;
        string where = GameInfo.Of(running).Name;
        if (!ok) return (false, $"Not moved: {message}.");
        return (true, (toBox ? $"{what} went into the box in {where}, now." : $"{what} came out of the box in {where}, now.") +
                      (message.Length > 0 ? $" ({message})" : ""));
    }

    static bool Stacks(InventoryItem i) => i.Category is ItemCategory.Goods or ItemCategory.Ammo;

    string? Blocked()
    {
        if (RunningGame?.Invoke() is Game running && !InGame(running)) return WaitsFor(running);
        foreach (var g in ItemCatalog.AllGames)
            if (File.Exists(PendingSaveWrite.PathFor(store.Directory, g)))
                return $"An earlier {GameInfo.Of(g).Name} save write was cut short. Travel there once so the launcher can finish it, then use the box.";
        return null;
    }

    /// <summary>The master entry a record of <paramref name="game"/>'s save stands for (null: not the shared character's, or
    /// a world-bound item). <paramref name="taken"/>: one set per listing, so two identical copies map to two entries.</summary>
    public static int? UidOf(LauncherCharacter master, Game game, InventoryItem record, ISet<int>? taken = null) =>
        SharedBox.UidOf(master, game, record, taken);

    /// <summary>Puts <paramref name="units"/> of entry <paramref name="uid"/> (all when null) in the box.</summary>
    public (bool Ok, string Message) Deposit(int uid, int? units = null) => Apply(ch => SharedBox.Deposit(ch, uid, units), true);

    /// <summary>Puts <paramref name="count"/> of a record of <paramref name="game"/>'s save (all when null) in the box.</summary>
    public (bool Ok, string Message) DepositRecord(Game game, InventoryItem record, int? count = null)
    {
        // While a game runs: its own bag and box, inside it (only that game's items); the rest waits for it to close.
        if (RunningGame?.Invoke() is Game running)
        {
            if (game != running || !InGame(running)) return (false, WaitsFor(running));
            int n = Stacks(record) ? Math.Clamp(count ?? record.Quantity, 1, Math.Max(1, record.Quantity)) : 1;
            return MoveLive(running, record with { Quantity = n }, true, n, record.Name ?? "The item");
        }
        return Apply(ch => SharedBox.DepositRecord(ch, game, record, count), true);
    }

    /// <summary>Takes <paramref name="units"/> of boxed entry <paramref name="uid"/> (all when null) out of the box.</summary>
    /// <summary>
    /// Takes <paramref name="count"/> of a record of the running <paramref name="game"/>'s own box (the bag view shows them
    /// with <see cref="InventoryItem.InStorage"/>) back into its bag, inside the game. Only while that game runs and takes
    /// box moves; otherwise the shared box's Take out (<see cref="Withdraw"/>) is the way.
    /// </summary>
    public (bool Ok, string Message) WithdrawRecord(Game game, InventoryItem record, int? count = null)
    {
        if (RunningGame?.Invoke() is not Game running || running != game || !InGame(running))
            return (false, RunningGame?.Invoke() is Game r ? WaitsFor(r) : "Take it out in the Bottomless Box view.");
        int n = Stacks(record) ? Math.Clamp(count ?? record.Quantity, 1, Math.Max(1, record.Quantity)) : 1;
        return MoveLive(running, record with { Quantity = n, InStorage = true }, false, n, record.Name ?? "The item");
    }

    public (bool Ok, string Message) Withdraw(int uid, int? units = null)
    {
        if (RunningGame?.Invoke() is Game running)
        {
            if (!InGame(running)) return (false, WaitsFor(running));
            // The entry as the box shows it now (the live view): only what lies in the running game's own box comes out there.
            BoxState state;
            try { state = Load(); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { return (false, ex.Message); }
            if (state.Items.FirstOrDefault(e => e.Uid == uid) is not { } entry) return (false, "Not moved: it is not in the box.");
            if (entry.Native != running) return (false, WaitsFor(running));
            int n = entry.Stackable ? Math.Clamp(units ?? entry.Quantity, 1, entry.Quantity) : 1;
            return MoveLive(running, entry.Item with { Quantity = n }, false, n, entry.Name);
        }
        return Apply(ch => SharedBox.Withdraw(ch, uid, units), false);
    }

    (bool Ok, string Message) Apply(Func<LauncherCharacter, BoxMove> move, bool toBox)
    {
        // character.json waits while a game runs (its moves go in game: DepositRecord, Withdraw).
        if (RunningGame?.Invoke() is Game running) return (false, WaitsFor(running));
        try
        {
            using var held = store.Exclusive();
            var master = store.Load();
            if (master == null) return (false, "The shared character is gone. Nothing was changed.");
            if (Blocked() is { } why) return (false, why);
            var r = move(master);
            if (!r.Ok) return (false, $"Not moved: {r.Message}.");
            store.Save(master);
            string name = master.Item(r.Uid!.Value) is { } e ? Catalog?[e.Key]?.Name ?? e.Key : "The item";
            int qty = master.Item(r.Uid.Value)?.Quantity ?? 1;
            string what = qty > 1 ? $"{name} x{qty}" : name;
            return (true, toBox
                ? $"{what} went into the Bottomless Box. It leaves your bag in every world the next time you travel."
                : $"{what} came out of the Bottomless Box. It is in your bag in every world from the next time you travel.");
        }
        catch (TimeoutException ex) { return (false, ex.Message); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        { return (false, $"The box could not be saved ({ex.Message}). Nothing was changed."); }
    }
}
