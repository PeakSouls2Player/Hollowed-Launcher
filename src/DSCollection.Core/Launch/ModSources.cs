using System.Text;
using DSCollection.Core.Model;

namespace DSCollection.Core.Launch;

/// <summary>How a mod file or folder is placed into the game folder for one Collection session (docs/research/mod-mount.md).</summary>
public enum MountKind
{
    /// <summary>An NTFS hard link to the source file (DSR). Falls back to <see cref="Copy"/> when the source is on another volume.</summary>
    HardLink,
    /// <summary>A directory junction to the source folder (DS2's lordran\). Removed as a link, never recursively.</summary>
    Junction,
    /// <summary>A copy of a small source file (DS2's dinput8.dll). Removed only when its SHA-256 is still the one placed.</summary>
    Copy,
}

/// <summary>What the mount does with something that is already at a target path.</summary>
public enum ExistingPolicy
{
    /// <summary>Move it into the journal's parked folder for the session and put it back after (DSR's stock files).</summary>
    Park,
    /// <summary>Park it only when its SHA-256 starts with one of <see cref="MountEntry.KnownSha256"/>; anything else is foreign: refuse.</summary>
    ParkIfKnown,
    /// <summary>Refuse the mount and report it.</summary>
    Refuse,
}

/// <summary>One thing a Collection mount places. <see cref="Target"/> is relative to the game folder, with '\' separators.</summary>
public sealed record MountEntry
{
    public required string Target { get; init; }
    public required MountKind Kind { get; init; }
    /// <summary>Absolute path of the source file (HardLink, Copy) or folder (Junction).</summary>
    public required string Source { get; init; }
    public ExistingPolicy Existing { get; init; } = ExistingPolicy.Park;
    /// <summary>SHA-256 prefixes (lower-case hex) of files that may be parked under <see cref="ExistingPolicy.ParkIfKnown"/>.</summary>
    public IReadOnlyList<string>? KnownSha256 { get; init; }
}

/// <summary>
/// Where each game's Collection mod lives. The defaults are the producers' own output folders on Michael's PC
/// (docs/research/mod-mount-wiring.md 1.4, mod-mount-ds2.md 6, mod-mount-ds3.md); a launcher setting overrides each.
/// </summary>
public sealed record ModSourceRoots
{
    /// <summary>GearPort's DSR output, laid out like the DSR install folder.</summary>
    public const string DefaultDsrSource = @"C:\Modding\GearPort\out\dsr";
    /// <summary>Echoes of Lordran's loader install set (dinput8.dll; v2.15 since 2026-11-03: engine fixes only, used with the Collection pack).</summary>
    public const string DefaultDs2LoaderDir = @"C:\Modding\EchoesOfLordran\game-folder-files\DS2-Game";
    /// <summary>The pack lordran.ini points at (absolute path; never mounted): the Collection's DS2 pack, vanilla DS2 plus GearPort's
    /// DS3 weapons, armour and spells, with no Echoes of Lordran content (Michael 2026-11-03). Built by C:\Modding\Ds2Collection.</summary>
    public const string DefaultDs2Pack = @"C:\Modding\Ds2Collection\pack";
    /// <summary>me3 packages in load order (the later one wins a conflicting file): Bonfire's full package, then the live build.</summary>
    public static readonly IReadOnlyList<string> DefaultDs3Packages =
    [
        @"C:\Modding\BonfireCollection\data\ds3-build\package\bonfire",
        @"C:\Modding\BonfireCollection\data\ds3-build",
    ];

    public string DsrSource { get; init; } = DefaultDsrSource;
    public string Ds2LoaderDir { get; init; } = DefaultDs2LoaderDir;
    public string Ds2Pack { get; init; } = DefaultDs2Pack;
    /// <summary>The launcher-owned folder the DS2 lordran\ junction points at; null = &lt;launcher data&gt;\mods\ds2\lordran.</summary>
    public string? Ds2LordranDir { get; init; }
    public IReadOnlyList<string> Ds3Packages { get; init; } = DefaultDs3Packages;
    /// <summary>More dinput8.dll SHA-256 values (or prefixes) to treat as Echoes of Lordran builds, besides <see cref="ModSources.KnownLordranLoaders"/>.</summary>
    public IReadOnlyList<string>? Ds2ExtraKnownLoaders { get; init; }
}

/// <summary>
/// The per-game mount manifest: which files of which source go where in the game folder, and
/// <see cref="SourceOf"/>, the absolute source path behind a game-relative path (the difficulty writer edits the source,
/// before the mount, so a hard link or junction shows the edit in the game folder).
/// </summary>
public sealed class ModSources
{
    /// <summary>DSR files that replace a stock file of the install, so the stock file is parked for the session.</summary>
    public static readonly IReadOnlyList<string> DsrReplacesStock =
    [
        @"param\GameParam\GameParam.parambnd.dcx",
        @"msg\ENGLISH\item.msgbnd.dcx",
        @"chr\c0000.anibnd.dcx",
        @"chr\c0000_dlc.anibnd.dcx",
        // The difficulty banner's redrawn area popups (DsrBannerWriter); only there while a preset other than Off is set.
        @"menu\menu.drb.dcx",
        @"menu\ENGLISH\menu_local.tpf.dcx",
        // The status screen's "Level (Tier N)" (DsrStatsLabelWriter); likewise only there while a preset other than Off is set.
        @"msg\ENGLISH\menu.msgbnd.dcx",
        // The ports' inventory icons (GearPort port-dsr-icons, run 22): new IconGP atlases in menu_5 and their 16 x 16
        // stand-ins in menu.tpf; the sprites are in menu.drb above.
        @"menu\menu_5.tpf.dcx",
        @"menu\menu.tpf.dcx",
        // GearPort port-goods' award-on-use goods (2026-11-16): stock common.emevd plus the restart event that gives a ported
        // gem's native material when it is used (event 9570, its start lines in event 0).
        @"event\common.emevd.dcx",
    ];

    /// <summary>The DSR files the patch tools edited in place, and their stock backups, oldest first (ClassicFiles.DsrInPlace's order).</summary>
    public static readonly IReadOnlyList<(string Path, string[] StockBackups)> DsrStockBackups =
    [
        (@"param\GameParam\GameParam.parambnd.dcx", [".before-spells", ".before-items"]),
        (@"msg\ENGLISH\item.msgbnd.dcx", [".before-spells", ".before-items"]),
    ];

    /// <summary>New DSR part files: parts\*.partsbnd.dcx (top level of parts\ only).</summary>
    public const string DsrPartsDir = "parts";
    public const string DsrPartsPattern = "*.partsbnd.dcx";

    /// <summary>GearPort (or any producer) writes this marker into its output while building; the mount refuses while it exists.</summary>
    public const string BuildingMarker = ".building";

    /// <summary>Longest pack= path the Lordran loader can read whole: MAX_PATH (260) minus the '' it appends and the NUL.</summary>
    public const int MaxPackPath = 258;

    /// <summary>
    /// Echoes of Lordran dinput8.dll builds (SHA-256 prefixes, mod-mount-ds2.md 3): a pre-existing one in DS2's Game\ is a
    /// leftover of the manual install and is parked for the session; any other dinput8.dll is foreign and refused.
    /// </summary>
    public static readonly IReadOnlyList<string> KnownLordranLoaders =
    [
        "f8d10a0430d1abc3ecdfe26e9637f11ffe333cad99fda63318370aa9f7f7ea14", // v2.15 (Collection pack)
        "fd02b4ae3800d3031ce7ac661fdadf0333a0b1fb5e3093ed29377e3eeada07b8", // v2.11-seam13 (current install set)
        "edf5d54af06869ca91f4e002da677e67e6fc72cab8feb22241902c617e5106d1", // v2.12-bot12
        "4496f593f2f1117dcdcde8ef141749f93cca693d9b65f62552b678074389f144", // base40 / v2.9-tae12
        "b50af87b444dd1657d09bf19be2184c1439cbb9847cf76689be7d5530590bc8b", // base39
        "f4e40f02115d5b45b5926ecff5235f3400c560a0f413924ec5c04c31bf077a3f", // Oct-3 build
        "651bbb4778105b72", // v2.9 main tree (prefix only)
        "95741fc3", // v2.5 (prefix only)
        "f64480f4", // v2.6 (prefix only)
    ];

    /// <summary>
    /// Mod Engine 1 files that must not sit in DS3's Game\ (a plain ME 0.1.13 dinput8.dll crashed DS3 1.15.2 at once,
    /// also under me3), nor in DS2's Game\ outside a mount.
    /// </summary>
    public static readonly IReadOnlyList<string> StrayLoaderFiles = ["dinput8.dll", "modengine.ini"];

    public ModSourceRoots Roots { get; }
    public string DataDirectory { get; }

    public ModSources(ModSourceRoots? roots = null, string? dataDirectory = null)
    {
        Roots = roots ?? new ModSourceRoots();
        DataDirectory = dataDirectory ?? ModMount.DefaultDataDirectory;
    }

    public string Ds2LordranDir => Roots.Ds2LordranDir ?? Path.Combine(DataDirectory, "mods", "ds2", "lordran");

    /// <summary>Why <paramref name="game"/>'s mod cannot be mounted now (a missing source, a build in progress); null when it can.</summary>
    public string? Problem(Game game)
    {
        switch (game)
        {
            case Game.Dsr:
            {
                string src = Roots.DsrSource;
                if (!Directory.Exists(src)) return $"The DSR mod source {src} does not exist. Build GearPort's DSR output or set the DSR mod source.";
                if (File.Exists(Path.Combine(src, BuildingMarker))) return $"GearPort is building into {src} ({BuildingMarker} is there). Start again when it has finished.";
                string gp = Path.Combine(src, Native(DsrReplacesStock[0]));
                if (!File.Exists(gp)) return $"The DSR mod source has no {DsrReplacesStock[0]} ({gp}).";
                return null;
            }
            case Game.Ds2:
            {
                string dll = Path.Combine(Roots.Ds2LoaderDir, "dinput8.dll");
                if (!File.Exists(dll)) return $"The DS2 loader {dll} does not exist. Set the DS2 loader folder.";
                string pack = Roots.Ds2Pack;
                // The loader reads pack= into a MAX_PATH (260) buffer and appends '\': a longer path is cut and DS2 boots
                // vanilla (mod-mount-ds2.md 1).
                if (pack.TrimEnd('\\', '/').Length > MaxPackPath)
                    return $"The Echoes of Lordran pack path is {pack.Length} characters; the loader reads at most {MaxPackPath} (its buffer is 260 with a '\\' added). Move the pack to a shorter path.";
                if (!Directory.Exists(pack)) return $"The Echoes of Lordran pack {pack} does not exist. Set the DS2 pack folder.";
                if (!File.Exists(Path.Combine(pack, "loader.ini"))) return $"The Echoes of Lordran pack {pack} has no loader.ini.";
                if (!File.Exists(Path.Combine(pack, "title", "enc_regulation.bnd.dcx"))) return $"The Echoes of Lordran pack {pack} has no title\\enc_regulation.bnd.dcx.";
                return null;
            }
            case Game.Ds3:
                // me3 drops a missing package with only a warning, so a missing package is checked here (mod-mount-ds3.md 4).
                foreach (var p in Roots.Ds3Packages)
                    if (!Directory.Exists(p)) return $"The DS3 me3 package {p} does not exist.";
                return Roots.Ds3Packages.Count == 0 ? "No DS3 me3 package is configured." : null;
            default:
                throw new ArgumentOutOfRangeException(nameof(game), game, null);
        }
    }

    /// <summary>
    /// The entries a Collection mount of <paramref name="game"/> places, in placement order. DS3 has none: me3 serves its
    /// packages and nothing goes in the game folder. Throws when <see cref="Problem"/> reports one.
    /// </summary>
    public IReadOnlyList<MountEntry> Plan(Game game)
    {
        if (Problem(game) is { } p) throw new InvalidOperationException(p);
        var list = new List<MountEntry>();
        switch (game)
        {
            case Game.Dsr:
                foreach (var rel in DsrReplacesStock)
                {
                    string src = Path.Combine(Roots.DsrSource, Native(rel));
                    if (File.Exists(src)) list.Add(new MountEntry { Target = rel, Kind = MountKind.HardLink, Source = src });
                }
                string parts = Path.Combine(Roots.DsrSource, DsrPartsDir);
                if (Directory.Exists(parts))
                    foreach (var f in Directory.EnumerateFiles(parts, DsrPartsPattern, SearchOption.TopDirectoryOnly).Order(StringComparer.OrdinalIgnoreCase))
                        list.Add(new MountEntry { Target = DsrPartsDir + "\\" + Path.GetFileName(f), Kind = MountKind.HardLink, Source = f });
                break;
            case Game.Ds2:
                list.Add(new MountEntry
                {
                    Target = "dinput8.dll", Kind = MountKind.Copy, Source = Path.Combine(Roots.Ds2LoaderDir, "dinput8.dll"),
                    Existing = ExistingPolicy.ParkIfKnown, KnownSha256 = [.. KnownLordranLoaders, .. Roots.Ds2ExtraKnownLoaders ?? []],
                });
                list.Add(new MountEntry { Target = "lordran", Kind = MountKind.Junction, Source = Ds2LordranDir, Existing = ExistingPolicy.Park });
                break;
            case Game.Ds3:
                break;
        }
        return list;
    }

    /// <summary>
    /// Writes the launcher-owned lordran\lordran.ini (pack= the configured pack) that DS2's junction points at. Rewritten
    /// only when it differs. ASCII, or UTF-16LE with a BOM for a non-ASCII path (GetPrivateProfileStringW reads both).
    /// </summary>
    public void PrepareDs2(ICollection<string>? log = null)
    {
        string dir = Ds2LordranDir;
        Directory.CreateDirectory(dir);
        string text = "; Written by the DSCollection launcher before each Collection launch of DS2. Rewritten every launch; do not edit.\r\n"
            + "[lordran]\r\npack=" + Roots.Ds2Pack + "\r\n";
        if (Roots.Ds2Pack.IndexOfAny(['\r', '\n']) >= 0) throw new ArgumentException("The DS2 pack path cannot contain line breaks.");
        bool ascii = text.All(c => c < 128);
        byte[] bytes = ascii ? Encoding.ASCII.GetBytes(text) : [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)];
        string ini = Path.Combine(dir, "lordran.ini");
        if (File.Exists(ini) && File.ReadAllBytes(ini).AsSpan().SequenceEqual(bytes)) return;
        File.WriteAllBytes(ini, bytes);
        log?.Add($"Wrote {ini} (pack={Roots.Ds2Pack}).");
    }

    /// <summary>
    /// The absolute source path behind <paramref name="relativePath"/> (relative to the game folder: DSR's install folder,
    /// DS2's Game\, DS3's data tree): the file a mount places there, or for DS3 the file me3 serves (the last package that
    /// has it). Null when the mount does not provide that path or the source file does not exist.
    /// </summary>
    public string? SourceOf(Game game, string relativePath)
    {
        string rel = relativePath.Replace('/', '\\').TrimStart('\\');
        // A game-relative path only: no drive, no root, no ".." (the difficulty writer edits what this returns).
        if (rel.Length == 0 || rel.Contains(':') || Path.IsPathRooted(Native(rel)) || rel.Split('\\').Any(s => s is ".." or "."))
            return null;
        switch (game)
        {
            case Game.Dsr:
            {
                bool listed = DsrReplacesStock.Any(r => string.Equals(r, rel, StringComparison.OrdinalIgnoreCase))
                    || (rel.StartsWith(DsrPartsDir + "\\", StringComparison.OrdinalIgnoreCase)
                        && rel.IndexOf('\\', DsrPartsDir.Length + 1) < 0
                        && rel.EndsWith(".partsbnd.dcx", StringComparison.OrdinalIgnoreCase));
                if (!listed) return null;
                string p = Path.Combine(Roots.DsrSource, Native(rel));
                return File.Exists(p) ? p : null;
            }
            case Game.Ds2:
            {
                if (string.Equals(rel, "dinput8.dll", StringComparison.OrdinalIgnoreCase))
                {
                    string p = Path.Combine(Roots.Ds2LoaderDir, "dinput8.dll");
                    return File.Exists(p) ? p : null;
                }
                if (rel.StartsWith("lordran\\", StringComparison.OrdinalIgnoreCase))
                {
                    string p = Path.Combine(Ds2LordranDir, Native(rel["lordran\\".Length..]));
                    return File.Exists(p) ? p : null;
                }
                return null;
            }
            case Game.Ds3:
                for (int i = Roots.Ds3Packages.Count - 1; i >= 0; i--)
                {
                    string p = Path.Combine(Roots.Ds3Packages[i], Native(rel));
                    if (File.Exists(p)) return p;
                }
                return null;
            default:
                throw new ArgumentOutOfRangeException(nameof(game), game, null);
        }
    }

    internal static string Native(string rel) => rel.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
}
