using Godot;

namespace DSCollection.Launcher.UI.Shell;

// Options as the games lay theirs out (System, Options): a list of categories on the left, the chosen category's
// rows on the right, one at a time. The sections themselves are built as before (Section(column, title), in this
// file's partial siblings), then gathered here: every setting stays, only its place changes. The category the cursor
// rests on shows at once; A or right steps into its rows, B or left comes back to the list.
public partial class SettingsPage : Pad.IPadPage
{
    readonly List<(Button Row, Control Holder, Control Card)> _categories = [];
    int _category = -1;
    VBoxContainer _categoryList = null!;

    public Control? PadFocus => _category >= 0 && _category < _categories.Count ? _categories[_category].Row : null;

    /// <summary>Called at the end of _Ready: moves the three columns' sections into the category list and its one pane.</summary>
    void GroupIntoCategories(HBoxContainer cols)
    {
        var cards = new List<Control>();
        foreach (var column in cols.GetChildren().OfType<Control>().ToList())
        {
            foreach (var card in column.GetChildren().OfType<Control>().ToList())
            {
                column.RemoveChild(card);
                cards.Add(card);
            }
            cols.RemoveChild(column);
            column.QueueFree();
        }

        _categoryList = Ui.VBox(0);
        _categoryList.CustomMinimumSize = new Vector2(290, 0);
        _categoryList.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        cols.AddChild(_categoryList);
        cols.AddChild(new ColorRect { Color = new Color(LauncherTheme.Accent, 0.22f), CustomMinimumSize = new Vector2(1, 0), SizeFlagsVertical = SizeFlags.Fill, MouseFilter = MouseFilterEnum.Ignore });
        var stack = Ui.VBox(0);
        stack.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        cols.AddChild(stack);

        foreach (var card in cards)
        {
            string title = card.FindChildren("*", nameof(Label), true, false).OfType<Label>().FirstOrDefault(l => l.ThemeTypeVariation == "SectionTitle")?.Text ?? "Other";
            int index = _categories.Count;
            var row = CategoryRow(title);
            row.FocusEntered += () => ShowCategory(index);
            row.Pressed += () =>
            {
                ShowCategory(index);
                // Into the category's rows, as A does in the games' option lists.
                if (Pad.PadInput.FirstIn(_categories[index].Card) is { } first) first.GrabFocus();
            };
            _categoryList.AddChild(row);
            var holder = new MarginContainer { Visible = false, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            card.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            card.CustomMinimumSize = new Vector2(0, 0);
            Plain(card);
            holder.AddChild(card);
            stack.AddChild(holder);
            _categories.Add((row, holder, card));
            // A section a mode takes away (hidden by its own code) leaves the list with it.
            card.VisibilityChanged += () => row.Visible = card.Visible;
            row.Visible = card.Visible;
        }
        // DSC_SETTINGS_SECTION=<title> opens that category (screenshots).
        string? wanted = DevHooks.Enabled ? System.Environment.GetEnvironmentVariable("DSC_SETTINGS_SECTION") : null;
        int start = wanted == null ? -1 : _categories.FindIndex(c => c.Row.Text.Equals(wanted, StringComparison.OrdinalIgnoreCase));
        ShowCategory(start >= 0 ? start : Math.Max(0, _categories.FindIndex(c => c.Row.Visible)));
    }

    /// <summary>
    /// A section as the games set an options page: no plate of its own, its name as a heading over a thin rule, and a
    /// hairline under each of its rows. (The sections were framed cards when they stood three abreast.)
    /// </summary>
    static void Plain(Control card)
    {
        if (card is not PanelContainer panel) return;
        var none = new StyleBoxEmpty();
        none.SetContentMarginAll(0);
        none.ContentMarginLeft = 26;
        panel.AddThemeStyleboxOverride("panel", none);
        if (panel.GetChildCount() == 0 || panel.GetChild(0) is not VBoxContainer box) return;
        foreach (var child in box.GetChildren().OfType<Control>().ToList())
        {
            if (child is Label { ThemeTypeVariation: var kind } title && kind == "SectionTitle")
            {
                title.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
                title.AddThemeFontOverride("font", LauncherTheme.Serif);
                title.AddThemeFontSizeOverride("font_size", 28);
                title.AddThemeColorOverride("font_color", LauncherTheme.Bone);
                var rule = Ui.Rule(0);
                rule.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                box.AddChild(rule);
                box.MoveChild(rule, title.GetIndex() + 1);
            }
            else if (child is CheckButton or HBoxContainer)
            {
                var line = new ColorRect { Color = new Color(LauncherTheme.Accent, 0.13f), CustomMinimumSize = new Vector2(0, 1), MouseFilter = MouseFilterEnum.Ignore };
                box.AddChild(line);
                box.MoveChild(line, child.GetIndex() + 1);
            }
        }
    }

    void ShowCategory(int index)
    {
        if (index < 0 || index >= _categories.Count) return;
        _category = index;
        for (int i = 0; i < _categories.Count; i++)
        {
            _categories[i].Holder.Visible = i == index;
            _categories[i].Row.SetPressedNoSignal(i == index);
        }
    }

    /// <summary>B or left inside a category's rows: back to the category list.</summary>
    public override void _UnhandledInput(InputEvent e)
    {
        if (!IsVisibleInTree() || _category < 0) return;
        var focus = GetViewport().GuiGetFocusOwner();
        if (focus == null || !_categories[_category].Card.IsAncestorOf(focus)) return;
        if (e.IsActionPressed("ui_cancel"))
        {
            _categories[_category].Row.GrabFocus();
            GetViewport().SetInputAsHandled();
        }
    }

    /// <summary>A category as a row of the games' option lists: mixed-case serif, the ember glow when it is the one shown.</summary>
    static Button CategoryRow(string title)
    {
        var b = new Button { Text = title, Alignment = HorizontalAlignment.Left, ToggleMode = true, MouseDefaultCursorShape = CursorShape.PointingHand, FocusMode = FocusModeEnum.All, SizeFlagsHorizontal = SizeFlags.Fill };
        var empty = new StyleBoxEmpty { ContentMarginLeft = 14, ContentMarginRight = 14, ContentMarginTop = 3, ContentMarginBottom = 5 };
        StyleBox Glow(float strength)
        {
            var sb = MenuStyle.RowGlow(strength);
            sb.ContentMarginLeft = sb.ContentMarginRight = 14;
            sb.ContentMarginTop = 3;
            sb.ContentMarginBottom = 5;
            return sb;
        }
        b.AddThemeStyleboxOverride("normal", empty);
        b.AddThemeStyleboxOverride("disabled", empty);
        b.AddThemeStyleboxOverride("hover", Glow(0.4f));
        b.AddThemeStyleboxOverride("pressed", Glow(0.75f));
        b.AddThemeStyleboxOverride("hover_pressed", Glow(0.9f));
        b.AddThemeStyleboxOverride("focus", Glow(1f));
        b.AddThemeFontOverride("font", LauncherTheme.Serif);
        b.AddThemeFontSizeOverride("font_size", 19);
        b.AddThemeColorOverride("font_color", new Color(LauncherTheme.Text, 0.6f));
        foreach (var state in new[] { "font_hover_color", "font_pressed_color", "font_hover_pressed_color", "font_focus_color" })
            b.AddThemeColorOverride(state, LauncherTheme.Bone);
        b.SetMeta("own_focus", true);
        return b;
    }
}
