using System.Text.Json;
using System.Text.Json.Serialization;
using DSCollection.Core.Model;

namespace DSCollection.Core.Launch;

public enum MountPhase
{
    /// <summary>The plan is written and entries are being placed. Recovery undoes every entry.</summary>
    Mounting,
    /// <summary>Every entry is in place.</summary>
    Mounted,
    /// <summary>Entries are being removed, or some could not be yet (locked, game running, a foreign file in the way).</summary>
    Unmounting,
}

/// <summary>One placed entry of a mount journal. Paths are relative to the journal's game folder, with '\' separators.</summary>
public sealed class MountJournalEntry
{
    public string Target { get; set; } = "";
    public MountKind Kind { get; set; }
    public string Source { get; set; } = "";
    /// <summary>HardLink: the source file's identity when the plan was made (the placed link has it).</summary>
    public string? ExpectedId { get; set; }
    /// <summary>Copy: the SHA-256 of the copy placed.</summary>
    public string? ExpectedSha256 { get; set; }
    /// <summary>What was at the target before the mount was moved to the parked folder (same relative path); null when nothing was.</summary>
    public bool Parked { get; set; }
    public bool ParkedIsDirectory { get; set; }
    public string? ParkedSha256 { get; set; }
    /// <summary>The target was already a link to this source when the mount started (a mount whose journal was lost); it is removed like a placed one.</summary>
    public bool Adopted { get; set; }
    public string? Note { get; set; }
}

/// <summary>
/// The mount journal: the whole plan, written before anything in the game folder is touched. Kept in two copies that are
/// always written together: &lt;launcher data&gt;\mount\&lt;game&gt;.json and &lt;game folder&gt;\_dsc-mount\journal.json (the
/// second is seen from both sides of the packaged-app %LocalAppData% redirect, mod-mount-wiring.md 3).
/// </summary>
public sealed class MountJournal
{
    public const string FormatName = "dscollection-mod-mount";
    public string Format { get; set; } = FormatName;
    public int FormatVersion { get; set; } = 1;
    public Game Game { get; set; }
    public string GameFolder { get; set; } = "";
    public MountPhase Phase { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    /// <summary>Folders the mount created (outermost first); removed after unmount when empty.</summary>
    public List<string> CreatedDirs { get; set; } = [];
    public List<MountJournalEntry> Entries { get; set; } = [];
    public List<string> Warnings { get; set; } = [];

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Reads a journal; throws <see cref="InvalidDataException"/> when the file is not one.</summary>
    public static MountJournal Parse(string json, string path)
    {
        MountJournal? j;
        try { j = JsonSerializer.Deserialize<MountJournal>(json, Json); }
        catch (JsonException e) { throw new InvalidDataException($"{path} is not a readable mount journal: {e.Message}", e); }
        if (j is null || j.Format != FormatName || j.FormatVersion != 1 || j.GameFolder.Length == 0)
            throw new InvalidDataException($"{path} is not a version-1 mount journal.");
        return j;
    }
}

/// <summary>Files an unmount left in the game folder because they changed during the session (&lt;data&gt;\mount\&lt;game&gt;.leftovers.json).</summary>
public sealed class MountLeftovers
{
    public Game Game { get; set; }
    public string GameFolder { get; set; } = "";
    public DateTime UpdatedUtc { get; set; }
    public List<string> Paths { get; set; } = [];
}

public enum MountOutcome
{
    Mounted,
    /// <summary>The same mount was already in place and intact; nothing was changed.</summary>
    AlreadyMounted,
    /// <summary>The game needs nothing in its folder (DS3 boots through me3).</summary>
    NothingToMount,
    /// <summary>Refused before anything in the game folder changed.</summary>
    Refused,
    /// <summary>Something failed while placing; what was placed has been undone as far as possible (see the log).</summary>
    Failed,
}

public sealed record MountResult(Game Game, MountOutcome Outcome, string Message, IReadOnlyList<string> Log)
{
    public bool Ok => Outcome is MountOutcome.Mounted or MountOutcome.AlreadyMounted or MountOutcome.NothingToMount;
}

public enum UnmountOutcome
{
    Unmounted,
    NothingMounted,
    /// <summary>The game still runs or a file is locked: the journal stays and the next recovery finishes it.</summary>
    Deferred,
    /// <summary>A parked original cannot go back because something else is at its place. Both are kept; the journal stays; mounting refuses.</summary>
    NeedsAttention,
    /// <summary>The journal could not be read. Nothing was touched.</summary>
    Unreadable,
}

public sealed record UnmountResult(Game? Game, UnmountOutcome Outcome, string Message, IReadOnlyList<string> Log, IReadOnlyList<string> Kept)
{
    /// <summary>The game folder is back at rest (nothing of the mount is left in it).</summary>
    public bool Ok => Outcome is UnmountOutcome.Unmounted or UnmountOutcome.NothingMounted;
}

public sealed record MountStatus(Game Game, string GameFolder, MountPhase? Phase, bool GameRunning, IReadOnlyList<string> Notes)
{
    public bool Mounted => Phase == MountPhase.Mounted;
    /// <summary>No journal and nothing of a mod in the game folder: the resting state Classic needs.</summary>
    public bool Clean => Phase is null && Notes.Count == 0;
}

public sealed record BaselineResult(bool Ok, string Message, IReadOnlyList<string> Log);
