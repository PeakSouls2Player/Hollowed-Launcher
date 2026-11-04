using DSCollection.Launcher.Model.Pvp;
using DSCollection.Launcher.UI.Shell;
using Godot;

namespace DSCollection.Launcher.UI.Pvp;

/// <summary>The lobby's voice strip: mic mode, a live level meter that lights while you transmit, and a mic test.</summary>
public partial class PvpPage
{
    ProgressBar? _micMeter;
    Label? _micState;

    Control BuildVoiceStrip(Lobby lobby)
    {
        var strip = Ui.HBox(8);
        if (lobby.Settings.Voice == VoiceChannel.Off)
        {
            strip.AddChild(Text("Voice is off in this lobby", "DimLabel"));
            _micMeter = null;
            _micState = null;
            return strip;
        }
        var mode = new Button { ThemeTypeVariation = "NavButton", CustomMinimumSize = new Vector2(150, 50), Text = MicText(_voice.Mode) };
        mode.Pressed += () =>
        {
            _voice.Mode = _voice.Mode switch { MicMode.PushToTalk => MicMode.Open, MicMode.Open => MicMode.Off, _ => MicMode.PushToTalk };
            mode.Text = MicText(_voice.Mode);
        };
        strip.AddChild(mode);
        var meterCol = Ui.VBox(5);
        meterCol.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _micState = Text("", "Caption", null, 10);
        meterCol.AddChild(_micState);
        _micMeter = new ProgressBar { MinValue = 0, MaxValue = 1, Step = 0.001, ShowPercentage = false, CustomMinimumSize = new Vector2(120, 6) };
        _micMeter.AddThemeStyleboxOverride("background", LauncherTheme.Box(new Color(1, 1, 1, 0.06f), new Color(0, 0, 0, 0), 0, 1, 0));
        meterCol.AddChild(_micMeter);
        strip.AddChild(meterCol);
        var test = new Button { Text = "Test mic", ThemeTypeVariation = "NavButton", ToggleMode = true, ButtonPressed = _voice.HearSelf, CustomMinimumSize = new Vector2(0, 50) };
        test.Toggled += on => _voice.HearSelf = on;
        strip.AddChild(test);
        return strip;
    }

    static string MicText(MicMode m) => m switch { MicMode.PushToTalk => "Push to talk (V)", MicMode.Open => "Open mic", _ => "Mic off" };

    void UpdateVoiceLive()
    {
        bool want = _pvp?.Stage is PvpStage.InLobby or PvpStage.Loading && _pvp.Lobby?.Settings.Voice != VoiceChannel.Off;
        _voice.Active = want;
        if (!want) _voices.Clear();
        if (_micMeter == null || !IsInstanceValid(_micMeter)) return;
        _micMeter.Value = _voice.Level;
        var fill = _voice.Transmitting ? LauncherTheme.Good : LauncherTheme.AccentDim;
        if (_micMeter.GetMeta("fill", "").AsString() != fill.ToHtml())
        {
            _micMeter.AddThemeStyleboxOverride("fill", LauncherTheme.Box(fill, new Color(0, 0, 0, 0), 0, 1, 0));
            _micMeter.SetMeta("fill", fill.ToHtml());
        }
        if (_micState != null)
            _micState.Text = _voice.Problem?.ToUpperInvariant() ?? (_voice.Transmitting ? "TRANSMITTING" : _voice.Mode == MicMode.Off ? "MIC OFF" : "MIC READY");
    }
}
