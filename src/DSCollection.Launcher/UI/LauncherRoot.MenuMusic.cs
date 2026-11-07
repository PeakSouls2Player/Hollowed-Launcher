using DSCollection.Launcher.Model.Themes;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// Each world's Home music from the player's own games: after the title is up, every world without a music file gets
/// its game's menu theme decoded in the background (<see cref="MenuMusicImporter"/>); a track that lands for the world
/// on screen fades in at once. Settings > Worlds runs the same import again and shows each world's status. DS3's menu
/// sounds come in alongside (<see cref="MenuSoundImporter"/>).
/// </summary>
public partial class LauncherRoot
{
    MenuMusicImports _menuMusic = null!;

    /// <summary>Called from _Ready before the Settings page is made (it shows the statuses); the run starts deferred.</summary>
    void SetUpMenuMusic()
    {
        _menuMusic = new MenuMusicImports(new MenuMusicImporter(_settings) { Log = line => GD.Print($"Menu music: {line}") });
        _menuMusic.Changed += r =>
        {
            if (r.State != MenuMusicState.Imported || !IsInstanceValid(_audio)) return;
            _audio.MusicArrived(r.Game);
            // Test runs: what the music bus plays once the fade-in is done.
            if (DevHooks.Enabled)
                GetTree().CreateTimer(4).Timeout += () =>
                    GD.Print($"Menu music: {r.Game} arrived, world {_world}, music level={_audio.MusicLevel:0.000} peak={_audio.MusicPeakDb:0.0} dB");
        };
        PerfProbe.Deferred("LauncherRoot.MenuMusic:30", _menuMusic.Start).CallDeferred();

        // DS3's own menu sounds (cursor, decide, cancel, press start) the same way; they replace the chimes once they land.
        _menuSounds = new MenuSoundImports(new MenuSoundImporter(_settings) { Log = line => GD.Print($"Menu sounds: {line}") });
        _menuSounds.Changed += r =>
        {
            if (r.State == MenuSoundState.Imported && IsInstanceValid(_audio)) _audio.LoadSounds();
        };
        PerfProbe.Deferred("LauncherRoot.MenuMusic:38", _menuSounds.Start).CallDeferred();
    }

    MenuSoundImports _menuSounds = null!;
}
