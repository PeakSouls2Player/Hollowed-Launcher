using System.Globalization;
using DSCollection.Core.Model;

namespace DSCollection.Core.Overlay;

/// <summary>A bonfire the character has lit, offered as a travel destination in the in-game overlay.</summary>
/// <param name="Id">DS3 BonfireWarpParam row id, DS2 or DSR bonfire id (the same ids as bonfire boot's WarpBonfire).</param>
/// <param name="Tier">Area tier 1-10 from the balance work, 0 when unknown.</param>
public sealed record OverlayDestination(Game Game, int Id, string Name, string Area, int Tier);

/// <summary>One area on the overlay's map (the launcher's Map page: data/map/world-map.tsv layout, x and y 0-100).</summary>
public sealed record OverlayMapNode(string Area, float X, float Y, int Tier, bool Reached, int Lit, int Felled, bool Here);

/// <summary>One world's map for the overlay: its areas and the roads between them.</summary>
public sealed record OverlayMap(Game Game, IReadOnlyList<OverlayMapNode> Nodes, IReadOnlyList<(string From, string To)> Routes);

/// <summary>The character card the overlay shows. <paramref name="Lines"/> are short summary lines.</summary>
public sealed record OverlayCharacter(string Name, int Level, int Tier, IReadOnlyList<string> Lines);

/// <summary>What the overlay in the game tells the launcher.</summary>
public abstract record OverlayEvent
{
    /// <summary>The overlay connected. <paramref name="Calls"/> lists what this game build supports, e.g. "travel", "quit".</summary>
    public sealed record Hello(Game Game, int ProcessId, IReadOnlySet<string> Calls) : OverlayEvent;
    public sealed record Rest(bool Resting, int Animation) : OverlayEvent;
    public sealed record PanelChanged(bool Open) : OverlayEvent;
    /// <summary>
    /// F1 in launcher mode: show the launcher over the game. The rect is the game window's in screen pixels and
    /// <paramref name="GameWindow"/> its HWND. The DLL has already let the launcher take the foreground and blocked the game's input.
    /// </summary>
    public sealed record LauncherOverlayRequested(int X, int Y, int Width, int Height, long GameWindow) : OverlayEvent;
    public sealed record TravelRequested(Game Game, int BonfireId) : OverlayEvent;
    public sealed record OpenLauncher : OverlayEvent;
    /// <summary>Raise the launcher on its Codex page; <paramref name="Query"/> (may be empty) is searched there.</summary>
    public sealed record OpenCodex(string Query) : OverlayEvent;
    /// <summary>The game reached its title screen after a quit request: it has saved.</summary>
    public sealed record AtTitle : OverlayEvent;
    public sealed record QuitFailed : OverlayEvent;
    /// <summary>
    /// The player quit to the title screen from the game's own menu (Quit Game), not on a trip the launcher asked for: the
    /// game has saved, and the launcher closes it so the player is back at the bonfire (dscboot title_exit_model.h).
    /// </summary>
    public sealed record LeftToTitle : OverlayEvent;
    /// <summary>
    /// Where the player is, read from game memory: the last rested bonfire (the save's id: entity id + 1000) and the
    /// map or play region id. Either is -1 when the overlay does not know it.
    /// </summary>
    public sealed record Where(Game Game, int LastBonfire, int MapId) : OverlayEvent;
    /// <summary>
    /// "equip" &lt;game&gt; &lt;ids&gt;: what the player has equipped right now, read from the game's memory and sent on every
    /// change (dscboot equip_live.h). Ids are the game's raw equip ids in its save's own slot order (DSR 20, DS3 22,
    /// DS2 20: L1 R1 L2 R2 L3 R3, head chest arms legs, 2 ammo, 4 unknown, rings 1-4); <see cref="Saves.LiveEquipment"/> reads them.
    /// </summary>
    public sealed record Equipped(Game Game, IReadOnlyList<uint> Ids) : OverlayEvent;
    /// <summary>
    /// "inv_begin" &lt;game&gt; &lt;seq&gt; &lt;count&gt; &lt;box known 0/1&gt;: the running game's inventory follows in "inv" lines of the
    /// same seq, closed by "inv_end" (dscboot inv_live.h). <see cref="LiveInventoryAssembler"/> puts them together into
    /// <see cref="Inventory"/>.
    /// </summary>
    public sealed record InventoryBegin(Game Game, int Seq, int Count, bool BoxKnown) : OverlayEvent;
    /// <summary>"inv" &lt;game&gt; &lt;seq&gt; &lt;records&gt;: up to ~200 records "list:type:id:qty:extra" (list h held, b box; type hex).</summary>
    public sealed record InventoryPart(Game Game, int Seq, IReadOnlyList<Saves.LiveItem> Items) : OverlayEvent;
    public sealed record InventoryEnd(Game Game, int Seq) : OverlayEvent;
    /// <summary>
    /// What the player carries in the running game right now, whole (held and, when <paramref name="BoxKnown"/>, the
    /// game's own box), sent on every change. <see cref="Saves.LiveInventory"/> reads it with the save readers' rules.
    /// </summary>
    public sealed record Inventory(Game Game, IReadOnlyList<Saves.LiveItem> Items, bool BoxKnown) : OverlayEvent;
    /// <summary>"inv_apply" &lt;seq&gt; ok | fail &lt;why&gt;: the game's answer to <see cref="OverlayProtocol.BoxMove"/>.</summary>
    public sealed record InventoryApplied(int Seq, bool Ok, string Why) : OverlayEvent;
    /// <summary>
    /// Self-test only (dscboot [selftest] launcher_entry = 1): press <paramref name="Value"/> in the launcher as the player
    /// would. Kind "key" (a Godot key name: Escape, F1), "pad" (B, Back) or "action" (back_to_game). The launcher acts on it
    /// only with DSC_SELFTEST=1.
    /// </summary>
    public sealed record SelfTestInput(string Kind, string Value) : OverlayEvent;
}

/// <summary>
/// The overlay link's wire format: one message per line, fields separated by tabs, UTF-8.
/// Kept in step with native/AutoBoot/src/overlay.cpp and pipe.cpp; see docs/research/overlay.md.
/// </summary>
public static class OverlayProtocol
{
    public const string PipeName = "DSCollection.Overlay";

    /// <summary>
    /// The pipe this process serves and writes into dscboot.ini: <see cref="PipeName"/>, or DSC_OVERLAY_PIPE when set, so a
    /// test launcher and its test game can run beside another launcher that holds the usual (single-instance) pipe.
    /// </summary>
    public static string ActivePipeName =>
        Environment.GetEnvironmentVariable("DSC_OVERLAY_PIPE") is { Length: > 0 } name ? name : PipeName;

    public static string GameId(Game game) => game switch { Game.Dsr => "dsr", Game.Ds2 => "ds2", _ => "ds3" };

    public static Game? ParseGame(string id) => id switch
    {
        "dsr" => Game.Dsr,
        "ds2" => Game.Ds2,
        "ds3" => Game.Ds3,
        _ => null,
    };

    static List<uint>? ParseIds(string field)
    {
        var ids = new List<uint>();
        foreach (var part in field.Split(',', StringSplitOptions.TrimEntries))
        {
            if (!uint.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)) return null;
            ids.Add(id);
        }
        return ids;
    }

    static bool TryInt(string s, out int v) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v);

    /// <summary>"h:4:292:3:0,b:0:200000:1:0" (dscboot inv_live_model.h Record); null when any record is malformed.</summary>
    public static List<Saves.LiveItem>? ParseLiveItems(string field)
    {
        var items = new List<Saves.LiveItem>();
        if (field.Trim().Length == 0) return items;
        foreach (var rec in field.Split(','))
        {
            var p = rec.Trim().Split(':');
            if (p.Length != 5 || p[0] is not ("h" or "b")) return null;
            if (!int.TryParse(p[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var type) || type is < 0 or > 15) return null;
            if (!uint.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ||
                !uint.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var qty) ||
                !uint.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var extra)) return null;
            items.Add(new Saves.LiveItem(p[0] == "b", type, unchecked((int)id), (int)Math.Min(qty, int.MaxValue), (int)Math.Min(extra, int.MaxValue)));
        }
        return items;
    }

    /// <summary>Parses one line from the overlay; null for anything unknown or malformed.</summary>
    public static OverlayEvent? Parse(string line)
    {
        var f = line.TrimEnd('\r').Split('\t');
        string At(int i) => i < f.Length ? f[i] : "";
        int Int(int i) => int.TryParse(At(i), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
        switch (f[0])
        {
            case "hello" when ParseGame(At(1)) is { } game:
                var calls = At(3).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
                return new OverlayEvent.Hello(game, Int(2), calls);
            case "rest":
                return new OverlayEvent.Rest(At(1) == "1", f.Length > 2 ? Int(2) : -1);
            case "overlay" when At(1) == "open" && At(2) == "launcher":
                return new OverlayEvent.LauncherOverlayRequested(Int(3), Int(4), Int(5), Int(6),
                    long.TryParse(At(7), NumberStyles.Integer, CultureInfo.InvariantCulture, out var hwnd) ? hwnd : 0);
            case "overlay":
                return new OverlayEvent.PanelChanged(At(1) == "open");
            // 0 is a real bonfire (DS3's Firelink Shrine is BonfireWarpParam row 0); only a missing or negative id is refused.
            case "travel" when ParseGame(At(1)) is { } target
                               && int.TryParse(At(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bonfire) && bonfire >= 0:
                return new OverlayEvent.TravelRequested(target, bonfire);
            case "equip" when ParseGame(At(1)) is { } equipGame && ParseIds(At(2)) is { Count: > 0 } ids:
                return new OverlayEvent.Equipped(equipGame, ids);
            case "inv_begin" when ParseGame(At(1)) is { } g1 && TryInt(At(2), out var s1) && TryInt(At(3), out var n1) && n1 >= 0:
                return new OverlayEvent.InventoryBegin(g1, s1, n1, At(4) == "1");
            case "inv" when ParseGame(At(1)) is { } g2 && TryInt(At(2), out var s2) && ParseLiveItems(At(3)) is { } items:
                return new OverlayEvent.InventoryPart(g2, s2, items);
            case "inv_end" when ParseGame(At(1)) is { } g3 && TryInt(At(2), out var s3):
                return new OverlayEvent.InventoryEnd(g3, s3);
            case "inv_apply" when TryInt(At(1), out var s4) && At(2) is "ok" or "fail":
                return new OverlayEvent.InventoryApplied(s4, At(2) == "ok", At(3).Trim());
            case "open_launcher":
                return new OverlayEvent.OpenLauncher();
            case "open_codex":
                return new OverlayEvent.OpenCodex(At(1).Trim());
            case "at_title":
                return new OverlayEvent.AtTitle();
            case "quit_failed":
                return new OverlayEvent.QuitFailed();
            case "left_to_title":
                return new OverlayEvent.LeftToTitle();
            case "selftest" when At(1).Length > 0 && At(2).Trim().Length > 0:
                return new OverlayEvent.SelfTestInput(At(1), At(2).Trim());
            case "where" when ParseGame(At(1)) is { } where:
                return new OverlayEvent.Where(where, int.TryParse(At(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) ? b : -1,
                    int.TryParse(At(3), NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ? m : -1);
            default:
                return null;
        }
    }

    public static string Line(params object[] fields) =>
        string.Join('\t', fields.Select(f => Clean(Convert.ToString(f, CultureInfo.InvariantCulture) ?? ""))) + "\n";

    /// <summary>Destinations go as one batch, so the overlay never shows a half-sent list.</summary>
    public static string Destinations(IEnumerable<OverlayDestination> destinations)
    {
        var lines = new System.Text.StringBuilder(Line("dest_begin"));
        foreach (var d in destinations)
            lines.Append(Line("dest", GameId(d.Game), d.Id, d.Name, d.Area, d.Tier));
        return lines.Append(Line("dest_end")).ToString();
    }

    /// <summary>
    /// The map as one batch (the overlay swaps its map only on map_end): map_begin, one mapnode per area (game, area, x,
    /// y, tier, reached, lit bonfires, lords felled, here), one maproute per road (game, area, area), map_end.
    /// </summary>
    public static string Map(OverlayMap map)
    {
        string g = GameId(map.Game);
        var lines = new System.Text.StringBuilder(Line("map_begin", g));
        foreach (var n in map.Nodes)
            lines.Append(Line("mapnode", g, n.Area, n.X.ToString("0.#", CultureInfo.InvariantCulture), n.Y.ToString("0.#", CultureInfo.InvariantCulture),
                n.Tier, n.Reached ? 1 : 0, n.Lit, n.Felled, n.Here ? 1 : 0));
        foreach (var (from, to) in map.Routes)
            lines.Append(Line("maproute", g, from, to));
        return lines.Append(Line("map_end", g)).ToString();
    }

    public static string Character(OverlayCharacter c) =>
        Line([.. new object[] { "character", c.Name, c.Level, c.Tier }, .. c.Lines]);

    public static string Quitout() => Line("quitout");

    /// <summary>A launcher equipment change for the running game: equip_set (put the item on in equip slot `slot`) or
    /// equip_clear (take off what the slot holds), then game, seq, slot, the record type nibble (hex) and the raw id
    /// (dscboot inv_apply.h). Answered with "inv_apply" like a box move.</summary>
    public static string EquipChange(bool put, Game game, int seq, int slot, int type, int id) =>
        Line(put ? "equip_set" : "equip_clear", GameId(game), seq, slot, type.ToString("x", CultureInfo.InvariantCulture), id);

    /// <summary>
    /// A launcher box move for the running game to apply (dscboot inv_apply.h): box_put (bag to the game's own box) or
    /// box_take, then game, seq, the record type nibble (hex), the raw id and the quantity, as inv_live's records.
    /// </summary>
    public static string BoxMove(bool put, Game game, int seq, int type, int id, int qty) =>
        Line(put ? "box_put" : "box_take", GameId(game), seq, type.ToString("x", CultureInfo.InvariantCulture), id, qty);

    /// <summary>
    /// The launcher's answer to hello: its pid and what it can do. "overlay" turns on launcher mode (F1 asks the launcher
    /// to come up over the game instead of drawing the built-in panel).
    /// </summary>
    public static string Launcher(int pid, params string[] caps) => Line("launcher", pid, string.Join(",", caps));

    /// <summary>"Back to game" from the launcher overlay. Call AllowSetForegroundWindow(game pid) first; the DLL answers overlay closed.</summary>
    public static string OverlayClose() => Line("overlay_close");

    /// <summary>Photo mode on or off in the game (native/AutoBoot/src/photo.h). Sent before <see cref="OverlayClose"/>: the
    /// game waits for the launcher to go before it starts.</summary>
    public static string Photo(bool on) => Line("photo", on ? "on" : "off");

    /// <summary>A short line on the overlay's toast. While a cross-game trip waits, a toast also cancels it in the overlay.</summary>
    public static string Toast(string text) => Line("toast", text);

    /// <summary>Tabs and line breaks cannot travel inside a field; they become spaces.</summary>
    public static string Clean(string field) => field.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
}
