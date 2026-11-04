using System.Collections.Concurrent;
using DSCollection.Launcher.Model.Pvp;
using Godot;

namespace DSCollection.Launcher.UI.Pvp;

/// <summary>
/// Other players' voices: one Opus decoder and one streaming player per speaker, fed from packets that may arrive on any
/// thread (<see cref="Enqueue"/>). A speaker who has been quiet for a while gives their player back.
/// </summary>
public partial class VoicePlayback : Node
{
    sealed class Speaker(VoiceDecoder decoder, AudioStreamPlayer player, AudioStreamGeneratorPlayback playback)
    {
        public VoiceDecoder Decoder { get; } = decoder;
        public AudioStreamPlayer Player { get; } = player;
        public AudioStreamGeneratorPlayback Playback { get; } = playback;
        public double Quiet;
    }

    readonly ConcurrentQueue<(string From, byte[] Opus)> _incoming = new();
    readonly Dictionary<string, Speaker> _speakers = [];

    /// <summary>Linear volume for every voice, 0..2.</summary>
    public float Volume { get; set; } = 1;

    public void Enqueue(string from, byte[] opus)
    {
        // A backlog (the page not processing, e.g. minimised) is dropped rather than played late.
        if (_incoming.Count < 200) _incoming.Enqueue((from, opus));
    }

    public override void _Process(double delta)
    {
        while (_incoming.TryDequeue(out var packet))
        {
            var speaker = SpeakerFor(packet.From);
            if (speaker == null) continue;
            speaker.Quiet = 0;
            var samples = speaker.Decoder.Decode(packet.Opus);
            int room = speaker.Playback.GetFramesAvailable();
            int n = Math.Min(room, samples.Length);
            for (int i = 0; i < n; i++) speaker.Playback.PushFrame(new Vector2(samples[i], samples[i]) * Volume);
        }
        foreach (var (id, s) in _speakers.ToList())
        {
            s.Quiet += delta;
            if (s.Quiet > 10) { s.Player.QueueFree(); _speakers.Remove(id); }
        }
    }

    Speaker? SpeakerFor(string id)
    {
        if (_speakers.TryGetValue(id, out var s)) return s;
        if (DisplayServer.GetName() == "headless") return null;
        int rate = (int)AudioServer.GetMixRate();
        var player = new AudioStreamPlayer { Stream = new AudioStreamGenerator { MixRate = rate, BufferLength = 0.3f } };
        AddChild(player);
        player.Play();
        if (player.GetStreamPlayback() is not AudioStreamGeneratorPlayback playback) { player.QueueFree(); return null; }
        return _speakers[id] = new Speaker(new VoiceDecoder(rate), player, playback);
    }

    /// <summary>Stops every voice (leaving a lobby).</summary>
    public void Clear()
    {
        _incoming.Clear();
        foreach (var s in _speakers.Values) s.Player.QueueFree();
        _speakers.Clear();
    }
}
