using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using SoulsFormats;

namespace DSCollection.Core.Difficulty;

/// <summary>
/// DS2 SotFS's enc_regulation.bnd.dcx: IV (16) + CWC tag (16) + AES-128-CTR ciphertext of a DCX DFLT BND4. The tag is
/// recomputed on write (the port of Ds2Collection\ds2cipher.py, which the DS2 pack thread builds the pack with).
/// </summary>
public static class Ds2Regulation
{
    static readonly byte[] Key = Convert.FromHexString("40178130DF0A94543309E171ECBF254C");
    static readonly BigInteger P = (BigInteger.One << 127) - 1;

    public static BND4 Read(byte[] file, out byte[] iv)
    {
        if (file.Length < 48) throw new InvalidDataException("the DS2 regulation is cut short");
        iv = file[..16];
        return BND4.Read(Crypt(iv, file.AsSpan(32)));
    }

    public static byte[] Write(BND4 bnd, byte[] iv)
    {
        byte[] cipher = Crypt(iv, bnd.Write());
        var result = new byte[32 + cipher.Length];
        iv.CopyTo(result, 0);
        Tag(iv, cipher).CopyTo(result, 16);
        cipher.CopyTo(result, 32);
        return result;
    }

    /// <summary>Whether the file's stored tag matches its ciphertext.</summary>
    public static bool TagMatches(byte[] file) => file.Length >= 32 && Tag(file[..16], file.AsSpan(32)).AsSpan().SequenceEqual(file.AsSpan(16, 16));

    static byte[] Ecb(ReadOnlySpan<byte> block)
    {
        using var aes = Aes.Create();
        aes.Key = Key;
        var o = new byte[16];
        aes.EncryptEcb(block, o, PaddingMode.None);
        return o;
    }

    static byte[] Crypt(ReadOnlySpan<byte> iv, ReadOnlySpan<byte> data)
    {
        var counter = new byte[16];
        counter[0] = 0x80;
        iv[..11].CopyTo(counter.AsSpan(1));
        counter[15] = 1;
        using var aes = Aes.Create();
        aes.Key = Key;
        var result = new byte[data.Length];
        var ks = new byte[16];
        for (int offset = 0; offset < data.Length; offset += 16)
        {
            aes.EncryptEcb(counter, ks, PaddingMode.None);
            int n = Math.Min(16, data.Length - offset);
            for (int i = 0; i < n; i++) result[offset + i] = (byte)(data[offset + i] ^ ks[i]);
            for (int i = 15; i >= 0 && ++counter[i] == 0; i--) { }
        }
        return result;
    }

    static byte[] Tag(ReadOnlySpan<byte> iv, ReadOnlySpan<byte> cipher)
    {
        var first = new byte[16];
        first[0] = 0xC0;
        var blk = Ecb(first);
        blk[0] &= 0x7F;
        var z = new BigInteger(blk, isUnsigned: true, isBigEndian: true);
        BigInteger acc = 0;
        var chunk = new byte[12];
        void Absorb(ReadOnlySpan<byte> data)
        {
            for (int o = 0; o < data.Length; o += 12)
            {
                Array.Clear(chunk);
                data.Slice(o, Math.Min(12, data.Length - o)).CopyTo(chunk);
                BigInteger a = BitConverter.ToUInt32(chunk, 0), b = BitConverter.ToUInt32(chunk, 4), c = BitConverter.ToUInt32(chunk, 8);
                acc = (acc + ((a << 64) | (b << 32) | c)) * z % P;
            }
        }
        Absorb(iv[..16]);
        Absorb(cipher);
        acc = (acc + (new BigInteger(16) << 64) + cipher.Length) % P;
        var accBytes = new byte[16];
        var raw = acc.ToByteArray(isUnsigned: true, isBigEndian: true);
        raw.CopyTo(accBytes, 16 - raw.Length);
        var r = Ecb(accBytes);
        var c0in = new byte[16];
        c0in[0] = 0x80;
        iv[..11].CopyTo(c0in.AsSpan(1));
        var c0 = Ecb(c0in);
        for (int i = 0; i < 16; i++) r[i] ^= c0[i];
        return r;
    }
}

/// <summary>data/difficulty/ds2-enemies.tsv: EnemyParam row → the highest tier of the areas that spawn it.</summary>
public static class Ds2EnemyTiers
{
    public const string RelativePath = "data/difficulty/ds2-enemies.tsv";

    public static IReadOnlyDictionary<int, int> Load(string? path = null)
    {
        path ??= Common.RepoPaths.FindUp(RelativePath, Common.RepoPaths.Kind.File);
        var d = new Dictionary<int, int>();
        if (path == null || !File.Exists(path)) return d;
        bool header = true;
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (header) { header = false; continue; }
            var c = line.Split('\t');
            d[int.Parse(c[0], CultureInfo.InvariantCulture)] = int.Parse(c[1], CultureInfo.InvariantCulture);
        }
        return d;
    }
}

/// <summary>
/// DS2's half of the difficulty writer. DS2 has no area SpEffect rows: each area spawns its own EnemyParam rows, so a row's
/// tier is the highest tier among the areas that spawn it (data/difficulty/ds2-enemies.tsv) and Scaled/Hard raise its HP
/// (every NG cycle's hitPoint) along DSR's HP curve (×2.7 over seven tiers), so a tier means the same as in DSR.
/// <para>
/// The DS2 pack's owner rebuilds the regulation from the live file and ships it, so the pack must hold its own bytes
/// whenever DS2 is not running: before writing, the file is copied to the ledger folder; <see cref="Restore"/> (after the
/// game exits, at the next launch, Off) copies it back byte for byte when the file is still exactly what was written. A
/// file that changed since (a rebuild) is left alone and the copy dropped.
/// </para>
/// </summary>
public sealed class Ds2DifficultyWriter
{
    /// <summary>DSR's Kiln maxHpRate: seven tiers multiply HP by this.</summary>
    public const double HpCurve = 2.7;

    static readonly string[] HpFields = ["hitPoint", "hitPoint02", "hitPoint03", "hitPoint04", "hitPoint05", "hitPoint06", "hitPoint07", "hitPoint08"];

    readonly string _dir;
    readonly IReadOnlyDictionary<int, int> _tiers;
    readonly string _paramdef;

    /// <param name="ledgerDir">AppDataPaths.Difficulty.</param>
    /// <param name="enemyTiers">From <see cref="Ds2EnemyTiers.Load"/>.</param>
    /// <param name="paramdefDir">data/ref/paramdefs (DS2S/CHR_PARAM.xml).</param>
    public Ds2DifficultyWriter(string ledgerDir, IReadOnlyDictionary<int, int> enemyTiers, string paramdefDir)
    {
        _dir = ledgerDir;
        _tiers = enemyTiers;
        _paramdef = Path.Combine(paramdefDir, "DS2S", "CHR_PARAM.xml");
    }

    string StatePath => Path.Combine(_dir, "ds2.json");
    string CopyPath => Path.Combine(_dir, "ds2-enc_regulation.original");

    sealed record State(string File, string OriginalSha, string WrittenSha);

    static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    /// <summary>Puts the pack's own regulation back if the launcher's scaled copy is still in place. Returns a log line, or null when there was nothing to do.</summary>
    public string? Restore()
    {
        if (!File.Exists(StatePath)) return null;
        var s = JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath))!;
        string line;
        if (!File.Exists(s.File)) line = $"{s.File} is gone; nothing to put back";
        else if (Sha(File.ReadAllBytes(s.File)) != s.WrittenSha) line = "the regulation was rebuilt since; left as it is";
        else
        {
            var original = File.ReadAllBytes(CopyPath);
            if (Sha(original) != s.OriginalSha) throw new InvalidDataException($"{CopyPath} does not match its recorded hash; {s.File} left scaled");
            Overwrite(s.File, original);
            line = "pack regulation put back byte for byte";
        }
        File.Delete(StatePath);
        if (File.Exists(CopyPath)) File.Delete(CopyPath);
        return line;
    }

    /// <summary>Restores first, then writes the scaled regulation for <paramref name="request"/> (nothing for Off or online).</summary>
    public string Apply(string regulation, DifficultyRequest request)
    {
        string? restored = Restore();
        string prefix = restored == null ? "" : restored + "; ";
        if (!File.Exists(regulation)) return prefix + $"no {Path.GetFileName(regulation)}, scaling skipped";
        if (request.IsVanilla || request.Online || request.CharacterTier == null) return prefix + "enemies as shipped";

        byte[] file = File.ReadAllBytes(regulation);
        var bnd = Ds2Regulation.Read(file, out var iv);
        var entry = bnd.Files.FirstOrDefault(f => DifficultyWriter.EntryName(f.Name).Equals("EnemyParam.param", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException("the DS2 regulation has no EnemyParam");
        var param = PARAM.Read(entry.Bytes);
        param.ApplyParamdef(PARAMDEF.XmlDeserialize(_paramdef));
        var raised = new List<int>();
        foreach (var row in param.Rows)
        {
            if (!_tiers.TryGetValue(row.ID, out int r)) continue;
            int t = Math.Max(r, request.Effective(r));
            if (t <= r) continue;
            double factor = AreaScalingRules.Factor(HpCurve, r, t);
            foreach (var f in HpFields)
                if (row[f] is { } cell && Convert.ToInt32(cell.Value) > 1)
                    cell.Value = (int)Math.Round(Convert.ToInt32(cell.Value) * factor);
            raised.Add(row.ID);
        }
        if (raised.Count == 0) return prefix + "no area below the effective tier; enemies as shipped";

        entry.Bytes = ParamRows.Splice(entry.Bytes, param.Write(), raised, param.DetectedSize);
        byte[] written = Ds2Regulation.Write(bnd, iv);
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(CopyPath, file);
        File.WriteAllText(StatePath, JsonSerializer.Serialize(new State(regulation, Sha(file), Sha(written))));
        Overwrite(regulation, written);
        return prefix + $"{raised.Count} enemy rows raised (HP); the pack's own file goes back after the game exits";
    }

    static void Overwrite(string path, byte[] bytes)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
        fs.SetLength(0);
        fs.Write(bytes);
    }
}
