using System.Globalization;
using System.Text;
using DSCollection.Core.Model;
using DSCollection.Core.Overlay;

namespace DSCollection.Core.Launch;

/// <summary>What dscboot.dll's in-game server block refuses (dscboot.ini [serverblock] mode).</summary>
public enum ServerBlockMode
{
    /// <summary>Every name but localhost, every address but loopback: nothing leaves the game.</summary>
    All,
    /// <summary>Only FromSoftware's names (Seamless Co-op, the private server).</summary>
    FromSoftware,
}

/// <summary>How dscboot.dll drives the start of a game. Written to dscboot.ini before each launch.</summary>
public sealed record AutoBootSettings
{
    /// <summary>
    /// Remove the publisher and engine logos (DS3 only; DSR and DS2 press through them). This patches game code,
    /// so it only happens when <see cref="OfflineConfirmed"/> is also set.
    /// </summary>
    public bool SkipLogos { get; init; } = true;

    /// <summary>
    /// The caller has checked that this run cannot reach FromSoftware's servers: Steam is in offline mode, or the
    /// game starts through Seamless Co-op or the private server. Without it the DLL never patches code (input only).
    /// </summary>
    public bool OfflineConfirmed { get; init; }

    /// <summary>
    /// Skip-title boot on (default). Off: the DLL still goes in for the server block, but presses, hides and patches nothing.
    /// </summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// What the in-game server block ([serverblock], native/AutoBoot/src/serverblock.h) refuses: <see cref="ServerBlockMode.All"/>
    /// (default: nothing leaves the game) or <see cref="ServerBlockMode.FromSoftware"/> (Seamless Co-op and the private server,
    /// which carry their own traffic: only FromSoftware's names).
    /// </summary>
    public ServerBlockMode ServerBlock { get; init; } = ServerBlockMode.All;

    /// <summary>
    /// The game may only run with the server block proven in place (default). <see cref="GameBooter"/> closes the game when the
    /// DLL cannot go in or its <c>DscServerBlock</c> does not confirm, and the DLL closes it itself when its block fails.
    /// </summary>
    public bool RequireServerBlock { get; init; } = true;

    /// <summary>The logo patch is applied only for a run confirmed offline.</summary>
    public bool PatchLogos => SkipLogos && OfflineConfirmed;

    /// <summary>Press through the title screen and "Continue" until the character is in the world.</summary>
    public bool Autoload { get; init; } = true;

    /// <summary>
    /// Keep the game's window out of sight while the boot presses through the logos, title and menus, so the player
    /// only sees the launcher's own loading screen: "cloak" (DWM cloaking, default), "alpha" (fully transparent) or
    /// "off". Neither works in exclusive fullscreen.
    /// </summary>
    public string Hide { get; init; } = "cloak";

    /// <summary>Mute the game's audio for the same time.</summary>
    public bool Mute { get; init; } = true;

    /// <summary>"auto" (a fake pad when the game has XInput loaded, else keys), "xinput" or "keyboard".</summary>
    public string Input { get; init; } = "auto";

    /// <summary>XInput buttons pressed in turn: A, B, X, Y, START, BACK, UP, DOWN, LEFT, RIGHT, LB, RB, LS, RS.</summary>
    public IReadOnlyList<string> Buttons { get; init; } = ["A"];

    /// <summary>
    /// Keys pressed in turn: a letter or digit, RETURN, SPACE, arrows, TAB. With Input "auto" a key goes with every pad
    /// press (DS3 1.15.2 ignored the fake pad alone), and only while the game has focus.
    /// </summary>
    public IReadOnlyList<string> Keys { get; init; } = ["RETURN", "E"];

    public int IntervalMs { get; init; } = 450;
    public int HoldMs { get; init; } = 90;
    public int StartDelayMs { get; init; }
    public int TimeoutMs { get; init; } = 120_000;

    /// <summary>
    /// How long the character must have existed (with the loading flag down) before the boot counts as done and the game
    /// is shown. The DLL's own default is 1500.
    /// </summary>
    public int SettleMs { get; init; } = 1500;

    /// <summary>
    /// DS3 casts per spell ([casts] section): dscboot.dll turns the FP bar into the selected spell's casts, from the
    /// dscboot-casts.tsv GearPort's ds3-spells writes (shipped next to the DLL). Spell standard: /mnt/project-files/spells.
    /// </summary>
    public bool Ds3Casts { get; init; }

    /// <summary>
    /// DSR attune page ([attune] section): resting at a bonfire, F1 (or the pad's View) opens the overlay's panel with an
    /// ATTUNE tab that attunes any held spell, GearPort's ports included (native/AutoBoot/src/attune_page.h); elsewhere F1
    /// still opens the launcher. Names come from the dscboot-spells.tsv shipped next to the DLL. Needs the overlay.
    /// </summary>
    public bool DsrAttune { get; init; }

    /// <summary>
    /// Stay hidden this much longer once the character is in the world, before the game is shown. DS3 still has its
    /// loading card up when the player check passes (loading-speed thread, 2026-10-30).
    /// </summary>
    public int RevealDelayMs { get; init; }

    /// <summary>
    /// Bonfire boot: once in the world, and still hidden, warp to this bonfire through the game's own Travel call,
    /// then show the game. DS3: the bonfire's entity id (Firelink Shrine 4002950, see <see cref="BonfireBoot"/>).
    /// DSR and DS2: the bonfire id. Null stays where the save left the character.
    /// </summary>
    public int? WarpBonfire { get; init; }

    /// <summary>The bonfire's lit flag (DS3: its BonfireWarpParam eventflagId). The DLL warps only when it is set.</summary>
    public uint? WarpFlag { get; init; }

    /// <summary>
    /// <see cref="WarpBonfire"/> is a raw spawn entity (arenas): no lit check. DS3 hands it to Lua_Warp as is
    /// instead of the bonfire's entity minus 1000; DSR and DS2 still take a bonfire id.
    /// </summary>
    public bool WarpRaw { get; init; }

    /// <summary>The frame rate cap (its own [fps] section); null or 60 leaves the game's frame rate as shipped.</summary>
    public FpsSettings? Fps { get; init; }

    /// <summary>The in-game performance HUD (its own [perf] section); null leaves it off.</summary>
    public PerfHudSettings? PerfHud { get; init; }

    /// <summary>The in-game overlay (its own [overlay] section); null leaves it off.</summary>
    public OverlaySettings? Overlay { get; init; }

    /// <summary>The in-game minimap's look (its own [minimap] section); null leaves the DLL's defaults.</summary>
    public MinimapSettings? Minimap { get; init; }
    /// <summary>Photo mode (its own [photo] section, native/AutoBoot/src/photo.h); null leaves the DLL's defaults (on, F9).
    /// It needs the overlay thread: <see cref="Overlay"/> on, or the minimap.</summary>
    public DSCollection.Core.Photos.PhotoSettings? Photo { get; init; }

    /// <summary>
    /// "Play inside the launcher" ([embed] section): the launcher adopts the game's window into its own
    /// (<see cref="GameWindowHost"/>), and the DLL keeps the game seeing itself as the foreground app.
    /// </summary>
    public bool Embed { get; init; }

    /// <summary>Extra dscboot.ini text appended after every generated section (<c>dsc boot --ini-extra</c>: a test kit's
    /// [save] redirect or [test] taps). Null or blank adds nothing.</summary>
    public string? ExtraIni { get; init; }

    /// <summary>
    /// Starting values per game. The menu flows are written down from memory of the games and are
    /// not verified yet (docs/research/autoboot.md); the boot log is how they get confirmed.
    /// DS2 shows "Press Start" on its title, so it alternates START and A.
    /// </summary>
    public static AutoBootSettings DefaultFor(Game game) => game switch
    {
        // DS2 stalled on its logos while DWM-cloaked (2026-10-30), so it is hidden by transparency instead.
        Game.Ds2 => new AutoBootSettings { Buttons = ["START", "A"], Keys = ["RETURN"], Hide = "alpha" },
        Game.Ds3 => new AutoBootSettings { Ds3Casts = true, RevealDelayMs = 1500 },
        Game.Dsr => new AutoBootSettings { DsrAttune = true },
        _ => new AutoBootSettings(),
    };

    public string ToIni()
    {
        var sb = new StringBuilder();
        sb.Append("; Written by the DSCollection launcher before each game start. Read by dscboot.dll.\r\n");
        sb.Append("[autoboot]\r\n");
        Line(sb, "enabled", Enabled ? "1" : "0");
        Line(sb, "skip_logos", PatchLogos ? "1" : "0");
        Line(sb, "autoload", Autoload ? "1" : "0");
        Line(sb, "input", Input);
        Line(sb, "buttons", string.Join(",", Buttons));
        Line(sb, "keys", string.Join(",", Keys));
        Line(sb, "interval_ms", IntervalMs);
        Line(sb, "hold_ms", HoldMs);
        Line(sb, "start_delay_ms", StartDelayMs);
        Line(sb, "timeout_ms", TimeoutMs);
        Line(sb, "settle_ms", SettleMs);
        Line(sb, "hide", Hide);
        Line(sb, "mute", Mute ? "1" : "0");
        if (RevealDelayMs > 0) Line(sb, "reveal_delay_ms", RevealDelayMs);
        if (WarpBonfire is int bonfire)
        {
            Line(sb, "warp_bonfire", bonfire);
            if (WarpFlag is uint flag) Line(sb, "warp_flag", flag.ToString(CultureInfo.InvariantCulture));
            if (WarpRaw) Line(sb, "warp_raw", "1");
        }
        sb.Append("[serverblock]\r\n");
        Line(sb, "mode", ServerBlock == ServerBlockMode.FromSoftware ? "fromsoftware" : "all");
        Line(sb, "required", RequireServerBlock ? "1" : "0");
        if (Ds3Casts)
        {
            sb.Append("[casts]\r\n");
            Line(sb, "enabled", "1");
        }
        if (DsrAttune)
        {
            sb.Append("[attune]\r\n");
            Line(sb, "page", "1");
        }
        if (Fps is not null) sb.Append(Fps.ToIniSection());
        if (Overlay is not null) sb.Append(Overlay.ToIniSection());
        if (Minimap is not null) sb.Append(Minimap.ToIniSection());
        if (PerfHud is not null) sb.Append(PerfHud.ToIniSection());
        if (Photo is not null) sb.Append(Photo.ToIniSection());
        if (Embed)
        {
            sb.Append("[embed]\r\n");
            Line(sb, "enabled", "1");
        }
        if (!string.IsNullOrWhiteSpace(ExtraIni))
        {
            string extra = ExtraIni.Replace("\r\n", "\n").Replace("\n", "\r\n");
            sb.Append(extra);
            if (!extra.EndsWith("\r\n", StringComparison.Ordinal)) sb.Append("\r\n");
        }
        return sb.ToString();
    }

    private static void Line(StringBuilder sb, string key, int value) => Line(sb, key, value.ToString(CultureInfo.InvariantCulture));

    private static void Line(StringBuilder sb, string key, string value)
    {
        if (value.IndexOfAny(['\r', '\n']) >= 0)
            throw new ArgumentException($"Value for {key} cannot contain line breaks.");
        sb.Append(key).Append(" = ").Append(value).Append("\r\n");
    }
}
