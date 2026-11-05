using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Pvp;
using DSCollection.Launcher.UI.Shell;
using Godot;
using Loadout = DSCollection.Launcher.Model.Pvp.Loadout;

namespace DSCollection.Launcher.UI.Pvp;

/// <summary>
/// Boss Mode's loadout column: pick the game (each game's bosses fight in that game), then the boss. The chosen boss
/// stands on a 3D stage (the Bosses page's own model) above its role, blurb and arena numbers. Arena only: a boss is
/// never brought into a playthrough or normal multiplayer.
/// </summary>
public partial class PvpPage
{
    Game _bossGame = Game.Ds3;
    CharacterView? _bossStage;
    int _bossShowSerial;

    /// <summary>Whether the page is set up for Boss Mode: the Quick Match playlist or the custom draft is a boss mode.</summary>
    bool BossModeActive => _pvp.Lobby is { } lobby && _pvp.Stage == PvpStage.InLobby ? lobby.Settings.Mode.Bosses
        : _tab == Tab.Quick ? _playlist.Modes.All(m => m.Bosses) : _draft.Mode.Bosses;

    /// <summary>The boss the loadout names, or the first boss of the shown game when it names none.</summary>
    BossFighter? ChosenBoss => BossRoster.ById(_loadout.BossId) ?? BossRoster.Of(_bossGame).FirstOrDefault();

    /// <summary>Entering Boss Mode with a character or preset loadout: bring the first boss instead (and back again).</summary>
    void SyncBossLoadout()
    {
        var before = _loadout;
        if (BossModeActive && !_loadout.IsBoss && ChosenBoss is { } first) _loadout = new Loadout(null, first.Id);
        else if (!BossModeActive && _loadout.IsBoss) _loadout = Loadout.Own;
        // In a lobby whose host switched into or out of Boss Mode: tell the lobby what you now bring.
        if (_loadout != before && _pvp.Stage == PvpStage.InLobby) _pvp.SetLoadout(_loadout);
    }

    Control BuildBossPanel()
    {
        var card = new PanelContainer { ThemeTypeVariation = "Card", SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        var v = Ui.VBox(10);
        card.AddChild(v);
        v.AddChild(Text("YOUR BOSS", "Caption"));
        _firstLoadout = null;
        if (BossRoster.ById(_loadout.BossId) is { } held) _bossGame = held.Game;

        // The games are the modes: each boss fights inside its own game.
        var games = Ui.HBox(8);
        foreach (var game in BossRoster.Games)
        {
            bool ready = BossRoster.Of(game).Any();
            var gv = Ui.VBox(0);
            gv.AddChild(Display(game switch { Game.Dsr => "DS1", Game.Ds2 => "DS2", _ => "DS3" }, 20, ready ? null : LauncherTheme.TextDim, HorizontalAlignment.Center));
            gv.AddChild(Text(ready ? $"{BossRoster.Of(game).Count()} bosses" : "Coming", "DimLabel", null, 0));
            var t = Tile(gv, game == _bossGame, pad: 8);
            t.Disabled = !ready;
            t.TooltipText = ready ? $"Bosses of {BossRoster.GameTitle(game)}, fought in {BossRoster.GameTitle(game)}" : $"{BossRoster.GameTitle(game)}'s bosses come after the Dark Souls III proof of concept.";
            t.Pressed += () =>
            {
                _bossGame = game;
                if (BossRoster.Of(game).FirstOrDefault() is { } first) _loadout = new Loadout(null, first.Id);
                SyncLoadout();
            };
            _firstLoadout ??= t;
            games.AddChild(t);
        }
        v.AddChild(games);

        var boss = ChosenBoss;
        if (boss == null)
        {
            v.AddChild(Text("No bosses are set up for this game yet.", "BodyLabel", LauncherTheme.TextDim, 16, wrap: true));
            return card;
        }

        // The stage: the boss in its attack pose, turning slowly.
        _bossStage = new CharacterView { Showcase = true, ShowHint = false, CustomMinimumSize = new Vector2(0, 250), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var stage = _bossStage;
        stage.Ready += () =>
        {
            foreach (var label in stage.GetChildren().OfType<Label>())
                if (label.Text.StartsWith("Drag to turn", StringComparison.Ordinal)) label.Visible = false;
            ShowBossModel(stage, boss);
        };
        v.AddChild(stage);

        var head = Ui.HBox(10);
        head.AddChild(Display(boss.Name, 24));
        head.AddChild(Ui.Spacer());
        head.AddChild(Text(boss.Role.ToUpperInvariant(), "Caption", LauncherTheme.AccentDim.Lightened(0.3f)));
        v.AddChild(head);
        v.AddChild(Text(boss.Blurb, "BodyLabel", LauncherTheme.TextDim, 16, wrap: true));
        v.AddChild(BossBars(boss));
        v.AddChild(Text($"{BossRoster.ArenaHp} HP in the arena (normally {boss.VanillaHp:N0}) · damage ×{boss.DamageScale:0.00} to even the field", "DimLabel", null, 0, wrap: true));

        var grid = new GridContainer { Columns = 3, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", 6);
        grid.AddThemeConstantOverride("v_separation", 6);
        foreach (var b in BossRoster.Of(_bossGame))
        {
            var bv = Ui.VBox(0);
            var name = Text(b.Name, "BodyLabel", null, 15);
            name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            name.CustomMinimumSize = new Vector2(60, 0);
            bv.AddChild(name);
            bv.AddChild(Text(b.Role, "DimLabel"));
            var t = Tile(bv, b.Id == boss.Id, pad: 8);
            t.TooltipText = b.Name;
            t.Pressed += () => { _loadout = new Loadout(null, b.Id); SyncLoadout(); };
            grid.AddChild(t);
        }
        v.AddChild(grid);
        v.AddChild(Text("Arena only: bosses never come into your playthrough or normal multiplayer.", "DimLabel"));
        return card;
    }

    async void ShowBossModel(CharacterView stage, BossFighter boss)
    {
        int serial = ++_bossShowSerial;
        var entry = BossList.For(boss.Game).FirstOrDefault(e => e.Id == boss.BossId);
        if (entry == null) { stage.ShowMannequin("No model is available for this boss."); return; }
        try { await BossesPage.ShowModel(stage, boss.Game, entry, () => serial == _bossShowSerial && IsInstanceValid(stage)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (IsInstanceValid(stage)) stage.ShowMannequin("This boss's model could not be read.");
        }
    }

    static Control BossBars(BossFighter boss)
    {
        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 8);
        grid.AddThemeConstantOverride("v_separation", 2);
        foreach (var (label, value) in new[] { ("Poise", boss.PoiseBar), ("Speed", boss.SpeedBar), ("Moveset", boss.MovesBar) })
        {
            grid.AddChild(Text(label, "Caption"));
            var bar = new ProgressBar { MinValue = 0, MaxValue = 1, Step = 0.01, Value = value, ShowPercentage = false, CustomMinimumSize = new Vector2(150, 6), SizeFlagsVertical = SizeFlags.ShrinkCenter, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            bar.AddThemeStyleboxOverride("background", LauncherTheme.Box(new Color(1, 1, 1, 0.05f), new Color(0, 0, 0, 0), 0, 1, 0));
            bar.AddThemeStyleboxOverride("fill", LauncherTheme.Box(new Color(LauncherTheme.Accent, 0.75f), new Color(0, 0, 0, 0), 0, 1, 0));
            grid.AddChild(bar);
        }
        return grid;
    }
}
