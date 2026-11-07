namespace DSCollection.Launcher.Model.Journey;

/// <summary>
/// The size of Home's Continue card for its text, in the page's own units (FitScale draws the 1600 x 900 layout
/// smaller on a 1280 x 720 window, so the card wraps at the same names there as at 1080p). The card keeps its 400 x 84
/// and grows only for a long bonfire name: wider first, up to 520 (the Home menu column is 620, so the grid stays put),
/// then a second line. Never an ellipsis for a name the tables hold.
/// </summary>
public static class ContinueCardFit
{
    public const float Width = 400, MaxWidth = 520, Height = 84;

    /// <param name="text">The widest text line, measured in the card's fonts.</param>
    /// <param name="around">Everything beside the text on its row: padding, picture, gaps, chevron.</param>
    /// <param name="lineHeight">The place line's height, added when it takes a second line.</param>
    public static (float Width, float Height, bool Wraps) For(float text, float around, float lineHeight)
    {
        float need = MathF.Ceiling(text + around);
        bool wraps = need > MaxWidth;
        return (Math.Clamp(need, Width, MaxWidth), wraps ? Height + lineHeight : Height, wraps);
    }
}
