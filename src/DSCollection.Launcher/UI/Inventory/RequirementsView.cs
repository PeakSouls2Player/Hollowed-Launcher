using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.Model.Items;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Inventory;

/// <summary>
/// The detail cards' SCALING · REQUIRES block (Equipment and Inventory): per stat the scaling letter, the requirement,
/// and YOU, the character's own value in the item's game. A shortfall turns its requirement, its YOU value and its
/// stat letters red, and a line under it says what is missing ("Needs 3 more STR").
/// </summary>
public static class RequirementsView
{
    static readonly Dictionary<string, int>? PreviewStats = DevHooks.Enabled ? ParsePreview(System.Environment.GetEnvironmentVariable("DSC_PREVIEW_STATS")) : null;

    /// <summary>
    /// The character whose stats the X and the YOU row use. DSC_PREVIEW_STATS="STR=6,DEX=8" sets those stats for one run
    /// (screenshots of a shortfall on a save that has none); unset, the character as read.
    /// </summary>
    public static GameCharacter? ForChecks(GameCharacter? character)
    {
        if (PreviewStats == null || character == null) return character;
        return character with { Stats = character.Stats.Select(kv => PreviewStats.TryGetValue(kv.Key, out int v) ? new KeyValuePair<string, int>(kv.Key, v) : kv).ToList() };
    }

    static Dictionary<string, int>? ParsePreview(string? spec)
    {
        if (spec is not { Length: > 0 }) return null;
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in spec.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            if (part.Split('=') is [var k, var v] && int.TryParse(v, out int n)) d[k.Trim()] = n;
        return d.Count > 0 ? d : null;
    }

    /// <summary>Adds the block to <paramref name="into"/>; nothing when the item has no scaling or requirements.</summary>
    public static void Add(VBoxContainer into, Game game, ItemDetails d, GameCharacter? character)
    {
        character = ForChecks(character);
        var check = Requirements.Check(game, d, character);
        if (d.Scaling.Count == 0 && d.Requirements.Count == 0)
        {
            // A spell with no stat requirement can still need more attunement slots than the character has.
            AddSummary(into, check);
            return;
        }
        // DS2 keeps no scaling letters in its params: its block is requirements only. Luck is DS3's alone.
        bool grades = game != Game.Ds2;
        into.AddChild(Ui.Margin(Ui.Label(grades ? "SCALING  ·  REQUIRES" : "REQUIRES", "Caption"), 0, 8, 0, 0));
        var stats = Requirements.Columns(game);
        var grid = new GridContainer { Columns = stats.Count + 1 };
        grid.AddThemeConstantOverride("h_separation", 18);
        grid.AddThemeConstantOverride("v_separation", 0);
        var have = character?.Stats.ToDictionary(kv => kv.Key.ToUpperInvariant(), kv => kv.Value) ?? [];

        Label RowName(string text)
        {
            var l = Ui.Label(text, "Caption");
            l.CustomMinimumSize = new Vector2(44, 0);
            return l;
        }
        bool Short(string stat) => check.Row(stat) is { Met: false };

        grid.AddChild(RowName(""));
        foreach (var stat in stats)
        {
            var l = Ui.Label(stat, "Caption", HorizontalAlignment.Center);
            if (Short(stat)) l.AddThemeColorOverride("font_color", LauncherTheme.Danger);
            grid.AddChild(l);
        }
        if (grades)
        {
            grid.AddChild(RowName("SCALE"));
            foreach (var stat in stats) grid.AddChild(Ui.Label(d.Scaling.FirstOrDefault(s => s.Stat == stat).Grade ?? "–", "ValueLabel", HorizontalAlignment.Center));
        }
        grid.AddChild(RowName("NEED"));
        foreach (var stat in stats)
        {
            int need = d.Requirements.FirstOrDefault(r => r.Stat == stat).Needed;
            var l = Ui.Label(need > 0 ? need.ToString() : "–", "BodyLabel", HorizontalAlignment.Center);
            if (Short(stat)) l.AddThemeColorOverride("font_color", LauncherTheme.Danger);
            grid.AddChild(l);
        }
        if (character != null)
        {
            grid.AddChild(RowName("YOU"));
            foreach (var stat in stats)
            {
                var l = Ui.Label(have.TryGetValue(stat, out int v) ? v.ToString() : "–", "ValueLabel", HorizontalAlignment.Center);
                if (Short(stat)) l.AddThemeColorOverride("font_color", LauncherTheme.Danger);
                else if (d.Requirements.Any(r => r.Stat == stat)) l.AddThemeColorOverride("font_color", new Color("8fc27a"));
                grid.AddChild(l);
            }
        }
        into.AddChild(grid);
        AddSummary(into, check);
    }

    static void AddSummary(VBoxContainer into, RequirementCheck check)
    {
        if (check.Summary is not { } summary) return;
        var line = Ui.Label(summary, "BodyLabel");
        line.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        line.AddThemeColorOverride("font_color", LauncherTheme.Danger);
        into.AddChild(Ui.Margin(line, 0, 4, 0, 0));
    }
}
