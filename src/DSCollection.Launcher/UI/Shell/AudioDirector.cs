using DSCollection.Core.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The shell's sound: each world's music (from its theme folder) crossfaded over 2.5 s on two players, a bonfire
/// crackle under it, and the menu sounds. Without theme files the music is silent and the menu sounds are
/// synthesized soft chimes. Buses: Music and Effects, both under Master, driven by the Settings sliders.
/// </summary>
public partial class AudioDirector : Node
{
    const float MusicFadeSeconds = 2.5f;
    const float SilentDb = -60f;

    AudioStreamPlayer _a = null!, _b = null!;
    AudioStreamPlayer _ambience = null!, _ui = null!;
    AudioStream _move = null!, _confirm = null!, _back = null!, _start = null!, _travel = null!;
    Game? _world;
    // The track that is playing: the world's own, or the locked one.
    Game? _track;
    Game? _lock;
    bool _ambienceOn = true;
    // The music bus as the settings set it, and how much of it plays: 1, or 0 while a game is on (SetGameActive).
    float _musicLinear = 1, _duck = 1;
    bool _gameActive;
    Tween? _duckTween;

    public override void _Ready()
    {
        EnsureBus("Music");
        EnsureBus("Effects");
        _a = new AudioStreamPlayer { Bus = "Music", VolumeDb = SilentDb };
        _b = new AudioStreamPlayer { Bus = "Music", VolumeDb = SilentDb };
        _ambience = new AudioStreamPlayer { Bus = "Effects", VolumeDb = -14, Stream = Synth.BonfireLoop() };
        _ui = new AudioStreamPlayer { Bus = "Effects", MaxPolyphony = 4 };
        AddChild(_a);
        AddChild(_b);
        AddChild(_ambience);
        AddChild(_ui);
        LoadSounds();
        _travel = ThemeAssets.CommonSound("travel") ?? Synth.Whoosh(1.8f);
    }

    /// <summary>
    /// The menu sounds: themes\common\ui_move/ui_confirm/ui_back/ui_start (the player's own, or DS3's own imported by
    /// MenuSoundImporter), else the synthesized chimes. Called again when an import lands.
    /// </summary>
    public void LoadSounds()
    {
        _move = ThemeAssets.CommonSound("ui_move") ?? Synth.Chime(1320, 0.07f, 0.16f);
        _confirm = ThemeAssets.CommonSound("ui_confirm") ?? Synth.Chime(660, 0.45f, 0.28f, 990);
        _back = ThemeAssets.CommonSound("ui_back") ?? Synth.Chime(880, 0.12f, 0.16f);
        _start = ThemeAssets.CommonSound("ui_start") ?? _confirm;
    }

    static void EnsureBus(string name)
    {
        if (AudioServer.GetBusIndex(name) >= 0) return;
        AudioServer.AddBus();
        int i = AudioServer.BusCount - 1;
        AudioServer.SetBusName(i, name);
        AudioServer.SetBusSend(i, "Master");
    }

    public void ApplyVolumes(UiSettings ui)
    {
        SetBus("Master", ui.MasterVolume);
        _musicLinear = ui.MusicOn ? ui.MusicVolume : 0;
        ApplyDuck(_duck);
        SetBus("Effects", ui.EffectsVolume);
        _ambienceOn = ui.BonfireAmbience;
        if (_lock != ui.MusicLock)
        {
            _lock = ui.MusicLock;
            if (_world is Game w) Crossfade(_lock ?? w);
        }
        if (_ambienceOn && !_ambience.Playing) _ambience.Play();
        if (!_ambienceOn) _ambience.Stop();
    }

    static void SetBus(string name, float linear)
    {
        int i = AudioServer.GetBusIndex(name);
        if (i < 0) return;
        AudioServer.SetBusVolumeDb(i, Mathf.LinearToDb(Mathf.Max(linear, 0.0001f)));
        AudioServer.SetBusMute(i, linear <= 0.001f);
    }

    /// <summary>
    /// A game is on (from the Travel until it closes, the in-game launcher included): the music and the bonfire fade
    /// out over 1.5 s and stay silent. Off: they fade back in over 2 s to the player's own volume (none when muted).
    /// UI sounds are unaffected. Same state again: nothing.
    /// </summary>
    public void SetGameActive(bool active, float seconds = -1)
    {
        if (active == _gameActive) return;
        _gameActive = active;
        if (seconds < 0) seconds = active ? 1.5f : 2f;
        _duckTween?.Kill();
        _duckTween = CreateTween();
        _duckTween.TweenMethod(Callable.From<float>(ApplyDuck), _duck, active ? 0f : 1f, Mathf.Max(seconds, 0.01f))
            .SetTrans(Tween.TransitionType.Sine).SetEase(active ? Tween.EaseType.In : Tween.EaseType.Out);
        GD.Print($"Audio: game {(active ? "on, music fading out" : "off, music fading in")}");
    }

    public bool GameActive => _gameActive;

    /// <summary>What the music bus plays at now (linear, 0..1): the player's volume times the game fade.</summary>
    public float MusicLevel => _musicLinear * _duck;

    void ApplyDuck(float duck)
    {
        _duck = duck;
        SetBus("Music", _musicLinear * duck);
        _ambience.VolumeDb = -14 + Mathf.LinearToDb(Mathf.Max(duck, 0.0001f));
    }

    /// <summary>Crossfades to the world's music (or keeps the locked track). Same track: nothing.</summary>
    public void PlayWorld(Game game)
    {
        _world = game;
        Crossfade(_lock ?? game);
    }

    void Crossfade(Game track)
    {
        if (_track == track) return;
        _track = track;
        var stream = ThemeAssets.Music(track);
        var (incoming, outgoing) = _a.Playing && _a.VolumeDb > SilentDb + 1 ? (_b, _a) : (_a, _b);
        var tween = CreateTween().SetParallel();
        if (outgoing.Playing)
            tween.TweenProperty(outgoing, "volume_db", SilentDb, MusicFadeSeconds).SetTrans(Tween.TransitionType.Sine);
        if (stream != null)
        {
            incoming.Stream = stream;
            incoming.VolumeDb = SilentDb;
            incoming.Play();
            tween.TweenProperty(incoming, "volume_db", 0f, MusicFadeSeconds).SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.Out);
        }
        tween.Chain().TweenCallback(Callable.From(() => { if (outgoing.VolumeDb <= SilentDb + 0.5f) outgoing.Stop(); }));
    }

    /// <summary>The music bus's current peak (dB, louder channel): about -200 when nothing sounds.</summary>
    public float MusicPeakDb
    {
        get
        {
            int i = AudioServer.GetBusIndex("Music");
            return i < 0 ? -200 : Mathf.Max(AudioServer.GetBusPeakVolumeLeftDb(i, 0), AudioServer.GetBusPeakVolumeRightDb(i, 0));
        }
    }

    /// <summary>A world's music file just arrived (the importer): fades it in when that world's track is the one wanted now.</summary>
    public void MusicArrived(Game game)
    {
        if (_world is not Game w || (_lock ?? w) != game) return;
        _track = null;
        Crossfade(game);
    }

    /// <summary>Fades everything down, e.g. while a game takes over.</summary>
    public void FadeOutAll(float seconds = 1.5f)
    {
        var tween = CreateTween().SetParallel();
        foreach (var p in new[] { _a, _b, _ambience })
            if (p.Playing) tween.TweenProperty(p, "volume_db", SilentDb, seconds);
    }

    public void Restore()
    {
        _track = null;
        _ambience.VolumeDb = -14;
        if (_world is Game g) PlayWorld(g);
    }

    public void Move() => Play(_move, -8, "ui_move");
    public void Confirm() => Play(_confirm, -4, "ui_confirm");
    public void Back() => Play(_back, -6, "ui_back");
    /// <summary>"Press any button" on the title screen.</summary>
    public void Start() => Play(_start, -2, "ui_start");
    public void Travel() => Play(_travel, -2);

    void Play(AudioStream s, float db, string? what = null)
    {
        // Test runs: which menu sound played, and whether it is a theme file (DS3's own once imported) or the chime.
        if (what != null && DevHooks.Enabled)
            GD.Print($"Audio: {what} ({(File.Exists(Path.Combine(ThemeAssets.Common, what + ".wav")) ? "theme file" : "built-in")})");
        _ui.Stream = s;
        _ui.VolumeDb = db;
        _ui.Play();
    }

    /// <summary>Small synthesized sounds, so the shell is never silent without theme files.</summary>
    static class Synth
    {
        const int Rate = 44100;

        static AudioStreamWav Wav(float[] samples, bool loop = false)
        {
            var bytes = new byte[samples.Length * 2];
            for (int i = 0; i < samples.Length; i++)
            {
                short v = (short)(Mathf.Clamp(samples[i], -1f, 1f) * 32000);
                bytes[2 * i] = (byte)(v & 0xff);
                bytes[2 * i + 1] = (byte)((v >> 8) & 0xff);
            }
            var wav = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = Rate, Stereo = false, Data = bytes };
            if (loop)
            {
                wav.LoopMode = AudioStreamWav.LoopModeEnum.Forward;
                wav.LoopBegin = 0;
                wav.LoopEnd = samples.Length;
            }
            return wav;
        }

        /// <summary>A bell-like tone: fundamental plus a soft inharmonic partial, exponential decay.</summary>
        public static AudioStreamWav Chime(float freq, float seconds, float gain, float second = 0)
        {
            int n = (int)(Rate * seconds);
            var s = new float[n];
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / Rate;
                float env = Mathf.Exp(-t * 9f / seconds) * Mathf.Min(1f, t * 400f);
                float v = Mathf.Sin(Mathf.Tau * freq * t) + 0.35f * Mathf.Sin(Mathf.Tau * freq * 2.76f * t) * Mathf.Exp(-t * 20f);
                if (second > 0 && t > seconds * 0.18f)
                {
                    float t2 = t - seconds * 0.18f;
                    v += 0.8f * Mathf.Sin(Mathf.Tau * second * t2) * Mathf.Exp(-t2 * 7f / seconds);
                }
                s[i] = v * env * gain;
            }
            return Wav(s);
        }

        /// <summary>A low rising rush of filtered noise: the travel sound.</summary>
        public static AudioStreamWav Whoosh(float seconds)
        {
            int n = (int)(Rate * seconds);
            var s = new float[n];
            var rng = new Random(7);
            float lp = 0, lp2 = 0;
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / n;
                float cutoff = 0.01f + 0.08f * t;
                lp += cutoff * ((float)rng.NextDouble() * 2 - 1 - lp);
                lp2 += cutoff * (lp - lp2);
                float env = Mathf.Sin(Mathf.Pi * Mathf.Pow(t, 0.7f));
                float tone = Mathf.Sin(Mathf.Tau * (55 + 30 * t) * i / Rate) * 0.25f;
                s[i] = (lp2 * 3.5f + tone) * env * 0.6f;
            }
            return Wav(s);
        }

        /// <summary>Ten seconds of fire: brown-noise roar with random crackles, crossfaded so it loops seamlessly.</summary>
        public static AudioStreamWav BonfireLoop()
        {
            const float seconds = 10f;
            int n = (int)(Rate * seconds), fade = Rate / 2;
            var s = new float[n + fade];
            var rng = new Random(1234);
            float brown = 0, lp = 0;
            for (int i = 0; i < s.Length; i++)
            {
                brown = Mathf.Clamp(brown + ((float)rng.NextDouble() * 2 - 1) * 0.02f, -1, 1) * 0.998f;
                lp += 0.05f * (brown - lp);
                s[i] = lp * 0.9f;
            }
            // Crackles: short decaying bursts of bright noise.
            int pops = (int)(seconds * 9);
            for (int k = 0; k < pops; k++)
            {
                int at = rng.Next(s.Length - 3000);
                float amp = 0.15f + (float)rng.NextDouble() * (rng.NextDouble() < 0.1 ? 0.6f : 0.25f);
                int len = 200 + rng.Next(1800);
                float hp = 0, prev = 0;
                for (int j = 0; j < len; j++)
                {
                    float w = (float)rng.NextDouble() * 2 - 1;
                    hp = 0.7f * (hp + w - prev);
                    prev = w;
                    s[at + j] += hp * amp * Mathf.Exp(-j * 6f / len);
                }
            }
            var loop = new float[n];
            for (int i = 0; i < n; i++)
            {
                if (i < fade)
                {
                    float x = (float)i / fade;
                    loop[i] = s[i] * x + s[n + i] * (1 - x);
                }
                else loop[i] = s[i];
            }
            return Wav(loop, loop: true);
        }
    }
}
