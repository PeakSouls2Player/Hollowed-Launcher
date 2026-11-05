using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using DSCollection.Core.Model;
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

/// <summary>data/difficulty/ds2-mapname.tsv: DS2's shipped English mapname.fmg (the names shown on entering an area).</summary>
public static class Ds2MapNames
{
    public const string RelativePath = "data/difficulty/ds2-mapname.tsv";

    public static SortedDictionary<int, string?> Load(string? path = null)
    {
        path ??= Common.RepoPaths.FindUp(RelativePath, Common.RepoPaths.Kind.File);
        var d = new SortedDictionary<int, string?>();
        if (path == null || !File.Exists(path)) return d;
        bool header = true;
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (header) { header = false; continue; }
            int tab = line.IndexOf('\t');
            string text = line[(tab + 1)..];
            d[int.Parse(line[..tab], CultureInfo.InvariantCulture)] = text == "(null)" ? null : Unescape(text);
        }
        return d;
    }

    static string Unescape(string s)
    {
        var b = new System.Text.StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 1 == s.Length) { b.Append(s[i]); continue; }
            char c = s[++i];
            b.Append(c switch { 'n' => '\n', 't' => '\t', _ => c });
        }
        return b.ToString();
    }
}

/// <summary>
/// DS2's half of the difficulty writer. DS2 has no area SpEffect rows: each area spawns its own EnemyParam rows, so a row's
/// tier is the highest tier among the areas that spawn it (data/difficulty/ds2-enemies.tsv), and Scaled/Hard raise its HP
/// (every NG cycle's hitPoint) along DSR's Kiln HP curve (x2.7 over seven tiers) and its damage (damageAdjustRate, the
/// enemy's own outgoing multiplier, which DS2 itself raises in its late areas) along DSR's Kiln attack curve (x2.5), so a
/// tier means the same as in DSR. Any preset but Off adds the "DIFFICULTY LEVEL N ZONE" line under the area names DS2
/// shows on entering an area: a mapname.fmg in the pack (gamedata\menu\text\english), which the boot DLL serves in place
/// of the archive's.
/// <para>
/// The DS2 pack's owner rebuilds the pack from its live files, so the pack must hold its own bytes whenever DS2 is not
/// running: before writing, each file is copied to the ledger folder (or noted as absent); <see cref="Restore"/> (after
/// the game exits, at the next launch, Off) puts each back byte for byte (or removes a file the writer added) when it is
/// still exactly what was written. A file that changed since (a rebuild) is left alone and its copy dropped.
/// </para>
/// </summary>
public sealed class Ds2DifficultyWriter
{
    /// <summary>DSR's Kiln maxHpRate: seven tiers multiply HP by this.</summary>
    public const double HpCurve = 2.7;
    /// <summary>DSR's Kiln physicsAttackPowerRate (and the other attack rates): seven tiers multiply damage by this.</summary>
    public const double DamageCurve = 2.5;
    /// <summary>The pack-relative path of the area-name text the banner goes into.</summary>
    public const string MapNameRelative = @"gamedata\menu\text\english\mapname.fmg";

    static readonly string[] HpFields = ["hitPoint", "hitPoint02", "hitPoint03", "hitPoint04", "hitPoint05", "hitPoint06", "hitPoint07", "hitPoint08"];
    const string DamageField = "damageAdjustRate";

    /// <summary>
    /// The tier line on the same line as the area name ("Majula · DIFFICULTY LEVEL I ZONE"). Seen in game 2026-11-03: DS2's
    /// area popup reads mapname.fmg but showed only "Majula" for "Majula\nDIFFICULTY LEVEL X ZONE" (inferred: it draws the
    /// first line only). The one-line form is under test.
    /// </summary>
    public bool InlineBanner { get; init; }
    public const string InlineSeparator = "  ·  ";

    /// <summary>The area popup pictures (<see cref="Ds2MapNameBanner"/>): their file names (map_name_AABBCC.tpf), the
    /// stock bytes of one by name (GameDataEbl, through a cache), the tier strips and the pack folder they go in. When
    /// set, the pictures carry the tier line and mapname.fmg (the travel menu's names) is left alone.</summary>
    public IReadOnlyList<string> PictureNames { get; set; } = [];
    public Func<string, byte[]?>? StockPicture { get; set; }
    public IReadOnlyDictionary<int, DsrMapNameBanner.Strip>? Strips { get; set; }
    public string? PictureDir { get; set; }
    /// <summary>
    /// The status screen (Michael 2026-11-04, "mark in the player stats ui on all games"). DS2's status screen shows icons,
    /// not words; the words are the help box of the highlighted row, iconhelp.fmg (gamedata\menu\text\english), whose
    /// "Level" entry (<see cref="LevelHelpId"/>) gets "Level (Tier N)" as its title line. The pack has no iconhelp.fmg of
    /// its own, so the stock one (<see cref="StockIconHelp"/>, GameDataEbl /menu/text/english/iconhelp.fmg) is written to
    /// <see cref="IconHelpPath"/> and taken out again with the rest.
    /// </summary>
    public const string IconHelpRelative = @"gamedata\menu\text\english\iconhelp.fmg";
    public const string IconHelpArchivePath = "/menu/text/english/iconhelp.fmg";
    public const int LevelHelpId = 909000;
    public string? IconHelpPath { get; set; }
    public Func<byte[]?>? StockIconHelp { get; set; }

    /// <summary>iconhelp.fmg with the Level entry's title line as "Level (Tier <paramref name="tier"/>)"; null when the
    /// file has no Level entry.</summary>
    public static byte[]? LevelHelp(byte[] iconHelp, int tier)
    {
        var d = Ds2Fmg.Read(iconHelp);
        if (!d.TryGetValue(LevelHelpId, out var text) || text is not { Length: > 0 }) return null;
        int nl = text.IndexOf('\n');
        string title = nl < 0 ? text : text[..nl], rest = nl < 0 ? "" : text[nl..];
        d[LevelHelpId] = StatsLabel.Text(StatsLabel.Strip(title), tier) + rest;
        return Ds2Fmg.Write(d);
    }

    /// <summary>
    /// The blue title bar of the status pages (Michael 2026-11-05, "in that blue bar next to Player"): ingamemenu.fmg's
    /// "Player Status" entries (<see cref="PlayerStatusIds"/>: the menu's status page and the two status windows) become
    /// "Player Status (Tier N)". Like iconhelp.fmg the pack has none, so the stock file goes to <see cref="IngameMenuPath"/>.
    /// </summary>
    public const string IngameMenuRelative = @"gamedata\menu\text\english\ingamemenu.fmg";
    public const string IngameMenuArchivePath = "/menu/text/english/ingamemenu.fmg";
    public static readonly int[] PlayerStatusIds = [2101010, 2210002, 2210003];
    public string? IngameMenuPath { get; set; }
    public Func<byte[]?>? StockIngameMenu { get; set; }

    /// <summary>ingamemenu.fmg with every "Player Status" title as "Player Status (Tier <paramref name="tier"/>)"; null when
    /// none is there.</summary>
    public static byte[]? StatusTitle(byte[] ingameMenu, int tier)
    {
        var d = Ds2Fmg.Read(ingameMenu);
        int n = 0;
        foreach (int id in PlayerStatusIds)
            if (d.TryGetValue(id, out var text) && text is { Length: > 0 } && !text.Contains('\n'))
            { d[id] = StatsLabel.Text(StatsLabel.Strip(text), tier); n++; }
        return n == 0 ? null : Ds2Fmg.Write(d);
    }

    bool Pictures => PictureNames.Count > 0 && StockPicture != null && Strips is { Count: > 0 } && PictureDir != null && _areas != null;

    readonly string _dir;
    readonly IReadOnlyDictionary<int, int> _tiers;
    readonly string _paramdef;
    readonly TierTable? _areas;
    readonly IReadOnlyDictionary<int, string?> _mapNames;

    /// <param name="ledgerDir">AppDataPaths.Difficulty.</param>
    /// <param name="enemyTiers">From <see cref="Ds2EnemyTiers.Load"/>.</param>
    /// <param name="paramdefDir">data/ref/paramdefs (DS2S/CHR_PARAM.xml).</param>
    /// <param name="areas">Area tiers for the banner (null: no banner).</param>
    /// <param name="mapNames">The shipped mapname.fmg table (<see cref="Ds2MapNames.Load"/>), used when the pack has none.</param>
    public Ds2DifficultyWriter(string ledgerDir, IReadOnlyDictionary<int, int> enemyTiers, string paramdefDir,
        TierTable? areas = null, IReadOnlyDictionary<int, string?>? mapNames = null)
    {
        _dir = ledgerDir;
        _tiers = enemyTiers;
        _paramdef = Path.Combine(paramdefDir, "DS2S", "CHR_PARAM.xml");
        _areas = areas;
        _mapNames = mapNames ?? new SortedDictionary<int, string?>();
    }

    string StatePath => Path.Combine(_dir, "ds2.json");

    sealed record Entry(string File, string? OriginalSha, string WrittenSha, string? Copy);
    sealed record State(List<Entry> Files);

    static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    /// <summary>Puts the pack's own files back (and removes a banner file the writer added) if the launcher's copies are
    /// still in place. Returns a log line, or null when there was nothing to do.</summary>
    public string? Restore()
    {
        if (!File.Exists(StatePath)) return null;
        var s = JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath));
        var lines = new List<string>();
        foreach (var e in s?.Files ?? [])
        {
            string name = Path.GetFileName(e.File);
            if (!File.Exists(e.File)) lines.Add(e.OriginalSha == null ? $"{name} already gone" : $"{name} is gone; nothing to put back");
            else if (Sha(File.ReadAllBytes(e.File)) != e.WrittenSha) lines.Add($"{name} was rebuilt since; left as it is");
            else if (e.OriginalSha == null) { File.Delete(e.File); lines.Add($"{name} removed (the pack has none of its own)"); }
            else
            {
                var original = File.ReadAllBytes(e.Copy!);
                if (Sha(original) != e.OriginalSha) throw new InvalidDataException($"{e.Copy} does not match its recorded hash; {e.File} left as written");
                Overwrite(e.File, original);
                lines.Add($"pack {name} put back byte for byte");
            }
        }
        File.Delete(StatePath);
        foreach (var e in s?.Files ?? []) if (e.Copy != null && File.Exists(e.Copy)) File.Delete(e.Copy);
        return lines.Count == 0 ? null : string.Join("; ", lines);
    }

    /// <summary>Restores first, then writes the scaled regulation and the banner for <paramref name="request"/>.
    /// <paramref name="files"/>: GameParam = the pack's title\enc_regulation.bnd.dcx, Msgbnd = the pack's mapname.fmg path.</summary>
    public string Apply(DifficultyFiles files, DifficultyRequest request)
    {
        string? restored = Restore();
        var log = new List<string>();
        if (restored != null) log.Add(restored);
        if (request.IsVanilla) { log.Add("enemies and area names as shipped"); return string.Join("; ", log); }

        var state = new State([]);
        byte[]? regulationBytes = null, bannerBytes = null;
        if (files.GameParam is not { } regulation || !File.Exists(regulation))
            log.Add($"no {Path.GetFileName(files.GameParam ?? "enc_regulation.bnd.dcx")}, scaling skipped");
        else if (request.Online || request.CharacterTier == null) log.Add("enemies as shipped");
        else
        {
            var (bytes, line) = Scale(File.ReadAllBytes(regulation), request);
            regulationBytes = bytes;
            log.Add(line);
        }
        var pictures = new List<(string Path, byte[] Bytes)>();
        if (Pictures)
        {
            int missing = 0;
            foreach (var name in PictureNames)
            {
                if (Ds2MapNameBanner.TextId(name) is not int id || !_mapNames.TryGetValue(id, out var areaName) || areaName is not { Length: > 0 }) continue;
                if (DifficultyWriter.AreaTier(_areas!, Game.Ds2, DifficultyWriter.StripBanner(areaName)) is not int areaTier) continue;
                if (StockPicture!(name) is not { } stock) { missing++; continue; }
                pictures.Add((Path.Combine(PictureDir!, name), Ds2MapNameBanner.Build(stock, request.Effective(areaTier), Strips!)));
            }
            log.Add($"{pictures.Count} area popups with a tier line" + (missing > 0 ? $" ({missing} stock pictures not found)" : ""));
        }
        if (files.Msgbnd is { } mapName && _areas != null && pictures.Count == 0)
        {
            var (bytes, line) = Banner(mapName, request);
            bannerBytes = bytes;
            log.Add(line);
        }

        byte[]? helpBytes = null;
        if (IconHelpPath != null && request.CharacterTier is int tier)
        {
            byte[]? source = File.Exists(IconHelpPath) ? File.ReadAllBytes(IconHelpPath) : StockIconHelp?.Invoke();
            helpBytes = source == null ? null : LevelHelp(source, tier);
            log.Add(helpBytes == null ? "status screen as shipped (no iconhelp.fmg)" : $"status screen: Level (Tier {TierStyle.Numeral(tier)})");
        }
        byte[]? menuBytes = null;
        if (IngameMenuPath != null && request.CharacterTier is int tier2)
        {
            byte[]? source = File.Exists(IngameMenuPath) ? File.ReadAllBytes(IngameMenuPath) : StockIngameMenu?.Invoke();
            menuBytes = source == null ? null : StatusTitle(source, tier2);
            log.Add(menuBytes == null ? "status title as shipped (no ingamemenu.fmg)" : $"status title: Player Status (Tier {TierStyle.Numeral(tier2)})");
        }

        Directory.CreateDirectory(_dir);
        if (regulationBytes != null) state.Files.Add(Snapshot(files.GameParam!, regulationBytes, "ds2-enc_regulation.original"));
        if (bannerBytes != null) state.Files.Add(Snapshot(files.Msgbnd!, bannerBytes, "ds2-mapname.original"));
        foreach (var (path, bytes) in pictures) state.Files.Add(Snapshot(path, bytes, "ds2-" + Path.GetFileNameWithoutExtension(path) + ".original"));
        if (helpBytes != null) state.Files.Add(Snapshot(IconHelpPath!, helpBytes, "ds2-iconhelp.original"));
        if (menuBytes != null) state.Files.Add(Snapshot(IngameMenuPath!, menuBytes, "ds2-ingamemenu.original"));
        if (state.Files.Count == 0) return string.Join("; ", log);
        // The state is saved before any file is written, so a crash in between still restores.
        File.WriteAllText(StatePath, JsonSerializer.Serialize(state));
        if (regulationBytes != null) Overwrite(files.GameParam!, regulationBytes);
        if (bannerBytes != null) { Directory.CreateDirectory(Path.GetDirectoryName(files.Msgbnd!)!); Overwrite(files.Msgbnd!, bannerBytes); }
        foreach (var (path, bytes) in pictures) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); Overwrite(path, bytes); }
        if (helpBytes != null) { Directory.CreateDirectory(Path.GetDirectoryName(IconHelpPath!)!); Overwrite(IconHelpPath!, helpBytes); }
        if (menuBytes != null) { Directory.CreateDirectory(Path.GetDirectoryName(IngameMenuPath!)!); Overwrite(IngameMenuPath!, menuBytes); }
        log.Add("the pack's own files go back after the game exits");
        return string.Join("; ", log);
    }

    Entry Snapshot(string file, byte[] written, string copyName)
    {
        if (!File.Exists(file)) return new Entry(file, null, Sha(written), null);
        byte[] original = File.ReadAllBytes(file);
        string copy = Path.Combine(_dir, copyName);
        File.WriteAllBytes(copy, original);
        return new Entry(file, Sha(original), Sha(written), copy);
    }

    (byte[]? Bytes, string Line) Scale(byte[] file, DifficultyRequest request)
    {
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
            double hp = AreaScalingRules.Factor(HpCurve, r, t), dmg = AreaScalingRules.Factor(DamageCurve, r, t);
            foreach (var f in HpFields)
                if (row[f] is { } cell && Convert.ToInt32(cell.Value) > 1)
                    cell.Value = (int)Math.Min(int.MaxValue, Math.Round(Convert.ToInt32(cell.Value) * hp));
            // 0.001 marks props that must stay harmless (HP 10, no souls).
            if (row[DamageField] is { } d && Convert.ToSingle(d.Value) > 0.01f)
                d.Value = (float)(Convert.ToSingle(d.Value) * dmg);
            raised.Add(row.ID);
        }
        if (raised.Count == 0) return (null, "no area below the effective tier; enemies as shipped");
        entry.Bytes = ParamRows.Splice(entry.Bytes, param.Write(), raised, param.DetectedSize);
        return (Ds2Regulation.Write(bnd, iv), $"{raised.Count} enemy rows raised (HP and damage)");
    }

    (byte[]? Bytes, string Line) Banner(string path, DifficultyRequest request)
    {
        var names = File.Exists(path) ? Ds2Fmg.Read(File.ReadAllBytes(path)) : new SortedDictionary<int, string?>(_mapNames.ToDictionary());
        if (names.Count == 0) return (null, "no DS2 area names, banner skipped");
        int lines = 0;
        foreach (int id in names.Keys.ToList())
        {
            if (names[id] is not { Length: > 0 } text) continue;
            string orig = DifficultyWriter.StripBanner(text);
            if (DifficultyWriter.AreaTier(_areas!, Game.Ds2, orig) is not int areaTier) continue;
            names[id] = orig + (InlineBanner ? InlineSeparator : "\n") + TierStyle.BannerLine(request.Effective(areaTier));
            lines++;
        }
        return lines == 0 ? (null, "no DS2 area name matched a tier") : (Ds2Fmg.Write(names), $"{lines} area names with a tier line");
    }

    static void Overwrite(string path, byte[] bytes)
    {
        using var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        fs.SetLength(0);
        fs.Write(bytes);
    }
}

/// <summary>
/// DS2's menu FMGs (version 1, little endian, UTF-16) in the exact layout of the DS2 pack thread's fmg1.py, which the game
/// is known to load from the pack: header 0x1c, id groups, one offset per id (0 = no text), strings in id order, no
/// sharing, zero padding to 16 bytes as the shipped files have. Writing the table read from the shipped mapname.fmg gives that file back byte for byte.
/// </summary>
public static class Ds2Fmg
{
    public static SortedDictionary<int, string?> Read(byte[] b)
    {
        if (b.Length < 0x1c || b[1] != 0 || b[2] != 1) throw new InvalidDataException("not a DS2 FMG");
        int gc = BitConverter.ToInt32(b, 0xc), so = BitConverter.ToInt32(b, 0x14);
        var d = new SortedDictionary<int, string?>();
        for (int g = 0; g < gc; g++)
        {
            int oi = BitConverter.ToInt32(b, 0x1c + g * 12), first = BitConverter.ToInt32(b, 0x20 + g * 12), last = BitConverter.ToInt32(b, 0x24 + g * 12);
            for (int k = 0; k <= last - first; k++)
            {
                int o = BitConverter.ToInt32(b, so + 4 * (oi + k));
                if (o == 0) { d[first + k] = null; continue; }
                int e = o;
                while (b[e] != 0 || b[e + 1] != 0) e += 2;
                d[first + k] = System.Text.Encoding.Unicode.GetString(b, o, e - o);
            }
        }
        return d;
    }

    public static byte[] Write(IReadOnlyDictionary<int, string?> entries)
    {
        var ids = entries.Keys.OrderBy(i => i).ToList();
        var groups = new List<int[]>();
        foreach (int i in ids)
            if (groups.Count > 0 && groups[^1][2] == i - 1) groups[^1][2] = i;
            else groups.Add([0, i, i]);
        int n = 0;
        foreach (var g in groups) { g[0] = n; n += g[2] - g[1] + 1; }
        int so = 0x1c + 12 * groups.Count, strBase = so + 4 * n;
        var strs = new MemoryStream();
        var offs = new List<int>();
        foreach (var g in groups)
            for (int i = g[1]; i <= g[2]; i++)
            {
                if (!entries.TryGetValue(i, out var s) || s == null) { offs.Add(0); continue; }
                offs.Add(strBase + (int)strs.Length);
                strs.Write(System.Text.Encoding.Unicode.GetBytes(s));
                strs.Write([0, 0]);
            }
        var o = new MemoryStream();
        var w = new BinaryWriter(o);
        w.Write(0x00010000); w.Write(0); w.Write(1); w.Write(groups.Count); w.Write(n); w.Write(so); w.Write(0);
        foreach (var g in groups) { w.Write(g[0]); w.Write(g[1]); w.Write(g[2]); }
        foreach (int off in offs) w.Write(off);
        w.Write(strs.ToArray());
        while (o.Length % 16 != 0) w.Write((byte)0); // the shipped files are padded to 16
        w.Flush();
        var bytes = o.ToArray();
        BitConverter.TryWriteBytes(bytes.AsSpan(4), bytes.Length);
        return bytes;
    }
}
