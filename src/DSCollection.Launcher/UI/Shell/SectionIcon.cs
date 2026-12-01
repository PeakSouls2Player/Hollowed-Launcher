using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// A section's mark for the quick menu, drawn here in thin worn-gold line (nothing from the games ships): a coiled
/// sword in its fire for the bonfire, a helm, a compass, an open book, an hourglass, two linked rings, a cog, a lens.
/// Square; it fills whatever size it is given.
/// </summary>
public partial class SectionIcon : Control
{
    public enum Kind { Bonfire, Character, World, Codex, Journey, Multiplayer, System, Search, Exit }

    public Kind Icon;
    Color _colour = LauncherTheme.Accent;

    public Color Colour
    {
        get => _colour;
        set { _colour = value; QueueRedraw(); }
    }

    public SectionIcon() => MouseFilter = MouseFilterEnum.Ignore;

    public SectionIcon(Kind icon) : this() => Icon = icon;

    public override void _Draw()
    {
        float s = Math.Min(Size.X, Size.Y);
        var o = (Size - new Vector2(s, s)) / 2;
        float w = Math.Max(1.2f, s / 26f);
        Vector2 P(float x, float y) => o + new Vector2(x, y) * s;
        void Line(float x0, float y0, float x1, float y1) => DrawLine(P(x0, y0), P(x1, y1), _colour, w, true);
        void Path(params float[] xy)
        {
            var pts = new Vector2[xy.Length / 2];
            for (int i = 0; i < pts.Length; i++) pts[i] = P(xy[i * 2], xy[i * 2 + 1]);
            DrawPolyline(pts, _colour, w, true);
        }
        void Ring(float x, float y, float r, float from = 0, float to = Mathf.Tau) => DrawArc(P(x, y), r * s, from, to, 40, _colour, w, true);

        switch (Icon)
        {
            case Kind.Bonfire:
                // The coiled sword, its guard, and the fire round its foot.
                Line(0.5f, 0.12f, 0.5f, 0.74f);
                Line(0.39f, 0.27f, 0.61f, 0.27f);
                Path(0.5f, 0.86f, 0.29f, 0.74f, 0.33f, 0.54f, 0.42f, 0.66f, 0.45f, 0.46f);
                Path(0.5f, 0.86f, 0.71f, 0.74f, 0.67f, 0.54f, 0.58f, 0.66f, 0.55f, 0.46f);
                Line(0.2f, 0.88f, 0.8f, 0.88f);
                break;
            case Kind.Character:
                // A helm: the dome, the cheeks, the visor slit and the breath line.
                Ring(0.5f, 0.45f, 0.27f, Mathf.Pi, Mathf.Tau);
                Path(0.23f, 0.45f, 0.23f, 0.74f, 0.4f, 0.84f, 0.6f, 0.84f, 0.77f, 0.74f, 0.77f, 0.45f);
                Line(0.32f, 0.52f, 0.68f, 0.52f);
                Line(0.5f, 0.52f, 0.5f, 0.84f);
                break;
            case Kind.World:
                // A compass rose in its ring.
                Ring(0.5f, 0.5f, 0.36f);
                Path(0.5f, 0.1f, 0.56f, 0.44f, 0.9f, 0.5f, 0.56f, 0.56f, 0.5f, 0.9f, 0.44f, 0.56f, 0.1f, 0.5f, 0.44f, 0.44f, 0.5f, 0.1f);
                break;
            case Kind.Codex:
                // An open book.
                Path(0.5f, 0.3f, 0.34f, 0.22f, 0.14f, 0.24f, 0.14f, 0.74f, 0.34f, 0.72f, 0.5f, 0.8f);
                Path(0.5f, 0.3f, 0.66f, 0.22f, 0.86f, 0.24f, 0.86f, 0.74f, 0.66f, 0.72f, 0.5f, 0.8f);
                Line(0.5f, 0.3f, 0.5f, 0.8f);
                Line(0.23f, 0.4f, 0.41f, 0.4f);
                Line(0.23f, 0.52f, 0.41f, 0.52f);
                Line(0.59f, 0.4f, 0.77f, 0.4f);
                Line(0.59f, 0.52f, 0.77f, 0.52f);
                break;
            case Kind.Journey:
                // An hourglass.
                Line(0.26f, 0.14f, 0.74f, 0.14f);
                Line(0.26f, 0.86f, 0.74f, 0.86f);
                Path(0.31f, 0.14f, 0.31f, 0.28f, 0.5f, 0.5f, 0.31f, 0.72f, 0.31f, 0.86f);
                Path(0.69f, 0.14f, 0.69f, 0.28f, 0.5f, 0.5f, 0.69f, 0.72f, 0.69f, 0.86f);
                Line(0.42f, 0.76f, 0.58f, 0.76f);
                break;
            case Kind.Multiplayer:
                // Two linked rings: a summon sign.
                Ring(0.38f, 0.5f, 0.22f);
                Ring(0.62f, 0.5f, 0.22f);
                break;
            case Kind.System:
                // A cog.
                Ring(0.5f, 0.5f, 0.13f);
                Ring(0.5f, 0.5f, 0.27f);
                for (int i = 0; i < 8; i++)
                {
                    float a = i * Mathf.Tau / 8;
                    var d = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                    DrawLine(P(0.5f, 0.5f) + d * 0.27f * s, P(0.5f, 0.5f) + d * 0.38f * s, _colour, w * 2.2f, true);
                }
                break;
            case Kind.Search:
                Ring(0.43f, 0.43f, 0.24f);
                Line(0.6f, 0.6f, 0.84f, 0.84f);
                break;
            case Kind.Exit:
                // An open doorway and the way out through it.
                Path(0.56f, 0.24f, 0.56f, 0.14f, 0.2f, 0.14f, 0.2f, 0.86f, 0.56f, 0.86f, 0.56f, 0.76f);
                Line(0.38f, 0.5f, 0.86f, 0.5f);
                Path(0.72f, 0.36f, 0.86f, 0.5f, 0.72f, 0.64f);
                break;
        }
    }
}
