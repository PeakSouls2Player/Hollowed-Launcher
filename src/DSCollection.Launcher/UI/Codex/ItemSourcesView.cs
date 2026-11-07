using DSCollection.Core.Model;
using DSCollection.Core.Wiki;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Codex;

/// <summary>
/// "Where to get it": an item's places, drops, merchants and trades in each game that has it, from the imported wikis
/// (<see cref="ItemSources"/>). Shared by the Codex's Lore tab and Character &gt; Inventory. Each game gets its title,
/// tags for the kinds of way (Found, Drop, Merchant, Boss soul, Trade, Reward, Starting gift), the wiki's own words
/// for each way with their links, then the enemies and merchants whose pages list the item, and the credit.
/// </summary>
static class ItemSourcesView
{
    /// <summary>
    /// Adds the section to <paramref name="target"/> once the sources are worked out (off the main thread: the first
    /// call indexes every enemy and merchant page). <paramref name="follow"/> gets a link's meta ("page:..." or
    /// "web:...") and the game it was in. <paramref name="cap"/> ways per game show at first; "Show all" reveals the rest.
    /// </summary>
    public static void Fill(VBoxContainer target, Func<List<GameItemSources>> compute, Action<string, Game> follow, int textSize = 19, int cap = 8)
    {
        // A holder of its own: when the pane moves on to another item before the answer comes, the holder is gone
        // with the old item and the answer is dropped instead of landing under the new one.
        var holder = Ui.VBox(0);
        var placeholder = Ui.Label("Looking up where to get it…", "DimLabel");
        holder.AddChild(placeholder);
        target.AddChild(holder);
        Task.Run(compute).ContinueWith(t => PerfProbe.Deferred("ItemSourcesView:29", () =>
        {
            if (!GodotObject.IsInstanceValid(holder) || holder.IsQueuedForDeletion()) return;
            placeholder.QueueFree();
            if (!t.IsCompletedSuccessfully)
            {
                GD.PushWarning($"Item sources: {t.Exception?.GetBaseException().Message}");
                return;
            }
            Build(holder, t.Result, follow, textSize, cap);
        }).CallDeferred());
    }

    static void Build(VBoxContainer target, List<GameItemSources> games, Action<string, Game> follow, int textSize, int cap)
    {
        var section = Ui.VBox(8);
        section.AddChild(Ui.Margin(Ui.Label("WHERE TO GET IT", "Caption"), 0, 10, 0, 0));
        if (games.Count == 0)
        {
            var none = CodexUi.Wrapped("The wikis on this PC don't say where to find this. Import or update them on the Codex page.", "DimLabel");
            section.AddChild(none);
            target.AddChild(section);
            return;
        }
        foreach (var g in games) section.AddChild(GameBlock(g, follow, textSize, cap));
        target.AddChild(section);
    }

    static Control GameBlock(GameItemSources g, Action<string, Game> follow, int textSize, int cap)
    {
        var style = WorldStyle.For(g.Game);
        var block = Ui.VBox(6);
        var head = new HFlowContainer();
        head.AddThemeConstantOverride("h_separation", 8);
        head.AddThemeConstantOverride("v_separation", 4);
        var title = Ui.Label(style.Title, "Caption");
        title.AddThemeColorOverride("font_color", style.Glow);
        head.AddChild(title);
        foreach (var kind in g.Kinds) head.AddChild(Tag(ItemSources.KindLabel(kind), style.Glow));
        block.AddChild(Ui.Margin(head, 0, 6, 0, 0));

        var rows = new List<Control>();
        foreach (var e in g.Entries)
        {
            var row = Ui.HBox(12);
            var kinds = Ui.Label(string.Join("\n", e.Kinds.Select(ItemSources.KindLabel)).ToUpperInvariant(), "Caption");
            kinds.CustomMinimumSize = new Vector2(88, 0);
            kinds.VerticalAlignment = VerticalAlignment.Top;
            kinds.AddThemeFontSizeOverride("font_size", 11);
            kinds.AddThemeColorOverride("font_color", LauncherTheme.TextDim);
            row.AddChild(kinds);
            var text = CodexUi.Rich(textSize);
            text.Text = e.Bbcode;
            text.MetaClicked += meta => follow(meta.AsString(), g.Game);
            row.AddChild(text);
            rows.Add(row);
        }
        foreach (var r in rows.Take(cap)) block.AddChild(r);
        if (rows.Count > cap)
        {
            var rest = rows.Skip(cap).ToList();
            Button? more = null;
            more = CodexUi.LinkButton($"Show all {rows.Count} ways", () =>
            {
                int at = more!.GetIndex();
                foreach (var r in rest) block.AddChild(r);
                for (int i = 0; i < rest.Count; i++) block.MoveChild(rest[i], at + i);
                more.QueueFree();
            });
            more.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
            block.AddChild(more);
        }

        if (g.ListedBy.Count > 0)
        {
            var listed = CodexUi.Rich(textSize - 2);
            string Part(ItemSourceLink l) =>
                $"[url=page:{Wikitext.Escape(l.PageTitle).Replace("]", "%5D").Replace("'", "%27").Replace("\"", "%22")}]{Wikitext.Escape(l.Name)}[/url]" +
                (l.Detail.Length > 0 ? $" ({Wikitext.Escape(l.Detail)}{(l.Kind == SourceKind.Merchant && char.IsDigit(l.Detail[0]) ? " souls" : "")})" : "");
            var parts = g.ListedBy.GroupBy(l => l.Kind).Select(k =>
                $"[color=#{LauncherTheme.TextDim.ToHtml(false)}]{(k.Key == SourceKind.Drop ? "Dropped by" : "Sold by")}[/color] {string.Join(", ", k.Select(Part))}");
            listed.Text = string.Join("\n", parts);
            listed.MetaClicked += meta => follow(meta.AsString(), g.Game);
            block.AddChild(listed);
        }

        if (g.Credit.Length > 0)
        {
            var credit = CodexUi.Rich(12);
            credit.Text = $"[color=#{LauncherTheme.TextDim.ToHtml(false)}]{g.Credit}[/color]";
            credit.MetaClicked += meta => follow(meta.AsString(), g.Game);
            block.AddChild(credit);
        }
        return block;
    }

    static Label Tag(string text, Color glow)
    {
        var tag = Ui.Label(text.ToUpperInvariant(), "Caption");
        tag.AddThemeFontSizeOverride("font_size", 11);
        tag.AddThemeColorOverride("font_color", LauncherTheme.Bone);
        var box = LauncherTheme.Box(new Color(glow, 0.12f), new Color(glow, 0.55f), 1, 9, 3);
        box.ContentMarginLeft = box.ContentMarginRight = 9;
        tag.AddThemeStyleboxOverride("normal", box);
        return tag;
    }
}
