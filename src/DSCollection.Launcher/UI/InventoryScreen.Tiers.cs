using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.Model.Items;
using DSCollection.Launcher.UI.Inventory;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// Equipment's item picker with tier, rarity and favorites (see InventoryBrowser.Tiers): sorts by tier, by rarity and
/// favorites first, a Show filter (favorites, a rarity, a tier), a star and a rarity line on the tiles, and the tier and
/// rarity under the item's name.
/// </summary>
public partial class InventoryScreen
{
    /// <summary>The character's favorites (the same instance the Inventory page uses). Set by the root.</summary>
    public ItemFavorites? Favorites { get; set; }

    OptionButton _showPicker = null!;
    readonly List<(bool Favorites, ItemRarity? Rarity, int? Tier)> _showChoices = [];
    (bool Favorites, ItemRarity? Rarity, int? Tier) _show;

    ItemTierInfo? TierOf(InventoryItem item) => ItemTiers.Default?.For(Home, item, ItemCatalog.Default);

    bool IsFavorite(InventoryItem item) => Favorites?.IsFavorite(Home, item) == true;

    Control BuildShowPicker()
    {
        _showPicker = new OptionButton { TooltipText = "Show only favorites, a rarity or a tier", FocusMode = FocusModeEnum.None };
        void Add(string text, (bool, ItemRarity?, int?) c) { _showPicker.AddItem(text); _showChoices.Add(c); }
        Add("Show all", (false, null, null));
        Add("Favorites", (true, null, null));
        _showPicker.AddSeparator(); _showChoices.Add((false, null, null));
        foreach (var r in new[] { ItemRarity.Boss, ItemRarity.Unique, ItemRarity.Rare, ItemRarity.Uncommon, ItemRarity.Common }) Add(r.ToString(), (false, r, null));
        _showPicker.AddSeparator(); _showChoices.Add((false, null, null));
        for (int t = 1; t <= 10; t++) Add($"Tier {t}", (false, null, t));
        InventoryBrowser.TintShowEntries(_showPicker, _showChoices);
        _showPicker.ItemSelected += i => { _show = _showChoices[(int)i]; RefreshBrowser(); };
        // DSC_EQUIP_SORT=<index> (screenshots): the picker's sort, 4-6 being tier, rarity, favorites first.
        if (int.TryParse(System.Environment.GetEnvironmentVariable("DSC_EQUIP_SORT"), out int s) && s >= 0 && s < _sortPicker.ItemCount)
        {
            _sortPicker.Select(s);
            _sort = (Sort)s;
        }
        return _showPicker;
    }

    /// <summary>A star changed (here or on the Inventory page): the picker's tiles follow.</summary>
    public void RefreshFavorites()
    {
        if (IsInstanceValid(this)) RefreshBrowser();
    }

    bool PassesShow(InventoryItem i)
    {
        if (_show.Favorites) return IsFavorite(i);
        if (_show.Rarity is ItemRarity r) return TierOf(i)?.Rarity == r;
        if (_show.Tier is int t) return TierOf(i)?.Tier == t;
        return true;
    }

    void AddTileMarks(ItemTile tile, InventoryItem item)
    {
        if (IsFavorite(item))
            tile.AddChild(new StarMark { Filled = true, Position = new Vector2(15, 3), Size = new Vector2(12, 12), MouseFilter = MouseFilterEnum.Ignore });
        if (TierOf(item) is { } tier) tile.AddChild(InventoryBrowser.TierNumeral(tier.Tier, 12));
        if (TierOf(item) is { Rarity: not ItemRarity.Common } t)
            tile.AddChild(new ColorRect
            {
                Color = new Color(InventoryBrowser.RarityColor(t.Rarity), 0.85f), MouseFilter = MouseFilterEnum.Ignore,
                AnchorTop = 1, AnchorRight = 1, AnchorBottom = 1, OffsetLeft = 8, OffsetRight = -8, OffsetTop = -3, OffsetBottom = -1,
            });
    }

    string TierTooltip(InventoryItem item) =>
        (TierOf(item) is { } t ? $"\nTier {t.Tier}  ·  {t.Rarity}" : "") + (IsFavorite(item) ? "  ·  favorite" : "");

    /// <summary>"Tier 4 · Rare" (in the rarity's colour) and a star, under the name.</summary>
    void AddTierLine(VBoxContainer titles, InventoryItem item)
    {
        var t = TierOf(item);
        if (t == null && !IsFavorite(item)) return;
        var row = Ui.HBox(6);
        if (IsFavorite(item)) row.AddChild(new StarMark { Filled = true, CustomMinimumSize = new Vector2(13, 13), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore });
        if (t != null)
        {
            var l = InventoryBrowser.TierRarityText(t, 15);
            l.TooltipText = t.How;
            l.MouseFilter = MouseFilterEnum.Pass;
            row.AddChild(l);
        }
        titles.AddChild(row);
    }
}
