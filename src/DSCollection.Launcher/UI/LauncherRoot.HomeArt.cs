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
    // One try per kind each session: no network means no art, not a retry on every settings change.
    bool _coversTried, _keyArtTried;

    bool SimpleHome => _ui.HomeBackground == HomeBackground.Simple;

    /// <summary>After Home is made, before it is added: Simple or the scene, the quiet-frames watch and the first fetch.</summary>
    void SetUpHomeArt()
    {
        _home.Simple = SimpleHome;
        AddChild(new QuietFrames { Root = this });
        ImportGameArt();
    }

    void ApplyHomeBackground()
    {
        _backdrop.SetSimple(SimpleHome);
        _home.SetSimple(SimpleHome);
        ImportGameArt();
    }

    /// <summary>Fetches the covers, and the key art when Simple is on, that are not in the themes folders yet.</summary>
    void ImportGameArt()
    {
        if (_artImport is { IsCompleted: false } || AutomatedRun && System.Environment.GetEnvironmentVariable("DSC_GAME_ART") != "1") return;
        bool covers = !_coversTried, keyArt = SimpleHome && !_keyArtTried;
        if (!covers && !keyArt) return;
        _coversTried = true;
        _keyArtTried |= keyArt;
        bool Wanted(GameArtSource s) => s.FileName == "keyart.jpg" ? keyArt : covers;
        if (GameArtImporter.Sources.Where(Wanted).All(GameArtImporter.Has)) return;
        var importer = new GameArtImporter { Log = line => GD.Print($"Game art: {line}") };
        _artImport = Task.Run(async () =>
        {
            var results = await importer.ImportMissingAsync(Wanted);
            if (results.Any(r => r.State == GameArtState.Downloaded))
                Callable.From(() =>
                {
                    if (!IsInstanceValid(this)) return;
                    _backdrop.Refresh();
                    _home.RefreshCover();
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
