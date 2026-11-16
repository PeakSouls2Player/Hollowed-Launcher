using DSCollection.Core.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// What Home's Continue offers: the world played last, the bonfire rested at when known, how long ago, and a picture
/// (the bonfire's warp-menu picture when the game has one, else the world's key art).
/// </summary>
public sealed record ContinueOffer(Game Game, string? Place, string When, Texture2D? Picture = null);

// "Continue": the first entry of the bonfire's menu when there is a world to go back to (it was a card over the world
// list before the overhaul of 2026-11-16). Pressing it is an ordinary Travel to the world played last (the game loads
// the save where the character quit), through the play mode chooser and the curtain. The line under the menu says
// where and how long ago; the prompt bar says A Continue.
public partial class HomePage
{
    /// <summary>Continue was pressed for this world.</summary>
    public event Action<Game>? ContinueRequested;

    /// <summary>The offer to show, or null to hide the entry. Set by LauncherRoot.Continue.</summary>
    public Func<ContinueOffer?> ContinueFor { get; set; } = () => null;

    Game? _continueGame;

    /// <summary>Reads the offer again (after a save read or a journey change).</summary>
    public void RefreshContinue()
    {
        if (_continueRow == null) return;
        var offer = ContinueFor();
        _continueGame = offer?.Game;
        ShowContinueRow(offer);
    }

    bool ContinueFocused(Control? focus) => focus != null && focus == _continueRow;
}
