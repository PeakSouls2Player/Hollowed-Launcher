using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Inventory;
using DSCollection.Launcher.Model.Items;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Inventory;

/// <summary>
/// Tier, rarity and favorites (Michael 2026-12-01). Every item has a tier (1-10, the area tier of where in its own game it
/// can first be had) and a rarity (Common, Uncommon, Rare, Unique, Boss), from data/items/item-tiers.tsv; a ported item
/// keeps its source game's. The launcher only: the games' own menus are unchanged. Favorites are starred items kept with
/// the shared character, so a star shows in every world. Here: three more sorts, a "Show" filter (favorites, a rarity, a
/// tier), a star and a rarity line on the tiles, and the tier, rarity and a star button on the card. F (L3) stars the
/// selected item. The Bag and the Bottomless Box views both use them.
/// </summary>
public partial class InventoryBrowser
{
    /// <summary>The character's favorites. Set by the root; without it there are no stars.</summary>
    public ItemFavorites? Favorites { get; set; }

    // Sort entries after the five OwnedSort ones.
    const int SortTier = 5, SortRarity = 6, SortFavorites = 7;
    int _sortIndex;
    OptionButton _showPicker = null!;
    // The Show filter: null = everything; else favorites, a rarity, or a tier.
    (bool Favorites, ItemRarity? Rarity, int? Tier) _show;
    readonly List<(bool Favorites, ItemRarity? Rarity, int? Tier)> _showChoices = [];

    static ItemTiers? Tiers => ItemTiers.Default;

    ItemTierInfo? TierOf(OwnedItem item) => Tiers?.For(item, _catalog);

    bool IsFavorite(OwnedItem item) => Favorites?.IsFavorite(item) == true;

    /// <summary>A tier's colour: the same as the Map and Bonfires pages and the in-game banner use for that area tier.</summary>
    public static Color TierColor(int tier) => new(TierStyle.Colour(tier));

    /// <summary>The tier as a small chip in its colour (dark number on the tier's colour), in a tile's bottom middle above
    /// the rarity line. Equipment's picker uses it too.</summary>
    public static Control TierNumeral(int tier, int size = 12)
    {
        var chip = new PanelContainer
        {
            MouseFilter = MouseFilterEnum.Ignore, AnchorLeft = 0.5f, AnchorRight = 0.5f, AnchorTop = 1, AnchorBottom = 1,
            OffsetLeft = -10, OffsetRight = 10, OffsetTop = -21, OffsetBottom = -6, GrowHorizontal = GrowDirection.Both,
        };
        var box = new StyleBoxFlat { BgColor = new Color(TierColor(tier), 0.92f), BorderColor = new Color(0, 0, 0, 0.7f) };
        box.SetBorderWidthAll(1);
        box.SetCornerRadiusAll(3);
        box.ContentMarginLeft = box.ContentMarginRight = 4;
        chip.AddThemeStyleboxOverride("panel", box);
        var l = new Label { Text = TierStyle.Numeral(tier), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
        l.AddThemeFontOverride("font", LauncherTheme.Serif);
        l.AddThemeFontSizeOverride("font_size", size);
        l.AddThemeColorOverride("font_color", new Color(0.08f, 0.06f, 0.04f));
        l.AddThemeConstantOverride("line_spacing", -4);
        chip.AddChild(l);
        return chip;
    }

    /// <summary>The Show picker's entries get a diamond in their tier's or rarity's colour.</summary>
    public static void TintShowEntries(OptionButton picker, IReadOnlyList<(bool Favorites, ItemRarity? Rarity, int? Tier)> choices)
    {
        for (int i = 0; i < choices.Count && i < picker.ItemCount; i++)
        {
            if (picker.IsItemSeparator(i)) continue;
            var c = choices[i];
            Color? colour = c.Tier is int t ? TierColor(t) : c.Rarity is ItemRarity r ? RarityColor(r) : c.Favorites ? LauncherTheme.Accent : null;
            if (colour is Color col) picker.SetItemIcon(i, c.Favorites ? StarMark.Texture(12, true) : LauncherTheme.Diamond(9, col));
        }
    }

    public static Color RarityColor(ItemRarity r) => r switch
    {
        ItemRarity.Uncommon => new Color("a3b48c"),
        ItemRarity.Rare => new Color("8ea8cf"),
        ItemRarity.Unique => LauncherTheme.Accent,
        ItemRarity.Boss => new Color("d0664f"),
        _ => LauncherTheme.TextDim,
    };

    /// <summary>Reads the stars again with the saves (the overlay or another page may have changed them), off the main thread.</summary>
    void ReloadFavorites()
    {
        if (Favorites is not { } favs) return;
        var before = favs.Keys.ToHashSet();
        Task.Run(favs.Reload).ContinueWith(_ => Callable.From(() =>
        {
            if (IsInstanceValid(this) && !before.SetEquals(favs.Keys)) RefreshGrid();
        }).CallDeferred());
    }

    /// <summary>The Show picker beside the sort: All, Favorites, each rarity, each tier.</summary>
    Control BuildShowPicker()
    {
        _showPicker = new OptionButton { TooltipText = "Show only favorites, a rarity or a tier" };
        void Add(string text, (bool, ItemRarity?, int?) choice)
        {
            _showPicker.AddItem(text);
            _showChoices.Add(choice);
        }
        Add("Show all", (false, null, null));
        Add("Favorites", (true, null, null));
        _showPicker.AddSeparator();
        _showChoices.Add((false, null, null));
        foreach (var r in new[] { ItemRarity.Boss, ItemRarity.Unique, ItemRarity.Rare, ItemRarity.Uncommon, ItemRarity.Common })
            Add(r.ToString(), (false, r, null));
        _showPicker.AddSeparator();
        _showChoices.Add((false, null, null));
        for (int t = 1; t <= 10; t++) Add($"Tier {t}", (false, null, t));
        TintShowEntries(_showPicker, _showChoices);
        _showPicker.ItemSelected += i => { _show = _showChoices[(int)i]; RefreshGrid(); };
        // DSC_INV_SHOW=favorites|boss|unique|rare|uncommon|common|tier<N> opens with that filter (screenshots).
        if (System.Environment.GetEnvironmentVariable("DSC_INV_SHOW")?.ToLowerInvariant() is { Length: > 0 } want)
        {
            int at = _showChoices.FindIndex(c => want == "favorites" ? c.Favorites : c.Rarity?.ToString().ToLowerInvariant() == want || $"tier{c.Tier}" == want);
            if (at >= 0) { _showPicker.Select(at); _show = _showChoices[at]; }
        }
        return _showPicker;
    }

    /// <summary>"By tier", "By rarity", "Favorites first" after the page's own sorts.</summary>
    void AddTierSorts(OptionButton picker)
    {
        picker.AddItem("By tier");
        picker.AddItem("By rarity");
        picker.AddItem("Favorites first");
        // DSC_INV_SORT=<index> (screenshots).
        if (int.TryParse(System.Environment.GetEnvironmentVariable("DSC_INV_SORT"), out int s) && s >= 0 && s < picker.ItemCount)
        {
            picker.Select(s);
            SetSortIndex(s);
        }
    }

    void SetSortIndex(int i)
    {
        _sortIndex = i;
        if (i < SortTier) _sort = (OwnedSort)i;
    }

    bool PassesShow(OwnedItem i)
    {
        if (_show.Favorites) return IsFavorite(i);
        if (_show.Rarity is ItemRarity r) return TierOf(i)?.Rarity == r;
        if (_show.Tier is int t) return TierOf(i)?.Tier == t;
        return true;
    }

    /// <summary>The grid's order: the page's own sorts, or tier (low first), rarity (Boss first), favorites first; ties by name.</summary>
    IEnumerable<OwnedItem> SortItems(IEnumerable<OwnedItem> items)
    {
        if (_sortIndex < SortTier) return OwnedItems.Sort(items, _sort);
        var byName = OwnedItems.Sort(items, OwnedSort.Name).ToList();
        return _sortIndex switch
        {
            SortTier => byName.OrderBy(i => TierOf(i)?.Tier ?? 99),
            SortRarity => byName.OrderByDescending(i => TierOf(i) is { } t ? (int)t.Rarity : -1).ThenBy(i => TierOf(i)?.Tier ?? 99),
            _ => byName.OrderByDescending(IsFavorite),
        };
    }

    /// <summary>The tile's marks: a star for a favorite (top left, beside the equipped diamond), and a thin line along the
    /// bottom in the rarity's colour (none for Common or an item without a known source).</summary>
    void AddTileMarks(ItemTile tile, OwnedItem item)
    {
        if (IsFavorite(item))
            tile.AddChild(new StarMark { Filled = true, Position = new Vector2(16, 3), Size = new Vector2(14, 14), MouseFilter = MouseFilterEnum.Ignore });
        if (TierOf(item) is { } tier) tile.AddChild(TierNumeral(tier.Tier));
        if (TierOf(item) is { Rarity: not ItemRarity.Common } t)
            tile.AddChild(new ColorRect
            {
                Color = new Color(RarityColor(t.Rarity), 0.85f), MouseFilter = MouseFilterEnum.Ignore,
                AnchorTop = 1, AnchorRight = 1, AnchorBottom = 1, OffsetLeft = 10, OffsetRight = -10, OffsetTop = -3, OffsetBottom = -1,
            });
    }

    /// <summary>The tooltip's extra line: "Tier 4 · Rare · Found in Farron Keep".</summary>
    string TierTooltip(OwnedItem item)
    {
        var t = TierOf(item);
        string line = t == null ? "" : $"\nTier {t.Tier}  ·  {t.Rarity}";
        return IsFavorite(item) ? line + "  ·  favorite" : line;
    }

    /// <summary>Under the item's kind on the card: the star button, then "TIER 4 · RARE" and where it is first had.</summary>
    void AddTierDetail(OwnedItem item)
    {
        var row = Ui.HBox(10);
        if (TierOf(item) is { } t)
        {
            var badge = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
            badge.AddThemeStyleboxOverride("panel", LauncherTheme.Box(new Color(0.06f, 0.05f, 0.04f, 0.85f), new Color(TierColor(t.Tier), 0.75f), 1, 2, 3));
            badge.AddChild(Ui.Margin(TierRarityText(t, 15), 8, 1, 8, 1));
            badge.TooltipText = $"Tier {t.Tier} of 10: where in {GameLabel(t.Game)} it can first be had. {RarityNote(t.Rarity)}";
            badge.MouseFilter = MouseFilterEnum.Pass;
            row.AddChild(badge);
        }
        if (Favorites != null) row.AddChild(FavoriteButton(item));
        if (row.GetChildCount() > 0) _detail.AddChild(row);
        if (TierOf(item) is { } t2)
        {
            var how = Ui.Label(t2.Game != item.HeldIn ? $"{t2.How}, in {GameLabel(t2.Game)}" : t2.How, "DimLabel");
            how.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _detail.AddChild(how);
        }
    }

    /// <summary>"Tier 4" in the tier's colour, a dot, then the rarity in its own colour.</summary>
    public static HBoxContainer TierRarityText(ItemTierInfo t, int size)
    {
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 0);
        foreach (var (text, colour) in new[] { ($"Tier {t.Tier}", TierColor(t.Tier)), ("  ·  ", LauncherTheme.TextDim), (t.Rarity.ToString(), RarityColor(t.Rarity).Lightened(0.1f)) })
        {
            var l = Ui.Label(text, "Caption");
            l.AddThemeColorOverride("font_color", colour);
            l.AddThemeFontSizeOverride("font_size", size);
            l.MouseFilter = MouseFilterEnum.Ignore;
            row.AddChild(l);
        }
        return row;
    }

    static string GameLabel(Game g) => g switch { Game.Dsr => "Dark Souls", Game.Ds2 => "Dark Souls II", _ => "Dark Souls III" };

    static string RarityNote(ItemRarity r) => r switch
    {
        ItemRarity.Boss => "Boss: a boss soul, or made or traded from one.",
        ItemRarity.Unique => "Unique: one per playthrough.",
        ItemRarity.Rare => "Rare: a rare drop, or two or three in the world.",
        ItemRarity.Uncommon => "Uncommon: an occasional drop, or a handful in the world.",
        _ => "Common: sold without limit, a frequent drop, or found all over.",
    };

    Button FavoriteButton(OwnedItem item)
    {
        bool on = IsFavorite(item);
        var b = new Button
        {
            Text = on ? "Favorite" : "Add to favorites", FocusMode = FocusModeEnum.All, MouseDefaultCursorShape = CursorShape.PointingHand,
            TooltipText = on ? "Starred in every world. Press to unstar (F, L3)" : "Star it: favorites show in every world (F, L3)",
        };
        b.AddThemeFontSizeOverride("font_size", 15);
        b.AddThemeConstantOverride("icon_max_width", 16);
        b.Icon = StarMark.Texture(16, on);
        b.Pressed += () => ToggleFavorite(item);
        return b;
    }

    void ToggleFavorite(OwnedItem? item)
    {
        if (item == null || Favorites is not { } favs) return;
        string key = favs.KeyOf(item);
        // character.json is 1-2 MB: written off the main thread, then the grid and the card follow.
        Task.Run(() => favs.Toggle(key)).ContinueWith(t => Callable.From(() =>
        {
            if (!IsInstanceValid(this)) return;
            if (!t.IsCompletedSuccessfully || !t.Result)
            {
                _boxFlash = (false, favs.Problem ?? "The favorite could not be saved.");
                UpdateBoxNote();
                return;
            }
            RefreshGrid();
        }).CallDeferred());
    }

    bool FavoriteHints(PadHints hints, Control? focus)
    {
        if (Favorites == null || _selected == null || focus is not ItemTile || !_grid.IsAncestorOf(focus)) return false;
        hints.Add(PadButton.LStick, IsFavorite(_selected) ? "Unstar" : "Favorite");
        return true;
    }

    /// <summary>F or L3 stars the selected item from the grid.</summary>
    sealed partial class FavoriteKeys : Node
    {
        public InventoryBrowser Browser = null!;

        public override void _UnhandledInput(InputEvent e)
        {
            if (Browser._gallery != null || !Browser.IsVisibleInTree() || Browser.Favorites == null || Browser._selected == null) return;
            bool l3 = e is InputEventJoypadButton { ButtonIndex: JoyButton.LeftStick, Pressed: true };
            bool f = e is InputEventKey { Keycode: Key.F, Pressed: true, Echo: false } && GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit);
            if (!l3 && !f) return;
            Browser.ToggleFavorite(Browser._selected);
            GetViewport().SetInputAsHandled();
        }
    }
}

/// <summary>A five-pointed star in the menus' gold, filled (a favorite) or outlined; also as a small texture for buttons.</summary>
public partial class StarMark : Control
{
    public bool Filled { get; set; } = true;

    static Vector2[] Points(Vector2 centre, float r)
    {
        var pts = new Vector2[10];
        for (int i = 0; i < 10; i++)
        {
            float a = -Mathf.Pi / 2 + i * Mathf.Pi / 5;
            float rr = i % 2 == 0 ? r : r * 0.45f;
            pts[i] = centre + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * rr;
        }
        return pts;
    }

    public override void _Draw()
    {
        var pts = Points(Size / 2, Mathf.Min(Size.X, Size.Y) / 2);
        var outline = pts.Append(pts[0]).ToArray();
        if (Filled)
        {
            DrawColoredPolygon(Points(Size / 2 + new Vector2(0, 0.5f), Mathf.Min(Size.X, Size.Y) / 2 + 1.2f), new Color(0, 0, 0, 0.8f));
            DrawColoredPolygon(pts, LauncherTheme.Accent);
        }
        else DrawPolyline(outline, LauncherTheme.Accent, 1.3f, antialiased: true);
    }

    static readonly Dictionary<(int, bool), Texture2D> Cache = new();

    /// <summary>The star drawn into an image (for a Button's icon).</summary>
    public static Texture2D Texture(int size, bool filled)
    {
        if (Cache.TryGetValue((size, filled), out var tex)) return tex;
        int s = size * 4;
        var img = Image.CreateEmpty(s, s, false, Image.Format.Rgba8);
        var pts = Points(new Vector2(s / 2f, s / 2f), s / 2f - 2);
        var gold = LauncherTheme.Accent;
        for (int y = 0; y < s; y++)
            for (int x = 0; x < s; x++)
            {
                var p = new Vector2(x + 0.5f, y + 0.5f);
                bool inside = Geometry2D.IsPointInPolygon(p, pts);
                if (filled ? inside : inside && !Geometry2D.IsPointInPolygon(p, Points(new Vector2(s / 2f, s / 2f), s / 2f - 9)))
                    img.SetPixel(x, y, gold);
            }
        img.Resize(size, size, Image.Interpolation.Lanczos);
        return Cache[(size, filled)] = ImageTexture.CreateFromImage(img);
    }
}
