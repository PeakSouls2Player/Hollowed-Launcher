using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Launch;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// DSC_PREVIEW_GAMEACTIVE=handoff (+ DSC_PREVIEW_SHOTS=dir): the whole hand-off without a game, for the curtain and the
/// music. No game starts and nothing is written: the trips are the curtain and the launcher's own state only. A trip to
/// DS3, the overlay opened and closed in quick turns, a trip on to DS2, the game closing (the way back), a trip to DSR
/// that fails before the curtain is up (dismissed with B, then a second B and a Travel at once), and the window mode
/// around a trip from a windowed launcher. The music level, the curtain and the window mode are logged every 0.25 s.
/// </summary>
public partial class LauncherRoot
{
    void PreviewHandoff()
    {
        string? shots = System.Environment.GetEnvironmentVariable("DSC_PREVIEW_SHOTS");
        if (shots is { Length: > 0 }) Directory.CreateDirectory(shots);
        ulong start = Time.GetTicksMsec();
        void At(double seconds, string what, Action act) => GetTree().CreateTimer(seconds).Timeout += () =>
        {
            GD.Print($"Handoff: {seconds:0.00} s {what}");
            act();
        };
        void Shot(double seconds, string name) => At(seconds, $"shot {name}", () =>
        {
            if (shots is { Length: > 0 }) GetViewport().GetTexture().GetImage().SavePng(Path.Combine(shots, name + ".png"));
        });
        void Press(string action) => Input.ParseInputEvent(new InputEventAction { Action = action, Pressed = true });
        var log = new Godot.Timer { WaitTime = 0.25, Autostart = true };
        log.Timeout += () => GD.Print($"Handoff state t={(Time.GetTicksMsec() - start) / 1000.0:0.00} music={_audio.MusicLevel:0.000} " +
            $"curtain={_curtain.Visible} launching={_launching} inGame={_inGame} veil={_gameVeil.Visible}/{_gameVeil.Color.A:0.00} " +
            $"chrome={_chrome.Modulate.A:0.00}@{_chrome.Position.Y:0} mode={DisplayServer.WindowGetMode()} " +
            $"session={GameSessionActive}({_previewGame}/{Embedded}/{_embedWatching}/{_pendingPid}/{RunningGame()?.ToString() ?? "-"})");
        AddChild(log);

        // A trip as TravelAsync starts one, without the launch: under the curtain, the music out.
        void Trip(Game game)
        {
            _previewGame = true;
            _launching = true;
            _audio.Travel();
            _audio.SetGameActive(true, 2f);
            BeginTravel(game);
        }
        void Arrive() => _curtain.Finish(new LaunchOutcome(true, [], null));

        Shot(5.5, "00-home");
        At(6, "travel to DS3", () => { Trip(Game.Ds3); _curtain.Stage("loading"); });
        Shot(6.7, "01-ds3-coming-up");
        Shot(9, "02-ds3-curtain");
        At(9.5, "DS3 is on", Arrive);
        Shot(14, "03-game-on");

        // The overlay opened and closed every 90 ms, ending open: the last open must stand (no slide-away callback after it).
        for (int i = 0; i < 12; i++)
        {
            bool open = i % 2 == 0;
            At(14.5 + i * 0.09, open ? "overlay open" : "overlay close", () =>
            {
                if (open)
                {
                    _overlayPreview = true;
                    _inGame = true;
                    _overGameAt = Time.GetTicksMsec();
                    SetInGameLook(true);
                    _chromeTween?.Kill();
                    _chrome.Modulate = Colors.White;
                    _chrome.Position = new Vector2(_chrome.Position.X, 0);
                }
                else BackToEmbeddedGame(tellGame: false);
            });
        }
        At(14.5 + 11 * 0.09 + 0.05, "overlay open (last)", () => { _inGame = true; SetInGameLook(true); });
        Shot(16.5, "04-overlay-after-spam");
        At(17, "overlay close", () => BackToEmbeddedGame(tellGame: false));

        // Game to game: the curtain goes up over the game, names DS2; the old game closing is under it.
        At(18, "travel on to DS2", () => { Trip(Game.Ds2); _curtain.Stage("menus"); });
        At(19.5, "DS3 closes under the curtain (no return curtain)", EndEmbedding);
        Shot(21, "05-ds2-curtain");
        At(21.5, "DS2 is on", Arrive);

        // The game closes: Returning to the Hub, the music back over 2 s.
        At(27, "DS2 closes", () => { _previewGame = false; _embedGame = Game.Ds2; EndEmbedding(); });
        Shot(27.03, "06-return-first-frame");
        Shot(27.7, "07-return-words");
        Shot(28.6, "08-return-lifting");
        Shot(30.5, "09-home-after-return");

        // A trip to DSR that fails just after the curtain is up: the reason at once, the music back, a windowed launcher
        // (ui.json Fullscreen off) back to a window behind the black; B dismisses it, a second B and a Travel do nothing.
        At(32, "travel to DSR (watching for its window, as a Collection start does)", () =>
        {
            Trip(Game.Dsr);
            _curtainUp = Task.Delay(1200);
            StartEmbedding(Game.Dsr);
        });
        Shot(34.6, "10-dsr-curtain");
        At(35, "DSR launch fails", () =>
        {
            _previewGame = false;
            _curtain.Fail("Steam is not signed in. Sign in to Steam, then travel again.");
            EmbedLaunchFinished(false);
        });
        Shot(36.2, "11-dsr-failed");
        At(38.5, "B on the failure", () => Press("ui_cancel"));
        At(38.55, "B again, and a Travel at once (must be ignored while lifting)", () =>
        {
            Press("ui_cancel");
            GD.Print($"Handoff: a Travel now would be {(_launching ? "ignored (launching)" : "taken")}");
        });
        Shot(40.5, "12-home-after-fail");

        // DSR again, the trip that arrives: the destination shot with a full curtain.
        At(41, "travel to DSR", () =>
        {
            Trip(Game.Dsr);
            _curtain.Stage("boot");
        });
        Shot(44, "13-dsr-curtain");
        At(44.5, "DSR is on", Arrive);
        At(51, "DSR closes", () => { _previewGame = false; _embedGame = Game.Dsr; EndEmbedding(); });
        Shot(51.7, "14-return-from-dsr");
        At(55, "done", () => GetTree().Quit());
    }
}
