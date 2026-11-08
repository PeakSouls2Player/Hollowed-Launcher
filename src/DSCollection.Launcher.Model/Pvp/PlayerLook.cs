using DSCollection.Core.Migration;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Pvp;

/// <summary>
/// How a player looks on the lobby stage: the DS3 rows of their four armour pieces and the weapon in each hand, and their
/// face. Small enough to travel with each lobby player, so everyone sees everyone else's real character standing in
/// the line-up. Null pieces are bare / empty-handed. Your own character is drawn from your own save instead.
/// </summary>
public sealed record PlayerLook(int? Head, int? Chest, int? Hands, int? Legs, int? Right, int? Left, bool Female = false)
{
    public Appearance? Face { get; init; }

    /// <summary>Identifies what the stage would draw, so an unchanged look is not rebuilt.</summary>
    public string Key => $"{Head}/{Chest}/{Hands}/{Legs}/{Right}/{Left}/{Female}/{Face?.GetHashCode()}";

    /// <summary>The preset's gear as DS3 rows, through the item catalog (names as the catalog has them).</summary>
    public static PlayerLook OfPreset(PresetClass preset, ItemCatalog catalog)
    {
        // Same-named armour is one row per game (havels-helm-ds3); other gear keeps its plain key.
        int? Row(string name) => name.Length == 0 ? null : (catalog[Slug(name) + "-ds3"] ?? catalog.Resolve(Slug(name)))?.Ds3.Id;
        var a = preset.ArmorPieces;
        return new PlayerLook(Row(a[0]), Row(a[1]), Row(a[2]), Row(a[3]), Row(preset.RightHand), Row(preset.LeftHand));
    }

    /// <summary>The catalog key of an item name: "Havel's Helm" is havels-helm.</summary>
    public static string Slug(string name)
    {
        var chars = name.ToLowerInvariant().Where(c => c != '\'' && c != '’').Select(c => char.IsLetterOrDigit(c) ? c : '-');
        var slug = new string(chars.ToArray());
        while (slug.Contains("--")) slug = slug.Replace("--", "-");
        return slug.Trim('-');
    }
}
