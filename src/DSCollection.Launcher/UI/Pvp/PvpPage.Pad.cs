using DSCollection.Launcher.Model.Pvp;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI.Pvp;

/// <summary>
/// Pad: LT/RT switch Quick Match and Custom Games on the front page; A picks; X opens the loadout in a lobby, Y the arena
/// (host); B cancels a search, closes a picker or takes a loading match back to the lobby; in a lobby B is the shell's (Home), the lobby stays.
/// </summary>
public partial class PvpPage : IPadPage, IPadHints, IPadActions, IPadOwnTabs
{
    public Control? PadFocus
    {
        get
        {
            if (PickerOpen) return null;
            return _pvp?.Stage switch
            {
                PvpStage.Searching => Live(_cancelSearch),
                PvpStage.InLobby => Live(_readyButton) is { Disabled: false } r ? r : Live(_arenaButton) ?? Live(_readyButton),
                PvpStage.Loading => Live(_cancelLoad),
                _ => _tab == Tab.Quick ? Live(_firstPlaylist) : Live(_createButton),
            };
        }
    }

    static Button? Live(Button? b) => b != null && IsInstanceValid(b) && b.IsVisibleInTree() ? b : null;

    public bool OwnsTabs => IsVisibleInTree() && _pvp?.Stage == PvpStage.Idle;

    public void StepTab(int dir) => SetTab(_tab == Tab.Quick ? Tab.Custom : Tab.Quick);

    public void AddPadHints(PadHints hints, Control? focus)
    {
        if (PickerOpen) { hints.Add(PadButton.A, "Choose").Add(PadButton.B, "Close"); return; }
        switch (_pvp?.Stage)
        {
            case PvpStage.Idle:
                hints.Add(PadButton.A, "Select");
                if (_tab == Tab.Quick) hints.Add(PadButton.X, "Find match");
                hints.Add(PadButton.LT, "Quick / Custom").Add(PadButton.RT, "Quick / Custom");
                break;
            case PvpStage.Searching:
                hints.Add(PadButton.B, "Cancel search");
                break;
            case PvpStage.InLobby:
                hints.Add(PadButton.A, "Select").Add(PadButton.X, "Loadout");
                if (_pvp.Lobby?.IsHost == true) hints.Add(PadButton.Y, "Arena");
                break;
            case PvpStage.Loading:
                hints.Add(PadButton.B, "Back to lobby");
                break;
        }
    }

    public bool PadAction(PadButton button)
    {
        if (!IsVisibleInTree() || PickerOpen) return false;
        switch (_pvp.Stage, button)
        {
            case (PvpStage.Idle, PadButton.X) when _tab == Tab.Quick:
                _pvp.QuickMatch(_playlist, _loadout);
                return true;
            case (PvpStage.InLobby, PadButton.X):
                OpenLoadoutPicker();
                return true;
            case (PvpStage.InLobby, PadButton.Y) when _pvp.Lobby?.IsHost == true:
                OpenArenaPicker();
                return true;
        }
        return false;
    }

    /// <summary>B (Esc) closes this page's own things first, before the shell takes you Home.</summary>
    public override void _UnhandledInput(InputEvent e)
    {
        if (!IsVisibleInTree() || !e.IsActionPressed("ui_cancel")) return;
        if (PickerOpen) ClosePicker();
        else if (_pvp.Stage == PvpStage.Searching) _pvp.CancelSearch();
        else if (_pvp.Stage == PvpStage.Loading) _pvp.CancelLoad();
        else return;
        GetViewport().SetInputAsHandled();
    }

    /// <summary>DSC_PVP: opens a view at start for screenshots (quick, custom, search, lobby, host, ffa, load, arenas, loadout).</summary>
    void ApplyStartView(string? view)
    {
        if (string.IsNullOrEmpty(view)) return;
        var preview = _pvp as PreviewPvpService;
        switch (view)
        {
            case "custom": _tab = Tab.Custom; break;
            case "search": _pvp.QuickMatch(MatchModes.Playlists[1], _loadout); preview?.Tick(); preview?.Tick(); break;
            case "lobby": _pvp.JoinLobby("ASH4EN", new Loadout("duelist")); for (int i = 0; i < 10; i++) preview?.Tick(); break;
            case "host" or "arenas" or "loadout":
                _pvp.CreateLobby(new LobbySettings { ModeId = "2v2v2", ArenaId = "ds3-pontiff", Lives = 2 }, Loadout.Own);
                for (int i = 0; i < 24; i++) preview?.Tick();
                if (view == "arenas") Callable.From(OpenArenaPicker).CallDeferred();
                if (view == "loadout") Callable.From(OpenLoadoutPicker).CallDeferred();
                break;
            case "ffa":
                _pvp.CreateLobby(new LobbySettings { ModeId = "ffa6", ArenaId = "um-grand-roof", Lives = 3, Private = false }, new Loadout("pyromancer"));
                for (int i = 0; i < 30; i++) preview?.Tick();
                break;
            // Boss Mode: the Quick Match page with the boss column, a boss duel lobby, and the boss arena picker.
            case "bosses":
                _playlist = MatchModes.Playlists.First(p => p.Modes.All(m => m.Bosses));
                _loadout = new Loadout(null, "ds3:pontiff-sulyvahn");
                break;
            case "bosslobby" or "bossarenas":
                _pvp.CreateLobby(new LobbySettings { ModeId = "boss-2v2", ArenaId = "boss-ds3-kiln" }, new Loadout(null, "ds3:soul-of-cinder"));
                for (int i = 0; i < 24; i++) preview?.Tick();
                if (view == "bossarenas") Callable.From(OpenArenaPicker).CallDeferred();
                break;
            case "load":
                _pvp.CreateLobby(new LobbySettings { ModeId = "2v2", ArenaId = "ds3-high-wall" }, Loadout.Own);
                for (int i = 0; i < 40 && _pvp.Lobby!.StartBlocker() != null; i++) preview?.Tick();
                _pvp.Start();
                for (int i = 0; i < 40 && _pvp.Stage != PvpStage.Loading; i++) preview?.Tick();
                for (int i = 0; i < 6; i++) preview?.Tick();
                break;
        }
    }
}
