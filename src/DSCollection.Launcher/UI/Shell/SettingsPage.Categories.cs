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

        // Seven categories, as short as the games' own Options list; each keeps its sections under ruled sub-headings.
        string GroupOf(string title) => title switch
        {
            "Display" or "Graphics" or "Performance" or "Minimap" => "Display",
            "Sound" => "Sound",
            "Travel" or "Difficulty" or "Worlds" or "Games" => "Game",
            "Characters" or "Cross Mode character" or "Classic Mode characters" => "Characters",
            "Controls" => "Controls",
            "Accessibility" => "Accessibility",
            _ => "System",
        };
        string[] order = ["Display", "Sound", "Game", "Characters", "Controls", "Accessibility", "System"];
        var groups = order.ToDictionary(g => g, _ => new List<(string Title, Control Card)>());
        foreach (var card in cards)
        {
            string title = card.FindChildren("*", nameof(Label), true, false).OfType<Label>().FirstOrDefault(l => l.ThemeTypeVariation == "SectionTitle")?.Text ?? "Other";
            groups[GroupOf(title)].Add((title, card));
        }
        var sectionGroup = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in order)
        {
            var members = groups[name];
            if (members.Count == 0) continue;
            int index = _categories.Count;
            var row = CategoryRow(name);
            var inner = Ui.VBox(26);
            inner.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.FocusEntered += () => ShowCategory(index);
            row.Pressed += () =>
            {
                ShowCategory(index);
                // Into the category's rows, as A does in the games' option lists.
                if (Pad.PadInput.FirstIn(inner) is { } first) first.GrabFocus();
            };
            _categoryList.AddChild(row);
            var holder = new MarginContainer { Visible = false, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            holder.AddChild(inner);
            foreach (var (title, card) in members)
            {
                sectionGroup[title] = index;
                card.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                card.CustomMinimumSize = new Vector2(0, 0);
                // A category of one section named like it needs no second heading.
                Plain(card, heading: !(members.Count == 1 && title == name));
                inner.AddChild(card);
                // A section a mode takes away (hidden by its own code) leaves its category; an empty category leaves the list.
                card.VisibilityChanged += () => row.Visible = members.Any(m => m.Card.Visible);
            }
            row.Visible = members.Any(m => m.Card.Visible);
            stack.AddChild(holder);
            _categories.Add((row, holder, inner));
        }
        // DSC_SETTINGS_SECTION=<category or section title> opens that category (screenshots).
        string? wanted = DevHooks.Enabled ? System.Environment.GetEnvironmentVariable("DSC_SETTINGS_SECTION") : null;
        int start = wanted == null ? -1 : _categories.FindIndex(c => c.Row.Text.Equals(wanted, StringComparison.OrdinalIgnoreCase));
        if (start < 0 && wanted != null && sectionGroup.TryGetValue(wanted, out int of)) start = of;
        ShowCategory(start >= 0 ? start : Math.Max(0, _categories.FindIndex(c => c.Row.Visible)));
        // A section title also scrolls down to that section once the page is laid out.
        if (wanted != null && cards.FirstOrDefault(c => c.FindChildren("*", nameof(Label), true, false).OfType<Label>()
                .Any(l => l.ThemeTypeVariation == "SectionTitle" && l.Text.Equals(wanted, StringComparison.OrdinalIgnoreCase))) is { } section)
            GetTree().CreateTimer(1.5).Timeout += () =>
            {
                for (Node? n = section.GetParent(); n != null; n = n.GetParent())
                    if (n is ScrollContainer scroll && scroll.GetChild(0) is Control content) { scroll.ScrollVertical = Math.Max(0, (int)(section.GlobalPosition.Y - content.GlobalPosition.Y) - 20); break; }
            };
    }

    /// <summary>
    /// A section as the games set an options page: no plate of its own, its name as a sub-heading over a thin rule, and a
    /// hairline under each of its rows. (The sections were framed cards when they stood three abreast.)
    /// </summary>
    static void Plain(Control card, bool heading)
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
                title.Visible = heading;
                title.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
                title.AddThemeFontOverride("font", LauncherTheme.Serif);
                title.AddThemeFontSizeOverride("font_size", 24);
                title.AddThemeColorOverride("font_color", LauncherTheme.Accent.Lightened(0.2f));
                if (!heading) continue;
                var rule = Ui.Rule(0);
                rule.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                box.AddChild(rule);
                box.MoveChild(rule, title.GetIndex() + 1);
            }
            else if (child is GridContainer or VBoxContainer && child is Container late) Hairlines(late);
            else if (child is CheckButton or HBoxContainer)
            {
                var line = new ColorRect { Color = new Color(LauncherTheme.Accent, 0.13f), CustomMinimumSize = new Vector2(0, 1), MouseFilter = MouseFilterEnum.Ignore };
                box.AddChild(line);
                box.MoveChild(line, child.GetIndex() + 1);
            }
        }
    }

    /// <summary>
    /// Hairlines under the rows of a list or table a section fills or refills later (the health check's lines, the
    /// bindings table): drawn by the container itself after each layout, so rows that come and go keep them.
    /// </summary>
    static void Hairlines(Container rows)
    {
        if (rows.HasMeta("hairlines")) return;
        rows.SetMeta("hairlines", true);
        rows.SortChildren += rows.QueueRedraw;
        rows.Draw += () =>
        {
            var colour = new Color(LauncherTheme.Accent, 0.13f);
            float last = -1;
            foreach (float y in rows.GetChildren().OfType<Control>().Where(c => c.Visible).Select(c => Mathf.Round(c.Position.Y + c.Size.Y)).Distinct().Order())
            {
                // Between two rows, in the middle of the gap; none under the last.
                if (last >= 0) rows.DrawLine(new Vector2(0, last + 2), new Vector2(rows.Size.X, last + 2), colour, 1);
                last = y;
            }
        };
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
        var empty = new StyleBoxEmpty { ContentMarginLeft = 14, ContentMarginRight = 14, ContentMarginTop = 6, ContentMarginBottom = 8 };
        StyleBox Glow(float strength)
        {
            var sb = MenuStyle.RowGlow(strength);
            sb.ContentMarginLeft = sb.ContentMarginRight = 14;
            sb.ContentMarginTop = 6;
            sb.ContentMarginBottom = 8;
            return sb;
        }
        b.AddThemeStyleboxOverride("normal", empty);
        b.AddThemeStyleboxOverride("disabled", empty);
        b.AddThemeStyleboxOverride("hover", Glow(0.4f));
        b.AddThemeStyleboxOverride("pressed", Glow(0.75f));
        b.AddThemeStyleboxOverride("hover_pressed", Glow(0.9f));
        b.AddThemeStyleboxOverride("focus", Glow(1f));
        b.AddThemeFontOverride("font", LauncherTheme.Serif);
        b.AddThemeFontSizeOverride("font_size", 24);
        b.AddThemeColorOverride("font_color", new Color(LauncherTheme.Text, 0.6f));
        foreach (var state in new[] { "font_hover_color", "font_pressed_color", "font_hover_pressed_color", "font_focus_color" })
            b.AddThemeColorOverride(state, LauncherTheme.Bone);
        b.SetMeta("own_focus", true);
        return b;
    }
}
