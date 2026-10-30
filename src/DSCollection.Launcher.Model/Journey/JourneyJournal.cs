using System.Text.Json;
using System.Text.Json.Serialization;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Journey;

// The journey journal: what the one character did across the three worlds over time. Saves only hold the present
// (deaths so far, play time, lords felled), so the launcher keeps the history itself by comparing each read of a save
// with the one before. Design: docs/journey.md.

/// <summary>%LocalAppData%\DSCollection\journey.json. Mutable for System.Text.Json; <see cref="JourneyBook"/> does the work.</summary>
public sealed class JourneyJournal
{
    public const string FormatName = "dscollection-journey";
    public const int CurrentFormatVersion = 1;

    public string Format { get; set; } = FormatName;
    public int FormatVersion { get; set; } = CurrentFormatVersion;
    public DateTimeOffset? Started { get; set; }
    public Dictionary<Game, WorldJourney> Worlds { get; set; } = new();
    /// <summary>The timeline, oldest first.</summary>
    public List<JourneyEvent> Events { get; set; } = [];
    /// <summary>Achievement id to when it was earned.</summary>
    public Dictionary<string, DateTimeOffset> Unlocked { get; set; } = new();

    public WorldJourney World(Game game) => Worlds.TryGetValue(game, out var w) ? w : Worlds[game] = new WorldJourney();

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static JourneyJournal FromJson(string json)
    {
        var j = JsonSerializer.Deserialize<JourneyJournal>(json, Json) ?? throw new InvalidDataException("empty journey file");
        if (j.Format != FormatName) throw new InvalidDataException($"not a journey file (format '{j.Format}')");
        if (j.FormatVersion > CurrentFormatVersion) throw new InvalidDataException($"journey file version {j.FormatVersion} is newer than this launcher ({CurrentFormatVersion})");
        return j;
    }
}

/// <summary>The save as it was last read (the baseline the next read is compared with).</summary>
public sealed class SaveSnapshot
{
    public int Slot { get; set; }
    public string Name { get; set; } = "";
    public int SoulLevel { get; set; }
    public long Souls { get; set; }
    public long? SoulMemory { get; set; }
    public int? Deaths { get; set; }
    public int? PlayTimeSeconds { get; set; }
    public int? NewGamePlus { get; set; }
    public List<string> Bosses { get; set; } = [];
    public List<int> Bonfires { get; set; } = [];
    public DateTimeOffset At { get; set; }

    public static SaveSnapshot Of(GameCharacter c, DateTimeOffset at) => new()
    {
        Slot = c.Slot, Name = c.Name, SoulLevel = c.SoulLevel, Souls = c.Souls, SoulMemory = c.SoulMemory, Deaths = c.Deaths,
        PlayTimeSeconds = c.PlayTimeSeconds, NewGamePlus = c.NewGamePlus, Bosses = c.BossesDefeated.ToList(), Bonfires = c.BonfiresLit.ToList(), At = at,
    };
}

/// <summary>Everything the journey counted in one world. Totals only grow; a restored or replaced save starts a new baseline.</summary>
public sealed class WorldJourney
{
    public SaveSnapshot? Last { get; set; }
    public DateTimeOffset? FirstSeen { get; set; }
    public DateTimeOffset? LastPlayed { get; set; }
    /// <summary>Sessions with play time or deaths since the journal began (the carried-in history is not a session).</summary>
    public int Sessions { get; set; }
    public long PlaySeconds { get; set; }
    public int Deaths { get; set; }
    public long SoulsEarned { get; set; }
    /// <summary>True when some of <see cref="SoulsEarned"/> is estimated (no soul memory in the save: DSR).</summary>
    public bool SoulsEstimated { get; set; }
    public int HighestSoulLevel { get; set; }
    public int HighestNewGamePlus { get; set; }
    /// <summary>Boss ids ever felled here, in the order the journal saw them.</summary>
    public List<string> BossesFelled { get; set; } = [];
    public List<int> BonfiresLit { get; set; } = [];
    /// <summary>Bosses felled in a session with no deaths.</summary>
    public List<string> FlawlessKills { get; set; } = [];
    /// <summary>The area the character was last pushing into (latest lit bonfire or felled lord).</summary>
    public string? Frontier { get; set; }
    /// <summary>Deaths per area. "" holds deaths from before the journal began, which no area can be named for.</summary>
    public Dictionary<string, int> DeathsByArea { get; set; } = new();
    /// <summary>Boss id to the deaths counted in its area up to and including the session it fell in.</summary>
    public Dictionary<string, int> DeathsBeforeKill { get; set; } = new();
}

public enum JourneyEventKind { Began, Session, Boss, Bonfire, Level, NewGamePlus, Achievement, Restored }

/// <summary>One line of the timeline.</summary>
public sealed class JourneyEvent
{
    public DateTimeOffset At { get; set; }
    public JourneyEventKind Kind { get; set; }
    public Game? Game { get; set; }
    public string Text { get; set; } = "";
    /// <summary>Boss id, achievement id or area, depending on <see cref="Kind"/>.</summary>
    public string? Ref { get; set; }
    public long? Value { get; set; }
}
