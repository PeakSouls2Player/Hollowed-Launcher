using DSCollection.Core.Model;
using DSCollection.Core.Saves;

namespace DSCollection.Core.Overlay;

/// <summary>
/// Puts the overlay's chunked inventory back together: inv_begin, its inv lines, inv_end (all of one seq) make one
/// <see cref="OverlayEvent.Inventory"/>. A batch is dropped (the next one is waited for) when a line of another seq or
/// game comes in between, a part comes without its begin, or the count at the end is not the count announced.
/// </summary>
public sealed class LiveInventoryAssembler
{
    Game? _game;
    int _seq, _count;
    bool _boxKnown;
    List<LiveItem>? _items;

    /// <summary>Why the last batch was dropped (for the log), or null.</summary>
    public string? Dropped { get; private set; }

    /// <summary>Feeds one parsed event. Returns the whole inventory on a good inv_end, else null.</summary>
    public OverlayEvent.Inventory? Feed(OverlayEvent e)
    {
        switch (e)
        {
            case OverlayEvent.InventoryBegin b:
                if (_items != null) Dropped = $"{_game} seq {_seq}: a new batch began before its end";
                _game = b.Game;
                _seq = b.Seq;
                _count = b.Count;
                _boxKnown = b.BoxKnown;
                _items = new List<LiveItem>(b.Count);
                return null;
            case OverlayEvent.InventoryPart p:
                if (_items == null || p.Game != _game || p.Seq != _seq) { Drop($"{p.Game} seq {p.Seq}: a part without its begin"); return null; }
                _items.AddRange(p.Items);
                if (_items.Count > _count) Drop($"{p.Game} seq {p.Seq}: more records than the {_count} announced");
                return null;
            case OverlayEvent.InventoryEnd end:
                if (_items == null || end.Game != _game || end.Seq != _seq) { Drop($"{end.Game} seq {end.Seq}: an end without its begin"); return null; }
                if (_items.Count != _count) { Drop($"{end.Game} seq {end.Seq}: {_items.Count} records, {_count} announced"); return null; }
                var done = new OverlayEvent.Inventory(end.Game, _items, _boxKnown);
                _items = null;
                _game = null;
                Dropped = null;
                return done;
            default:
                return null;
        }
    }

    void Drop(string why)
    {
        Dropped = why;
        _items = null;
        _game = null;
    }
}
