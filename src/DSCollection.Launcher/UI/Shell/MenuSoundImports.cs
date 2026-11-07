using DSCollection.Launcher.Model.Themes;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The menu-sound import as the shell runs it: one background run at a time (at startup and from Settings > Worlds), its
/// last status, and <see cref="Changed"/> on the main thread whenever the status moves.
/// </summary>
public sealed class MenuSoundImports(MenuSoundImporter importer)
{
    Task? _running;

    /// <summary>The status changed (raised on the main thread).</summary>
    public event Action<MenuSoundResult>? Changed;

    public bool Running => _running is { IsCompleted: false };

    public MenuSoundResult? Last { get; private set; }

    /// <summary>Imports the menu sounds that have no file yet; nothing when a run is going or every sound has one.</summary>
    public void Start()
    {
        if (Running || MenuSoundImporter.Missing(MenuSoundImporter.CommonFolder).Count == 0) return;
        Post(new(MenuSoundState.Importing, "importing", []));
        _running = Task.Run(() =>
        {
            try { Post(importer.Import()); }
            catch (Exception ex) { Post(new(MenuSoundState.Failed, ex.Message, [])); }
        });
    }

    void Post(MenuSoundResult r) => Callable.From(() =>
    {
        Last = r;
        Changed?.Invoke(r);
    }).CallDeferred();

    /// <summary>
    /// The line Settings shows: each sound's file with its size (and whether it is DS3's or the built-in chime), or why
    /// there is none.
    /// </summary>
    public static string Describe(MenuSoundResult? r, string commonFolder)
    {
        var parts = MenuSoundImporter.Sources.Select(s =>
            MenuSoundImporter.Existing(commonFolder, s.Name) is { } f
                ? $"{Path.GetFileName(f)} {Math.Max(1, new FileInfo(f).Length / 1024)} KB"
                : $"{s.Name} built-in").ToList();
        string why = r?.State switch
        {
            MenuSoundState.Importing => "importing…",
            MenuSoundState.Imported => "from your DS3",
            MenuSoundState.NotInstalled => "DS3 not found",
            MenuSoundState.NoSource => "DS3's menu sounds not found",
            MenuSoundState.NoTool => "vgmstream missing",
            MenuSoundState.Failed => "import failed",
            _ => "",
        };
        return $"Menu sounds{(why.Length > 0 ? $" ({why})" : "")}:  {string.Join("  ·  ", parts)}";
    }
}
