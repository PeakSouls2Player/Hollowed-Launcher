using DSCollection.Launcher.Model.Journey;

namespace DSCollection.Launcher.Model.Tests;

public class ContinueCardFitTests
{
    const float Around = 8 + 120 + 16 + 16 + 14 + 8 + 4, Line = 24;

    [Fact]
    public void A_short_name_keeps_the_card_as_it_was() =>
        Assert.Equal((400f, 84f, false), ContinueCardFit.For(140, Around, Line));

    [Fact]
    public void A_long_name_widens_the_card_on_one_line_before_wrapping()
    {
        // About DS3 "Within the Earthen Peak Ruins" at the place line's 19 px serif: wider, still one line.
        var (width, height, wraps) = ContinueCardFit.For(280, Around, Line);
        Assert.InRange(width, 400.01f, 520f);
        Assert.Equal(84f, height);
        Assert.False(wraps);
    }

    [Fact]
    public void Past_the_widest_card_the_name_takes_a_second_line_not_an_ellipsis() =>
        Assert.Equal((520f, 108f, true), ContinueCardFit.For(400, Around, Line));
}
