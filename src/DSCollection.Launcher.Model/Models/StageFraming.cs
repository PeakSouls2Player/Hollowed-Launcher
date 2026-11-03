using System.Numerics;

namespace DSCollection.Launcher.Model.Models;

/// <summary>How far the turntable camera stands from a model it shows whole.</summary>
public static class StageFraming
{
    /// <summary>
    /// The distance that keeps a model of <paramref name="size"/> (metres, X wide, Y tall, Z deep) in view while it
    /// turns: its height in the vertical field of view, the circle its footprint sweeps in the horizontal one. Never
    /// further than <paramref name="farthest"/>, the old one-size-fits-all distance (2.4 times the longest side), so
    /// no model comes out smaller than before. That distance framed a knight well but left flat, wide bosses small:
    /// the Guardian Dragon's 40 m wingspan made its 10 m body a sliver (DS2's Sinh, DS3's Nameless King on his dragon).
    /// Never nearer than 1.6 times the swept circle's radius either: on a wide stage a long, low body (a leech, a
    /// lying cat) otherwise had its near end almost touching the lens and filled the view.
    /// </summary>
    /// <param name="fovDegrees">The camera's vertical field of view.</param>
    /// <param name="aspect">The view's width over its height.</param>
    public static float Distance(Vector3 size, float fovDegrees, float aspect, float farthest)
    {
        float tan = MathF.Tan(fovDegrees * 0.5f * MathF.PI / 180f);
        if (tan <= 0 || aspect <= 0 || size.Y <= 0) return farthest;
        // Room above and below for the camera looking slightly down, and at the sides for the near end of a long
        // body swinging past.
        float tall = size.Y * 0.5f * 1.35f / tan;
        float radius = 0.5f * MathF.Sqrt(size.X * size.X + size.Z * size.Z);
        // A very wide stage (the Codex's, about 3:1) is framed as if 2:1: filling its whole width made a crystal
        // lizard or a drake tower over the stage's height.
        float wide = radius * 1.1f / (tan * MathF.Min(aspect, 2f));
        float clear = radius * 1.6f;
        return MathF.Min(farthest, MathF.Max(MathF.Max(tall, wide), clear));
    }
}
