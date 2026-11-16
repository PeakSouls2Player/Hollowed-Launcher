using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The games' own menu language on the launcher's controls, drawn here (nothing from the games ships):
/// <list type="bullet">
/// <item>panels are worn charcoal plates, grained and darker toward a soft burnt edge, as DS3's menu bases;</item>
/// <item>cards and sheets carry a double hairline frame with small corner studs inside that edge (DS3's command lists,
/// DS2's carved borders, kept quiet);</item>
/// <item>the selected entry glows: a warm ember haze behind the text and a bright thread under it that fades out at both
/// ends (DS3's menu cursor, DS2's lit slot), instead of a boxed outline;</item>
/// <item>section titles sit on a dark strip that fades away to the right (DS3's list titles).</item>
/// </list>
/// Applied over <see cref="LauncherTheme"/> and <see cref="ThemePolish"/>; the textures are made once at start (a few ms).
/// </summary>
public static class MenuStyle
{
    static readonly Color Plate = new(0.072f, 0.066f, 0.058f);
    static readonly Color Ember = new(0.93f, 0.55f, 0.22f);

    /// <summary>A worn plate, as a nine-patch: <paramref name="frame"/> adds the double hairline and corner studs.</summary>
    public static StyleBoxTexture Panel(float alpha, bool frame, float margin = 18)
    {
        var sb = new StyleBoxTexture
        {
            Texture = frame ? (alpha > 0.8f ? FramedSolid.Value : Framed.Value) : (alpha > 0.8f ? PlainSolid.Value : Plain.Value),
            AxisStretchHorizontal = StyleBoxTexture.AxisStretchMode.TileFit,
            AxisStretchVertical = StyleBoxTexture.AxisStretchMode.TileFit,
            ModulateColor = new Color(1, 1, 1, Mathf.Clamp(alpha / (alpha > 0.8f ? 0.94f : 0.8f), 0, 1)),
        };
        sb.SetTextureMarginAll(Edge);
        sb.SetContentMarginAll(margin);
        return sb;
    }

    /// <summary>The selected entry's glow: ember haze behind, a bright thread under (no outline).</summary>
    public static StyleBoxTexture Glow(float strength = 1f, float margin = 8)
    {
        var sb = new StyleBoxTexture { Texture = GlowTexture.Value, ModulateColor = new Color(1, 1, 1, strength) };
        sb.TextureMarginLeft = sb.TextureMarginRight = 0;
        sb.SetContentMarginAll(margin);
        sb.ContentMarginLeft = sb.ContentMarginRight = margin + 6;
        return sb;
    }

    /// <summary>The glow for a list row (ledgers, pickers): no padding of its own, the row keeps its layout.</summary>
    public static StyleBoxTexture RowGlow(float strength)
    {
        var sb = Glow(strength, 0);
        sb.ContentMarginLeft = sb.ContentMarginRight = 0;
        return sb;
    }

    /// <summary>A dark strip fading out to the right, under a section title.</summary>
    public static StyleBoxTexture Strip(float margin = 6)
    {
        var sb = new StyleBoxTexture { Texture = StripTexture.Value };
        sb.SetContentMarginAll(margin);
        sb.ContentMarginLeft = 12;
        sb.ContentMarginRight = 40;
        return sb;
    }

    /// <summary>
    /// A bar's shade, as the games lay their menu bars over the world: black fading from <paramref name="from"/> at the
    /// top to <paramref name="to"/> at the bottom, no box and no hard edge.
    /// </summary>
    public static StyleBoxTexture Fade(float from, float to)
    {
        var sb = new StyleBoxTexture
        {
            Texture = new GradientTexture2D
            {
                Gradient = new Gradient { Colors = [new Color(0, 0, 0, from), new Color(0, 0, 0, to)], Offsets = [0f, 1f] },
                FillFrom = new Vector2(0, 0), FillTo = new Vector2(0, 1), Width = 4, Height = 64,
            },
        };
        sb.SetContentMarginAll(0);
        return sb;
    }

    /// <summary>
    /// A thin rule that fades out toward both ends (the line under DS3's menu headers): white, tinted by Modulate.
    /// Anchor it across its parent and give it a height of 1.
    /// </summary>
    public static TextureRect Hairline() => new()
    {
        Texture = HairlineTexture, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = Control.MouseFilterEnum.Ignore,
    };

    /// <summary>The <see cref="Hairline"/>'s texture, for drawing one directly.</summary>
    public static Texture2D HairlineTexture => HairlineTex.Value;

    static readonly Lazy<GradientTexture2D> HairlineTex = new(() => new GradientTexture2D
    {
        Gradient = new Gradient
        {
            Colors = [new Color(1, 1, 1, 0), new Color(1, 1, 1, 1), new Color(1, 1, 1, 1), new Color(1, 1, 1, 0)],
            Offsets = [0f, 0.18f, 0.82f, 1f],
        },
        Width = 512, Height = 1,
    });

    const int Size = 192, Edge = 28, SmallEdge = 7;

    static readonly Lazy<ImageTexture> Plain = new(() => PlateTexture(0.8f, false));
    static readonly Lazy<ImageTexture> PlainSolid = new(() => PlateTexture(0.94f, false));
    static readonly Lazy<ImageTexture> Framed = new(() => PlateTexture(0.8f, true));
    static readonly Lazy<ImageTexture> FramedSolid = new(() => PlateTexture(0.94f, true));
    static readonly Lazy<ImageTexture> SmallPlate = new(() => PlateTexture(0.94f, false, small: true));

    /// <summary>A small plate for buttons and fields: the same grain with a narrow soft edge, for heights down to 20 px.</summary>
    public static StyleBoxTexture Small(float alpha, float h = 14, float v = 9)
    {
        var sb = new StyleBoxTexture
        {
            Texture = SmallPlate.Value,
            AxisStretchHorizontal = StyleBoxTexture.AxisStretchMode.TileFit,
            AxisStretchVertical = StyleBoxTexture.AxisStretchMode.TileFit,
            ModulateColor = new Color(1, 1, 1, Mathf.Clamp(alpha / 0.94f, 0, 1)),
        };
        sb.SetTextureMarginAll(SmallEdge);
        sb.ContentMarginLeft = sb.ContentMarginRight = h;
        sb.ContentMarginTop = sb.ContentMarginBottom = v;
        return sb;
    }
    static readonly Lazy<ImageTexture> GlowTexture = new(MakeGlow);
    static readonly Lazy<ImageTexture> StripTexture = new(MakeStrip);

    // Value noise on a hashed lattice: the plate's grain and its mottled wear.
    static float Hash(int x, int y)
    {
        uint h = (uint)(x * 374761393 + y * 668265263);
        h = (h ^ (h >> 13)) * 1274126177;
        return ((h ^ (h >> 16)) & 0xffff) / 65535f;
    }

    // Wraps on the texture size, so the tiled centre has no seams.
    static float Noise(float x, float y, int cell)
    {
        int n = Size / cell;
        int x0 = (int)MathF.Floor(x / cell), y0 = (int)MathF.Floor(y / cell);
        float fx = x / cell - x0, fy = y / cell - y0;
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        float H(int i, int j) => Hash(((i % n) + n) % n, ((j % n) + n) % n);
        float a = Mathf.Lerp(H(x0, y0), H(x0 + 1, y0), fx), b = Mathf.Lerp(H(x0, y0 + 1), H(x0 + 1, y0 + 1), fx);
        return Mathf.Lerp(a, b, fy);
    }

    static ImageTexture PlateTexture(float alpha, bool frame, bool small = false)
    {
        var img = Image.CreateEmpty(Size, Size, false, Image.Format.Rgba8);
        var gold = new Color(LauncherTheme.Accent, 1);
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                // Distance in from the nearest edge, in pixels: the edge is only ever drawn from the 28 px border.
                float d = Math.Min(Math.Min(x, y), Math.Min(Size - 1 - x, Size - 1 - y));
                float wear = Noise(x, y, 32) * 0.6f + Noise(x, y, 8) * 0.4f;
                float grain = Hash(x * 7 + 3, y * 13 + 5) - 0.5f;
                float v = 1f + (wear - 0.5f) * 0.22f + grain * 0.07f;
                // Darker toward the rim (the plate's soot), then a feathered, uneven burnt edge.
                float soot = Mathf.SmoothStep(0, small ? 6 : 22, d);
                var c = new Color(Plate.R * v, Plate.G * v, Plate.B * v) * (0.55f + 0.45f * soot);
                float ragged = small ? 1.2f + Noise(x * 1.7f, y * 1.7f, 16) : 2.5f + Noise(x * 1.7f, y * 1.7f, 16) * 3f;
                float a = alpha * Mathf.SmoothStep(0, ragged, d);
                if (frame)
                {
                    // Two hairlines inside the edge (outer brighter), and a stud where they turn each corner.
                    float line = Line(d, 9) * 0.42f + Line(d, 12) * 0.2f;
                    float cx = Math.Min(x, Size - 1 - x), cy = Math.Min(y, Size - 1 - y);
                    if (cx < 16 && cy < 16)
                    {
                        float stud = Mathf.Clamp(2.6f - (Mathf.Abs(cx - 10.5f) + Mathf.Abs(cy - 10.5f)), 0, 1);
                        line = Math.Max(line, stud * 0.7f);
                    }
                    c = c.Lerp(gold, line * (0.85f + 0.3f * wear));
                    a = Math.Max(a, line * alpha);
                }
                img.SetPixel(x, y, new Color(c.R, c.G, c.B, a));
            }
        return ImageTexture.CreateFromImage(img);
    }

    // A 1 px line at <paramref name="at"/> pixels in, anti-aliased.
    static float Line(float d, float at) => Mathf.Clamp(1f - Mathf.Abs(d - at), 0, 1);

    static ImageTexture MakeGlow()
    {
        const int w = 256, h = 48;
        var img = Image.CreateEmpty(w, h, false, Image.Format.Rgba8);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w * 2 - 1, v = (y + 0.5f) / h;
                float across = Mathf.Pow(Mathf.Max(0, 1 - u * u), 1.6f);
                // Haze: strongest a little below the middle (behind the letters' lower half), gone at the top.
                float haze = across * Mathf.Exp(-Mathf.Pow((v - 0.62f) / 0.32f, 2)) * 0.34f;
                // The thread: 1.5 px near the bottom, brighter and whiter at its centre.
                float thread = across * Mathf.Clamp(1.6f - Mathf.Abs(y - (h - 4)), 0, 1);
                var c = Ember * haze + new Color(1f, 0.82f, 0.55f) * thread * 0.95f;
                float a = Mathf.Clamp(haze + thread * 0.9f, 0, 1);
                img.SetPixel(x, y, new Color(a > 0 ? c.R / Math.Max(a, 1e-4f) : 0, a > 0 ? c.G / Math.Max(a, 1e-4f) : 0, a > 0 ? c.B / Math.Max(a, 1e-4f) : 0, a));
            }
        return ImageTexture.CreateFromImage(img);
    }

    static ImageTexture MakeStrip()
    {
        const int w = 256, h = 32;
        var img = Image.CreateEmpty(w, h, false, Image.Format.Rgba8);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w, v = (y + 0.5f) / h;
                float a = 0.8f * (1 - Mathf.SmoothStep(0.35f, 1f, u)) * Mathf.SmoothStep(0, 0.12f, v) * Mathf.SmoothStep(1, 0.88f, v);
                float g = 1 + (Hash(x * 5, y * 11) - 0.5f) * 0.1f;
                var c = Plate * 0.8f * g;
                // A faint warm hairline along the bottom, fading with the strip.
                float line = Mathf.Clamp(1.2f - Mathf.Abs(y - (h - 2)), 0, 1) * (1 - Mathf.SmoothStep(0.2f, 0.95f, u));
                c = c.Lerp(LauncherTheme.AccentDim, line * 0.8f);
                img.SetPixel(x, y, new Color(c.R, c.G, c.B, Math.Max(a, line * 0.7f)));
            }
        return ImageTexture.CreateFromImage(img);
    }

    public static void Apply(Theme t)
    {
        // Plates: every panel, the raised ones, cards (framed), drop-down menus and tooltips (framed, solid).
        t.SetStylebox("panel", "PanelContainer", Panel(0.82f, false, 8));
        t.SetStylebox("panel", "Panel", Panel(0.82f, false, 8));
        t.SetStylebox("panel", "RaisedPanel", Panel(0.88f, false, 8));
        t.SetStylebox("panel", "Card", Panel(0.8f, true, 22));
        t.SetStylebox("panel", "CardDim", Panel(0.6f, false, 16));
        t.SetStylebox("panel", "PopupMenu", Panel(0.96f, true, 12));
        t.SetStylebox("panel", "TooltipPanel", Panel(0.96f, true, 12));
        t.SetStylebox("panel", "ItemList", Panel(0.7f, false, 6));
        t.SetStylebox("normal", "LineEdit", Small(0.9f, 10, 6));

        // Selection: the ember glow, for buttons, drop-downs, list rows and menu rows. Plain buttons keep a plate at rest.
        foreach (var type in new[] { "Button", "OptionButton" })
        {
            t.SetStylebox("normal", type, Small(0.86f));
            t.SetStylebox("hover", type, Margins(Glow(1f), 14, 9));
            t.SetStylebox("focus", type, Margins(Glow(0.75f), 14, 9));
            t.SetStylebox("pressed", type, Margins(Glow(1f), 14, 9));
            t.SetStylebox("hover_pressed", type, Margins(Glow(1f), 14, 9));
            t.SetStylebox("disabled", type, Small(0.5f));
        }
        t.SetStylebox("selected", "ItemList", Glow(0.9f, 2));
        t.SetStylebox("selected_focus", "ItemList", Glow(1f, 2));
        t.SetStylebox("hovered", "ItemList", Glow(0.5f, 2));
        t.SetStylebox("hover", "PopupMenu", Glow(1f, 4));
        t.SetStylebox("focus", "CheckButton", Margins(Glow(0.75f), 4, 4));
        t.SetStylebox("hover", "CheckButton", Margins(Glow(0.45f), 4, 4));

        // Top bar tabs and Home's worlds: the glow under the one in focus (the pressed tab keeps its gold text).
        foreach (var type in new[] { "NavButton", "WorldButton" })
        {
            // These buttons rest on an empty stylebox (no padding), so the glow must not bring padding of its own: with
            // Glow's content margins a hovered tab had 20 px less room for its text and lost letters ("JOURNE",
            // "SETTIN"). The glow reaches past the button instead, the same amount.
            t.SetStylebox("focus", type, Spread(Glow(0.85f, 4)));
            t.SetStylebox("hover", type, Spread(Glow(0.55f, 4)));
        }

        // The call to action: a framed plate that lights from within.
        t.SetStylebox("normal", "PrimaryButton", Panel(0.92f, true, 16));
        t.SetStylebox("hover", "PrimaryButton", Lit());
        t.SetStylebox("focus", "PrimaryButton", Lit());
        t.SetStylebox("pressed", "PrimaryButton", Lit());
        t.SetStylebox("hover_pressed", "PrimaryButton", Lit());
        t.SetStylebox("disabled", "PrimaryButton", Panel(0.55f, true, 16));

        t.SetTypeVariation("SectionTitle", "Label");
        t.SetStylebox("normal", "SectionTitle", Strip());
        t.SetFont("font", "SectionTitle", LauncherTheme.DisplayWide);
        t.SetFontSize("font_size", "SectionTitle", 17);
        t.SetColor("font_color", "SectionTitle", LauncherTheme.Accent.Lightened(0.1f));
    }

    /// <summary>The stylebox without padding: its side padding becomes overhang past the control, so it takes no room from the text.</summary>
    static StyleBoxTexture Spread(StyleBoxTexture sb)
    {
        sb.ExpandMarginLeft = sb.ContentMarginLeft;
        sb.ExpandMarginRight = sb.ContentMarginRight;
        sb.SetContentMarginAll(0);
        return sb;
    }

    static StyleBox Margins(StyleBox sb, float h, float v)
    {
        sb.ContentMarginLeft = sb.ContentMarginRight = h;
        sb.ContentMarginTop = sb.ContentMarginBottom = v;
        return sb;
    }

    /// <summary>The framed plate with the ember haze inside it: a lit variant baked once (hover and focus of plates).</summary>
    public static StyleBoxTexture Lit(float margin = 16)
    {
        var sb = Panel(0.95f, true, margin);
        sb.Texture = LitTexture.Value;
        sb.ModulateColor = Colors.White;
        return sb;
    }

    static readonly Lazy<ImageTexture> LitTexture = new(() =>
    {
        var img = FramedSolid.Value.GetImage();
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                var c = img.GetPixel(x, y);
                float d = Math.Min(Math.Min(x, y), Math.Min(Size - 1 - x, Size - 1 - y));
                float inside = Mathf.SmoothStep(4, 26, d);
                c = new Color(c.R + Ember.R * 0.16f * inside, c.G + Ember.G * 0.16f * inside, c.B + Ember.B * 0.16f * inside, c.A);
                img.SetPixel(x, y, c);
            }
        return ImageTexture.CreateFromImage(img);
    });
}
