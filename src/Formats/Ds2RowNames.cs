using SoulsFormats;

namespace Lordran.Tools.Formats;

/// <summary>
/// DS2 SotFS regulation params ship with no row names: every row header's name offset is 0 and the file ends at the strings
/// offset (vanilla: 0 names in all 205 params). GearPort's DS2 writers name the rows they add ("GearPort DS3 ...: 1H R1 #1",
/// "[GearPort goods] ...") in UTF-16, which cost 323,654 bytes of the regulation heap on 2026-12-02 (10,462,866 B regulation,
/// vanilla heap cap 10,485,728; scratch\everyitem\ds2-budget). The game never reads them, and no GearPort DS2 step reads them
/// back (they are copied or logged only), so <see cref="Ds2RegulationCipher.WriteBnd"/> strips them from every param before
/// writing. Byte level, no paramdef needed: the string block is dropped and every name offset set to 0 (or, in the tables vanilla ships that way, to the strings offset with an empty name's 4 zero bytes); the row headers and
/// row data stay byte-identical (the layout SoulsFormats writes for a nameless DS2 param).
/// `gearport strip-ds2-names REG [--to FILE] [--check 1]` does the same to a finished regulation / checks one.
/// </summary>
public static class Ds2RowNames
{
    const int HeaderSize = 0x40;   // DS2: LongDataOffset layout, no OffsetParamType
    const int RowHeaderSize = 24;  // id s32, pad s32, data offset s64, name offset s64
    const int Tail = 4;            // vanilla tables whose rows point at an empty name: an empty UTF-16 string + 2 zero bytes

    static bool IsDs2Layout(byte[] p) =>
        p.Length >= HeaderSize && p[0x2C] == 0
        && ((PARAM.FormatFlags1)p[0x2D]).HasFlag(PARAM.FormatFlags1.LongDataOffset)
        && !((PARAM.FormatFlags1)p[0x2D]).HasFlag(PARAM.FormatFlags1.OffsetParamType);

    /// <summary>Rows that carry a name: name offset neither the strings offset (vanilla: every row points at the empty
    /// string there) nor 0.</summary>
    public static int CountNamed(byte[] param)
    {
        if (!IsDs2Layout(param)) return 0;
        uint strings = BitConverter.ToUInt32(param, 0);
        int rows = BitConverter.ToUInt16(param, 0x0A), n = 0;
        for (int i = 0; i < rows; i++)
            if (BitConverter.ToInt64(param, HeaderSize + i * RowHeaderSize + 16) is var o && o != 0 && o != strings) n++;
        return n;
    }

    /// <summary>Whether the param is nameless as vanilla ships it. Vanilla has two forms: every name offset 0 and the file
    /// ends at the strings offset (PlayerDamageParam, ItemParam, WeaponAttackMotionParam, ...), or every name offset = the
    /// strings offset, where 4 zero bytes (an empty UTF-16 name + 2 bytes of padding) end the file (RingParam, SpellParam,
    /// WeaponParam, ...).</summary>
    public static bool IsNameless(byte[] param)
    {
        if (!IsDs2Layout(param)) return true;
        uint strings = BitConverter.ToUInt32(param, 0);
        int rows = BitConverter.ToUInt16(param, 0x0A);
        bool zero = false, empty = false;
        for (int i = 0; i < rows; i++)
        {
            long o = BitConverter.ToInt64(param, HeaderSize + i * RowHeaderSize + 16);
            if (o == 0) zero = true; else if (o == strings) empty = true; else return false;
        }
        if (zero && empty) return false;
        return empty ? strings + Tail == param.Length && BitConverter.ToInt32(param, (int)strings) == 0 : strings == param.Length;
    }

    /// <summary>The param in vanilla's nameless form, or the same array when it already is. Named rows take the form of the
    /// table's other rows: name offset 0 and the string block cut off when some row has offset 0 (or none points at the empty
    /// name), else name offset = the strings offset and the block reduced to its 4 zero bytes. Row ids, data offsets and row
    /// data are unchanged.</summary>
    public static byte[] Strip(byte[] param, out int named)
    {
        named = CountNamed(param);
        if (IsNameless(param)) return param;
        uint strings = BitConverter.ToUInt32(param, 0);
        int rows = BitConverter.ToUInt16(param, 0x0A);
        if (strings < HeaderSize + (long)rows * RowHeaderSize || strings > param.Length)
            throw new InvalidDataException($"param strings offset 0x{strings:X} is outside the file ({param.Length} B, {rows} rows)");
        bool zero = false, empty = false;
        for (int i = 0; i < rows; i++)
        {
            int h = HeaderSize + i * RowHeaderSize;
            long data = BitConverter.ToInt64(param, h + 8), name = BitConverter.ToInt64(param, h + 16);
            if (data > strings) throw new InvalidDataException($"row {BitConverter.ToInt32(param, h)}: data at 0x{data:X} lies past the strings offset 0x{strings:X}");
            if (name != 0 && name < strings) throw new InvalidDataException($"row {BitConverter.ToInt32(param, h)}: name at 0x{name:X} lies before the strings offset 0x{strings:X}");
            if (name == 0) zero = true; else if (name == strings) empty = true;
        }
        bool toEmpty = empty && !zero;
        var o = new byte[strings + (toEmpty ? Tail : 0)];
        param.AsSpan(0, (int)strings).CopyTo(o);
        for (int i = 0; i < rows; i++)
            BitConverter.TryWriteBytes(o.AsSpan(HeaderSize + i * RowHeaderSize + 16, 8), toEmpty ? (long)strings : 0L);
        return o;
    }
    /// <summary>Strips every .param of the regulation BND in place. Returns (rows that had names, bytes removed).</summary>
    public static (int Rows, long Bytes) StripBnd(BND4 bnd)
    {
        int rows = 0; long bytes = 0;
        foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".param", StringComparison.OrdinalIgnoreCase)))
        {
            var s = Strip(f.Bytes, out int n);
            if (ReferenceEquals(s, f.Bytes)) continue;
            rows += n; bytes += f.Bytes.Length - s.Length;
            f.Bytes = s;
        }
        return (rows, bytes);
    }

    /// <summary>Tables that still carry names: (table, named rows).</summary>
    public static List<(string Table, int Rows)> Named(BND4 bnd) =>
        bnd.Files.Where(f => f.Name.EndsWith(".param", StringComparison.OrdinalIgnoreCase))
            .Where(f => !IsNameless(f.Bytes))
            .Select(f => (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')), CountNamed(f.Bytes))).ToList();

    /// <summary>`strip-ds2-names REG|--pack PACK [--to FILE] [--check 1]`. REG = enc_regulation.bnd.dcx (PACK: its
    /// title\enc_regulation.bnd.dcx). --check 1 changes nothing and exits 2 when a row name remains; else the stripped regulation
    /// goes to FILE (--to; not --out, which is GearPort's output folder; default: REG itself, via FILE.tmp + rename), encrypted under REG's IV with a fresh tag. A regulation with no
    /// names is left untouched (exit 0).</summary>
    public static int Run(string[] args)
    {
        string? Opt(string n) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        string? reg = Opt("--pack") is { } pk ? Path.Combine(pk, "title", "enc_regulation.bnd.dcx")
            : Enumerable.Range(1, Math.Max(0, args.Length - 1)).Where(i => !args[i].StartsWith("--") && !args[i - 1].StartsWith("--")).Select(i => args[i]).FirstOrDefault();
        if (reg == null || !File.Exists(reg)) { Console.Error.WriteLine("usage: strip-ds2-names REG|--pack PACK [--to FILE] [--check 1]"); return 1; }
        byte[] enc = File.ReadAllBytes(reg);
        byte[] dcx = Ds2RegulationCipher.Decrypt(enc);
        var bnd = BND4.Read(dcx);
        var named = Named(bnd);
        if (Opt("--check") == "1")
        {
            if (named.Count == 0) { Console.WriteLine($"strip-ds2-names --check: {reg}: no row names (as vanilla)"); return 0; }
            Console.WriteLine($"strip-ds2-names --check: {reg}: FAILED, {named.Sum(t => t.Rows)} named rows: {string.Join(", ", named.Select(t => $"{t.Table} {t.Rows}"))}");
            return 2;
        }
        string outPath = Opt("--to") ?? reg;
        if (named.Count == 0 && Path.GetFullPath(outPath) == Path.GetFullPath(reg)) { Console.WriteLine($"strip-ds2-names: {reg}: no row names, unchanged"); return 0; }
        long before = DCX.Decompress(dcx).Length;
        byte[] plain = Ds2RegulationCipher.WriteBnd(bnd);   // WriteBnd strips the names
        long after = DCX.Decompress(plain).Length;
        byte[] output = Ds2RegulationCipher.Encrypt(plain, enc);
        if (Named(BND4.Read(Ds2RegulationCipher.Decrypt(output))).Count != 0) { Console.Error.WriteLine("strip-ds2-names: names remain after stripping"); return 2; }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        File.WriteAllBytes(outPath + ".tmp", output);
        File.Move(outPath + ".tmp", outPath, overwrite: true);
        Console.WriteLine($"strip-ds2-names: {named.Sum(t => t.Rows)} named rows in {named.Count} tables; regulation {before:N0} -> {after:N0} B decompressed (-{before - after:N0}; cap {GearPort.MergeDs2.Ds2RegulationLimit:N0}); written {outPath}");
        return 0;
    }
}