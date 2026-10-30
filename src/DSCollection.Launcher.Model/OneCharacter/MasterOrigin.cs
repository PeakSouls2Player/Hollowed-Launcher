using System.Text.Json;
using System.Text.Json.Serialization;
using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.OneCharacter;

/// <summary>
/// The one-character flow's switches for <see cref="Launch.SaveWriteStep"/> (set <see cref="Launch.SaveWriteStep.OneCharacter"/>).
/// Without them the step keeps its earlier behaviour (a first launch in any game imports the selected slot; a game the
/// master is not in needs a slot to write over), which the save-sync tests rely on.
/// With them (Michael's decision, 2026-10-30):
///  - the master is never made by a launch: it is created from a DS3 slot (<see cref="OneCharacterService.Create"/>).
///    With no master, a DS3 launch starts the game with its own save (to create the character there) and a DSR or DS2
///    launch is refused;
///  - a game the master has no slot in gets one from <see cref="Provisioner"/>; the slot selected in the UI is ignored
///    (Michael never picks a DSR or DS2 slot);
///  - a launcher-made copy whose slot was deleted in game is provisioned again.
/// </summary>
public sealed record OneCharacterOptions
{
    public required ISlotProvisioner Provisioner { get; init; }

    /// <summary>The game the character is created in (Michael: DS3).</summary>
    public Game HomeGame { get; init; } = Game.Ds3;

    /// <summary>Provision again when a launcher-made copy's slot no longer holds a character (deleted in game). Default true.</summary>
    public bool ReprovisionDeletedCopies { get; init; } = true;

    /// <summary>Finds the game's save when the launch request names none and no sync record does yet (null: none is
    /// looked for). <see cref="OneCharacterService"/> passes one that scans the games' save folders for the Collection save
    /// (DS3: the me3 savefile, never DS30000.sl2). Whatever it returns, the step still refuses a file that is not the
    /// Collection save (<see cref="Launch.SaveWriteStep.CollectionSaveName"/>).</summary>
    public Func<Game, string?>? FindSave { get; init; }
}

/// <summary>
/// Where the master character came from: %LocalAppData%\DSCollection\one-character.json, next to character.json (whose Core
/// format has no field for it). Written by <see cref="OneCharacterService.Create"/>; a master without it was made by the
/// earlier "first launch imports" rule (<see cref="OneCharacterState.LegacyMaster"/>).
/// </summary>
public sealed record MasterOrigin
{
    public const string FormatName = "dscollection-one-character";
    public string Format { get; init; } = FormatName;
    public int FormatVersion { get; init; } = 1;
    /// <summary>The game the character was created in.</summary>
    public Game HomeGame { get; init; } = Game.Ds3;
    public string Name { get; init; } = "";
    public string SavePath { get; init; } = "";
    /// <summary>Reader slot number (DS3 0-9).</summary>
    public int Slot { get; init; }
    public string? ClassName { get; init; }
    public DateTime CreatedUtc { get; init; }
    /// <summary>When this master replaced another one: the folder the previous character's files were moved to.</summary>
    public string? ReplacedArchive { get; init; }

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static MasterOrigin FromJson(string json)
    {
        var o = JsonSerializer.Deserialize<MasterOrigin>(json, Json) ?? throw new InvalidDataException("empty one-character file");
        if (o.Format != FormatName) throw new InvalidDataException($"not a one-character file (format must be '{FormatName}')");
        if (o.FormatVersion is < 1 or > 1) throw new InvalidDataException($"one-character file version {o.FormatVersion} is not supported");
        return o;
    }
}
