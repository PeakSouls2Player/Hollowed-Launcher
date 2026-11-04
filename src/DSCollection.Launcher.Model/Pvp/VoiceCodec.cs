using Concentus;
using Concentus.Enums;

namespace DSCollection.Launcher.Model.Pvp;

/// <summary>
/// Arena voice as Opus (Concentus, BSD licence, pure C#): 48 kHz mono, 20 ms frames, ~24 kbit/s with in-band error
/// correction. The launcher's mic runs at the audio mix rate, so audio is resampled on the way in and out.
/// </summary>
public static class VoiceCodec
{
    public const int SampleRate = 48000;
    /// <summary>Samples in one 20 ms frame at 48 kHz.</summary>
    public const int FrameSamples = 960;
    public const int Bitrate = 24000;

    static VoiceCodec() => OpusCodecFactory.AttemptToUseNativeLibrary = false;

    internal static IOpusEncoder NewEncoder()
    {
        var e = OpusCodecFactory.CreateEncoder(SampleRate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
        e.Bitrate = Bitrate;
        e.UseInbandFEC = true;
        e.PacketLossPercent = 5;
        e.SignalType = OpusSignal.OPUS_SIGNAL_VOICE;
        e.Complexity = 5;
        return e;
    }

    internal static IOpusDecoder NewDecoder() => OpusCodecFactory.CreateDecoder(SampleRate, 1);
}

/// <summary>Your voice going out: mono samples at the mic's rate in, Opus packets (one per 20 ms) out.</summary>
public sealed class VoiceEncoder(int inputRate)
{
    readonly IOpusEncoder _opus = VoiceCodec.NewEncoder();
    readonly Resampler _resample = new(inputRate, VoiceCodec.SampleRate);
    readonly List<float> _pending = new(VoiceCodec.FrameSamples * 2);
    readonly byte[] _packet = new byte[1275];

    /// <summary>Adds captured samples; returns the packets for every full frame now buffered.</summary>
    public List<byte[]> Encode(ReadOnlySpan<float> mono)
    {
        _resample.Process(mono, _pending);
        var packets = new List<byte[]>();
        var frame = new float[VoiceCodec.FrameSamples];
        while (_pending.Count >= VoiceCodec.FrameSamples)
        {
            _pending.CopyTo(0, frame, 0, frame.Length);
            _pending.RemoveRange(0, frame.Length);
            int n = _opus.Encode(frame, VoiceCodec.FrameSamples, _packet, _packet.Length);
            if (n > 0) packets.Add(_packet.AsSpan(0, n).ToArray());
        }
        return packets;
    }

    /// <summary>Transmission stopped: drop the part-frame so the next talk starts clean.</summary>
    public void Reset()
    {
        _pending.Clear();
        _resample.Reset();
    }
}

/// <summary>One player's voice coming in: Opus packets in, mono samples at the speaker's rate out.</summary>
public sealed class VoiceDecoder(int outputRate)
{
    readonly IOpusDecoder _opus = VoiceCodec.NewDecoder();
    readonly Resampler _resample = new(VoiceCodec.SampleRate, outputRate);
    readonly float[] _frame = new float[VoiceCodec.FrameSamples * 6];   // up to 120 ms in one packet

    public float[] Decode(ReadOnlySpan<byte> packet)
    {
        int n;
        try { n = _opus.Decode(packet, _frame, _frame.Length, false); }
        catch (Exception e) when (e is OpusException or ArgumentException or IndexOutOfRangeException) { return []; }
        if (n <= 0) return [];
        var output = new List<float>(n * outputRate / VoiceCodec.SampleRate + 2);
        _resample.Process(_frame.AsSpan(0, n), output);
        return output.ToArray();
    }
}

/// <summary>A streaming linear resampler (voice only needs this much); keeps its position between blocks.</summary>
public sealed class Resampler(int fromRate, int toRate)
{
    readonly double _step = (double)fromRate / toRate;
    double _pos;          // position of the next output sample, in input samples, relative to the current block
    float _last;          // the previous block's final sample (index -1)

    public void Process(ReadOnlySpan<float> input, List<float> output)
    {
        if (fromRate == toRate) { foreach (var s in input) output.Add(s); return; }
        // Each output sample sits between input i and i+1; i = -1 is the previous block's last sample.
        while (_pos < input.Length - 1)
        {
            int i = (int)Math.Floor(_pos);
            double f = _pos - i;
            float a = i < 0 ? _last : input[i];
            float b = input[i + 1];
            output.Add((float)(a + (b - a) * f));
            _pos += _step;
        }
        if (input.Length > 0) _last = input[^1];
        _pos -= input.Length;
    }

    public void Reset() { _pos = 0; _last = 0; }
}
