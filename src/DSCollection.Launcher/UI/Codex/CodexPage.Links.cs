using DSCollection.Core.Difficulty;
using DSCollection.Core.Maps;
using DSCollection.Core.Model;
using DSCollection.Core.Wiki;
using DSCollection.Launcher.Model;
using Godot;

namespace DSCollection.Launcher.UI.Codex;

/// <summary>
/// Jumps from inside a game (the overlay's "View in Codex" plates, <see cref="CodexLink"/>): the highlighted inventory
/// item, the NPC being talked to, or the rested-at bonfire's area opens on its own wiki page. A plain query is a search.
/// </summary>
public partial class CodexPage
{
    TierTable? _tiers;

    void OpenQuery(string query)
    {
        if (CodexLink.Parse(query) is not { } link)
        {
            _wiki.Search(query);
            return;
        }
        string? title = Title(link);
        GD.Print($"Codex: link {query} -> {title ?? "(nothing)"}");
        if (title == null) return;
        // The link's own game: an item, NPC or place of that game, whichever world the filter shows.
        if (_data?.Wiki.Find(title, link.Game) != null) _wiki.OpenTitle(title, link.Game);
        else _wiki.Search(title);
    }

    string? Title(CodexLink link)
    {
        switch (link)
        {
            case CodexLink.Item item:
                return _data is { } d ? CodexLink.FindItem(d.GameText, item)?.Name : null;
            case CodexLink.Npc npc:
                return npc.Name;
            case CodexLink.Area area:
                try
                {
                    _tiers ??= TierTable.Load();
                    var atlas = MapAtlas.Load(Path.Combine(LauncherSettings.DefaultDirectory, "maps", area.Game.ToString().ToLowerInvariant()));
                    return CodexLink.AreaName(atlas, _tiers, area);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
                {
                    GD.PushWarning($"Codex: area link {area.MapId}: {e.Message}");
                    return null;
                }
            default:
                return null;
        }
    }
}
