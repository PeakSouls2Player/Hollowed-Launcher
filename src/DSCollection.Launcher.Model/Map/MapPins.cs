using System.Text.Json;
using System.Text.Json.Serialization;
using DSCollection.Core.Common;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Map;

/// <summary>What a pin marks; each kind has its own mark and colour on the map.</summary>
public enum PinKind { ComeBack, Item, Danger, Npc, Secret, Note }

/// <summary>
/// The player's own mark on a world map: where it is and what they wrote. A pin on the real map has a world position
/// (metres, the atlas's X/Y/Z) and the map file under it; a pin placed on the schematic has only its area. Area is filled
/// whenever it is known, so the schematic, the area panel and Search can show every pin.
/// </summary>
public sealed record MapPin
{
    public string Id { get; init; } = Guid.NewGuid().ToString("n")[..12];
    public Game Game { get; init; }
    public PinKind Kind { get; init; } = PinKind.Note;
    public string Note { get; init; } = "";
    public string? Area { get; init; }
    /// <summary>The atlas map file the pin sits on (its id), when placed on the real map.</summary>
    public string? Map { get; init; }
    public float? X { get; init; }
    public float? Y { get; init; }
    public float? Z { get; init; }
    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
    /// <summary>Dealt with ("came back with the key"): kept, drawn faded, listed last.</summary>
    public bool Done { get; init; }

    [JsonIgnore] public bool OnRealMap => X != null && Z != null;

    /// <summary>The pin's text for lists: its note, or the kind's name when the note is empty.</summary>
    [JsonIgnore] public string Title => Note.Trim() is { Length: > 0 } n ? n : MapPins.KindName(Kind);
}

/// <summary>
/// The player's map pins and notes for all three worlds, kept in map-pins.json in the launcher folder
/// (<see cref="AppDataPaths"/>, so DSC_DATA_DIR moves it too). Thread safe; every change is saved at once.
/// </summary>
public sealed class MapPins
{
    public const string FileName = "map-pins.json";
    /// <summary>A note longer than this is cut: pins are for a line, not a page.</summary>
    public const int MaxNote = 140;

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    readonly string _path;
    readonly object _gate = new();
    List<MapPin> _pins;

    public MapPins(string path)
    {
        _path = path;
        _pins = Read(path);
    }

    static MapPins? _shared;
    /// <summary>The one copy the Map page and Search share.</summary>
    public static MapPins Shared => _shared ??= new MapPins(AppDataPaths.Combine(FileName));

    /// <summary>Raised after any change (on the caller's thread).</summary>
    public event Action? Changed;

    public string Path => _path;

    public IReadOnlyList<MapPin> All { get { lock (_gate) return _pins.ToList(); } }

    /// <summary>A world's pins: open ones first, newest first.</summary>
    public IReadOnlyList<MapPin> Of(Game game)
    {
        lock (_gate) return _pins.Where(p => p.Game == game).OrderBy(p => p.Done).ThenByDescending(p => p.Created).ToList();
    }

    public IReadOnlyList<MapPin> InArea(Game game, string area) => Of(game).Where(p => p.Area == area).ToList();

    public MapPin? Find(string id) { lock (_gate) return _pins.FirstOrDefault(p => p.Id == id); }

    /// <summary>Adds a pin, or replaces the one with the same id.</summary>
    public MapPin Put(MapPin pin)
    {
        pin = pin with { Note = Clean(pin.Note) };
        lock (_gate)
        {
            int i = _pins.FindIndex(p => p.Id == pin.Id);
            if (i >= 0) _pins[i] = pin; else _pins.Add(pin);
            Save();
        }
        Changed?.Invoke();
        return pin;
    }

    public bool Remove(string id)
    {
        bool removed;
        lock (_gate)
        {
            removed = _pins.RemoveAll(p => p.Id == id) > 0;
            if (removed) Save();
        }
        if (removed) Changed?.Invoke();
        return removed;
    }

    public MapPin? SetDone(string id, bool done) => Find(id) is { } p ? Put(p with { Done = done }) : null;

    /// <summary>One line, trimmed, at most <see cref="MaxNote"/> characters.</summary>
    public static string Clean(string? note)
    {
        var s = string.Join(' ', (note ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return s.Length <= MaxNote ? s : s[..MaxNote].TrimEnd();
    }

    public static string KindName(PinKind kind) => kind switch
    {
        PinKind.ComeBack => "Come back later",
        PinKind.Item => "Item",
        PinKind.Danger => "Danger",
        PinKind.Npc => "Someone here",
        PinKind.Secret => "Secret",
        _ => "Note",
    };

    /// <summary>Ready-made notes for each kind, so a pad player can pin without typing.</summary>
    public static IReadOnlyList<string> QuickNotes(PinKind kind) => kind switch
    {
        PinKind.ComeBack => ["Come back with a key", "Locked door", "Can't reach it yet", "Come back stronger", "Ladder to kick down"],
        PinKind.Item => ["Item out of reach", "Item I left behind", "Upgrade materials", "Chest", "Mimic?"],
        PinKind.Danger => ["Ambush", "Invader here", "Tough enemy", "Drop to death", "Trap"],
        PinKind.Npc => ["Merchant", "NPC to talk to again", "Summon sign", "Hostile NPC"],
        PinKind.Secret => ["Illusory wall?", "Hidden path", "Shortcut", "Jump to a ledge"],
        _ => ["Remember this spot", "Good place to farm", "Nice view"],
    };

    void Save()
    {
        var dir = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new PinFile { Pins = _pins }, Json));
        File.Move(tmp, _path, overwrite: true);
    }

    static List<MapPin> Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            return JsonSerializer.Deserialize<PinFile>(File.ReadAllText(path), Json)?.Pins?.Where(p => p != null).ToList() ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A broken file is kept aside rather than lost; the map starts with no pins.
            try { File.Copy(path, path + ".broken", overwrite: true); } catch (Exception) { }
            return [];
        }
    }

    sealed class PinFile
    {
        public int Version { get; set; } = 1;
        public List<MapPin> Pins { get; set; } = [];
    }
}
