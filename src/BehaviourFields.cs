using SoulsFormats;

namespace GearPort;

/// <summary>
/// 2026-12-01 rule (Michael): a template change only changes BEHAVIOUR, never the item's own numbers. When a converter
/// picks a second, "behaviour" template for an item (a shield that parries or bashes, a bow or crossbow set, a casting
/// weapon type), the item's row is still built from its class ("stat") template and its source values as before, and
/// then only these fields are copied from the behaviour template: weapon class / type, moveset (wepmotion, spAtk,
/// guard motion, one- and two-hand motion ids), weapon art, behaviour variation, parry / guard ability. Attack, guard and
/// absorption, scaling and upgrade growth, durability, weight, requirements, poise, status and resistances, repel and
/// parry rates, bow range, stamina use, prices, sort order and sounds stay the stat template's / the source's.
/// </summary>
public static class BehaviourFields
{
    /// <summary>DS3 EquipParamWeapon.</summary>
    public static readonly string[] Ds3 =
        ["wepmotionCategory", "guardmotionCategory", "spAtkCategory", "swordArtsParamId", "behaviorVariationId",
         "wepmotionOneHandId", "wepmotionBothHandId", "enableParry", "enableGuard"];

    /// <summary>DSR EquipParamWeapon.</summary>
    public static readonly string[] Dsr =
        ["wepmotionCategory", "guardmotionCategory", "spAtkcategory", "behaviorVariationId",
         "wepmotionOneHandId", "wepmotionBothHandId", "enableParry", "enableGuard"];

    /// <summary>DS2 WeaponParam (the moveset and the class: WeaponTypeParam holds casting, parry type, stances).</summary>
    public static readonly string[] Ds2Weapon = ["weaponActionCategoryId", "weaponTypeId"];

    /// <summary>Copies <paramref name="fields"/> from <paramref name="from"/> onto <paramref name="to"/> (fields the
    /// paramdef lacks are skipped); returns "field a->b" notes for the changed ones.</summary>
    public static List<string> Copy(PARAM.Row from, PARAM.Row to, IEnumerable<string> fields)
    {
        var notes = new List<string>();
        foreach (string f in fields)
        {
            if (!Cells.Has(from, f) || !Cells.Has(to, f)) continue;
            var src = from[f]!; var dst = to[f]!;
            if (Equals(src.Value, dst.Value)) continue;
            notes.Add($"{f} {dst.Value}->{src.Value}");
            dst.Value = src.Value;
        }
        return notes;
    }
}
