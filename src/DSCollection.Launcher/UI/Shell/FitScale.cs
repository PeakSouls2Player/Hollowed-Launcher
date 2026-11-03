using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Keeps the launcher's layout whole on any window: the pages are laid out for 1600 x 900 and up, so a smaller window
/// (1280 x 720, a 1366 x 768 laptop, a 150 % desktop) scales the whole UI down to fit instead of clipping cards and
/// crowding the top bar; a 4K window scales up so text is not tiny. Between 1600 x 900 and 2560 x 1440 nothing changes.
/// The player's UI scale (Settings, Controls) multiplies on top.
/// </summary>
public static class FitScale
{
    const float BaseWidth = 1600, BaseHeight = 900;
    // Up to 2560 x 1440 the pages simply get more room; past it they grow with the window.
    const float GrowFrom = 1.6f;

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
        return f > GrowFrom ? f / GrowFrom : 1f;
    }

    static void Refresh(Window root)
    {
        float scale = Fit(root.Size) * _user;
        if (!Mathf.IsEqualApprox(root.ContentScaleFactor, scale)) root.ContentScaleFactor = scale;
    }
}
