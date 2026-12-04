using DSCollection.Core.Covenants;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Covenants;
using DSCollection.Launcher.UI.Codex;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Character &gt; Covenants: one row per world with its emblem, the covenant its character has joined and what is known of
/// the rank, each opening to that world's covenant progress (every covenant: joined or not, rank floor, offerings held, the
/// next rank, and each rank's reward with a link to its Codex page). Read from each game's own save through the roster;
/// covenants are never carried from one world to another, so nothing here compares or maps them across games.
/// No covenant art ships with the launcher: each covenant gets a drawn sigil in its world's colour.
/// </summary>
public partial class CovenantsPage : Control, Pad.IPadTabs
{
    readonly Roster _roster;
    VBoxContainer _rows = null!;
    readonly HashSet<Game> _open = new();
    IReadOnlyList<CovenantRow> _data = [];
    int _generation;

    /// <summary>A reward's Codex page was clicked: (page title, game).</summary>
    public event Action<string, Game>? CodexRequested;

    public CovenantsPage(Roster roster) => _roster = roster;

    public CovenantsPage() : this(null!) { }

    /// <summary>LT / RT: Status' other page (Attributes).</summary>
    public void StepTab(int dir) => StatusSwitch.Step("Covenants");
    public string TabsLabel => "View";

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var col = Ui.VBox(14);
        var margin = Ui.Margin(col, 96, 30, 96, 24);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(margin);

        col.AddChild(StatusSwitch.Build("Covenants"));
        col.AddChild(Ui.Label("Covenants", "TitleLabel"));
        col.AddChild(Ui.Label("Each world keeps its own covenant, read from its own save. Nothing here is carried between worlds.", "ItalicLabel"));

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _rows = Ui.VBox(12);
        _rows.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(_rows);
        col.AddChild(scroll);

        // DSC_COVENANTS_OPEN=dsr,ds2,ds3 opens those worlds' progress at start (screenshots, like DSC_PAGE).
        foreach (var key in (System.Environment.GetEnvironmentVariable("DSC_COVENANTS_OPEN") ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            if (WorldStyle.All.FirstOrDefault(s => s.Game.ToString().Equals(key, StringComparison.OrdinalIgnoreCase)) is { } style) _open.Add(style.Game);

        _roster.Changed += Reload;
        Reload();
    }

    public override void _ExitTree() => _roster.Changed -= Reload;

    /// <summary>Re-reads every world's covenant off the main thread (each save is opened once, read only).</summary>
    void Reload()
    {
        int gen = ++_generation;
        var chars = WorldStyle.All.Select(s => (s.Game, Character: _roster.Of(s.Game), Problem: _roster.ProblemOf(s.Game))).ToList();
        if (!_roster.Loaded) { Paint(chars.Select(c => new CovenantRow(c.Game, null, null, "Reading the save…")).ToList()); return; }
        _ = Task.Run(() => chars.Select(c => CovenantOverview.Read(c.Game, c.Character, c.Problem)).ToList()).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully) Callable.From(() => { if (gen == _generation && IsInstanceValid(this)) Paint(t.Result); }).CallDeferred();
        });
    }

    void Paint(IReadOnlyList<CovenantRow> data)
    {
        _data = data;
        if (_rows == null) return;
        _rows.QueueFreeChildren();
        foreach (var row in data) _rows.AddChild(GameRow(row));
    }

    // ---- one world ----------------------------------------------------------------------------------------------

    Control GameRow(CovenantRow row)
    {
        var accent = Tint(row.Game);
        var card = new PanelContainer();
        card.AddThemeStyleboxOverride("panel", MenuStyle.Panel(0.82f, true, 18));
        var stack = Ui.VBox(14);
        card.AddChild(stack);

        var head = Ui.HBox(18);
        head.AddChild(GameEmblem.Rect(row.Game, 40));
        var current = row.Standing?.Current;
        head.AddChild(Sigil(current?.Name, current != null ? accent : LauncherTheme.TextDim, 46));
        var text = Ui.VBox(0);
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var line = Ui.Label($"{WorldStyle.For(row.Game).Title}{(row.Character != null ? "  ·  " + row.Character.Character.Name : "")}", "Caption");
        line.AddThemeColorOverride("font_color", accent);
        text.AddChild(line);
        var name = Ui.Label(row.Title, "HeaderMedium");
        name.AddThemeFontSizeOverride("font_size", 24);
        name.AddThemeColorOverride("font_color", current != null ? LauncherTheme.Bone : LauncherTheme.TextDim);
        text.AddChild(name);
        text.AddChild(Ui.Label(row.Detail, "DimLabel"));
        head.AddChild(text);

        if (row.Standing != null)
        {
            bool open = _open.Contains(row.Game);
            var toggle = CodexUi.LinkButton(open ? "Hide progress  ▴" : "Covenant progress  ▾", () =>
            {
                if (!_open.Remove(row.Game)) _open.Add(row.Game);
                Paint(_data);
            });
            toggle.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            head.AddChild(toggle);
        }
        stack.AddChild(head);

        if (row.Standing is { } standing && _open.Contains(row.Game))
        {
            stack.AddChild(Ui.Rule(0));
            stack.AddChild(Ui.Label("Offerings already given are not kept in a readable place in the save, so ranks are the least the inventory shows: a covenant-only reward held means its rank was reached.", "ItalicLabel"));
            foreach (var p in standing.All.OrderByDescending(p => p.Membership).ThenBy(p => p.Covenant.Id)) stack.AddChild(Progress(row.Game, p, accent));
        }
        return card;
    }

    Control Progress(Game game, CovenantProgress p, Color accent)
    {
        var box = Ui.VBox(4);
        var head = Ui.HBox(12);
        head.AddChild(Sigil(p.Covenant.Name, p.Membership == CovenantMembership.None ? LauncherTheme.TextDim : accent, 28));
        var name = Ui.Label(p.Covenant.Name, "HeaderMedium");
        name.AddThemeFontSizeOverride("font_size", 19);
        name.AddThemeColorOverride("font_color", p.Membership == CovenantMembership.None ? LauncherTheme.Text : LauncherTheme.Bone);
        head.AddChild(name);
        var badge = Ui.Label(p.Membership switch
        {
            CovenantMembership.Current => "JOINED",
            CovenantMembership.Former => "JOINED BEFORE",
            _ => "NOT JOINED",
        }, "Caption");
        badge.AddThemeColorOverride("font_color", p.Membership == CovenantMembership.Current ? accent : LauncherTheme.TextDim);
        badge.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        head.AddChild(badge);
        head.AddChild(Ui.Spacer());
        head.AddChild(Ui.Label(Summary(p), "DimLabel", HorizontalAlignment.Right));
        box.AddChild(head);

        foreach (var reward in p.Rewards) box.AddChild(RewardLine(game, reward, accent));
        return Ui.Margin(box, 6, 6, 6, 6);
    }

    static string Summary(CovenantProgress p)
    {
        var parts = new List<string>();
        if (p.Covenant.MaxRank > 0) parts.Add(p.RankFloor is int r ? $"rank +{r} or more" : "rank unknown");
        if (p.Covenant.Offering != null && p.Covenant.OfferingItems.Count > 0) parts.Add($"{p.TokensHeld} {p.Covenant.Offering} held");
        if (p.NextRank is { Required: int need } next)
            parts.Add(p.Covenant.Offering is { } what ? $"+{next.Rank} needs {need} {what} offered in all" : $"+{next.Rank} at {need}");
        return string.Join("  ·  ", parts);
    }

    Control RewardLine(Game game, CovenantRewardState s, Color accent)
    {
        var line = Ui.HBox(10);
        var mark = Ui.Label(s.Earned ? "✓" : s.Held ? "●" : "◇", "DimLabel");
        mark.CustomMinimumSize = new Vector2(46, 0);
        mark.HorizontalAlignment = HorizontalAlignment.Right;
        mark.AddThemeColorOverride("font_color", s.Earned ? accent : LauncherTheme.TextDim);
        line.AddChild(mark);
        var rank = Ui.Label(s.Rank.Rank == 0 ? "Join" : $"+{s.Rank.Rank}", "Caption");
        rank.CustomMinimumSize = new Vector2(44, 0);
        line.AddChild(rank);
        var need = Ui.Label(s.Rank.Required is int n ? n.ToString() : "", "DimLabel", HorizontalAlignment.Right);
        need.CustomMinimumSize = new Vector2(40, 0);
        need.TooltipText = "Offerings (or victories) in all";
        line.AddChild(need);
        if (s.Rank.Codex is { } title)
        {
            var link = CodexUi.LinkButton(s.Rank.Reward, () => CodexRequested?.Invoke(title, game));
            link.TooltipText = $"Open \"{title}\" in the Codex";
            if (!s.Earned) link.AddThemeColorOverride("font_color", LauncherTheme.Text);
            line.AddChild(link);
        }
        else
        {
            var plain = Ui.Label(s.Rank.Reward, "BodyLabel");
            plain.AddThemeColorOverride("font_color", s.Earned ? LauncherTheme.Bone : LauncherTheme.TextDim);
            line.AddChild(plain);
        }
        string state = s.Earned ? "earned" : s.Held ? "in the inventory" : "locked";
        var note = Ui.Label(s.Rank.Note.Length > 0 ? $"{s.Rank.Note}  ·  {state}" : state, "DimLabel");
        note.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        line.AddChild(note);
        return line;
    }

    /// <summary>The launcher's gold leaning toward the world's own glow.</summary>
    static Color Tint(Game game) => LauncherTheme.Accent.Lerp(WorldStyle.For(game).Glow, 0.35f);

    /// <summary>A covenant's sigil: its initial in a thin diamond, in the world's colour. Empty diamond for no covenant.</summary>
    static Control Sigil(string? covenant, Color color, float size)
    {
        var frame = new CenterContainer { CustomMinimumSize = new Vector2(size, size), SizeFlagsVertical = SizeFlags.ShrinkCenter };
        var diamond = new TextureRect
        {
            Texture = LauncherTheme.Diamond((int)size, new Color(color, 0.22f)), CustomMinimumSize = new Vector2(size, size),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        frame.AddChild(diamond);
        var letter = Ui.Label(covenant is { Length: > 0 } c ? c[..1] : "–", "HeaderMedium", HorizontalAlignment.Center);
        letter.AddThemeFontSizeOverride("font_size", (int)(size * 0.42f));
        letter.AddThemeColorOverride("font_color", color);
        frame.AddChild(letter);
        return frame;
    }
}
