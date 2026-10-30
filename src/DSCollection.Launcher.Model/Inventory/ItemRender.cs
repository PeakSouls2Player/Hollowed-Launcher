namespace DSCollection.Launcher.Model.Inventory;

/// <summary>
/// Which items get a 3D render on the Inventory page: equipment the character wears or holds (weapons, shields,
/// catalysts and talismans, the four armor pieces). Rings, consumables, key items, upgrade materials, ammo and spells
/// have none, so their card shows only the icon and the text: no stage, no stand-in.
/// </summary>
public static class ItemRender
{
    public static bool HasRender(OwnedCategory category) => category is
        OwnedCategory.Weapons or OwnedCategory.Shields or OwnedCategory.Catalysts or
        OwnedCategory.Head or OwnedCategory.Chest or OwnedCategory.Hands or OwnedCategory.Legs;
}
