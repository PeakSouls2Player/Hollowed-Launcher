using DSCollection.Core.Migration;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Saves;

/// <summary>
/// The shared character as the launcher holds it now (character.json), worn on one game's own slot of it. A game's save
/// only learns the shared loadout on that game's next trip, so the DS3 slot Home shows still wears what DS3 last saw
/// after gear changed in DSR or DS2 (Michael, 2026-12-01: Home showed the old red mask and no armour while DSR wore the
/// Knight Helm and Smough's Armor). The shared loadout is put on the slot with the ids the launcher last wrote for each
/// item into that game (its link's written items); an item never written there keeps the slot empty, as the next write
/// would leave it unless it can be ported.
/// </summary>
public static class SharedLook
{
    /// <summary>
    /// <paramref name="slot"/> wearing <paramref name="master"/>'s loadout, when it is the master's slot in its game (the
    /// link's slot and the same name); otherwise <paramref name="slot"/> unchanged.
    /// </summary>
    public static GameCharacter Wearing(GameCharacter slot, LauncherCharacter? master)
    {
        if (master == null || !master.Links.TryGetValue(slot.Game, out var link) || link.Slot != slot.Slot
            || !string.Equals(master.Name, slot.Name, StringComparison.OrdinalIgnoreCase))
            return slot;
        var lo = master.Loadout;
        var (hands, rings) = Migrator.SlotCounts(slot.Game);

        int? Id(int? uid)
        {
            if (uid is not int u || master.Item(u) is { InBox: true }) return null;
            if (link.WrittenItems.FirstOrDefault(w => w.Uid == u) is { } w) return w.Id;
            // Bought or found since the last write: its own game's id, when it is this game's item.
            return master.Item(u) is { Native: { } n } && n.Game == slot.Game ? n.Id : null;
        }
        int?[] Map(int?[] uids, int count)
        {
            var ids = new int?[count];
            for (int i = 0; i < count && i < uids.Length; i++) ids[i] = Id(uids[i]);
            return ids;
        }

        var worn = new Loadout(Map(lo.RightHand, hands), Map(lo.LeftHand, hands), Id(lo.Head), Id(lo.Chest), Id(lo.Hands), Id(lo.Legs),
            Map(lo.Rings, rings), slot.Equipped?.Spells ?? []);
        return slot with { Equipped = worn };
    }
}
