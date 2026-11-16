using System.Numerics;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// Where an assembled character's head is, as posed: for framing a portrait (the profile card) on any body (DS3's FaceGen
/// face and hair, DSR's FaceGen head and hair rows, DS2's own FaceGen parts) instead of a fixed height per game.
/// </summary>
public static class CharacterBounds
{
    /// <summary>
    /// The box around the head's parts after posing, in the character's own space (metres, Y up, the figure facing -Z):
    /// face, eyes, brows, beard and hair (parts named FG_* and HR_*, any game), and with <paramref name="withHelm"/> the
    /// worn helmet (role Head). Null when the character has none of them (no head data).
    /// </summary>
    public static (Vector3 Min, Vector3 Max)? Head(AssembledCharacter character, bool withHelm = true)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        bool any = false;
        foreach (var p in character.Parts)
        {
            string name = p.Model.Name;
            bool head = name.StartsWith("FG_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("HR_", StringComparison.OrdinalIgnoreCase)
                        || withHelm && p.Role == "Head";
            if (!head) continue;
            foreach (var m in p.Meshes)
                for (int v = 0; v < m.VertexCount; v++)
                {
                    var at = Vector3.Transform(new Vector3(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]), p.Transform);
                    min = Vector3.Min(min, at);
                    max = Vector3.Max(max, at);
                    any = true;
                }
        }
        return any ? (min, max) : null;
    }

    /// <summary>The head's centre and the half-height of its box (a camera target and a framing size), or null.</summary>
    public static (Vector3 Centre, float HalfHeight)? HeadFrame(AssembledCharacter character, bool withHelm = true) =>
        Head(character, withHelm) is var (lo, hi) ? ((lo + hi) / 2, (hi.Y - lo.Y) / 2) : null;
}
