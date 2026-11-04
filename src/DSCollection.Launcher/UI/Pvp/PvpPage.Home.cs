using DSCollection.Launcher.Model.Pvp;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Pvp;

/// <summary>The two front doors: Quick Match's playlists and Custom Games' create / join, each beside your loadout.</summary>
public partial class PvpPage
{
    Button? _findButton, _createButton, _firstPlaylist, _firstLoadout;
    LineEdit? _codeEdit;
    Label? _joinError;

    Control BuildQuick()
    {
        var row = Ui.HBox(28);
        var left = Ui.VBox(14);
        left.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        left.SizeFlagsStretchRatio = 1.6f;
        row.AddChild(left);

        left.AddChild(Text("PLAYLISTS", "Caption"));
        var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", 14);
        grid.AddThemeConstantOverride("v_separation", 14);
        left.AddChild(grid);
        _firstPlaylist = null;
        foreach (var list in MatchModes.Playlists)
        {
            var card = Ui.VBox(8);
            var top = Ui.HBox(10);
            top.AddChild(Display(list.Name, 26));
            top.AddChild(Ui.Spacer());
            top.AddChild(Text(list.Short, "Caption"));
            card.AddChild(top);
            card.AddChild(Text(list.Blurb, "BodyLabel", LauncherTheme.TextDim, 17, wrap: true));
            var dots = Ui.HBox(18);
            foreach (var m in list.Modes.Take(2)) dots.AddChild(TeamDots(m));
            card.AddChild(dots);
            var b = Tile(card, list.Id == _playlist.Id, pad: 18);
            b.CustomMinimumSize = new Vector2(0, 148);
            b.Pressed += () => { _playlist = list; Refresh(); };
            _firstPlaylist ??= b;
            grid.AddChild(b);
        }

        // The arenas this playlist rotates through.
        left.AddChild(Text($"IN ROTATION · {_playlist.Name.ToUpperInvariant()}", "Caption"));
        var strip = Ui.HBox(10);
        foreach (var arena in _playlist.Arenas.Take(5))
        {
            var a = Ui.VBox(4);
            a.AddChild(PreviewRect(arena, new Vector2(150, 84)));
            a.AddChild(Text(arena.Title, "DimLabel"));
            strip.AddChild(a);
        }
        left.AddChild(strip);
        left.AddChild(Ui.Spacer(false));
        var go = Ui.HBox(16);
        _findButton = new Button { Text = "Find match", ThemeTypeVariation = "PrimaryButton", CustomMinimumSize = new Vector2(300, 58) };
        _findButton.Pressed += () => _pvp.QuickMatch(_playlist, _loadout);
        go.AddChild(_findButton);
        var hint = Ui.VBox(0);
        hint.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        hint.AddChild(Text($"{_playlist.Name} · bringing {LoadoutPhrase()}", "BodyLabel", null, 17));
        hint.AddChild(Text("Matched by region and difficulty tier. Arenas rotate every round.", "DimLabel"));
        go.AddChild(hint);
        left.AddChild(go);

        row.AddChild(BuildLoadoutPanel());
        return row;
    }

    Control BuildCustom()
    {
        var row = Ui.HBox(28);
        var left = Ui.VBox(14);
        left.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        left.SizeFlagsStretchRatio = 1.6f;
        row.AddChild(left);

        // Host: the lobby opens with the last rules; everything can change inside.
        left.AddChild(Text("HOST", "Caption"));
        var host = Ui.HBox(20);
        host.AddChild(PreviewRect(_draft.Arena, new Vector2(240, 150)));
        var hv = Ui.VBox(6);
        hv.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        hv.AddChild(Display("Create a lobby", 28));
        hv.AddChild(Text("You set the mode, the arena and the rules. Friends join with the lobby's code; public lobbies also take players from Quick Match.", "BodyLabel", LauncherTheme.TextDim, 17, wrap: true));
        hv.AddChild(Text($"{_draft.Mode.Name} {_draft.Mode.Short} · {(_draft.Arena?.Title ?? "Random arena")} · {LobbySettings.LivesText(_draft.Lives)} · {LobbySettings.RoundsText(_draft.RoundsToWin)}", "Caption"));
        host.AddChild(hv);
        _createButton = Tile(host, false, pad: 18);
        _createButton.Pressed += () => _pvp.CreateLobby(_draft, _loadout);
        left.AddChild(_createButton);

        left.AddChild(Text("JOIN", "Caption"));
        var joinCard = new PanelContainer { ThemeTypeVariation = "Card" };
        var jv = Ui.VBox(10);
        joinCard.AddChild(jv);
        jv.AddChild(Display("Join with a code", 24));
        var jr = Ui.HBox(12);
        _codeEdit = new LineEdit { PlaceholderText = "LOBBY CODE", MaxLength = 6, CustomMinimumSize = new Vector2(260, 52), Alignment = HorizontalAlignment.Center };
        _codeEdit.AddThemeFontOverride("font", LauncherTheme.DisplayWide);
        _codeEdit.AddThemeFontSizeOverride("font_size", 24);
        _codeEdit.TextChanged += t => { int caret = _codeEdit.CaretColumn; _codeEdit.Text = t.ToUpperInvariant(); _codeEdit.CaretColumn = caret; };
        _codeEdit.TextSubmitted += _ => Join();
        jr.AddChild(_codeEdit);
        var join = new Button { Text = "Join", ThemeTypeVariation = "PrimaryButton", CustomMinimumSize = new Vector2(140, 52) };
        join.Pressed += Join;
        jr.AddChild(join);
        _joinError = Text("", "DimLabel", LauncherTheme.Danger);
        _joinError.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        jr.AddChild(_joinError);
        jv.AddChild(jr);
        jv.AddChild(Text("Six letters, from the host's lobby screen. Codes work only between players on the same Collection version.", "DimLabel"));
        left.AddChild(joinCard);
        left.AddChild(Ui.Spacer(false));

        row.AddChild(BuildLoadoutPanel());
        return row;
    }

    void Join()
    {
        if (_codeEdit == null) return;
        if (!_pvp.JoinLobby(_codeEdit.Text, _loadout) && _joinError != null)
            _joinError.Text = "No lobby with that code.";
    }

    /// <summary>The right column: what you bring. Your own character, or one of the preset classes.</summary>
    Control BuildLoadoutPanel()
    {
        if (BossModeActive) return BuildBossPanel();
        var card = new PanelContainer { ThemeTypeVariation = "Card", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        var v = Ui.VBox(10);
        card.AddChild(v);
        v.AddChild(Text("YOUR LOADOUT", "Caption"));
        _firstLoadout = null;

        var (name, tier, level) = LocalIdentity();
        var own = Ui.HBox(14);
        own.AddChild(new AuraDot { Color = Aura(PhantomAura.White), CustomMinimumSize = new Vector2(26, 26), SizeFlagsVertical = SizeFlags.ShrinkCenter });
        var ov = Ui.VBox(0);
        ov.AddChild(Display(name, 22));
        ov.AddChild(Text($"Your shared character · SL {level} · tier {tier}", "DimLabel"));
        own.AddChild(ov);
        var ownTile = Tile(own, _loadout.IsOwn, pad: 12);
        ownTile.Pressed += () => { _loadout = Loadout.Own; SyncLoadout(); };
        _firstLoadout = ownTile;
        v.AddChild(ownTile);

        v.AddChild(Text("PRESET CLASSES · SOUL LEVEL 120", "Caption"));
        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 8);
        grid.AddThemeConstantOverride("v_separation", 8);
        foreach (var p in PresetClasses.All)
        {
            var pv = Ui.VBox(0);
            pv.AddChild(Display(p.Name, 19));
            pv.AddChild(Text(p.Role, "DimLabel"));
            var t = Tile(pv, _loadout.PresetId == p.Id, pad: 10);
            t.Pressed += () => { _loadout = new Loadout(p.Id); SyncLoadout(); };
            grid.AddChild(t);
        }
        v.AddChild(grid);

        // The chosen preset's sheet: blurb, stats and the gear it carries.
        if (_loadout.Preset is { } chosen)
        {
            v.AddChild(Text(chosen.Blurb, "BodyLabel", LauncherTheme.TextDim, 16, wrap: true));
            v.AddChild(StatBars(chosen));
            v.AddChild(Text($"{chosen.RightHand} · {chosen.LeftHand} · {chosen.Armor}", "DimLabel", null, 0, wrap: true));
            if (chosen.Spells.Length > 0) v.AddChild(Text(string.Join(" · ", chosen.Spells), "DimLabel", LauncherTheme.AccentDim.Lightened(0.3f), 0, wrap: true));
        }
        else
            v.AddChild(Text("Your character comes as they are: level, gear and spells from the shared save. Nothing they earn in the arena is kept, and nothing is lost.", "BodyLabel", LauncherTheme.TextDim, 16, wrap: true));
        return card;
    }

    /// <summary>"your own character", "the Knight preset", "Iudex Gundyr".</summary>
    string LoadoutPhrase() => BossRoster.ById(_loadout.BossId) is { } boss ? boss.Name
        : _loadout.Preset is { } preset ? $"the {preset.Name} preset" : "your own character";

    /// <summary>The loadout changed: the lobby hears it, the front pages redraw.</summary>
    void SyncLoadout()
    {
        if (_pvp.Stage == PvpStage.InLobby) { _pvp.SetLoadout(_loadout); ClosePicker(); }
        _shownKey = "";
        Refresh();
    }

    static Control StatBars(PresetClass p)
    {
        var grid = new GridContainer { Columns = 3 };
        grid.AddThemeConstantOverride("h_separation", 8);
        grid.AddThemeConstantOverride("v_separation", 2);
        foreach (var (stat, value) in p.Stats)
        {
            grid.AddChild(Text(stat, "Caption"));
            var bar = new ProgressBar { MinValue = 0, MaxValue = 60, Value = Math.Min(value, 60), ShowPercentage = false, CustomMinimumSize = new Vector2(150, 6), SizeFlagsVertical = SizeFlags.ShrinkCenter, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            bar.AddThemeStyleboxOverride("background", LauncherTheme.Box(new Color(1, 1, 1, 0.05f), new Color(0, 0, 0, 0), 0, 1, 0));
            bar.AddThemeStyleboxOverride("fill", LauncherTheme.Box(new Color(LauncherTheme.Accent, 0.75f), new Color(0, 0, 0, 0), 0, 1, 0));
            grid.AddChild(bar);
            grid.AddChild(Text(value.ToString(), "DimLabel"));
        }
        return grid;
    }
}
