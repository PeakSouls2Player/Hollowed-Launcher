using System.Runtime.CompilerServices;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;

namespace DSCollection.Launcher.Model.Saves;

/// <summary>
/// Cross Mode's rule for the shared character's living/hollow state (docs/hollowing.md). Pure: it reads nothing and
/// writes nothing; the save sync (OneCharacter) decides when to apply it.
///
/// The character carries its state with it: the canonical state is the one read from the game played last. Living
/// forms map to each other (DS3 Embered = DS1/DS2 Human; DS3 Unembered = Hollow). Hollow depth carries as a fraction of each game's
/// fully hollow level (DS2 10, DS3 15); DS1 is only Hollow, so a hollow arriving from DS1 keeps the target's own depth
/// (at least the shallowest hollow). DS1's humanity count is never carried: it stays with DS1.
/// </summary>
public static class HumanityCarry
{
    /// <summary>The state read from the game played last: the newest <c>PlayedUtc</c> among the states whose form is known
    /// (DSR's is not located, so it never leads); null when none is.</summary>
    public static HumanityState? Canonical(IEnumerable<(HumanityState State, DateTime PlayedUtc)> read) =>
        read.Where(r => r.State.FormKnown).OrderByDescending(r => r.PlayedUtc).Select(r => r.State).FirstOrDefault();

    /// <summary>
    /// <paramref name="source"/> as <paramref name="to"/>'s state. <paramref name="targetNow"/> is the target slot's current
    /// state (keeps DS1's humanity, and the depth when DS1 says only "Hollow"). A DS3 hollow level above 0 needs the Dark
    /// Sigil in the slot for the game to keep it; the writer must give it.
    /// </summary>
    public static HumanityState Carry(HumanityState source, Game to, HumanityState? targetNow = null)
    {
        if (!source.FormKnown) throw new ArgumentException($"{source.Game}'s form is not known, so it cannot be carried", nameof(source));
        int? humanity = to == Game.Dsr ? targetNow?.Humanity : null;
        if (source.Game == to) return source with { Humanity = humanity ?? source.Humanity };
        if (source.IsHuman) return new HumanityState(to, true, 0, humanity, [$"living form carried from {source.Game}"]);

        int full = HumanityState.FullHollowing(to);
        int level;
        if (to == Game.Dsr) level = 1;
        else if (source.Game == Game.Dsr || source.HollowLevel == null)
            // No depth to carry (DS1 is just Hollow; a DS3 level not read): keep the target's own, else the shallowest.
            level = targetNow is { IsHuman: false, HollowLevel: int own } ? own : to == Game.Ds2 ? 1 : 0;
        else
        {
            double fraction = source.HollowLevel.Value / (double)HumanityState.FullHollowing(source.Game);
            level = (int)Math.Round(Math.Clamp(fraction, 0, 1) * full, MidpointRounding.AwayFromZero);
            // DS2 has no hollow at 0 (0 is human); DS3 Unembered at hollowing 0 is a hollow form already.
            if (to == Game.Ds2) level = Math.Max(level, 1);
        }
        return new HumanityState(to, false, level, humanity, [$"hollow carried from {source.Game} level {source.HollowLevel?.ToString() ?? "?"}"]);
    }

    static readonly ConditionalWeakTable<GameCharacter, HumanityState> Known = new();

    /// <summary>The state read with <paramref name="character"/> (CharacterLoader), or null when it was not read.</summary>
    public static HumanityState? Of(GameCharacter character) => Known.TryGetValue(character, out var s) ? s : null;

    internal static void Remember(GameCharacter character, HumanityState? state)
    {
        if (state != null) Known.AddOrUpdate(character, state);
    }
}
