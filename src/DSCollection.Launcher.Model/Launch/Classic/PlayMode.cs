namespace DSCollection.Launcher.Model.Launch.Classic;

/// <summary>
/// How a game is launched.
/// <list type="bullet">
/// <item><see cref="Collection"/>: the one shared character, written into the game's save before launch and read back
/// after it (save sync), with the Collection's mods, the skip-title boot DLL and the Multiplayer tab's online modes.</item>
/// <item><see cref="Classic"/>: the game played normally. Its own characters, untouched game files, started through Steam
/// with nothing injected. <see cref="ProfileSwitch"/> puts the Classic side's save and game files in place for the
/// launch and the Collection's back after the game exits, so the two never share a file.</item>
/// </list>
/// </summary>
public enum PlayMode
{
    Collection,
    Classic,
}
