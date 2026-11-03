using System.Numerics;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Tests;

public class StageFramingTests
{
    const float Fov = 32f, Aspect = 1.13f, Old = 2.4f * 2.4f;

    [Fact]
    public void A_knight_stays_about_where_it_was()
    {
        // The Pursuer, scaled to 2.4 m tall.
        float d = StageFraming.Distance(new Vector3(2.15f, 2.4f, 2.1f), Fov, Aspect, Old);
        Assert.InRange(d, Old * 0.95f, Old);
    }

    [Fact]
    public void A_flat_dragon_comes_closer()
    {
        // The Guardian Dragon's measured box (40.4 x 10.6 x 24.9 m) scaled to 2.4 m on its longest side.
        var size = new Vector3(40.44f, 10.55f, 24.90f) * (2.4f / 40.44f);
        float d = StageFraming.Distance(size, Fov, Aspect, Old);
        Assert.True(d < Old * 0.85f, $"distance {d}");
        // Still far enough that its sweep fits across the view.
        float radius = 0.5f * MathF.Sqrt(size.X * size.X + size.Z * size.Z);
        Assert.True(d * MathF.Tan(Fov * 0.5f * MathF.PI / 180f) * Aspect >= radius);
    }

    [Fact]
    public void A_long_low_body_stays_clear_of_the_lens()
    {
        // DSR's Giant Leech (1.0 x 0.9 x 3.6 m) scaled to 2.4 m, on the Codex's wide stage.
        var size = new Vector3(1.0f, 0.9f, 3.6f) * (2.4f / 3.6f);
        float d = StageFraming.Distance(size, Fov, 3.16f, Old);
        float radius = 0.5f * MathF.Sqrt(size.X * size.X + size.Z * size.Z);
        Assert.True(d >= radius * 1.6f - 0.001f, $"distance {d}, radius {radius}");
        // Framed no closer than on a 2:1 stage.
        Assert.Equal(StageFraming.Distance(size, Fov, 2f, Old), d);
    }

    [Fact]
    public void Never_further_than_before()
    {
        Assert.Equal(Old, StageFraming.Distance(new Vector3(2.4f, 2.4f, 2.4f), Fov, 0.5f, Old));
        Assert.Equal(Old, StageFraming.Distance(new Vector3(1, 0, 1), Fov, Aspect, Old));
    }
}
