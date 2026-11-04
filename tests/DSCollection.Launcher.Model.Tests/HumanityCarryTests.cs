using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.Saves;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>Cross Mode's living/hollow carry rule (docs/hollowing.md).</summary>
public sealed class HumanityCarryTests
{
    static HumanityState S(Game g, bool human, int? level, int? humanity = null) => new(g, human, level, humanity, []);

    [Theory]
    [InlineData(Game.Dsr, Game.Ds2)]
    [InlineData(Game.Dsr, Game.Ds3)]
    [InlineData(Game.Ds2, Game.Dsr)]
    [InlineData(Game.Ds2, Game.Ds3)]
    [InlineData(Game.Ds3, Game.Dsr)]
    [InlineData(Game.Ds3, Game.Ds2)]
    public void Living_forms_map_to_each_other(Game from, Game to)
    {
        var r = HumanityCarry.Carry(S(from, true, 0), to);
        Assert.True(r.IsHuman);
        Assert.Equal(0, r.HollowLevel);
        Assert.Equal(to, r.Game);
    }

    [Fact]
    public void Ds3_depth_scales_to_Ds2_and_back()
    {
        Assert.Equal(7, HumanityCarry.Carry(S(Game.Ds3, false, 10), Game.Ds2).HollowLevel); // 10/15 of 10 = 6.67
        Assert.Equal(15, HumanityCarry.Carry(S(Game.Ds2, false, 10), Game.Ds3).HollowLevel);
        Assert.Equal(15, HumanityCarry.Carry(S(Game.Ds2, false, 40), Game.Ds3).HollowLevel);
        // Unembered at hollowing 0 is still not living, and DS2 has no hollow at 0.
        Assert.Equal(1, HumanityCarry.Carry(S(Game.Ds3, false, 0), Game.Ds2).HollowLevel);
    }

    [Fact]
    public void Ds1_hollow_keeps_the_targets_own_depth_and_its_humanity_stays_home()
    {
        Assert.Equal(6, HumanityCarry.Carry(S(Game.Dsr, false, 1, 9), Game.Ds2, S(Game.Ds2, false, 6)).HollowLevel);
        Assert.Equal(1, HumanityCarry.Carry(S(Game.Dsr, false, 1, 9), Game.Ds2, S(Game.Ds2, true, 0)).HollowLevel);
        var toDs1 = HumanityCarry.Carry(S(Game.Ds2, false, 3), Game.Dsr, S(Game.Dsr, true, 0, 12));
        Assert.False(toDs1.IsHuman);
        Assert.Equal(12, toDs1.Humanity);
        Assert.Null(HumanityCarry.Carry(S(Game.Dsr, true, 0, 9), Game.Ds3).Humanity);
    }

    [Fact]
    public void The_last_played_game_is_canonical()
    {
        var t = new DateTime(2026, 10, 30, 0, 0, 0, DateTimeKind.Utc);
        var c = HumanityCarry.Canonical([(S(Game.Ds2, false, 4), t), (S(Game.Ds3, true, 0), t.AddHours(1)), (S(Game.Dsr, false, 1), t.AddHours(-1))]);
        Assert.Equal(Game.Ds3, c!.Game);
        Assert.Null(HumanityCarry.Canonical([]));
    }

    [Fact]
    public void An_unknown_Dsr_form_never_leads_or_carries()
    {
        var t = new DateTime(2026, 11, 4, 0, 0, 0, DateTimeKind.Utc);
        var dsr = new HumanityState(Game.Dsr, false, null, 3, [], FormKnown: false);
        var c = HumanityCarry.Canonical([(S(Game.Ds2, false, 4), t), (dsr, t.AddHours(1))]);
        Assert.Equal(Game.Ds2, c!.Game);
        Assert.Null(HumanityCarry.Canonical([(dsr, t)]));
        Assert.Throws<ArgumentException>(() => HumanityCarry.Carry(dsr, Game.Ds3));
    }
}
