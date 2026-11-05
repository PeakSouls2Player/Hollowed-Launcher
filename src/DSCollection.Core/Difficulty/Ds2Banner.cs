using System.Text;
using System.Text.RegularExpressions;

namespace DSCollection.Core.Difficulty;

/// <summary>
/// DS2's area-entry popup is a picture as well: GameDataEbl's /menu/tex/icon/mapname/english/map_name_AABBCC.tpf, one
/// 1024x64 DXT5 texture per area holding the centred name (observed 2026-11-05; mapname.fmg only names the travel menu).
/// The picture AABBC0 shows mapname.fmg id AABB000C (map_name_100400 = 10040000, Majula; map_name_101620 = 10160002, Belfry Luna). The tier line goes in
/// the way DSR's does (<see cref="DsrMapNameBanner"/>): the name shrinks to <see cref="NameHeight"/> pixels at the top
/// and "DIFFICULTY LEVEL N ZONE" fills the rest in the tier's colour; the texture keeps its size and the TPF its layout,
/// only the pixel bytes are replaced.
/// </summary>
public static partial class Ds2MapNameBanner
{
    public const string ArchiveDir = "/menu/tex/icon/mapname/english/";
    /// <summary>Where the pack serves them from (the boot DLL's loose redirect, like the item icons).</summary>
    public const string PackDir = @"gamedata\menu\tex\icon\mapname\english";
    public const int NameHeight = 40;

    [GeneratedRegex(@"^map_name_(\d{6})\.tpf$")]
    private static partial Regex FileName();

    /// <summary>The mapname.fmg id a picture shows, or null for a name that is not a map_name picture.</summary>
    public static int? TextId(string fileName)
    {
        if (FileName().Match(fileName) is not { Success: true } m) return null;
        string d = m.Groups[1].Value; // AABBCD: map AA_BB, sub-area C (map_name_101620 = 10160002, Belfry Luna)
        return int.Parse(d[..4]) * 10000 + (d[4] - '0');
    }

    /// <summary>The TPF with its picture redrawn for <paramref name="tier"/>; same length, same layout.</summary>
    public static byte[] Build(byte[] tpf, int tier, IReadOnlyDictionary<int, DsrMapNameBanner.Strip> strips)
    {
        int at = IndexOf(tpf, "DDS "u8);
        if (at < 0 || tpf.Length < at + 128 || Encoding.ASCII.GetString(tpf, at + 84, 4) != "DXT5") throw new InvalidDataException("not a DXT5 picture TPF");
        int h = BitConverter.ToInt32(tpf, at + 12), w = BitConverter.ToInt32(tpf, at + 16), mips = Math.Max(1, BitConverter.ToInt32(tpf, at + 28));
        if (tpf.Length < at + 128 + Bc3.Size(w, h) || h < 32) throw new InvalidDataException($"unexpected picture {w}x{h}");
        var img = Bc3.Decode(tpf.AsSpan(at + 128, Bc3.Size(w, h)), w, h);

        int nh = Math.Min(NameHeight, h * 5 / 8), nw = (int)Math.Round(w * (double)nh / h);
        var small = DsrMapNameBanner.Shrink(img, w, h, nw, nh);
        var cell = new byte[w * h * 4];
        int ox = (w - nw) / 2;
        for (int r = 0; r < nh; r++) Array.Copy(small, r * nw * 4, cell, (r * w + ox) * 4, nw * 4);
        var strip = DsrMapNameBanner.ScaleStrip(strips[Math.Clamp(tier, TierStyle.Min, TierStyle.Max)], h - nh - 2);
        DsrMapNameBanner.DrawStrip(cell, w, h, (w - strip.Width) / 2, h - strip.Height, strip, tier);

        var output = (byte[])tpf.Clone();
        int offset = at + 128, lw = w, lh = h;
        var level = cell;
        for (int m = 0; m < mips; m++)
        {
            Bc3.Encode(level, lw, lh).CopyTo(output, offset);
            offset += Bc3.Size(lw, lh);
            if (m + 1 < mips) (level, lw, lh) = Bc3.Half(level, lw, lh);
        }
        return output;
    }

    /// <summary>The popup pictures' file names, from data/difficulty/ds2-extract.txt.</summary>
    public static IReadOnlyList<string> LoadNames(string? path = null)
    {
        path ??= Common.RepoPaths.FindUp("data/difficulty/ds2-extract.txt", Common.RepoPaths.Kind.File);
        if (path == null || !File.Exists(path)) return [];
        return File.ReadLines(path).Select(l => l.Trim()).Where(l => l.StartsWith(ArchiveDir, StringComparison.Ordinal))
            .Select(l => l[ArchiveDir.Length..]).Where(n => TextId(n) != null).ToList();
    }

    /// <summary>Stock pictures by file name: from <paramref name="cacheDir"/>, else read once from DS2's GameDataEbl in
    /// <paramref name="gameDir"/> (read only) and kept in the cache. Null for a picture neither has.</summary>
    public static Func<string, byte[]?> StockFrom(string cacheDir, string? gameDir)
    {
        var files = ArchiveFiles(cacheDir, gameDir);
        return name => files(ArchiveDir + name);
    }

    /// <summary>Stock files by archive path (/menu/...): from <paramref name="cacheDir"/> (by file name), else read from
    /// DS2's GameDataEbl in <paramref name="gameDir"/> (read only, opened once) and kept in the cache.</summary>
    public static Func<string, byte[]?> ArchiveFiles(string cacheDir, string? gameDir)
    {
        Ds2GameArchive? archive = null;
        bool opened = false;
        return archivePath =>
        {
            string cached = Path.Combine(cacheDir, archivePath[(archivePath.LastIndexOf('/') + 1)..]);
            if (File.Exists(cached)) return File.ReadAllBytes(cached);
            byte[]? bytes;
            try
            {
                if (!opened) { opened = true; archive = gameDir == null ? null : Ds2GameArchive.OpenGameData(gameDir); }
                bytes = archive?.Read(archivePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidCastException
                                           or Org.BouncyCastle.Crypto.CryptoException)
            { archive = null; return null; }
            if (bytes == null) return null;
            Directory.CreateDirectory(cacheDir);
            File.WriteAllBytes(cached, bytes);
            return bytes;
        };
    }

    static int IndexOf(byte[] b, ReadOnlySpan<byte> what) => b.AsSpan().IndexOf(what);
}
