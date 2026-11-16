using System.Text;

namespace DSCollection.Core.Overlay;

/// <summary>The [overlay] section of dscboot.ini. The launcher turns the overlay on only for games it started.</summary>
public sealed record OverlaySettings
{
    /// <summary>Off unless asked for: dscboot.dll hooks nothing of D3D11 while this is 0.</summary>
    public bool Enabled { get; init; }

    /// <summary>Show the small Collection card while seated at a bonfire.</summary>
    public bool Toast { get; init; } = true;

    /// <summary>
    /// F1 to F12, or a key name keyboard mode understands. On a pad the launcher opens from the game's own start menu
    /// ("Open launcher", L3; dscboot's [launcher_entry], native/AutoBoot/src/launcher_entry.h).
    /// </summary>
    public string Hotkey { get; init; } = "F1";

    /// <summary>
    /// Animation ids that mean seated at a bonfire, e.g. "68000-68999". Not confirmed on the real
    /// game yet: dscboot.log lists every animation id, so one rest gives the real values.
    /// </summary>
    public string RestAnimations { get; init; } = "68000-68999";

    public bool LogAnimations { get; init; } = true;

    /// <summary>The launcher's Assets\Fonts (EB Garamond, Cinzel), so the overlay matches it; null = Segoe UI.</summary>
    public string? FontDirectory { get; init; }

    /// <summary>
    /// A Collection (Cross Mode) boot of the shared character: the game's own Travel menu gets DS1 / DS2 / DS3 pages for
    /// the other games' bonfires (native/AutoBoot/src/travel_tabs_model.h). Classic boots leave it off.
    /// </summary>
    public bool CrossMode { get; init; }

    /// <summary>The shared character's place on the load screen, 0-based (DS3 slot 0 = 0, DSR/DS2 slot 1 = 0); null = not known.</summary>
    public int? SharedSlot { get; init; }

    /// <summary>
    /// The launcher's cache of the games' own menu looks (dsr\, ds2\, ds3\ with style.json), for the travel pages; null
    /// = none, dscboot draws them plain.
    /// </summary>
    public string? MenuStyleDirectory { get; init; }

    /// <summary>
    /// The launcher's bonfire pictures (data\bonfire-art\&lt;game&gt;\&lt;bonfire&gt;.jpg): DS2's travel menu shows another game's
    /// areas and bonfires with them, as it shows its own. Null: tiles without pictures.
    /// </summary>
    public string? BonfireArtDirectory { get; init; }

    public string ToIniSection()
    {
        var sb = new StringBuilder("[overlay]\r\n");
        Line(sb, "enabled", Enabled ? "1" : "0");
        Line(sb, "toast", Toast ? "1" : "0");
        Line(sb, "hotkey", Hotkey);
        Line(sb, "rest_anims", RestAnimations);
        Line(sb, "log_anims", LogAnimations ? "1" : "0");
        if (FontDirectory is not null) Line(sb, "font_dir", FontDirectory);
        if (CrossMode)
        {
            Line(sb, "cross_mode", "1");
            if (SharedSlot is int slot) Line(sb, "shared_slot", slot.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        // Each game's menu look is for every play mode: the search and Codex prompts are drawn in it (native_ui.h).
        if (MenuStyleDirectory is not null) Line(sb, "menu_style_dir", MenuStyleDirectory);
        if (BonfireArtDirectory is not null) Line(sb, "bonfire_art_dir", BonfireArtDirectory);
        // DSC_OVERLAY_PIPE (tests beside another launcher): the game talks to this process's pipe.
        if (OverlayProtocol.ActivePipeName != OverlayProtocol.PipeName) Line(sb, "pipe", @"\\.\pipe\" + OverlayProtocol.ActivePipeName);
        return sb.ToString();
    }

    private static void Line(StringBuilder sb, string key, string value)
    {
        if (value.IndexOfAny(['\r', '\n']) >= 0)
            throw new ArgumentException($"Value for {key} cannot contain line breaks.");
        sb.Append(key).Append(" = ").Append(value).Append("\r\n");
    }
}
