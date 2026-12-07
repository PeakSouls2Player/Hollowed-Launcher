using System.Text;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-sound mAA_BB_00_00 [--data DIR]: a DS2 map's music and ambience as its DS3 slot's sound banks. Both games ship
/// FMOD FSB5 Vorbis banks with the same naming (a = ambience, m = music, y = the "x" bank's loop); DS3 encrypts its
/// banks (FsbInfo.Keys[0]), DS2 doesn't. DS3 plays an MSB Sound region's event "a&lt;ID&gt;" (Environment) or "m&lt;ID&gt;" (BGM)
/// from the area's stream bank fdp_smAA (vanilla Firelink: BGM region 400100001 -> m400100001 in fdp_sm40). Rules
/// (Rules\sound.tsv: slot, DS3 template area, template sample, DS2 sample):
/// - fdp_sm{TT}.fev = the template area's event project with its bank name moved (same-length byte replace: events,
///   sounds and waves keep the template's names, so the template's events play our samples);
/// - fdp_sm{TT}.fsb = the template bank rebuilt: each listed sample's audio (FSB5 sample header + its Vorbis chunks +
///   data) replaced by the DS2 sample, keeping the template sample's name; the rest unchanged; then encrypted;
/// - fdp_xm{TT}.fsb = the DS2 x bank's loop under the template's sample name (y960000000), encrypted;
/// - ds2-msb adds the regions (BGM / Environment boxes over the whole map with the template event IDs).
/// </summary>
public static class Ds2Sound
{
    sealed record Sample(string Name, ulong Header, byte[] Chunks, byte[] Data);

    public static int Run(string[] args)
    {
        string map = args[1], data = Ds2Collision.DefaultData;
        for (int i = 2; i < args.Length; i++) if (args[i] == "--data") data = args[++i];
        string target = MapIds.Target("ds2-" + map), tt = target[1..3];
        string ds2Area = $"{map[1..3]}{map[4..6]}";                       // m10_04 -> 1004
        var rules = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "sound.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => c[0] == target).ToList();
        if (rules.Count == 0) { Console.WriteLine($"no Rules\\sound.tsv rows for {target}"); return 2; }
        string tmplArea = rules[0][1];
        string snd3 = Path.Combine(Program.DataDir, "sound"), outDir = Path.Combine(Program.BuildDir, "sound");
        Directory.CreateDirectory(outDir);

        var ds2Bank = Read(File.ReadAllBytes(Path.Combine(data, "sound", $"frpg2_sm{ds2Area}.fsb")), out _);
        var tmpl = Read(FsbInfo.Decrypt(File.ReadAllBytes(Path.Combine(snd3, $"fdp_sm{tmplArea}.fsb")), FsbInfo.Keys[0]), out int ver, out byte[] tail);
        int replaced = 0;
        foreach (var r in rules.Where(r => r[2].Length > 0))
        {
            int k = tmpl.FindIndex(s => s.Name == r[2]);
            var src = ds2Bank.FirstOrDefault(s => s.Name == r[3]);
            if (k < 0 || src == null) { Console.WriteLine($"  rule {r[2]} <- {r[3]}: {(k < 0 ? "template sample" : "DS2 sample")} not found"); continue; }
            tmpl[k] = src with { Name = r[2] };
            replaced++;
        }
        File.WriteAllBytes(Path.Combine(outDir, $"fdp_sm{tt}.fsb"), FsbInfo.Encrypt(Write(tmpl, ver, tail), FsbInfo.Keys[0]));
        // event project: bank name moved (fdp_sm40 -> fdp_sm53, same length)
        byte[] fev = File.ReadAllBytes(Path.Combine(snd3, $"fdp_sm{tmplArea}.fev"));
        int moved = ReplaceAll(fev, $"sm{tmplArea}", $"sm{tt}");
        File.WriteAllBytes(Path.Combine(outDir, $"fdp_sm{tt}.fev"), fev);
        File.Copy(Path.Combine(snd3, $"fdp_sm{tmplArea}.itl"), Path.Combine(outDir, $"fdp_sm{tt}.itl"), true);

        // x bank: DS2's loop under the slot's own sample name
        string xm = Path.Combine(snd3, $"fdp_xm{tt}.fsb");
        if (File.Exists(xm))
        {
            var x3 = Read(FsbInfo.Decrypt(File.ReadAllBytes(xm), FsbInfo.Keys[0]), out int xver, out byte[] xtail);
            var x2 = Read(File.ReadAllBytes(Path.Combine(data, "sound", $"frpg2_xm{ds2Area}.fsb")), out _);
            if (x3.Count == 1 && x2.Count >= 1)
            {
                File.WriteAllBytes(Path.Combine(outDir, $"fdp_xm{tt}.fsb"), FsbInfo.Encrypt(Write(new() { x2[0] with { Name = x3[0].Name } }, xver, xtail), FsbInfo.Keys[0]));
                Console.WriteLine($"  fdp_xm{tt}: {x3[0].Name} <- DS2 {x2[0].Name}");
            }
        }
        // check: what we wrote reads back
        var back = Read(FsbInfo.Decrypt(File.ReadAllBytes(Path.Combine(outDir, $"fdp_sm{tt}.fsb")), FsbInfo.Keys[0]), out _);
        Console.WriteLine($"{map} sound -> fdp_sm{tt} (template fdp_sm{tmplArea}, {moved} name refs moved): {replaced} samples replaced with DS2's; bank reads back with {back.Count} samples ({string.Join(", ", rules.Where(r => r[2].Length > 0).Select(r => $"{r[2]}<-{r[3]}"))})");
        return 0;
    }

    static int ReplaceAll(byte[] b, string from, string to)
    {
        byte[] f = Encoding.ASCII.GetBytes(from), t = Encoding.ASCII.GetBytes(to); int n = 0;
        for (int i = 0; i + f.Length <= b.Length; i++)
            if (b.AsSpan(i, f.Length).SequenceEqual(f)) { t.CopyTo(b, i); n++; }
        return n;
    }

    /// <summary>FSB5 samples: packed header, raw extra chunks, name, audio bytes.</summary>
    static List<Sample> Read(byte[] d, out int ver) => Read(d, out ver, out _);

    static List<Sample> Read(byte[] d, out int ver, out byte[] tail)
    {
        ver = BitConverter.ToInt32(d, 4);
        tail = d[28..(ver == 0 ? 64 : 60)];                // FSB5 header after the codec: flags + hash, kept from the source
        int count = BitConverter.ToInt32(d, 8), shSize = BitConverter.ToInt32(d, 12), nameSize = BitConverter.ToInt32(d, 16), dataSize = BitConverter.ToInt32(d, 20);
        int hdr = ver == 0 ? 64 : 60, p = hdr, nameBase = hdr + shSize, dataBase = hdr + shSize + nameSize;
        var raw = new List<(ulong H, byte[] Chunks, long Off)>();
        for (int i = 0; i < count; i++)
        {
            ulong h = BitConverter.ToUInt64(d, p); p += 8;
            int cs = p; bool next = (h & 1) != 0;
            while (next) { uint c = BitConverter.ToUInt32(d, p); next = (c & 1) != 0; p += 4 + (int)((c >> 1) & 0xFFFFFF); }
            raw.Add((h, d[cs..p], (long)((h >> 7) & 0x7FFFFFF) * 32));
        }
        var list = new List<Sample>();
        for (int i = 0; i < count; i++)
        {
            string name = "";
            if (nameSize > 0) { int s = nameBase + BitConverter.ToInt32(d, nameBase + i * 4); name = Encoding.ASCII.GetString(d, s, Array.IndexOf(d, (byte)0, s) - s); }
            // data offsets aren't always in sample order (DS2's 794-sample bank): a sample ends at the next higher offset
            long start = raw[i].Off;
            long end = raw.Select(x => x.Off).Where(o => o > start).DefaultIfEmpty(Math.Min(dataSize, d.Length - dataBase)).Min();
            if (dataBase + end > d.Length || start > end) throw new InvalidDataException($"sample {i} {name}: data {start}..{end} outside the bank ({d.Length - dataBase} bytes of data)");
            list.Add(new Sample(name, raw[i].H, raw[i].Chunks, d[(int)(dataBase + start)..(int)(dataBase + end)]));
        }
        return list;
    }

    static byte[] Write(List<Sample> samples, int ver, byte[]? tail = null)
    {
        // sample headers (offsets in 32-byte units), names table, data (each sample padded to 32 bytes)
        var sh = new MemoryStream(); var data = new MemoryStream();
        foreach (var s in samples)
        {
            long off = data.Length;
            ulong h = (s.Header & ~(0x7FFFFFFUL << 7)) | ((ulong)(off / 32) << 7);   // FSB5: offset/32 in bits 7..33 (vgmstream)
            sh.Write(BitConverter.GetBytes(h)); sh.Write(s.Chunks);
            data.Write(s.Data);
            while (data.Length % 32 != 0) data.WriteByte(0);
        }
        while (sh.Length % 16 != 0) sh.WriteByte(0);
        var names = new MemoryStream(); var offs = new List<int>();
        var strings = new MemoryStream();
        foreach (var s in samples) { offs.Add(samples.Count * 4 + (int)strings.Length); strings.Write(Encoding.ASCII.GetBytes(s.Name)); strings.WriteByte(0); }
        foreach (int o in offs) names.Write(BitConverter.GetBytes(o));
        strings.Position = 0; strings.CopyTo(names);
        while (names.Length % 16 != 0) names.WriteByte(0);
        var o2 = new MemoryStream(); var w = new BinaryWriter(o2);
        w.Write(Encoding.ASCII.GetBytes("FSB5")); w.Write(ver); w.Write(samples.Count); w.Write((int)sh.Length); w.Write((int)names.Length); w.Write((int)data.Length);
        w.Write(15);                                        // codec: Vorbis (both games)
        w.Write(tail ?? new byte[(ver == 0 ? 64 : 60) - 28]);
        w.Write(sh.ToArray()); w.Write(names.ToArray()); w.Write(data.ToArray());
        return o2.ToArray();
    }
}
