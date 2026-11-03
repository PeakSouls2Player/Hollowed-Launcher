using System.Runtime.CompilerServices;
using DSCollection.Core.Lore;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Codex;
using DSCollection.Launcher.UI.Inventory;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Codex;

/// <summary>
/// "Drops" on an enemy's Codex page: each item it can drop, with the item's icon and name from the player's own game
/// and its vanilla chance per kill (no item discovery), from <see cref="EnemyDrops"/> (the games' own params). A drop
/// only some of the enemies carry (the ones holding that weapon, or in some areas) says so; one-time drops say so.
/// Pressing a drop opens that item's page.
/// </summary>
static class EnemyDropsView
{
    const int TileWidth = 252;

    /// <summary>Adds the section for <paramref name="title"/> in <paramref name="game"/>; nothing when no drops are known.</summary>
    public static void Add(VBoxContainer target, Game game, string title, IReadOnlyList<LoreEntry> text, Action<string> open)
    {
        var drops = EnemyDrops.For(game, title);
        if (drops.Count == 0) return;
        var names = Names.GetValue(text, Index);
        var style = WorldStyle.For(game);

        var section = Ui.VBox(8);
        var head = Ui.HBox(12);
        var caption = Ui.Label("DROPS", "Caption");
        caption.AddThemeColorOverride("font_color", style.Glow);
        head.AddChild(caption);
        var note = Ui.Label("Chance per kill in an unmodded game, before any item discovery bonus", "DimLabel");
        note.AddThemeFontSizeOverride("font_size", 13);
        head.AddChild(note);
        section.AddChild(Ui.Margin(head, 0, 6, 0, 0));

        var flow = new HFlowContainer();
        flow.AddThemeConstantOverride("h_separation", 10);
        flow.AddThemeConstantOverride("v_separation", 10);
        foreach (var drop in drops) flow.AddChild(Tile(game, drop, names, style, open));
        section.AddChild(flow);
        target.AddChild(section);
    }

    static Control Tile(Game game, EnemyDrop drop, NameIndex names, WorldStyle style, Action<string> open)
    {
        var entry = names.Find(game, drop);
        string name = entry?.Name ?? "Unknown item";
        var category = entry?.Category ?? drop.Category ?? ItemCategory.Goods;

        var tile = new Button
        {
            CustomMinimumSize = new Vector2(TileWidth, 78), FocusMode = Control.FocusModeEnum.All,
            MouseDefaultCursorShape = entry != null ? Control.CursorShape.PointingHand : Control.CursorShape.Arrow,
            ClipContents = true,
        };
        var normal = LauncherTheme.Box(new Color(0, 0, 0, 0.32f), LauncherTheme.Border, 1, 4, 6);
        var hover = LauncherTheme.Box(new Color(style.Glow, 0.08f), new Color(style.Glow, 0.55f), 1, 4, 6);
        tile.AddThemeStyleboxOverride("normal", normal);
        tile.AddThemeStyleboxOverride("hover", hover);
        tile.AddThemeStyleboxOverride("pressed", hover);
        tile.AddThemeStyleboxOverride("focus", LauncherTheme.Box(new Color(0, 0, 0, 0), new Color(style.Glow, 0.9f), 2, 4, 6));
        if (entry != null) tile.Pressed += () => open(name);

        var row = Ui.HBox(10);
        row.MouseFilter = Control.MouseFilterEnum.Ignore;
        row.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        row.OffsetLeft = 8; row.OffsetRight = -8; row.OffsetTop = 6; row.OffsetBottom = -6;

        var frame = new PanelContainer { CustomMinimumSize = new Vector2(56, 56), MouseFilter = Control.MouseFilterEnum.Ignore, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        frame.AddThemeStyleboxOverride("panel", LauncherTheme.Box(new Color(0, 0, 0, 0.45f), LauncherTheme.Border, 1, 3, 3));
        var icon = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            CustomMinimumSize = new Vector2(48, 48), MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        frame.AddChild(icon);
        if (drop.Count > 1)
        {
            var count = Ui.Label($"×{drop.Count}", "Caption");
            count.AddThemeFontSizeOverride("font_size", 12);
            count.AddThemeColorOverride("font_color", LauncherTheme.Bone);
            count.AddThemeConstantOverride("outline_size", 4);
            count.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.9f));
            count.HorizontalAlignment = HorizontalAlignment.Right;
            count.VerticalAlignment = VerticalAlignment.Bottom;
            count.MouseFilter = Control.MouseFilterEnum.Ignore;
            frame.AddChild(count);
        }
        row.AddChild(frame);
        InventoryData.Icon(game, new InventoryItem(category, entry?.Id ?? drop.Item, 1), tex =>
        {
            if (GodotObject.IsInstanceValid(icon)) icon.Texture = tex;
        });

        var text = Ui.VBox(1);
        text.MouseFilter = Control.MouseFilterEnum.Ignore;
        text.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        text.Alignment = BoxContainer.AlignmentMode.Center;
        var label = Ui.Label(name, "ValueLabel");
        label.AddThemeFontOverride("font", LauncherTheme.Serif);
        label.AddThemeFontSizeOverride("font_size", 15);
        label.AddThemeColorOverride("font_color", LauncherTheme.Text);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.MaxLinesVisible = 2;
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        label.MouseFilter = Control.MouseFilterEnum.Ignore;
        text.AddChild(label);

        var line = Ui.HBox(8);
        line.MouseFilter = Control.MouseFilterEnum.Ignore;
        var chance = Ui.Label(drop.ChanceText, "ValueLabel");
        chance.AddThemeFontSizeOverride("font_size", 20);
        chance.AddThemeColorOverride("font_color", drop.Guaranteed ? style.Glow : LauncherTheme.Bone);
        chance.MouseFilter = Control.MouseFilterEnum.Ignore;
        line.AddChild(chance);
        if (drop.Once) line.AddChild(Tag("ONCE", style.Glow));
        if (drop.Some) line.AddChild(Tag("SOME", LauncherTheme.TextDim));
        text.AddChild(line);
        row.AddChild(text);
        tile.AddChild(row);

        var tip = new List<string> { $"{name}{(drop.Count > 1 ? $" ×{drop.Count}" : "")}: {drop.ChanceText} per kill" };
        if (drop.Guaranteed) tip[0] = $"{name}{(drop.Count > 1 ? $" ×{drop.Count}" : "")}: always dropped";
        if (drop.Once) tip.Add("Dropped once: the game remembers it was given.");
        if (drop.Some)
            tip.Add(drop.Areas.Length > 0 ? $"Only the ones in {drop.Areas} ({drop.Carriers} of {drop.Placed} placed) drop it."
                : $"Only some of them drop it ({drop.Carriers} of {drop.Placed} placed), usually the ones holding it.");
        else if (drop.ChanceMax > drop.Chance) tip.Add("The chance differs between areas.");
        if (entry != null) tip.Add("Press to open its page.");
        tile.TooltipText = string.Join("\n", tip);
        return tile;
    }

    static Label Tag(string text, Color glow)
    {
        var tag = Ui.Label(text, "Caption");
        tag.AddThemeFontSizeOverride("font_size", 10);
        tag.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        var box = LauncherTheme.Box(new Color(glow, 0.12f), new Color(glow, 0.55f), 1, 8, 2);
        box.ContentMarginLeft = box.ContentMarginRight = 6;
        tag.AddThemeStyleboxOverride("normal", box);
        tag.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        tag.MouseFilter = Control.MouseFilterEnum.Ignore;
        return tag;
    }

    // ---- Names --------------------------------------------------------------------------------------------------

    static readonly ConditionalWeakTable<IReadOnlyList<LoreEntry>, NameIndex> Names = new();

    static NameIndex Index(IReadOnlyList<LoreEntry> text) => new(text);

    /// <summary>The game text's entries by game and id, to name a drop and pick the category its icon is filed under.</summary>
    sealed class NameIndex(IReadOnlyList<LoreEntry> text)
    {
        readonly ILookup<(Game, int), LoreEntry> _byId = text.SelectMany(e => e.Ids.Append(e.Id).Distinct().Select(id => (Key: (e.Game, id), Entry: e)))
            .ToLookup(x => x.Key, x => x.Entry);

        public LoreEntry? Find(Game game, EnemyDrop drop)
        {
            var all = _byId[(game, drop.Item)].ToList();
            if (all.Count == 0) return null;
            if (drop.Category is not { } c) return all[0];
            return all.FirstOrDefault(e => e.Category == c) ?? all.FirstOrDefault(e => Same(e.Category, c)) ?? all[0];
        }

        // DSR/DS3 lots file arrows under weapons and spells under goods.
        static bool Same(ItemCategory a, ItemCategory b) =>
            (a, b) is (ItemCategory.Ammo, ItemCategory.Weapon) or (ItemCategory.Spell, ItemCategory.Goods);
    }
}
