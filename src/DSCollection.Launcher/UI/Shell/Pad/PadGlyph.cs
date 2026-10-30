using Godot;

namespace DSCollection.Launcher.UI.Shell.Pad;

/// <summary>The buttons a prompt can name. Keyboard players see the matching key.</summary>
public enum PadButton { A, B, X, Y, LB, RB, LT, RT, View, Menu, LStick, RStick, DPad, DPadH, DPadV }

/// <summary>
/// One button drawn as the player's device shows it: Xbox or PlayStation face buttons, shoulder and trigger pills,
/// sticks and the d-pad, or a key cap for keyboard and mouse players. Redraws itself when the device changes.
/// </summary>
public partial class PadGlyph : Control
{
    PadButton _button;

    public PadButton Button
    {
        get => _button;
        set { _button = value; Fit(); }
    }

    public PadGlyph(PadButton button)
    {
        _button = button;
        MouseFilter = MouseFilterEnum.Ignore;
        SizeFlagsVertical = SizeFlags.ShrinkCenter;
    }

    public PadGlyph() : this(PadButton.A) { }

    public override void _EnterTree()
    {
        PadInput.DeviceChanged += Fit;
        Fit();
    }

    public override void _ExitTree() => PadInput.DeviceChanged -= Fit;

    /// <summary>Always draw the pad button, whatever the player is using (Settings' remap table).</summary>
    public bool ForcePad { get; init; }

    bool Keys => !ForcePad && PadInput.Device != InputDevice.Pad;

    /// <summary>What is drawn: the pad button the player bound to this one (Settings, Controls).</summary>
    PadButton Shown => Keys ? _button : PadBindings.PadOf(_button);

    /// <summary>The key a keyboard player presses for this button (bound in Settings, Controls).</summary>
    public static string KeyOf(PadButton b) => PadBindings.KeyOf(b) is Key bound && b is not (PadButton.A or PadButton.B)
        ? KeyName(bound)
        : b switch
    {
        PadButton.A => "Enter",
        PadButton.B => "Esc",
        PadButton.X => "X",
        PadButton.Y => "Y",
        PadButton.LB => "Q",
        PadButton.RB => "E",
        PadButton.LT => "Z",
        PadButton.RT => "C",
        PadButton.View => "F1",
        PadButton.Menu => "F10",
        PadButton.RStick => "Wheel",
        PadButton.LStick or PadButton.DPad => "Arrows",
        PadButton.DPadH => "◄ ►",
        PadButton.DPadV => "▲ ▼",
        _ => "",
    };

    static string KeyName(Key key) => key switch
    {
        Key.Pageup => "PgUp",
        Key.Pagedown => "PgDn",
        Key.Shift => "Shift",
        Key.Ctrl => "Ctrl",
        Key.Alt => "Alt",
        _ => OS.GetKeycodeString(key),
    };

    static string PillText(PadButton b) => (b, PadInput.Style) switch
    {
        (PadButton.LB, PadStyle.PlayStation) => "L1",
        (PadButton.RB, PadStyle.PlayStation) => "R1",
        (PadButton.LT, PadStyle.PlayStation) => "L2",
        (PadButton.RT, PadStyle.PlayStation) => "R2",
        (PadButton.View, PadStyle.PlayStation) => "CREATE",
        (PadButton.Menu, PadStyle.PlayStation) => "OPTIONS",
        (PadButton.LB, PadStyle.Nintendo) => "L",
        (PadButton.RB, PadStyle.Nintendo) => "R",
        (PadButton.LT, PadStyle.Nintendo) => "ZL",
        (PadButton.RT, PadStyle.Nintendo) => "ZR",
        (PadButton.View, PadStyle.Nintendo) => "−",
        (PadButton.Menu, PadStyle.Nintendo) => "+",
        _ => b.ToString(),
    };

    static Font Font => LauncherTheme.Sans;

    void Fit()
    {
        float w = Keys ? Mathf.Max(26, Font.GetStringSize(KeyOf(_button), HorizontalAlignment.Left, -1, 12).X + 14)
            : Shown switch
            {
                PadButton.LB or PadButton.RB or PadButton.LT or PadButton.RT => 34,
                PadButton.View or PadButton.Menu when PadInput.Style == PadStyle.PlayStation => Font.GetStringSize(PillText(Shown), HorizontalAlignment.Left, -1, 9).X + 14,
                _ => 24,
            };
        CustomMinimumSize = new Vector2(w, 24);
        QueueRedraw();
    }

    // Muted versions of the usual face colours, so they sit with the gold.
    static readonly Color Green = new("7fb069"), Red = new("d0705a"), Blue = new("6f97c9"), Yellow = new("d8b85a"), Pink = new("c98bb3");

    public override void _Draw()
    {
        var size = Size;
        var c = size / 2;
        var dark = new Color(0, 0, 0, 0.55f);
        var line = new Color(LauncherTheme.Bone, 0.8f);
        var shown = Shown;
        if (Keys)
        {
            var rect = new Rect2(0, 1, size.X, size.Y - 2);
            DrawStyleBox(LauncherTheme.Box(dark, new Color(LauncherTheme.Bone, 0.45f), 1, 4, 0), rect);
            // The cap's lower lip, like a real key.
            DrawLine(new Vector2(3, size.Y - 2), new Vector2(size.X - 3, size.Y - 2), new Color(LauncherTheme.Bone, 0.25f), 2);
            Text(KeyOf(_button), c + new Vector2(0, -1), 12, LauncherTheme.Bone);
            return;
        }
        switch (shown)
        {
            case PadButton.A or PadButton.B or PadButton.X or PadButton.Y:
                Face(c, 11, shown);
                break;
            case PadButton.LB or PadButton.RB or PadButton.LT or PadButton.RT:
            {
                bool trigger = shown is PadButton.LT or PadButton.RT;
                var rect = new Rect2(1, trigger ? 1 : 4, size.X - 2, trigger ? size.Y - 2 : size.Y - 8);
                var box = LauncherTheme.Box(dark, new Color(LauncherTheme.Bone, 0.6f), 1, 0, 0);
                // Triggers are tall and rounded on top; bumpers are flat pills.
                box.CornerRadiusTopLeft = box.CornerRadiusTopRight = trigger ? 9 : 8;
                box.CornerRadiusBottomLeft = box.CornerRadiusBottomRight = trigger ? 3 : 8;
                DrawStyleBox(box, rect);
                Text(PillText(shown), c, 10, LauncherTheme.Bone);
                break;
            }
            case PadButton.View or PadButton.Menu when PadInput.Style == PadStyle.PlayStation:
                DrawStyleBox(LauncherTheme.Box(dark, new Color(LauncherTheme.Bone, 0.6f), 1, 8, 0), new Rect2(1, 5, size.X - 2, size.Y - 10));
                Text(PillText(shown), c, 9, LauncherTheme.Bone);
                break;
            case PadButton.View or PadButton.Menu when PadInput.Style == PadStyle.Nintendo:
                DrawCircle(c, 11, dark);
                DrawArc(c, 11, 0, Mathf.Tau, 32, new Color(LauncherTheme.Bone, 0.6f), 1, true);
                Text(PillText(shown), c, 14, LauncherTheme.Bone);
                break;
            case PadButton.View:
                DrawCircle(c, 11, dark);
                DrawArc(c, 11, 0, Mathf.Tau, 32, new Color(LauncherTheme.Bone, 0.6f), 1, true);
                DrawRect(new Rect2(c + new Vector2(-6, -5), new Vector2(8, 6)), line, false, 1.2f);
                DrawRect(new Rect2(c + new Vector2(-2, -1), new Vector2(8, 6)), line, false, 1.2f);
                break;
            case PadButton.Menu:
                DrawCircle(c, 11, dark);
                DrawArc(c, 11, 0, Mathf.Tau, 32, new Color(LauncherTheme.Bone, 0.6f), 1, true);
                for (int i = -1; i <= 1; i++) DrawLine(c + new Vector2(-5, i * 3.5f), c + new Vector2(5, i * 3.5f), line, 1.4f);
                break;
            case PadButton.LStick or PadButton.RStick:
                DrawCircle(c, 11, dark);
                DrawArc(c, 11, 0, Mathf.Tau, 32, new Color(LauncherTheme.Bone, 0.6f), 1, true);
                DrawArc(c, 7, 0, Mathf.Tau, 24, new Color(LauncherTheme.Bone, 0.35f), 1, true);
                Text(shown == PadButton.LStick ? "L" : "R", c, 10, LauncherTheme.Bone);
                break;
            default:
                DPad(c, shown);
                break;
        }
    }

    void Face(Vector2 c, float r, PadButton shown)
    {
        DrawCircle(c, r, new Color(0, 0, 0, 0.6f));
        if (PadInput.Style == PadStyle.PlayStation)
        {
            var col = shown switch { PadButton.A => Blue, PadButton.B => Red, PadButton.X => Pink, _ => Green };
            DrawArc(c, r, 0, Mathf.Tau, 32, new Color(col, 0.7f), 1.2f, true);
            switch (shown)
            {
                case PadButton.A:
                    DrawLine(c + new Vector2(-4.5f, -4.5f), c + new Vector2(4.5f, 4.5f), col, 1.8f, true);
                    DrawLine(c + new Vector2(4.5f, -4.5f), c + new Vector2(-4.5f, 4.5f), col, 1.8f, true);
                    break;
                case PadButton.B:
                    DrawArc(c, 5, 0, Mathf.Tau, 24, col, 1.6f, true);
                    break;
                case PadButton.X:
                    DrawRect(new Rect2(c - new Vector2(4.5f, 4.5f), new Vector2(9, 9)), col, false, 1.6f);
                    break;
                default:
                    DrawPolyline([c + new Vector2(0, -5.5f), c + new Vector2(5.5f, 4), c + new Vector2(-5.5f, 4), c + new Vector2(0, -5.5f)], col, 1.6f, true);
                    break;
            }
            return;
        }
        if (PadInput.Style == PadStyle.Nintendo)
        {
            // Nintendo's letters sit the other way round: the bottom button reads B, the right A, the left Y, the top X.
            DrawArc(c, r, 0, Mathf.Tau, 32, new Color(LauncherTheme.Bone, 0.7f), 1.2f, true);
            Text(shown switch { PadButton.A => "B", PadButton.B => "A", PadButton.X => "Y", _ => "X" }, c, 12, LauncherTheme.Bone);
            return;
        }
        var face = shown switch { PadButton.A => Green, PadButton.B => Red, PadButton.X => Blue, _ => Yellow };
        DrawArc(c, r, 0, Mathf.Tau, 32, new Color(face, 0.75f), 1.2f, true);
        Text(shown.ToString(), c, 12, face);
    }

    void DPad(Vector2 c, PadButton shown)
    {
        var dim = new Color(LauncherTheme.Bone, 0.35f);
        var lit = LauncherTheme.Bone;
        bool h = shown is PadButton.DPad or PadButton.DPadH, v = shown is PadButton.DPad or PadButton.DPadV;
        const float arm = 9, half = 3.2f;
        DrawRect(new Rect2(c.X - half, c.Y - arm, half * 2, arm * 2), new Color(0, 0, 0, 0.6f));
        DrawRect(new Rect2(c.X - arm, c.Y - half, arm * 2, half * 2), new Color(0, 0, 0, 0.6f));
        DrawRect(new Rect2(c.X - half, c.Y - arm, half * 2, arm * 2), v ? lit : dim, false, 1);
        DrawRect(new Rect2(c.X - arm, c.Y - half, arm * 2, half * 2), h ? lit : dim, false, 1);
    }

    void Text(string text, Vector2 center, int size, Color color)
    {
        var s = Font.GetStringSize(text, HorizontalAlignment.Left, -1, size);
        float ascent = Font.GetAscent(size), descent = Font.GetDescent(size);
        DrawString(Font, new Vector2(center.X - s.X / 2, center.Y + (ascent - descent) / 2), text, HorizontalAlignment.Left, -1, size, color);
    }
}
