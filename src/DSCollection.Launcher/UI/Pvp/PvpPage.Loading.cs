using DSCollection.Launcher.Model.Pvp;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Pvp;

/// <summary>
/// The match loading screen: the arena's plate behind, its name, the teams facing each other in their colours, and the
/// steps from mounting the arena to standing at the spawn. Then the arena pickers (arena grid, loadout) the lobby opens.
/// </summary>
public partial class PvpPage
{
    Button? _cancelLoad;

    Control BuildLoading(MatchLoad load)
    {
        var lobby = load.Lobby;
        var mode = lobby.Settings.Mode;
        var stack = new Control();

        var plate = PreviewRect(load.Arena, Vector2.Zero);
        plate.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        plate.Modulate = new Color(1, 1, 1, 0.38f);
        stack.AddChild(plate);
        var shade = new ColorRect { Color = new Color(0.02f, 0.015f, 0.01f, 0.55f), MouseFilter = MouseFilterEnum.Ignore };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        stack.AddChild(shade);

        var v = Ui.VBox(16);
        var m = Ui.Margin(v, 48, 28, 48, 28);
        m.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        stack.AddChild(m);
        v.AddChild(Text($"{mode.Name.ToUpperInvariant()} · {mode.Short} · {LobbySettings.RoundsText(lobby.Settings.RoundsToWin).ToUpperInvariant()} · {LobbySettings.LivesText(lobby.Settings.Lives).ToUpperInvariant()}", "Caption"));
        v.AddChild(Display(load.Arena?.Title ?? "The Arena", 58));
        if (load.Arena != null) v.AddChild(Text(load.Arena.Place, "ItalicLabel"));

        // Versus: each team's names in its colour.
        var versus = Ui.HBox(28);
        versus.SizeFlagsVertical = SizeFlags.ExpandFill;
        versus.Alignment = BoxContainer.AlignmentMode.Center;
        int teams = mode.FreeForAll ? 1 : mode.Teams;
        for (int t = 0; t < teams; t++)
        {
            if (t > 0) versus.AddChild(Display("VS", 28, LauncherTheme.AccentDim, HorizontalAlignment.Center));
            var players = mode.FreeForAll ? lobby.Players.Where(p => p.Team >= 0).ToList() : lobby.OnTeam(t).ToList();
            var col = Ui.VBox(6);
            col.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            var aura = mode.FreeForAll ? PhantomAura.Red : mode.AuraOf(t);
            col.AddChild(Text(mode.FreeForAll ? "FREE-FOR-ALL" : PhantomAuras.Name(aura).ToUpperInvariant(), "Caption", Aura(aura).Lightened(0.2f), 12));
            foreach (var p in players)
            {
                var r = Ui.HBox(8);
                r.AddChild(new AuraDot { Color = Aura(mode.FreeForAll && p.Id == lobby.LocalId ? PhantomAura.White : aura), CustomMinimumSize = new Vector2(18, 18), SizeFlagsVertical = SizeFlags.ShrinkCenter });
                r.AddChild(Display(p.Name, 22, p.Id == lobby.LocalId ? new Color("f4e2b8") : LauncherTheme.Bone));
                r.AddChild(Text(p.Loadout.ToString(), "DimLabel"));
                col.AddChild(r);
            }
            versus.AddChild(col);
        }
        v.AddChild(versus);

        // Steps.
        var steps = Ui.HBox(22);
        int reached = load.Step == MatchLoadStep.Done ? MatchLoadSteps.Order.Length : Array.IndexOf(MatchLoadSteps.Order, load.Step);
        for (int i = 0; i < MatchLoadSteps.Order.Length; i++)
        {
            var st = Ui.HBox(6);
            string mark = i < reached ? "✓" : i == reached ? "◆" : "·";
            var color = i < reached ? LauncherTheme.Good : i == reached ? LauncherTheme.Accent : LauncherTheme.TextDim;
            st.AddChild(Text(mark, "BodyLabel", color, 16));
            st.AddChild(Text(MatchLoadSteps.Text(MatchLoadSteps.Order[i]), "BodyLabel", color, 16));
            steps.AddChild(st);
        }
        var bottom = Ui.HBox(16);
        bottom.AddChild(steps);
        bottom.AddChild(Ui.Spacer());
        _cancelLoad = new Button { Text = "Back to lobby", ThemeTypeVariation = "NavButton", CustomMinimumSize = new Vector2(150, 44) };
        _cancelLoad.Pressed += _pvp.CancelLoad;
        bottom.AddChild(_cancelLoad);
        v.AddChild(bottom);
        if (load.Problem != null) v.AddChild(Text(load.Problem, "DimLabel", LauncherTheme.Accent));
        return stack;
    }

    // ---- pickers ------------------------------------------------------------------------------------------------

    Control? _picker;

    bool PickerOpen => _picker != null && IsInstanceValid(_picker);

    void ClosePicker()
    {
        if (!PickerOpen) return;
        _picker!.QueueFree();
        _picker = null;
        Callable.From(() => PadFocus?.GrabFocus()).CallDeferred();
    }

    /// <summary>A dimmed sheet over the page with a title and a scrollable body; B or a click outside closes it.</summary>
    (Control Sheet, VBoxContainer Body) OpenSheet(string caption, string title)
    {
        ClosePicker();
        var veil = new ColorRect { Color = new Color(0, 0, 0, 0.72f) };
        veil.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        veil.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) ClosePicker(); };
        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        veil.AddChild(center);
        var card = new PanelContainer { ThemeTypeVariation = "Card", CustomMinimumSize = new Vector2(1180, 640) };
        center.AddChild(card);
        var v = Ui.VBox(12);
        card.AddChild(v);
        var head = Ui.HBox(10);
        var t = Ui.VBox(0);
        t.AddChild(Text(caption, "Caption"));
        t.AddChild(Display(title, 32));
        head.AddChild(t);
        head.AddChild(Ui.Spacer());
        var close = new Button { Text = "Close", ThemeTypeVariation = "NavButton" };
        close.Pressed += ClosePicker;
        head.AddChild(close);
        v.AddChild(head);
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        var body = Ui.VBox(10);
        body.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(body);
        v.AddChild(scroll);
        AddChild(veil);
        _picker = veil;
        return (veil, body);
    }

    void OpenArenaPicker()
    {
        if (_pvp.Lobby is not { IsHost: true } lobby) return;
        var (_, body) = OpenSheet("CHOOSE THE ARENA", "Arenas");
        var grid = new GridContainer { Columns = 3, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 12);
        body.AddChild(grid);
        Button? first = null;
        foreach (var arena in ArenaCatalog.All.Where(a => a.Suits(lobby.Settings.Mode)).Prepend(null))
        {
            var v = Ui.VBox(6);
            v.AddChild(PreviewRect(arena, new Vector2(340, 150)));
            var tr = Ui.HBox(6);
            tr.AddChild(Display(arena?.Title ?? "Random arena", 19));
            tr.AddChild(Ui.Spacer());
            if (arena != null) tr.AddChild(Text(arena.SizeName.ToUpperInvariant(), "Caption"));
            v.AddChild(tr);
            v.AddChild(Text(arena == null ? "A new one every round" : arena.Place, "DimLabel"));
            bool fits = arena == null || lobby.Settings.Mode.Players <= arena.SuggestedMax;
            if (!fits) v.AddChild(Text($"Tight for {lobby.Settings.Mode.Players} players", "DimLabel", LauncherTheme.Danger));
            string id = arena?.Id ?? ArenaCatalog.Random;
            var tile = Tile(v, lobby.Settings.ArenaId == id, pad: 10);
            tile.Pressed += () => { _pvp.ChangeSettings(_pvp.Lobby!.Settings with { ArenaId = id }); ClosePicker(); };
            if (lobby.Settings.ArenaId == id || first == null) first = tile;
            grid.AddChild(tile);
        }
        Callable.From(() => first?.GrabFocus()).CallDeferred();
    }

    void OpenLoadoutPicker()
    {
        var (_, body) = OpenSheet("WHAT YOU BRING", "Loadout");
        var panel = BuildLoadoutPanel();
        body.AddChild(panel);
        if (_pvp.Lobby is { } l && l.Settings.Loadouts != LoadoutRule.Any)
            body.AddChild(Text("This lobby allows " + LobbySettings.LoadoutText(l.Settings.Loadouts).ToLowerInvariant() + ".", "DimLabel", LauncherTheme.Accent));
        Callable.From(() => _firstLoadout?.GrabFocus()).CallDeferred();
    }
}
