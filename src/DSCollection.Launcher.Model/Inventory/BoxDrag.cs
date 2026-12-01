using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Inventory;

/// <summary>Which side of Character &gt; Inventory's side-by-side view: the bag (left) or the Bottomless Box (right).</summary>
public enum BoxSide { Bag, Box }

/// <summary>The two moves of the shared box (<see cref="SharedBoxService"/>), apart so a drop can be tested without a character file.</summary>
public interface IBoxMoves
{
    (bool Ok, string Message) DepositRecord(Game game, InventoryItem record, int? count = null);
    (bool Ok, string Message) Withdraw(int uid, int? units = null);
}

/// <summary>
/// What is being dragged: a bag entry (its world and the save record it stands for, with the quantity the view shows) or a
/// boxed entry (its master uid). <paramref name="Uid"/> of a bag entry is the master entry it maps to, null when none does
/// (world-bound, or not the shared character's).
/// </summary>
public sealed record BoxDragItem(
    BoxSide From, string Name, Game Game, InventoryItem? Record, int? Uid, int Quantity, bool Stackable,
    bool GameBound = false, bool InStorage = false, bool Equipped = false)
{
    /// <summary>A stack that can move in part.</summary>
    public bool Splittable => Stackable && Quantity > 1;

    public static BoxDragItem FromBag(Game game, string name, InventoryItem record, int? uid, bool stackable, bool gameBound, bool equipped) =>
        new(BoxSide.Bag, name, game, record, uid, record.Quantity, stackable, gameBound, record.InStorage, equipped);

    public static BoxDragItem FromBox(BoxEntry e) =>
        new(BoxSide.Box, e.Name, e.Native, e.Item, e.Uid, e.Quantity, e.Stackable);
}

/// <summary>What a drop does: nothing (same side), refused with a note, ask how many, or move now.</summary>
public enum BoxDropKind { None, Refused, AskCount, Move }

/// <param name="Count">Move: how many (null: the whole entry). AskCount: the most that can move, the default.</param>
public sealed record BoxDrop(BoxDropKind Kind, string? Message = null, int? Count = null)
{
    public static readonly BoxDrop None = new(BoxDropKind.None);
    public static BoxDrop Refuse(string why) => new(BoxDropKind.Refused, why);
}

/// <summary>
/// The side-by-side view's drag and drop (Michael 2026-12-01: the box on the right, the bag on the left, items dragged
/// between them). The same rules as the card's Put in box / Take out: world-bound items stay out, nothing moves while a
/// cut-short save write is pending, a stack asks how many (Shift moves it whole). The move itself is the service's.
/// </summary>
public static class BoxDrag
{
    public const string GameBoundMessage = "Stays in its own world, so it cannot go in the shared box.";
    public const string NotSharedMessage = "Not one of your shared character's items, so it cannot go in the shared box.";
    public const string AlreadyBoxedMessage = "Already in the Bottomless Box.";

    /// <param name="blocked">Why box moves are held back now (<see cref="BoxState.Blocked"/>), or null.</param>
    /// <param name="readOnly">Why drags are off now (the live view of a running game), or null.</param>
    public static BoxDrop Plan(BoxDragItem item, BoxSide target, bool wholeStack, string? blocked, string? readOnly = null)
    {
        if (item.From == target) return BoxDrop.None;
        if (readOnly != null) return BoxDrop.Refuse(readOnly);
        if (blocked != null) return BoxDrop.Refuse(blocked);
        if (item.From == BoxSide.Bag)
        {
            if (item.InStorage) return BoxDrop.Refuse(AlreadyBoxedMessage);
            if (item.GameBound) return BoxDrop.Refuse(GameBoundMessage);
            if (item.Uid == null || item.Record == null) return BoxDrop.Refuse(NotSharedMessage);
        }
        else if (item.Uid == null) return BoxDrop.Refuse("Not in the box any more.");
        if (!item.Splittable) return new(BoxDropKind.Move, Count: null);
        return wholeStack ? new(BoxDropKind.Move, Count: item.Quantity) : new(BoxDropKind.AskCount, Count: item.Quantity);
    }

    /// <summary>
    /// Moves <paramref name="count"/> of <paramref name="item"/> (null or a single item: all of it) to the other side, the
    /// card's calls: a bag record goes in by <see cref="IBoxMoves.DepositRecord"/> (only a stack takes a count, an equipped
    /// item comes off), a boxed entry comes out by <see cref="IBoxMoves.Withdraw"/>.
    /// </summary>
    public static (bool Ok, string Message) Execute(IBoxMoves box, BoxDragItem item, int? count)
    {
        int? n = item.Splittable && count is int c ? Math.Clamp(c, 1, item.Quantity) : null;
        if (item.From == BoxSide.Bag)
        {
            if (item.Record is not { } record) return (false, NotSharedMessage);
            // The view's quantity: part of a stack that went in already is not offered again.
            return box.DepositRecord(item.Game, record with { Quantity = item.Quantity }, item.Splittable ? n ?? item.Quantity : null);
        }
        if (item.Uid is not int uid) return (false, "Not in the box any more.");
        return box.Withdraw(uid, item.Splittable ? n ?? item.Quantity : 1);
    }
}
