using DSCollection.Launcher.Model.Pvp;

namespace DSCollection.Launcher.Model.Tests.Pvp;

public sealed class VoiceCodecTests
{
    static float[] Tone(int rate, double seconds, double hz = 440) =>
        Enumerable.Range(0, (int)(rate * seconds)).Select(i => (float)(0.3 * Math.Sin(2 * Math.PI * hz * i / rate))).ToArray();

    [Fact]
    public void Resampler_keeps_the_rate_ratio_across_blocks()
    {
        var r = new Resampler(44100, 48000);
        var output = new List<float>();
        var tone = Tone(44100, 1);
        for (int i = 0; i < tone.Length; i += 512) r.Process(tone.AsSpan(i, Math.Min(512, tone.Length - i)), output);
        Assert.InRange(output.Count, 47990, 48001);
    }

    [Fact]
    public void A_tone_survives_encode_and_decode()
    {
        var enc = new VoiceEncoder(44100);
        var dec = new VoiceDecoder(44100);
        var tone = Tone(44100, 0.5);
        var packets = new List<byte[]>();
        // Godot hands over uneven blocks; the encoder frames them at 20 ms.
        for (int i = 0; i < tone.Length; i += 735) packets.AddRange(enc.Encode(tone.AsSpan(i, Math.Min(735, tone.Length - i))));
        Assert.InRange(packets.Count, 23, 25);
        Assert.All(packets, p => Assert.InRange(p.Length, 10, 200));

        var heard = packets.SelectMany(p => dec.Decode(p)).ToArray();
        Assert.InRange(heard.Length, 23 * 882 - 10, 25 * 882 + 10);
        // After the codec's start-up, the level is close to the tone's (RMS 0.3/√2 ≈ 0.21).
        var tail = heard.Skip(heard.Length / 2).ToArray();
        double rms = Math.Sqrt(tail.Average(s => s * s));
        Assert.InRange(rms, 0.15, 0.27);
    }

    [Fact]
    public void A_broken_packet_decodes_to_nothing_instead_of_throwing()
    {
        var dec = new VoiceDecoder(48000);
        var result = dec.Decode([0xff, 0xff, 0xff]);
        Assert.NotNull(result);
    }
}
