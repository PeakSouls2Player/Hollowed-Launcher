using DSCollection.Core.Covenants;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Saves;

namespace DSCollection.Launcher.Model.Covenants;

/// <summary>One game's row on Character &gt; Covenants: the character's standing, or why it could not be read.</summary>
/// <param name="Character">The character it was read for (the roster's), null when the game has none.</param>
/// <param name="Standing">Null when the save could not be read; <see cref="Problem"/> says why.</param>
public sealed record CovenantRow(Game Game, LoadedCharacter? Character, CovenantStanding? Standing, string? Problem)
{
    /// <summary>"Warrior of Sunlight", or "No covenant".</summary>
    public string Title => Standing?.Current?.Name ?? (Standing?.CurrentId is int id and > 0 ? $"Unknown covenant {id}" : "No covenant");

    /// <summary>The rank line under the name: "Rank +1 or more · 4 Sunlight Medals held", or what is known.</summary>
    public string Detail
    {
        get
        {
            if (Standing == null) return Problem ?? "Not read";
            if (Standing.CurrentProgress is not { } p) return Standing.CurrentId is int id and > 0 ? "Not in this game's covenant table" : "Not in any covenant";
            var parts = new List<string>();
            if (p.Covenant.MaxRank == 0) parts.Add("No ranks");
            else parts.Add(p.RankFloor is int r and > 0 ? $"Rank +{r} or more" : "Rank +0 or more");
            if (p.Covenant.Offering != null && p.Covenant.OfferingItems.Count > 0)
                parts.Add($"{p.TokensHeld} {p.Covenant.Offering}{(p.TokensHeld == 1 ? "" : "s")} held");
            return string.Join("  ·  ", parts);
        }
    }
}

/// <summary>
/// Reads the joined covenant of each game's character from that game's own save (the roster's save and slot) and combines it
/// with the covenant table. Read-only. Covenants are never carried between games: each row only looks at its own save.
/// </summary>
public static class CovenantOverview
{
    /// <summary>Hook for screenshots: DSC_COVENANT_&lt;DSR|DS2|DS3&gt;=&lt;id&gt; shows that covenant id instead of the save's.</summary>
    public static int? Override(Game game) =>
        int.TryParse(Environment.GetEnvironmentVariable($"DSC_COVENANT_{game.ToString().ToUpperInvariant()}"), out int id) ? id : null;

    public static CovenantRow Read(Game game, LoadedCharacter? character, string? rosterProblem = null)
    {
        if (character == null) return new CovenantRow(game, null, null, rosterProblem ?? "No character");
        var table = CovenantTable.Load(game);
        try
        {
            int? id = Override(game) ?? CovenantSave.Read(game, character.SavePath, character.Character.Slot);
            return new CovenantRow(game, character, CovenantStanding.Build(table, id, character.Character.Inventory), null);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            return new CovenantRow(game, character, null, $"Covenant not read: {ex.Message}");
        }
    }
}
