using DSCollection.Core.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>How each world looks and is named in the shell: palette for the procedural backdrop, place names.</summary>
public sealed record WorldStyle(Game Game, string Title, string Realm, string TravelVerb,
    Color SkyTop, Color SkyBottom, Color Fog, Color Glow, float Seed)
{
    public static WorldStyle Ds3 { get; } = new(Game.Ds3, "Dark Souls III", "Lothric", "Lothric",
        new("08080a"), new("2a221d"), new("6a6058"), new("ff8a3c"), 3.1f);
    public static WorldStyle Ds2 { get; } = new(Game.Ds2, "Dark Souls II", "Drangleic", "Drangleic",
        new("06100f"), new("22302c"), new("70745f"), new("ffad55"), 7.7f);
    public static WorldStyle Dsr { get; } = new(Game.Dsr, "Dark Souls", "Lordran", "Lordran",
        new("07070b"), new("1c1e2d"), new("4b4e66"), new("ff7a30"), 11.3f);

    public static IReadOnlyList<WorldStyle> All { get; } = [Ds3, Ds2, Dsr];

    public static WorldStyle For(Game game) => game switch { Game.Ds2 => Ds2, Game.Dsr => Dsr, _ => Ds3 };

    /// <summary>
    /// The world's own colour for small marks of the interface (the header's rule, the lit entry of a world switch): Lothric
    /// ember, Drangleic sea-teal, Lordran moonlight. The backdrop glows are all firelight orange and would not tell them apart.
    /// </summary>
    public static Color TintOf(Game game) => game switch { Game.Ds2 => new Color("6fb3a6"), Game.Dsr => new Color("8d97d4"), _ => new Color("e0894a") };
}
