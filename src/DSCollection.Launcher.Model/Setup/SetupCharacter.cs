using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.OneCharacter;

namespace DSCollection.Launcher.Model.Setup;

/// <summary>
/// The wizard's character step: the shared character when there is one, else the characters of DS3's Collection save to
/// choose from, else nothing yet (the player makes one in Lothric on the first trip and chooses it on the way back).
/// </summary>
public sealed record SetupCharacter(OneCharacterState State, string? Name, string? Save, IReadOnlyList<CharacterSummary> Candidates, string? Problem)
{
    public bool HasCharacter => State is OneCharacterState.Ready or OneCharacterState.LegacyMaster;
    public bool CanChoose => !HasCharacter && Save != null && Candidates.Any(c => c.Problem == null);

    /// <summary>Reads it through the launcher's one-character service. Read-only.</summary>
    public static SetupCharacter Read(OneCharacterService one)
    {
        OneCharacterStatus status;
        try { status = one.Status(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { return new(OneCharacterState.Broken, null, null, [], ex.Message); }
        if (status.State != OneCharacterState.NoCharacter)
            return new(status.State, status.Name, null, [], status.State == OneCharacterState.Broken ? status.Summary : null);
        string? save = one.FindSaveOnDisk(Game.Ds3);
        if (save == null) return new(status.State, null, null, [], null);
        try { return new(status.State, null, save, one.Candidates(save), null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        { return new(status.State, null, save, [], $"{Path.GetFileName(save)} could not be read: {ex.Message}"); }
    }
}
