using System.Text;

namespace BonfireCollection.Commands;

/// <summary>
/// fsb-info FILE.fsb [--key KEY] [--out DECRYPTED.fsb]: FMOD Ex sound bank (FSB4) header: sample count, codec flags,
/// each sample's name, length, frequency, channels. FromSoft encrypts their banks with FMOD's own scheme (each byte's
/// bits reversed, then XOR with the key, repeating); keys: DS3 "FDPrVuT4fAFvdHJYAgyMzRF4EcBAnKg", DS2 "DFm3t4lFTW"
/// (tried in turn when --key is not given; the right one yields "FSB4").
/// </summary>
public static class FsbInfo
{
    public static readonly string[] Keys = { "FDPrVuT4fAFvdHJYAgyMzRF4EcBAnKg", "DFm3t4lFTW" };

    public static byte[] Decrypt(byte[] data, string key)
    {
        var o = new byte[data.Length];
        byte[] k = Encoding.ASCII.GetBytes(key);
        for (int i = 0; i < data.Length; i++) o[i] = (byte)(Reverse(data[i]) ^ k[i % k.Length]);
        return o;
    }

    public static byte[] Encrypt(byte[] data, string key)
    {
        var o = new byte[data.Length];
        byte[] k = Encoding.ASCII.GetBytes(key);
        for (int i = 0; i < data.Length; i++) o[i] = Reverse((byte)(data[i] ^ k[i % k.Length]));
        return o;
    }

    /// <summary>FSB5 header (FMOD low-level bank): version, sample count, header/name/data sizes, codec, and per sample
    /// (64-bit packed: next-chunk flag, frequency index, channels, data offset x16 (or x32), sample count) + name.</summary>
    static void Fsb5(byte[] d)
    {
        int ver = BitConverter.ToInt32(d, 4), count = BitConverter.ToInt32(d, 8), shSize = BitConverter.ToInt32(d, 12), nameSize = BitConverter.ToInt32(d, 16), dataSize = BitConverter.ToInt32(d, 20);
        int codec = BitConverter.ToInt32(d, 24);
        int hdr = ver == 0 ? 64 : 60;
        string[] codecs = { "none", "PCM8", "PCM16", "PCM24", "PCM32", "PCMFLOAT", "GCADPCM", "IMAADPCM", "VAG", "HEVAG", "XMA", "MPEG", "CELT", "AT9", "XWMA", "VORBIS", "FADPCM" };
        Console.WriteLine($"  FSB5 v{ver}: {count} samples, codec {(codec < codecs.Length ? codecs[codec] : codec.ToString())}, sample headers {shSize}, names {nameSize}, data {dataSize}");
        int[] freqs = { 4000, 8000, 11000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 96000 };
        int p = hdr; int nameBase = hdr + shSize;
        for (int i = 0; i < count; i++)
        {
            ulong h = BitConverter.ToUInt64(d, p); p += 8;
            bool next = (h & 1) != 0; int fi = (int)((h >> 1) & 0xF); int ch = new[] { 1, 2, 6, 8 }[(int)((h >> 5) & 3)]; long off = (long)((h >> 7) & 0x7FFFFFF) * 32; long samples = (long)(h >> 34);
            while (next) { uint c = BitConverter.ToUInt32(d, p); next = (c & 1) != 0; int clen = (int)((c >> 1) & 0xFFFFFF); int ctype = (int)(c >> 25); if (ctype == 1) ch = d[p + 4]; p += 4 + clen; }
            string name = "";
            if (nameSize > 0) { int no = BitConverter.ToInt32(d, nameBase + i * 4); int s = nameBase + no; int e = Array.IndexOf(d, (byte)0, s); name = Encoding.ASCII.GetString(d, s, e - s); }
            if (i < 15 || i == count - 1) Console.WriteLine($"  [{i}] {name} {(fi < freqs.Length ? freqs[fi] : fi)} Hz ch {ch} samples {samples} ({samples / (double)(fi < freqs.Length ? freqs[fi] : 44100):0.0} s) data@{off}");
        }
    }

    static byte Reverse(byte b) { b = (byte)((b * 0x0202020202UL & 0x010884422010UL) % 1023); return b; }

    public static int Run(string[] args)
    {
        byte[] raw = File.ReadAllBytes(args[1]);
        string? key = null, outPath = null;
        for (int i = 2; i < args.Length; i++) { if (args[i] == "--key") key = args[++i]; else if (args[i] == "--out") outPath = args[++i]; }
        byte[] d = raw;
        if (Encoding.ASCII.GetString(raw, 0, 3) != "FSB")
        {
            foreach (string k in key != null ? new[] { key } : Keys)
            {
                var t = Decrypt(raw.AsSpan(0, Math.Min(raw.Length, 64)).ToArray(), k);
                if (Encoding.ASCII.GetString(t, 0, 3) == "FSB") { key = k; d = Decrypt(raw, k); break; }
            }
        }
        string magic = Encoding.ASCII.GetString(d, 0, 4);
        Console.WriteLine($"{Path.GetFileName(args[1])}: {magic} (key {key ?? "none"})");
        if (magic == "FSB5") { Fsb5(d); if (outPath != null) File.WriteAllBytes(outPath, d); return 0; }
        if (magic != "FSB4") return 2;
        int count = BitConverter.ToInt32(d, 4), shdr = BitConverter.ToInt32(d, 8), dataSize = BitConverter.ToInt32(d, 12);
        uint ver = BitConverter.ToUInt32(d, 16), mode = BitConverter.ToUInt32(d, 20);
        Console.WriteLine($"  samples {count}, header {shdr} bytes, data {dataSize} bytes, version {ver:X}, mode {mode:X}");
        int p = 48;
        for (int i = 0; i < count && p < 48 + shdr; i++)
        {
            int size = BitConverter.ToUInt16(d, p);
            string name = Encoding.ASCII.GetString(d, p + 2, 30).TrimEnd('\0');
            uint samples = BitConverter.ToUInt32(d, p + 32), comp = BitConverter.ToUInt32(d, p + 36);
            uint loopStart = BitConverter.ToUInt32(d, p + 40), loopEnd = BitConverter.ToUInt32(d, p + 44), smode = BitConverter.ToUInt32(d, p + 48);
            int freq = BitConverter.ToInt32(d, p + 52); int chans = BitConverter.ToUInt16(d, p + 62);
            if (i < 12 || i == count - 1) Console.WriteLine($"  [{i}] {name} samples {samples} bytes {comp} loop {loopStart}-{loopEnd} mode {smode:X} {freq} Hz ch {chans}");
            p += size;
        }
        if (outPath != null) { File.WriteAllBytes(outPath, d); Console.WriteLine($"  decrypted -> {outPath}"); }
        return 0;
    }
}
