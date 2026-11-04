using Godot;

namespace DSCollection.Launcher.UI.Pvp;

public enum MicMode { PushToTalk, Open, Off }

/// <summary>
/// The arena's voice chat, launcher side: the microphone through Godot's own audio input (an AudioStreamMicrophone on a
/// muted bus with an AudioEffectCapture), a level meter, push-to-talk (hold V) or an open mic with a gate, and a
/// "hear yourself" test. The mic is open only while a lobby or match wants it (<see cref="Active"/>).
/// Captured audio goes out through <see cref="FrameCaptured"/> as mono float frames at the mix rate: the network side
/// encodes them with Opus (Concentus, BSD) and relays them through the Collection server's lobby channel.
/// Seamless Co-op's code is not used: it is closed source with no licence to reuse.
/// </summary>
public partial class VoiceChat : Node
{
    const string BusName = "DscVoiceMic";
    public const Key PushToTalkKey = Key.V;

    AudioStreamPlayer? _mic;
    AudioEffectCapture? _capture;
    AudioStreamPlayer? _loopback;
    AudioStreamGeneratorPlayback? _loopPlayback;
    bool _active;
    float _hold;

    /// <summary>Mono frames while transmitting (sample rate = AudioServer.GetMixRate()).</summary>
    public event Action<float[]>? FrameCaptured;
    /// <summary>Transmission stopped (key released, gate closed, mic closed): the encoder drops its part-frame.</summary>
    public event Action? TransmitEnded;

    public MicMode Mode { get; set; } = MicMode.PushToTalk;
    /// <summary>Open-mic gate, 0..1 RMS.</summary>
    public float Gate { get; set; } = 0.025f;
    /// <summary>The last block's level, 0..1 (smoothed), for the meter.</summary>
    public float Level { get; private set; }
    /// <summary>True while your voice is going out (push-to-talk held, or the open mic above its gate).</summary>
    public bool Transmitting { get; private set; }
    /// <summary>Play your own mic back to you, to check it.</summary>
    public bool HearSelf { get; set; }
    /// <summary>No input device, or the mic could not be opened.</summary>
    public string? Problem { get; private set; }

    /// <summary>Opens the mic while true (in a lobby or a match with voice on); closes it when false.</summary>
    public bool Active
    {
        get => _active;
        set
        {
            if (value == _active) return;
            _active = value;
            if (value) Open(); else Close();
        }
    }

    void Open()
    {
        Problem = null;
        if (DisplayServer.GetName() == "headless" || AudioServer.GetInputDeviceList().Length == 0)
        {
            Problem = "No microphone found.";
            return;
        }
        int bus = AudioServer.GetBusIndex(BusName);
        if (bus < 0)
        {
            AudioServer.AddBus();
            bus = AudioServer.BusCount - 1;
            AudioServer.SetBusName(bus, BusName);
            AudioServer.AddBusEffect(bus, new AudioEffectCapture { BufferLength = 0.25f });
            AudioServer.SetBusMute(bus, true);   // captured, never played into the speakers
        }
        _capture = AudioServer.GetBusEffect(bus, 0) as AudioEffectCapture;
        _mic = new AudioStreamPlayer { Stream = new AudioStreamMicrophone(), Bus = BusName };
        AddChild(_mic);
        _mic.Play();
        _loopback = new AudioStreamPlayer { Stream = new AudioStreamGenerator { MixRate = AudioServer.GetMixRate(), BufferLength = 0.2f } };
        AddChild(_loopback);
        _loopback.Play();
        _loopPlayback = _loopback.GetStreamPlayback() as AudioStreamGeneratorPlayback;
        if (_capture == null) Problem = "The microphone could not be opened.";
    }

    void Close()
    {
        _mic?.QueueFree();
        _loopback?.QueueFree();
        _mic = null;
        _loopback = null;
        _loopPlayback = null;
        _capture?.ClearBuffer();
        Level = 0;
        if (Transmitting) TransmitEnded?.Invoke();
        Transmitting = false;
    }

    public override void _Process(double delta)
    {
        if (!_active || _capture == null) return;
        int frames = _capture.GetFramesAvailable();
        if (frames <= 0) { Level = Mathf.Lerp(Level, 0, 0.2f); return; }
        var stereo = _capture.GetBuffer(frames);
        var mono = new float[stereo.Length];
        double sum = 0;
        for (int i = 0; i < stereo.Length; i++)
        {
            float s = (stereo[i].X + stereo[i].Y) * 0.5f;
            mono[i] = s;
            sum += s * s;
        }
        float rms = (float)Math.Sqrt(sum / Math.Max(1, mono.Length));
        Level = Mathf.Lerp(Level, Math.Min(1, rms * 4), 0.35f);

        bool ptt = Input.IsPhysicalKeyPressed(PushToTalkKey) && DisplayServer.WindowIsFocused();
        if (Mode == MicMode.Open && rms > Gate) _hold = 0.35f;   // the gate holds a moment after you stop
        else _hold = Math.Max(0, _hold - (float)delta);
        bool was = Transmitting;
        Transmitting = Mode switch
        {
            MicMode.PushToTalk => ptt,
            MicMode.Open => _hold > 0,
            _ => false,
        };
        if (was && !Transmitting) TransmitEnded?.Invoke();
        if (Transmitting) FrameCaptured?.Invoke(mono);
        if (HearSelf && _loopPlayback != null)
        {
            int room = _loopPlayback.GetFramesAvailable();
            for (int i = 0; i < Math.Min(room, stereo.Length); i++) _loopPlayback.PushFrame(stereo[i]);
        }
    }

    public override void _ExitTree() => Close();
}
