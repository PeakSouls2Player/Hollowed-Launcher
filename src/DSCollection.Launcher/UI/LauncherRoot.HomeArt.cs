using DSCollection.Launcher.Model.Themes;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// Home's background (Settings, Display): the bonfire scene, or Simple, each world's official art held still behind every
/// page. The art and the covers beside the world list come from the Steam store the first time they are needed
/// (<see cref="GameArtImporter"/>); a picture that lands shows at once. At rest on a Simple Home nothing moves, so the
/// launcher only draws when something changes (Godot's low-processor mode), and wakes for any hover, tween or page.
/// </summary>
public partial class LauncherRoot
{
    Task? _artImport;
    // One try each session: no network means no art, not a retry on every settings change.
    bool _artTried;

    bool SimpleHome => _ui.HomeBackground == HomeBackground.Simple;

    /// <summary>After Home is made, before it is added: Simple or the scene, the quiet-frames watch and the first fetch.</summary>
    void SetUpHomeArt()
    {
        _shownArt = ArtChoice;
        _home.Simple = SimpleHome;
        AddChild(new QuietFrames { Root = this });
        ImportGameArt();
    }

    // The wallpapers chosen in Settings as last shown, so the art is redrawn only when a choice changed.
    string _shownArt = "";
    string ArtChoice => string.Join("|", _ui.GameArt.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value}"));

    void ApplyHomeBackground()
    {
        _backdrop.SetSimple(SimpleHome);
        _home.SetSimple(SimpleHome);
        if (ArtChoice != _shownArt)
        {
            _shownArt = ArtChoice;
            _backdrop.Refresh();
            _home.RefreshContinue();
        }
        ImportGameArt();
    }

    /// <summary>
    /// Fetches the covers and key art not in the themes folders yet. The key art is wanted on either background: it is
    /// Simple's backdrop and the Continue card's picture.
    /// </summary>
    void ImportGameArt()
    {
        if (_artImport is { IsCompleted: false } || _artTried || AutomatedRun && System.Environment.GetEnvironmentVariable("DSC_GAME_ART") != "1") return;
        _artTried = true;
        if (GameArtImporter.Sources.All(GameArtImporter.Has)) return;
        var importer = new GameArtImporter { Log = line => GD.Print($"Game art: {line}") };
        _artImport = Task.Run(async () =>
        {
            var results = await importer.ImportMissingAsync(_ => true);
            if (results.Any(r => r.State == GameArtState.Downloaded))
                Callable.From(() =>
                {
                    if (!IsInstanceValid(this)) return;
                    _backdrop.Refresh();
                    _home.RefreshCover();
                    _home.RefreshContinue();
                }).CallDeferred();
        });
    }

    /// <summary>Whether nothing on screen moves by itself: a Simple Home with no curtain, card or game over it.</summary>
    bool QuietScreen =>
        SimpleHome && _page == 0 && !_titleShowing && !SetupShowing && !_recapCard.Visible && !_launching && !_inGame && !_curtain.Visible;

    /// <summary>Turns low-processor drawing on while the screen is quiet and off the moment anything animates by itself.</summary>
    sealed partial class QuietFrames : Node
    {
        public LauncherRoot Root { get; init; } = null!;

        public override void _Process(double delta)
        {
            bool quiet = Root.QuietScreen;
            if (OS.LowProcessorUsageMode != quiet) OS.LowProcessorUsageMode = quiet;
        }

        public override void _ExitTree() => OS.LowProcessorUsageMode = false;
    }
}
