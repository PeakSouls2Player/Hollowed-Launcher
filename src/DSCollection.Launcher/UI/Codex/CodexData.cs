using DSCollection.Core.Lore;
using DSCollection.Core.Model;
using DSCollection.Core.Wiki;
using DSCollection.Launcher.Model;
using GameTextReader = DSCollection.Core.Lore.GameText;

namespace DSCollection.Launcher.UI.Codex;

/// <summary>
/// What the Codex reads, loaded off the main thread: the imported wikis, the games' own item texts and the NPC list.
/// The game texts come from the player's installs or unpacked data at run time; nothing of them ships.
/// </summary>
public sealed class CodexData
{
    public WikiLibrary Wiki { get; private set; } = new([]);
    ItemSources? _sources;
    /// <summary>"Where to get it" for items, over <see cref="Wiki"/> (made on first use, remade after a wiki reload).</summary>
    public ItemSources Sources => _sources ??= new ItemSources(Wiki);
    public IReadOnlyList<LoreEntry> GameText { get; private set; } = [];
    public NpcQuests Npcs { get; private set; } = new([], NpcQuests.DefaultProgressPath);
    public List<string> Problems { get; } = [];

    static Task<CodexData>? _shared;

    /// <summary>
    /// The one copy every page reads (the Codex, Inventory's "Where to get it"), loaded once in the background. A
    /// failed load is tried again on the next call.
    /// </summary>
    public static Task<CodexData> Shared(LauncherSettings settings)
    {
        var task = _shared;
        if (task == null || task.IsFaulted || task.IsCanceled) _shared = task = Task.Run(() => Load(settings));
        return task;
    }

    /// <summary>The shared copy when it has finished loading (pages without settings at hand, e.g. Character &gt; Planner), else null.</summary>
    public static CodexData? Ready => _shared is { IsCompletedSuccessfully: true } t ? t.Result : null;

    public static CodexData Load(LauncherSettings settings)
    {
        var data = new CodexData();
        try
        {
            if (WikiStore.AdoptPackagedCopies() is { Count: > 0 } adopted)
                Godot.GD.Print($"Codex: copied the wiki downloaded from the Claude app ({string.Join(", ", adopted)})");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { data.Problems.Add($"Wiki copy: {ex.Message}"); }
        data.ReloadWiki();
        var text = new List<LoreEntry>();
        void Read(string what, string? path, Func<string, List<LoreEntry>> reader)
        {
            if (path == null)
            {
                data.Problems.Add($"{what}: text files not found.");
                return;
            }
            try { text.AddRange(reader(path)); }
            catch (Exception ex) { data.Problems.Add($"{what}: {ex.Message}"); }
        }
        Read("DARK SOULS REMASTERED", DsrText(settings), GameTextReader.ReadDsr);
        // An unpacked copy when there is one, else the player's own packed install (a Steam install is packed).
        if (Ds2Text(settings) is { } ds2Dir) Read("DARK SOULS II", ds2Dir, GameTextReader.ReadDs2);
        else Read("DARK SOULS II", Ds2Archive(settings), GameTextReader.ReadDs2Install);
        Read("DARK SOULS III", Ds3Text(settings), GameTextReader.ReadDs3);
        data.GameText = text;
        data.Npcs = NpcQuests.Load();
        return data;
    }

    public void ReloadWiki()
    {
        Wiki = WikiLibrary.Load();
        _sources = null;
    }

    /// <summary>DSR keeps its texts loose in the install: msg\ENGLISH\item.msgbnd.dcx.</summary>
    static string? DsrText(LauncherSettings s) =>
        First(Path.Combine(s.InstallDirOf(Game.Dsr), "msg", "ENGLISH", "item.msgbnd.dcx"));

    /// <summary>DS2's install packs its texts; an unpacked copy (UXM, Bonfire Collection, Echoes of Lordran) has menu\text\english.</summary>
    static string? Ds2Text(LauncherSettings s)
    {
        string[] dirs =
        [
            Path.Combine(s.InstallDirOf(Game.Ds2), "Game", "menu", "text", "english"),
            @"C:\Modding\BonfireCollection\data\ds2\menu\text\english",
            @"C:\Modding\EchoesOfLordran\workspace\data\ds2\menu\text\english",
        ];
        return dirs.FirstOrDefault(d => File.Exists(Path.Combine(d, "itemname.fmg")));
    }

    /// <summary>DS2's Game folder when it holds the packed GameDataEbl.</summary>
    static string? Ds2Archive(LauncherSettings s) =>
        Path.Combine(s.InstallDirOf(Game.Ds2), "Game") is var game && File.Exists(Path.Combine(game, "GameDataEbl.bhd")) ? game : null;

    /// <summary>DS3: the unpacked data the inventory already uses (msg\engus\item_dlc2.msgbnd.dcx).</summary>
    static string? Ds3Text(LauncherSettings s) =>
        First(s.ResolveDs3DataDirs().Concat(LauncherSettings.DefaultDs3DataDirs)
            .Select(d => Path.Combine(d, "msg", "engus", "item_dlc2.msgbnd.dcx")).ToArray());

    static string? First(params string[] files) => files.FirstOrDefault(File.Exists);
}
