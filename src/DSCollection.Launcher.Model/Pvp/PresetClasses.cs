namespace DSCollection.Launcher.Model.Pvp;

/// <summary>
/// A ready-made PvP build: DS3 stats and gear, so a lobby can be fair without anyone's own character. Stats are in DS3's
/// order (Vigor, Attunement, Endurance, Vitality, Strength, Dexterity, Intelligence, Faith, Luck); every preset sits at
/// soul level 120, the usual PvP meta level. Gear is named as the item catalog names it (ArmorPieces: head, chest, hands,
/// legs; "" for bare); the match loader turns names into item ids
/// through the item tables and writes a temporary arena character, never the shared character.
/// </summary>
public sealed record PresetClass(
    string Id, string Name, string Role, string Blurb,
    int Vigor, int Attunement, int Endurance, int Vitality, int Strength, int Dexterity, int Intelligence, int Faith, int Luck,
    string RightHand, string LeftHand, string Armor, string[] ArmorPieces, string[] Rings, string[] Spells)
{
    /// <summary>DS3 soul level: the stat total minus 89.</summary>
    public int Level => Vigor + Attunement + Endurance + Vitality + Strength + Dexterity + Intelligence + Faith + Luck - 89;

    public (string Name, int Value)[] Stats =>
    [
        ("VGR", Vigor), ("ATN", Attunement), ("END", Endurance), ("VIT", Vitality), ("STR", Strength),
        ("DEX", Dexterity), ("INT", Intelligence), ("FTH", Faith), ("LCK", Luck),
    ];
}

public static class PresetClasses
{
    public static readonly IReadOnlyList<PresetClass> All =
    [
        new("knight", "Knight", "Quality", "Sword and board. Even strength and dexterity, a solid shield, nothing fancy.",
            40, 10, 30, 23, 40, 40, 9, 9, 8,
            "Claymore", "Grass Crest Shield", "Lothric Knight set", ["Lothric Knight Helm", "Lothric Knight Armor", "Lothric Knight Gauntlets", "Lothric Knight Leggings"], ["Chloranthy Ring +2", "Ring of Favor"], []),
        new("duelist", "Duelist", "Dexterity", "Fast blades and a parrying dagger. Punishes every mistake.",
            40, 10, 35, 15, 12, 60, 9, 9, 19,
            "Uchigatana", "Parrying Dagger", "Shadow set", ["Shadow Mask", "Shadow Garb", "Shadow Gauntlets", "Shadow Leggings"], ["Hornet Ring", "Lloyd's Sword Ring"], []),
        new("brute", "Brute", "Strength", "Heavy armour and a weapon that ends trades. Slow, and proud of it.",
            42, 9, 35, 25, 60, 12, 9, 9, 8,
            "Zweihander", "Spiked Shield", "Havel's set", ["Havel's Helm", "Havel's Armor", "Havel's Gauntlets", "Havel's Leggings"], ["Havel's Ring +2", "Ring of Favor"], []),
        new("sorcerer", "Sorcerer", "Intelligence", "Soul spears from range, a flashsword when they close in.",
            32, 35, 20, 12, 12, 16, 60, 9, 13,
            "Court Sorcerer's Staff", "Estoc", "Black Iron set", ["Black Iron Helm", "Black Iron Armor", "Black Iron Gauntlets", "Black Iron Leggings"], ["Bellowing Dragoncrest Ring", "Young Dragon Ring"],
            ["Great Heavy Soul Arrow", "Crystal Soul Spear", "Farron Flashsword", "Great Magic Weapon"]),
        new("pyromancer", "Pyromancer", "Pyromancy", "Fire up close and from afar. Chaos and combustion.",
            35, 30, 25, 15, 18, 18, 30, 30, 8,
            "Pyromancy Flame", "Sellsword Twinblades", "Black Leather set", ["", "Black Leather Armor", "Black Leather Gloves", "Black Leather Boots"], ["Great Swamp Ring", "Witch's Ring"],
            ["Great Combustion", "Great Chaos Fire Orb", "Chaos Bed Vestiges", "Power Within"]),
        new("cleric", "Cleric", "Faith", "Lightning, heals and a mace. Outlasts everyone.",
            38, 30, 25, 15, 25, 12, 9, 50, 5,
            "Morne's Great Hammer", "Sunlight Talisman", "Brigand set", ["Brigand Hood", "Brigand Armor", "Brigand Gauntlets", "Brigand Trousers"], ["Lloyd's Talisman", "Ring of the Sun's First Born"],
            ["Lightning Spear", "Sunlight Spear", "Heal", "Lightning Blade"]),
    ];

    public static PresetClass? ById(string? id) => All.FirstOrDefault(p => p.Id == id);
}

/// <summary>What a player brings into the arena: their own shared character, or a preset.</summary>
/// <summary>What a player brings: their own character, a preset class, or (Boss Mode) a boss to control by its roster id.</summary>
public readonly record struct Loadout(string? PresetId, string? BossId = null)
{
    public static readonly Loadout Own = new(null);
    public bool IsOwn => PresetId is null && BossId is null;
    public bool IsBoss => BossId is not null;
    public PresetClass? Preset => PresetClasses.ById(PresetId);
    public override string ToString() => IsBoss ? "Boss" : Preset?.Name ?? "Own character";
}
