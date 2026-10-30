using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Journey;

/// <summary>
/// Home's "Continue where I left off": the world the character played last, by the journey journal (a world's
/// <see cref="WorldJourney.LastPlayed"/> moves when a read of its save shows play since the read before). Travelling there
/// is an ordinary Travel: the game loads the save where the character stood when it quit.
/// </summary>
public sealed record ContinuePoint(Game Game, DateTimeOffset At)
{
    /// <summary>The world played most recently, or null before the journal has seen any play.</summary>
    public static ContinuePoint? Latest(JourneyJournal journal) =>
        journal.Worlds
            .Where(w => w.Value.LastPlayed != null)
            .Select(w => new ContinuePoint(w.Key, w.Value.LastPlayed!.Value))
            .OrderByDescending(p => p.At)
            .FirstOrDefault();

    /// <summary>
    /// The bonfire the character last rested at, by name, when the journey atlas lists it under the id the save keeps:
    /// DS2's MapObjectBonfireParam id (The Far Fire 4650). DS3 keeps a BonfireWarpParam row only through the bonfire table
    /// the shell reads, and DSR's bonfires are not listed yet, so both give null here.
    /// </summary>
    public static string? BonfireName(Game game, int? lastBonfire, JourneyAtlas atlas) =>
        game == Game.Ds2 && lastBonfire is int id ? atlas.BonfireName(game, id) : null;

    /// <summary>"just now", "25 minutes ago", "3 hours ago", "yesterday", "4 days ago", or the date past a fortnight.</summary>
    public static string Ago(DateTimeOffset at, DateTimeOffset now)
    {
        var span = now - at;
        if (span < TimeSpan.FromMinutes(2)) return "just now";
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes} minutes ago";
        if (span < TimeSpan.FromHours(2)) return "an hour ago";
        if (span < TimeSpan.FromDays(1)) return $"{(int)span.TotalHours} hours ago";
        if (span < TimeSpan.FromDays(2)) return "yesterday";
        if (span < TimeSpan.FromDays(14)) return $"{(int)span.TotalDays} days ago";
        return at.ToLocalTime().ToString("d MMMM yyyy");
    }
}
