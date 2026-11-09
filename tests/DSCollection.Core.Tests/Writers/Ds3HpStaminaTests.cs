using DSCollection.Core.Games.Ds3;

namespace DSCollection.Core.Tests.Writers;

/// <summary>DS3 max HP by Vigor and max stamina by Endurance (<see cref="Ds3HpStamina"/>).</summary>
public class Ds3HpStaminaTests
{
    [Fact]
    public void Table_Points_And_Shape()
    {
        // In game 2026-11-09: the Knight template (Vigor 12, Endurance 11) showed 454 HP and 95 stamina.
        Assert.Equal(454, Ds3HpStamina.MaxHp(12));
        Assert.Equal(95, Ds3HpStamina.MaxStamina(11));
        Assert.Equal(1000, Ds3HpStamina.MaxHp(27));
        Assert.Equal(1400, Ds3HpStamina.MaxHp(99));
        Assert.Equal(160, Ds3HpStamina.MaxStamina(40));
        Assert.Equal(170, Ds3HpStamina.MaxStamina(99));
        for (int v = 2; v <= 99; v++)
        {
            Assert.True(Ds3HpStamina.MaxHp(v) > Ds3HpStamina.MaxHp(v - 1), $"HP not rising at Vigor {v}");
            Assert.True(Ds3HpStamina.MaxStamina(v) >= Ds3HpStamina.MaxStamina(v - 1), $"stamina falling at Endurance {v}");
        }
        Assert.True(Ds3HpStamina.MaxHp(1) > 0 && Ds3HpStamina.MaxStamina(1) > 0);
    }
}
