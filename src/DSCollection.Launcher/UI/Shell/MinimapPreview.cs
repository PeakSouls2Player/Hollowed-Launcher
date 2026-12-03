using DSCollection.Core.Common;
using DSCollection.Core.Overlay;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Settings, Minimap: the minimap close up as the game draws it (shape, colours, opacity, frame, compass, label, zoom,
/// turning with the player), beside a small screen showing its corner and size. The map is one of the maps the launcher
/// exported to %LocalAppData%\DSCollection\maps, or a drawn placeholder when there are none yet.
/// </summary>
public partial class MinimapPreview : Control
{
    MinimapSettings _settings = new();
    static Texture2D? _map;

    // The close-up is this fraction of the size the game draws at 1080p.
    const float CloseUp = 0.32f;
    // Where the player is shown moving (up and a little right), so turning with the player shows.
    static readonly Vector2 Heading = new Vector2(0.5f, -0.866f).Normalized();

    public MinimapSettings Settings
    {
        get => _settings;
        set { _settings = value.Normalized(); QueueRedraw(); }
    }

    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(0, 160);
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        MouseFilter = MouseFilterEnum.Ignore;
        if (_map != null) return;
        // Found and decoded on a worker (a walk of the maps folder and a multi-MB PNG held the launcher's start up
        // ~0.1-0.2 s); the preview draws its map once it is in, long before Settings is first opened.
        _sample ??= SampleImage(new Color(LauncherTheme.TextDim, 0.55f));
        _sample.ContinueWith(t => Callable.From(() =>
        {
            if (t.Status == TaskStatus.RanToCompletion) _map ??= ImageTexture.CreateFromImage(t.Result);
            if (IsInstanceValid(this)) QueueRedraw();
        }).CallDeferred());
    }

    static Task<Image>? _sample;

    /// <summary>The largest exported map image, or a drawn stand-in, decoded on a worker.</summary>
    static Task<Image> SampleImage(Color floor) => Task.Run(() =>
    {
        try
        {
            if (Directory.Exists(AppDataPaths.Maps))
            {
                var png = new DirectoryInfo(AppDataPaths.Maps).EnumerateFiles("*.png", SearchOption.AllDirectories)
                    .Where(f => f.Length < 16 << 20).OrderByDescending(f => f.Length).FirstOrDefault();
                if (png != null && Image.LoadFromFile(png.FullName) is { } img && !img.IsEmpty())
                    return img;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning($"Minimap preview: {ex.Message}"); }
        // A few rooms and corridors in the map's bone colours.
        var stand = Image.CreateEmpty(256, 256, false, Image.Format.Rgba8);
        stand.Fill(new Color(0, 0, 0, 0));
        foreach (var r in new Rect2I[] { new(30, 40, 70, 50), new(140, 30, 80, 90), new(60, 150, 120, 70), new(95, 85, 14, 70), new(100, 60, 45, 12), new(180, 115, 12, 40) })
            stand.FillRect(r, floor);
        return stand;
    });

    public override void _Draw()
    {
        var s = _settings;
        float op = s.Opacity / 100f, strong = Mathf.Max(op, 0.6f);
        Color frame = new Color(s.FrameColor) with { A = 200 / 255f * strong };
        Color arrow = new Color(s.ArrowColor) with { A = strong };
        Color background = new Color(s.BackgroundColor) with { A = 200 / 255f * op };
        float turn = s.RotateWithPlayer ? -Mathf.Pi / 2 - Mathf.Atan2(Heading.Y, Heading.X) : 0;

        // The close-up, on the left.
        float side = MinimapSettings.Pixels(s.Size) * CloseUp;
        float half = side / 2;
        var c = new Vector2(8 + half, Size.Y / 2);
        var outline = Outline(s.Shape, c, half, s.Shape == MinimapShape.Circle ? half : 10 * CloseUp * 1.6f);
        DrawColoredPolygon(outline, background);
        if (_map is { } map)
        {
            var mapSize = map.GetSize();
            var uvs = new Vector2[outline.Length];
            for (int i = 0; i < outline.Length; i++)
            {
                // Map pixels from the player (the map's middle), turned back by the map's turn.
                var d = ((outline[i] - c) / CloseUp / (float)s.Zoom).Rotated(-turn);
                uvs[i] = ((mapSize / 2 + d) / mapSize).Clamp(Vector2.Zero, Vector2.One);
            }
            DrawPolygon(outline, new[] { new Color(1, 1, 1, 235 / 255f * op) }, uvs, map);
        }
        var h = Heading.Rotated(turn);
        float r = 9 * CloseUp * 1.8f;
        var tip = c + h * r * 1.4f;
        var left = c - h * r * 0.8f + new Vector2(-h.Y, h.X) * r * 0.8f;
        var right = c - h * r * 0.8f - new Vector2(-h.Y, h.X) * r * 0.8f;
        DrawColoredPolygon([tip, left, right], arrow);
        DrawPolyline([tip, left, right, tip], new Color(20 / 255f, 14 / 255f, 8 / 255f, strong), 1.2f, true);
        if (s.ShowFrame) DrawPolyline([.. outline, outline[0]], frame, 1.5f, true);
        var font = LauncherTheme.Sans;
        if (s.ShowCompass)
        {
            var at = c + new Vector2(0, -1).Rotated(turn) * (half - 9);
            DrawCircle(at, 7, new Color(12 / 255f, 10 / 255f, 8 / 255f, 200 / 255f * strong));
            DrawString(font, at + new Vector2(-4, 4), "N", HorizontalAlignment.Left, -1, 11, new Color(s.FrameColor) with { A = strong });
        }
        if (s.ShowLabel)
        {
            bool top = s.Corner is MinimapCorner.TopRight or MinimapCorner.TopLeft;
            bool rightSide = s.Corner is MinimapCorner.TopRight or MinimapCorner.BottomRight;
            const string label = "m10_01_00_00";
            float w = font.GetStringSize(label, HorizontalAlignment.Left, -1, 10).X;
            float x = rightSide ? c.X + half - w - 2 : c.X - half + 2;
            float y = top ? c.Y + half + 12 : c.Y - half - 4;
            DrawString(font, new Vector2(x, y), label, HorizontalAlignment.Left, -1, 10, LauncherTheme.TextDim with { A = 220 / 255f * strong });
        }

        // The screen, on the right: where the corner and size put it in a 16:9 game.
        float sw = Mathf.Min(150, Mathf.Max(90, Size.X - side - 40)), sh = sw * 9 / 16;
        var screen = new Rect2(Size.X - sw - 4, (Size.Y - sh) / 2, sw, sh);
        DrawRect(screen, LauncherTheme.Background);
        DrawRect(screen, LauncherTheme.Border, false, 1);
        float k = sh / 1080f, mini = MinimapSettings.Pixels(s.Size) * Mathf.Max(k, 0.6f * k), margin = s.Margin * k;
        float mx = s.Corner is MinimapCorner.TopRight or MinimapCorner.BottomRight ? screen.End.X - margin - mini : screen.Position.X + margin;
        float my = s.Corner is MinimapCorner.TopRight or MinimapCorner.TopLeft ? screen.Position.Y + margin : screen.End.Y - margin - mini;
        var small = Outline(s.Shape, new Vector2(mx + mini / 2, my + mini / 2), mini / 2, s.Shape == MinimapShape.Circle ? mini / 2 : 2);
        DrawColoredPolygon(small, new Color(s.FrameColor) with { A = 0.25f + 0.5f * op });
        if (s.ShowFrame) DrawPolyline([.. small, small[0]], frame, 1, true);
        if (!s.Enabled) DrawRect(new Rect2(Vector2.Zero, Size), LauncherTheme.Background with { A = 0.6f });
    }

    /// <summary>The shape's outline, clockwise from the top: a circle, or a square with rounded corners.</summary>
    static Vector2[] Outline(MinimapShape shape, Vector2 c, float half, float round)
    {
        var points = new List<Vector2>();
        if (shape == MinimapShape.Circle)
        {
            for (int i = 0; i < 48; i++) points.Add(c + Vector2.FromAngle(-Mathf.Pi / 2 + Mathf.Tau * i / 48) * half);
            return [.. points];
        }
        float r = Mathf.Clamp(round, 0, half);
        Vector2[] centres = [c + new Vector2(half - r, -half + r), c + new Vector2(half - r, half - r), c + new Vector2(-half + r, half - r), c + new Vector2(-half + r, -half + r)];
        for (int k = 0; k < 4; k++)
            for (int i = 0; i <= 5; i++)
                points.Add(centres[k] + Vector2.FromAngle(-Mathf.Pi / 2 + k * Mathf.Pi / 2 + Mathf.Pi / 2 * i / 5) * r);
        return [.. points];
    }
}
