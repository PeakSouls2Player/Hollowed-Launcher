using DSCollection.Core.Saves;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The living/hollow state under a character's name in its game's own terms (HumanityState.Label), with a small glyph: a warm ember for a living form,
/// a cracked grey ring for a hollow one; the label alone (DSR: "HUMANITY 3") when the form is not known. Hidden when the
/// state was not read or has nothing to show.
/// </summary>
public sealed partial class HumanityBadge : HBoxContainer
{
    readonly Glyph _glyph = new() { CustomMinimumSize = new Vector2(12, 12), SizeFlagsVertical = SizeFlags.ShrinkCenter };
    readonly Label _text = Ui.Label("", "Caption");

    public HumanityBadge()
    {
        AddThemeConstantOverride("separation", 6);
        MouseFilter = MouseFilterEnum.Pass;
        AddChild(_glyph);
        AddChild(_text);
        Visible = false;
    }

    /// <summary>A badge placed right after <paramref name="line"/> in its container.</summary>
    public static HumanityBadge After(Control line)
    {
        var badge = new HumanityBadge();
        line.AddSibling(badge);
        return badge;
    }

    public void Show(HumanityState? state)
    {
        Visible = state != null && state.Label != "";
        if (!Visible) return;
        _text.Text = state!.Label.ToUpperInvariant();
        // Form not known (DSR): the count alone, no living/hollow colour or glyph.
        _text.AddThemeColorOverride("font_color", state.FormKnown && state.IsHuman ? LauncherTheme.Accent : LauncherTheme.TextDim);
        _glyph.Visible = state.FormKnown;
        _glyph.Living = state.IsHuman;
        _glyph.QueueRedraw();
        TooltipText = string.Join("\n", state.Notes);
    }

    sealed partial class Glyph : Control
    {
        public bool Living;

        public override void _Draw()
        {
            var c = Size / 2;
            float r = Mathf.Min(Size.X, Size.Y) / 2 - 1;
            if (Living)
            {
                // An ember: a soft glow, a flame-shaped diamond, a bright core.
                DrawCircle(c, r, new Color(LauncherTheme.Danger, 0.18f));
                DrawColoredPolygon([c + new Vector2(0, -r), c + new Vector2(r * 0.62f, r * 0.15f), c + new Vector2(0, r * 0.85f), c + new Vector2(-r * 0.62f, r * 0.15f)],
                    new Color("e0894a"));
                DrawCircle(c + new Vector2(0, r * 0.2f), r * 0.28f, new Color("f6d38a"));
            }
            else
            {
                // The Darksign as a hollow: a dim ring, broken by a crack.
                DrawArc(c, r * 0.8f, Mathf.Pi * 0.62f, Mathf.Pi * 2.38f, 24, LauncherTheme.TextDim, 1.6f, true);
                DrawLine(c + new Vector2(-r * 0.15f, -r * 0.8f), c + new Vector2(r * 0.12f, -r * 0.2f), LauncherTheme.TextDim, 1.2f, true);
                DrawCircle(c, r * 0.22f, new Color(LauncherTheme.Background, 0.9f));
            }
        }
    }
}
