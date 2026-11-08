using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Keeps the launcher's layout whole on any window: the pages are laid out for 1600 x 900 and up, so a smaller window
/// (1280 x 720, a 1366 x 768 laptop, a 150 % desktop) scales the whole UI down to fit instead of clipping cards and
/// crowding the top bar; a larger one (1080p, 1440p, 4K) scales it up the same way, so every screen looks as designed.
/// The player's UI scale (Settings, Controls) multiplies on top.
/// </summary>
public static class FitScale
{
    const float BaseWidth = 1600, BaseHeight = 900;
    const float MinWidth = 1440, MinHeight = 810;

    static float _user = 1f;
    static Window? _root;

    /// <summary>Sets the player's own scale and applies the fitted result to <paramref name="root"/>.</summary>
    public static void Apply(Window root, float userScale)
    {
        _user = userScale;
        if (_root != root)
        {
            _root = root;
            root.SizeChanged += () => Refresh(root);
        }
        Refresh(root);
    }

    public static float Fit(Vector2I size)
    {
        if (size.X <= 0 || size.Y <= 0) return 1f;
        float f = Mathf.Min(size.X / BaseWidth, size.Y / BaseHeight);
        if (f < 1f) return Mathf.Max(f, 0.6f);
        // Larger windows show the same layout, larger: at 1920 x 1080 and 2560 x 1440 the pages had kept their
        // 1600 x 900 size and left a third of the screen empty around small text.
        return f;
    }

    static void Refresh(Window root)
    {
        float scale = Fit(root.Size) * _user;
        // A larger UI scale never shrinks the layout below 1440 x 810: past that the top bar and the wide pages
        // would spill off the window rather than grow.
        if (_user > 1f && root.Size.X > 0 && root.Size.Y > 0)
            scale = Mathf.Max(Fit(root.Size), Mathf.Min(scale, Mathf.Min(root.Size.X / MinWidth, root.Size.Y / MinHeight)));
        if (Mathf.IsEqualApprox(root.ContentScaleFactor, scale)) return;
        root.ContentScaleFactor = scale;
        Changed?.Invoke();
    }

    /// <summary>The content scale changed: 3D stages (CharacterView) resize their viewports to the new screen pixels.</summary>
    public static event Action? Changed;
}
