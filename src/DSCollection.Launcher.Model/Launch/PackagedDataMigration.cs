using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DSCollection.Core.Common;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>One file the migration placed in the real launcher folder.</summary>
/// <param name="RelativePath">Path in the packaged folder, with '\' separators.</param>
/// <param name="Class">wiki, cache, ds3os or archive.</param>
/// <param name="Target">Where it went.</param>
/// <param name="ReplacedOlder">The real folder had an older, different file under that name.</param>
public sealed record PackagedCopiedFile(string RelativePath, string Class, string Target, long Bytes, string Sha256, bool ReplacedOlder);

/// <summary>Files left where they are, grouped by top-level entry (or by wiki source) and reason.</summary>
public sealed record PackagedSkip(string What, int Files, long Bytes, string Reason);

/// <summary>What one run did with one packaged folder. Also what migrated-from-packaged.json keeps.</summary>
public sealed class PackagedMigrationReport
{
    public string Source { get; set; } = "";
    public string? PackageFamily { get; set; }
    public string Target { get; set; } = "";
    /// <summary>False when the folder was not looked at (see <see cref="NotRunReason"/>).</summary>
    public bool Ran { get; set; }
    public string? NotRunReason { get; set; }
    public bool DryRun { get; set; }
    /// <summary>SHA-256 of the list (path, size, time) of the files this migration reads; the run-once key.</summary>
    public string Fingerprint { get; set; } = "";
    public DateTime RanUtc { get; set; }
    [JsonIgnore] public List<PackagedCopiedFile> Copied { get; set; } = [];
    /// <summary>The copied files as kept in the marker, one line each: "sha256 bytes new|replaced class relative-path".</summary>
    public List<string> CopiedFiles
    {
        get => Copied.Count > 0
            ? Copied.Select(c => $"{c.Sha256} {c.Bytes} {(c.ReplacedOlder ? "replaced" : "new")} {c.Class} {c.RelativePath}").ToList()
            : _copiedFiles;
        set => _copiedFiles = value;
    }
    List<string> _copiedFiles = [];
    public List<PackagedCopiedFile> Archived { get; set; } = [];
    /// <summary>launcher.json settings filled in (e.g. "SteamRoot", "Games.Ds2.InstallDir").</summary>
    public List<string> SettingsFilled { get; set; } = [];
    /// <summary>launcher.json settings left behind, with the reason.</summary>
    public List<string> SettingsLeft { get; set; } = [];
    public List<PackagedSkip> Skipped { get; set; } = [];
    /// <summary>Lines for the player (an archived save, a save a test run wrote).</summary>
    public List<string> Notices { get; set; } = [];
    /// <summary>Things that failed; the run is retried at the next start when there are any.</summary>
    public List<string> Warnings { get; set; } = [];

    /// <summary>A short log for GD.Print or the console.</summary>
    public IEnumerable<string> Summary()
    {
        if (!Ran) { yield return $"{Source}: not migrated ({NotRunReason})"; yield break; }
        string verb = DryRun ? "would copy" : "copied";
        var byClass = Copied.GroupBy(c => c.Class).Select(g => $"{g.Key} {g.Count()}");
        yield return $"{Source}: {verb} {Copied.Count} files ({Mb(Copied.Sum(c => c.Bytes))}) into {Target}" +
                     (Copied.Count > 0 ? $" ({string.Join(", ", byClass)})" : "");
        if (Archived.Count > 0)
            yield return $"{(DryRun ? "would archive" : "archived")} {Archived.Count} files ({Mb(Archived.Sum(a => a.Bytes))}) under archive\\ (not restore points)";
        if (SettingsFilled.Count > 0) yield return $"launcher.json: {(DryRun ? "would fill" : "filled")} {string.Join(", ", SettingsFilled)}";
        foreach (var s in SettingsLeft) yield return $"launcher.json: left {s}";
        foreach (var s in Skipped) yield return $"left behind: {s.What} ({s.Files} file{(s.Files == 1 ? "" : "s")}, {Mb(s.Bytes)}): {s.Reason}";
        foreach (var n in Notices) yield return n;
        foreach (var w in Warnings) yield return "warning: " + w;
    }

    static string Mb(long bytes) => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
}

/// <summary>
/// Copies the real user state out of the folder that tool runs from the packaged Claude app wrote as
/// %LocalAppData%\DSCollection (really %LocalAppData%\Packages\Claude_*\LocalCache\Local\DSCollection, see
/// <see cref="AppDataPaths"/>) into the real launcher folder. Rules (docs/research/packaged-appdata.md and
/// mod-mount-wiring.md section 3.3):
/// <list type="bullet">
/// <item>Runs only in an unpackaged process (the launcher the player starts themselves), and once per change of the source:
/// migrated-from-packaged.json in the real folder keeps a fingerprint per source.</item>
/// <item>An allowlist. Caches (wiki\, maps\, icons\, themes\, hubs\bounds.tsv) are copied only when the real file is
/// missing or older and different; a newer real file is never replaced. A wiki is taken as a whole source only when its
/// pages.jsonl.gz is newer. ds3os\Injector.dll only when its SHA-256 is a known release.</item>
/// <item>launcher.json: only machine settings (where things are: Steam root, install and data folders), only where the
/// real file leaves them unset, only when the path exists on this PC, and not at all when the real file is newer. Never
/// Slot, SavePath, ShownGame, PlayMode or Difficulty, and never a setting that changes what a launch does to a game
/// (LaunchProgram, LaunchArguments, ClassicExtraFiles, BootDll, ModSources, Ds3Packages, Me3Exe).</item>
/// <item>Links and junctions in the packaged folder are never entered or read.</item>
/// <item>backups\ is archived as evidence under archive\packaged-app\&lt;family&gt;\backups\ (never a restore point).</item>
/// <item>Everything else stays behind: anything that names a save, a slot, a character or a ledger of written values,
/// test switches, and anything unknown. Copy only: the source is never changed or deleted.</item>
/// </list>
/// </summary>
public sealed class PackagedDataMigration
{
    public const string MarkerFile = "migrated-from-packaged.json";
    const string TmpSuffix = ".dsc-migrate.tmp";

    public sealed class Options
    {
        /// <summary>The real launcher folder. Default <see cref="AppDataPaths.Root"/>.</summary>
        public string? RealRoot { get; init; }
        /// <summary>The real %LocalAppData% to look for Packages\ in. Default <see cref="AppDataPaths.LocalAppData"/>.</summary>
        public string? LocalAppData { get; init; }
        public string PackagePattern { get; init; } = AppDataPaths.ClaudePackagePattern;
        /// <summary>Packaged folders to read instead of searching (tests, dsc appdata import --from).</summary>
        public IReadOnlyList<string>? Sources { get; init; }
        /// <summary>Default <see cref="AppDataPaths.Package"/>. A packaged process never migrates.</summary>
        public PackageContext? Package { get; init; }
        /// <summary>Report only; write nothing (not even the marker).</summary>
        public bool DryRun { get; init; }
        /// <summary>Run even when the marker says this source is unchanged.</summary>
        public bool Force { get; init; }
        /// <summary>SHA-256 (lower-case hex) of ds3os Injector.dll builds known to come from a ds3os release. Empty: never copied.</summary>
        public IReadOnlySet<string> KnownDs3osInjectors { get; init; } = new HashSet<string>();
        /// <summary>Whether a configured path exists on this PC (tests fake it).</summary>
        public Func<string, bool>? PathExists { get; init; }
        public Func<DateTime>? UtcNow { get; init; }
    }

    readonly string _root;
    readonly string _localAppData;
    readonly Options _o;
    readonly Func<string, bool> _exists;
    readonly Func<DateTime> _now;

    public PackagedDataMigration(Options? options = null)
    {
        _o = options ?? new Options();
        _root = Path.GetFullPath(_o.RealRoot ?? AppDataPaths.Root);
        _localAppData = _o.LocalAppData ?? AppDataPaths.LocalAppData;
        _exists = _o.PathExists ?? (p => File.Exists(p) || Directory.Exists(p));
        _now = _o.UtcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>Default run at launcher start-up. Never throws; problems end up in the reports' warnings.</summary>
    public static IReadOnlyList<PackagedMigrationReport> RunAtStartup(Options? options = null) => new PackagedDataMigration(options).Run();

    /// <summary>Every packaged folder found (or given), one report each.</summary>
    public IReadOnlyList<PackagedMigrationReport> Run()
    {
        var package = _o.Package ?? AppDataPaths.Package;
        var sources = _o.Sources ?? AppDataPaths.FindPackagedCopies(_localAppData, _o.PackagePattern);
        var reports = new List<PackagedMigrationReport>();
        foreach (var s in sources)
        {
            if (PackagedRefusal(s, package) is { } refused) { reports.Add(refused); continue; }
            PackagedMigrationReport r;
            try { r = RunOne(s); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Runs at launcher start-up: nothing here may stop the launcher. No marker is written, so it is tried again.
                r = new PackagedMigrationReport { Source = s, Target = _root, Ran = true, DryRun = _o.DryRun };
                r.Warnings.Add($"stopped: {ex.Message}");
            }
            reports.Add(r);
        }
        return reports;
    }

    // ---------------------------------------------------------------- classification

    enum Kind { Cache, Wiki, Settings, Injector, Archive, SyncRecord, Never, Unknown }

    sealed record Entry(string Full, string Rel, FileInfo Info, Kind Kind, string Group, string? Reason);

    static readonly (Regex Pattern, string Reason)[] NeverRules =
    [
        (R(@"^(character\.json|one-character\.json|characters/)"), "the master character: the player makes the one character in DS3 themselves; a test run's character must not become theirs"),
        (R(@"^sync-[^/]+\.json$"), "save-sync record of a save a test run wrote; the next read-back would pull that slot into the master"),
        (R(@"^pending-loadout-[^/]+\.json$"), "a test run's pending loadout; SaveWriteStep would apply it at the next launch"),
        (R(@"^journey\.json$"), "journey built from test characters; the real journey starts at the first real read"),
        (R(@"^templates/"), "slot templates name a save and a slot"),
        (R(@"^profiles/"), "Classic profiles: only the launcher that parked those files may put them back"),
        (R(@"^difficulty/"), "difficulty ledger of written values; it belongs with the files it edited (hand it to the difficulty thread)"),
        (R(@"^autoboot/"), "boot DLL copies, logs, dumps and test switches; rewritten before each start"),
        (R(@"^ui\.json"), "UI choices made by screenshot runs; the player makes these choices themselves"),
        (R(@"^(planner-draft\.json|plans/)"), "planner state from test runs"),
        (R(@"^npc-quests\.json$"), "quest marks from a test run"),
        (R(@"^multiplayer\.token$"), "a multiplayer sign-in token of the run that got it"),
        (R(@"^rejected/"), "files a save writer rejected; evidence for the run that made them"),
        (R(@"^(archive/|migrated-from-packaged\.json$)"), "this migration's own output"),
        (R(@"^mounts?/|^_dsc-mount/"), "a mount journal belongs in the game folder, never here"),
    ];

    /// <summary>Top-level files of one family are reported together (ui.json*, pending-loadout-*.json).</summary>
    static string GroupLabel(string top) =>
        top.StartsWith("ui.json", StringComparison.OrdinalIgnoreCase) ? "ui.json*"
        : top.StartsWith("pending-loadout-", StringComparison.OrdinalIgnoreCase) ? "pending-loadout-*.json"
        : top;

    static Regex R(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static Entry Classify(string full, string rel, FileInfo info)
    {
        string r = rel.Replace('\\', '/');
        string top = r.Contains('/') ? r[..r.IndexOf('/')] + "\\" : r;
        string name = Path.GetFileName(r);
        if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)
            || r.Split('/').Any(p => p.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)))
            return new(full, rel, info, Kind.Never, top, "an unfinished write");
        if (r.Equals("launcher.json", StringComparison.OrdinalIgnoreCase)) return new(full, rel, info, Kind.Settings, top, null);
        if (Regex.IsMatch(r, @"^sync-[^/]+\.json$", RegexOptions.IgnoreCase))
            return new(full, rel, info, Kind.SyncRecord, "sync-*.json", NeverRules[1].Reason);
        foreach (var (pattern, reason) in NeverRules)
            if (pattern.IsMatch(r)) return new(full, rel, info, Kind.Never, GroupLabel(top), reason);
        // Evidence first: a save backup may itself be named *.bak (a game's own .bak save), and every one of them is kept.
        if (r.StartsWith("backups/", StringComparison.OrdinalIgnoreCase)) return new(full, rel, info, Kind.Archive, top, null);
        if (name.Contains(".bak", StringComparison.OrdinalIgnoreCase)) return new(full, rel, info, Kind.Never, top, "a backup copy");
        var wiki = Regex.Match(r, @"^wiki/([^/]+)/(.+)$", RegexOptions.IgnoreCase);
        if (wiki.Success)
        {
            string group = $"wiki\\{wiki.Groups[1].Value}\\";
            if (wiki.Groups[2].Value.Equals("pending.jsonl", StringComparison.OrdinalIgnoreCase))
                return new(full, rel, info, Kind.Never, group, "an unfinished wiki import");
            return new(full, rel, info, Kind.Wiki, group, null);
        }
        if (Regex.IsMatch(r, @"^(maps|icons|themes)/", RegexOptions.IgnoreCase) || r.Equals("hubs/bounds.tsv", StringComparison.OrdinalIgnoreCase))
            return new(full, rel, info, Kind.Cache, top, null);
        if (r.Equals("ds3os/Injector.dll", StringComparison.OrdinalIgnoreCase)) return new(full, rel, info, Kind.Injector, top, null);
        return new(full, rel, info, Kind.Unknown, top, "not on the migration allowlist");
    }

    // ---------------------------------------------------------------- one source

    PackagedMigrationReport? PackagedRefusal(string source, PackageContext package) => !package.IsPackaged ? null : new PackagedMigrationReport
    {
        Source = source, Target = _root, DryRun = _o.DryRun,
        NotRunReason = $"this process runs inside the app package {package.FullName}, so what it writes here would land in the package's own copy",
    };

    /// <summary>Migrates one packaged folder (refused, like <see cref="Run"/>, in a packaged process).</summary>
    public PackagedMigrationReport RunOne(string source)
    {
        if (PackagedRefusal(source, _o.Package ?? AppDataPaths.Package) is { } refused) return refused;
        source = Path.GetFullPath(source);
        string? family = AppDataPaths.FamilyOfPackagedCopy(source);
        var report = new PackagedMigrationReport
        {
            Source = source, PackageFamily = family, Target = _root, DryRun = _o.DryRun, RanUtc = _now(),
        };
        if (!Directory.Exists(source)) { report.NotRunReason = "the folder does not exist"; return report; }
        if (Same(source, _root)) { report.NotRunReason = "the packaged folder is the launcher folder itself"; return report; }

        var links = new List<string>();
        var entries = FilesWithoutLinks(source, links)
            .Select(f => Classify(f, Path.GetRelativePath(source, f).Replace('/', '\\'), new FileInfo(f)))
            .OrderBy(e => e.Rel, StringComparer.OrdinalIgnoreCase)
            .ToList();
        report.Fingerprint = Fingerprint(entries.Where(e => e.Kind is not (Kind.Never or Kind.Unknown)));

        var marker = Marker.Load(_root);
        var previous = marker.Sources.FirstOrDefault(s => Same(s.Source, source));
        if (!_o.Force && previous is { Warnings.Count: 0 } && previous.Fingerprint == report.Fingerprint)
        {
            report.NotRunReason = $"already migrated on {previous.RanUtc:yyyy-MM-dd HH:mm} UTC and unchanged since";
            return report;
        }
        report.Ran = true;

        var skips = new Dictionary<(string What, string Reason), (int Files, long Bytes)>();
        void Skip(Entry e, string reason)
        {
            var key = (e.Group, reason);
            skips.TryGetValue(key, out var v);
            skips[key] = (v.Files + 1, v.Bytes + e.Info.Length);
        }

        string archiveDir = Path.Combine(_root, "archive", "packaged-app", family ?? "unknown-package");

        // Wiki sources go as a whole when their finished download is newer than ours.
        var wikiTake = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase); // group -> null (take) or reason
        foreach (var g in entries.Where(e => e.Kind == Kind.Wiki).Select(e => e.Group).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var theirs = new FileInfo(Path.Combine(source, Os(g), "pages.jsonl.gz"));
            var ours = new FileInfo(Path.Combine(_root, Os(g), "pages.jsonl.gz"));
            wikiTake[g] = !theirs.Exists ? "no finished download (pages.jsonl.gz is missing)"
                : ours.Exists && ours.Length > 0 && ours.LastWriteTimeUtc >= theirs.LastWriteTimeUtc ? "the wiki copy here is as new or newer"
                : null;
        }

        foreach (var e in entries)
        {
            try
            {
                switch (e.Kind)
                {
                    case Kind.Never:
                    case Kind.Unknown:
                    case Kind.SyncRecord:
                        Skip(e, e.Reason!);
                        break;
                    case Kind.Settings:
                        MigrateSettings(e, report, archiveDir);
                        break;
                    case Kind.Wiki when wikiTake[e.Group] is { } why:
                        Skip(e, why);
                        break;
                    case Kind.Wiki:
                    case Kind.Cache:
                        CopyIfNewer(e, Path.Combine(_root, Os(e.Rel)), e.Kind == Kind.Wiki ? "wiki" : "cache", report, Skip);
                        break;
                    case Kind.Injector:
                        string sha = Sha256(e.Full);
                        if (_o.KnownDs3osInjectors.Any(k => k.Trim().Equals(sha, StringComparison.OrdinalIgnoreCase))) CopyIfNewer(e, Path.Combine(_root, Os(e.Rel)), "ds3os", report, Skip);
                        else Skip(e, $"origin not verified (SHA-256 {sha} is not a known ds3os release); get Injector.dll from the ds3os release instead");
                        break;
                    case Kind.Archive:
                        ArchiveFile(e, Path.Combine(archiveDir, Os(e.Rel)), report);
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                report.Warnings.Add($"{e.Rel}: {ex.Message}");
            }
        }

        foreach (var link in links)
        {
            string rel = Path.GetRelativePath(source, link).Replace('/', '\\');
            var key = (rel, "a link or junction: never followed, so nothing outside the packaged folder is read through it");
            skips.TryGetValue(key, out var v);
            skips[key] = (v.Files + 1, v.Bytes);
        }
        report.Skipped = skips.Select(kv => new PackagedSkip(kv.Key.What, kv.Value.Files, kv.Value.Bytes, kv.Key.Reason))
            .OrderBy(s => s.What, StringComparer.OrdinalIgnoreCase).ToList();
        AddNotices(entries, report, archiveDir);

        if (!_o.DryRun)
        {
            if (report.Warnings.Count > 0) report.Notices.Add("Some files could not be copied; the launcher tries again at its next start.");
            marker.Sources.RemoveAll(s => Same(s.Source, source));
            marker.Sources.Add(report);
            marker.Save(_root);
        }
        return report;
    }

    /// <summary>
    /// Every file under <paramref name="root"/>, without entering or reading any symbolic link, junction or other reparse
    /// point (they go to <paramref name="links"/>). Directory.EnumerateFiles follows directory symlinks on Unix and would
    /// loop on one that points up; on Windows a junction would be listed as a file that cannot be read.
    /// </summary>
    static IEnumerable<string> FilesWithoutLinks(string root, List<string> links)
    {
        var flat = new EnumerationOptions { RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = false };
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", flat))
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0 || entry.LinkTarget != null) links.Add(entry.FullName);
                else if (entry is DirectoryInfo) pending.Push(entry.FullName);
                else yield return entry.FullName;
            }
        }
    }

    // ---------------------------------------------------------------- copying

    void CopyIfNewer(Entry e, string target, string cls, PackagedMigrationReport report, Action<Entry, string> skip)
    {
        var dst = new FileInfo(target);
        if (Directory.Exists(target)) { report.Warnings.Add($"{e.Rel}: a folder is in the way at {target}"); return; }
        bool replacing = false;
        if (dst.Exists)
        {
            if (dst.LastWriteTimeUtc >= e.Info.LastWriteTimeUtc) { skip(e, "the file here is as new or newer"); return; }
            if (dst.Length == e.Info.Length && Sha256(target) == Sha256(e.Full)) { skip(e, "the same file is already here"); return; }
            replacing = true;
        }
        string sha = _o.DryRun ? Sha256(e.Full) : CopyChecked(e.Full, target, e.Info.LastWriteTimeUtc, allowReplaceOlder: replacing);
        report.Copied.Add(new PackagedCopiedFile(e.Rel, cls, target, e.Info.Length, sha, replacing));
    }

    void ArchiveFile(Entry e, string target, PackagedMigrationReport report)
    {
        string sha = Sha256(e.Full);
        if (File.Exists(target))
        {
            if (Sha256(target) == sha) return; // archived by an earlier run
            target = $"{target}.{sha[..8]}";
            if (File.Exists(target)) return;
        }
        if (!_o.DryRun) CopyChecked(e.Full, target, e.Info.LastWriteTimeUtc, allowReplaceOlder: false);
        report.Archived.Add(new PackagedCopiedFile(e.Rel, "archive", target, e.Info.Length, sha, false));
    }

    /// <summary>Copies to a temp file, checks the copy against the source's hash, gives it the source's time and moves it in.
    /// Right before the move it checks again that no newer file appeared under the target name. Returns the SHA-256.</summary>
    static string CopyChecked(string from, string to, DateTime sourceUtc, bool allowReplaceOlder)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        string tmp = to + TmpSuffix;
        string sha = Sha256(from);
        File.Copy(from, tmp, overwrite: true);
        try
        {
            if (Sha256(tmp) != sha) throw new IOException($"{from} changed while it was copied");
            File.SetLastWriteTimeUtc(tmp, sourceUtc);
            var now = new FileInfo(to);
            if (now.Exists && (!allowReplaceOlder || now.LastWriteTimeUtc >= sourceUtc))
                throw new IOException($"{to} appeared or changed during the copy; kept it");
            File.Move(tmp, to, overwrite: allowReplaceOlder);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
        return sha;
    }

    static string Sha256(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }

    static string Fingerprint(IEnumerable<Entry> entries)
    {
        var sb = new StringBuilder();
        foreach (var e in entries)
            sb.Append(e.Rel.ToLowerInvariant()).Append('|').Append(e.Info.Length).Append('|').Append(e.Info.LastWriteTimeUtc.Ticks).Append('\n');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    /// <summary>A report path ('\' separators) as a path on this OS.</summary>
    static string Os(string rel) => rel.Replace('\\', Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar);

    static bool Same(string a, string b) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- launcher.json

    /// <summary>Machine settings: where things are on this PC. Copied only where the real launcher.json leaves them unset.</summary>
    static readonly string[] MachineSettings =
        ["SteamRoot", "Ds3DataDirs", "Ds3Regulation", "Ds2ModelDirs", "GearPortOut", "ModRoot", "DsrDataDirs"];
    static readonly string[] MachineGameSettings = ["InstallDir"];
    /// <summary>Values that are not paths (no exists check). None are carried today.</summary>
    static readonly string[] NotPaths = [];

    const string LaunchChoice = "decides how a game starts or what goes into it (in Classic too); a test run's choice must not reach a real launch, so the player sets it themselves";

    static readonly Dictionary<string, string> PlayerSettings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Slot"] = "names a slot a test run picked",
        ["SavePath"] = "names a save; the launcher finds the newest save itself",
        ["ShownGame"] = "a test run's pick",
        ["PlayMode"] = "the player chooses Classic or Collection themselves",
        ["Difficulty"] = "the player chooses the difficulty themselves",
        ["Ds3Savefile"] = "names a save",
        // Settings that change what a launch does to a game. A test run may point them at scratch builds, a fake launcher
        // or a test package; carried over, the next real launch (Classic included) would use them.
        ["LaunchProgram"] = LaunchChoice,
        ["LaunchArguments"] = LaunchChoice,
        ["ClassicExtraFiles"] = "files every Classic launch moves out of the game folder; " + LaunchChoice,
        ["BootDll"] = "the DLL injected into every game; " + LaunchChoice,
        ["ModSources"] = "what a Collection launch mounts into the game folder; " + LaunchChoice,
        ["Ds3Packages"] = "what me3 serves to DS3; " + LaunchChoice,
        ["Me3Exe"] = "the program that starts DS3 in the Collection; " + LaunchChoice,
    };

    static readonly JsonSerializerOptions SettingsJson = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    void MigrateSettings(Entry e, PackagedMigrationReport report, string archiveDir)
    {
        string realPath = Path.Combine(_root, "launcher.json");
        var real = new FileInfo(realPath);
        if (real.Exists && real.LastWriteTimeUtc >= e.Info.LastWriteTimeUtc)
        {
            report.SettingsLeft.Add("everything: the launcher.json here is newer");
            return;
        }
        if (JsonNode.Parse(File.ReadAllText(e.Full)) is not JsonObject theirs)
        {
            report.Warnings.Add("launcher.json in the packaged folder is not a JSON object; left it");
            return;
        }
        JsonObject ours;
        if (real.Exists)
        {
            try { ours = JsonNode.Parse(File.ReadAllText(realPath)) as JsonObject ?? throw new JsonException("not an object"); }
            catch (JsonException ex)
            {
                report.Warnings.Add($"the launcher.json here cannot be read ({ex.Message}); left it as it is");
                return;
            }
        }
        else ours = new JsonObject();
        var defaults = JsonSerializer.SerializeToNode(new LauncherSettings(), SettingsJson)!.AsObject();

        foreach (var (name, value) in theirs)
        {
            if (name == "Games") continue;
            if (!MachineSettings.Contains(name)) { report.SettingsLeft.Add($"{name}: {PlayerSettings.GetValueOrDefault(name, "not a machine setting")}"); continue; }
            Fill(ours, name, name, value, defaults[name], report);
        }
        if (theirs["Games"] is JsonObject games)
            foreach (var (game, gs) in games)
            {
                if (gs is not JsonObject g) continue;
                foreach (var (name, value) in g)
                {
                    string label = $"Games.{game}.{name}";
                    if (!MachineGameSettings.Contains(name)) { report.SettingsLeft.Add($"{label}: {PlayerSettings.GetValueOrDefault(name, "not a machine setting")}"); continue; }
                    var og = ours["Games"] as JsonObject ?? new JsonObject();
                    var target = og[game] as JsonObject ?? new JsonObject();
                    if (!Fill(target, name, label, value, null, report)) continue;
                    // Only a filled value creates the Games / game objects in the real file.
                    if (target.Parent is null) og[game] = target;
                    if (og.Parent is null) ours["Games"] = og;
                }
            }

        if (report.SettingsFilled.Count == 0 || _o.DryRun) return;
        Directory.CreateDirectory(_root);
        if (real.Exists)
        {
            Directory.CreateDirectory(archiveDir);
            string keep = Path.Combine(archiveDir, $"launcher.json.before-migration-{CharacterStore.Stamp(_now())}");
            File.Copy(realPath, keep);
        }
        File.WriteAllText(realPath + ".tmp", ours.ToJsonString(SettingsJson));
        File.Move(realPath + ".tmp", realPath, overwrite: true);
    }

    /// <summary>Sets <paramref name="name"/> in <paramref name="ours"/> when allowed; true when it did.</summary>
    bool Fill(JsonObject ours, string name, string label, JsonNode? value, JsonNode? defaultValue, PackagedMigrationReport report)
    {
        if (value is null) return false;
        if (ours[name] is not null) { report.SettingsLeft.Add($"{label}: already set here"); return false; }
        if (defaultValue is not null && JsonNode.DeepEquals(value, defaultValue)) return false; // the default; nothing to carry
        var kept = NotPaths.Contains(name) ? value.DeepClone() : KeepExisting(value);
        if (kept is null) { report.SettingsLeft.Add($"{label}: the path does not exist on this PC"); return false; }
        ours[name] = kept;
        report.SettingsFilled.Add(label);
        return true;
    }

    /// <summary>The value with every absolute path that does not exist dropped (null when nothing is left).</summary>
    JsonNode? KeepExisting(JsonNode value)
    {
        switch (value)
        {
            case JsonValue v when v.TryGetValue(out string? s):
                return !LooksAbsolute(s) || _exists(s) ? JsonValue.Create(s) : null;
            case JsonArray a:
                var arr = new JsonArray();
                foreach (var item in a) if (item is not null && KeepExisting(item) is { } k) arr.Add(k);
                return arr.Count > 0 ? arr : null;
            case JsonObject o:
                var obj = new JsonObject();
                foreach (var (k, item) in o) if (item is not null && KeepExisting(item) is { } kept) obj[k] = kept;
                return obj.Count > 0 ? obj : null;
            default:
                return value.DeepClone();
        }
    }

    static bool LooksAbsolute(string s) =>
        Path.IsPathRooted(s) || Regex.IsMatch(s, @"^[A-Za-z]:[\\/]") || s.StartsWith(@"\\", StringComparison.Ordinal);

    // ---------------------------------------------------------------- notices

    void AddNotices(List<Entry> entries, PackagedMigrationReport report, string archiveDir)
    {
        string verb = _o.DryRun ? "would be kept" : "is kept";
        foreach (var a in report.Archived)
        {
            var m = Regex.Match(a.RelativePath, @"^backups\\([^\\]+)\\([0-9]{8}-[0-9]{6})-[0-9]{7}_([^\\]+)$", RegexOptions.IgnoreCase);
            if (!m.Success || !DateTime.TryParseExact(m.Groups[2].Value, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp)) continue;
            string game = GameInfo.All.FirstOrDefault(g => g.Short.Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase))?.Name ?? m.Groups[1].Value;
            string when = stamp.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            string reasonFile = Path.Combine(report.Source, Os(a.RelativePath) + ".state", SaveBackups.ReasonFile);
            string reason = "";
            try { if (File.Exists(reasonFile)) reason = $" (\"{File.ReadAllText(reasonFile).Trim()}\")"; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            report.Notices.Add($"A copy of your {game} save {m.Groups[3].Value} from {when} UTC, taken by a launcher run started from the Claude app{reason}, " +
                               $"{verb} in {a.Target}. It is not a restore point.");
        }
        foreach (var e in entries.Where(e => e.Kind == Kind.SyncRecord))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(e.Full)) is not JsonObject rec) continue;
                string? save = (string?)rec["savePath"];
                if (save is null || rec["writtenUtc"] is null) continue;
                string written = DateTime.Parse((string)rec["writtenUtc"]!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal)
                    .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                string backupName = Path.GetFileName(((string?)rec["backupPath"] ?? "").Replace('\\', '/'));
                var archived = backupName.Length > 0
                    ? report.Archived.FirstOrDefault(a => Path.GetFileName(Os(a.RelativePath)).Equals(backupName, StringComparison.OrdinalIgnoreCase))
                      ?? FindArchived(archiveDir, backupName)
                    : null;
                report.Notices.Add($"A launcher run started from the Claude app wrote {(string?)rec["characterName"] ?? "a character"} into slot {rec["slot"]} of {save} " +
                                   $"on {written} UTC. The launcher here has no record of that write." +
                                   (archived is not null ? $" The save from before it {verb} in {archived.Target}." : ""));
            }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException) { }
        }
    }

    static PackagedCopiedFile? FindArchived(string archiveDir, string name)
    {
        if (!Directory.Exists(archiveDir)) return null;
        var hit = Directory.EnumerateFiles(archiveDir, name, SearchOption.AllDirectories).FirstOrDefault();
        return hit is null ? null : new PackagedCopiedFile(name, "archive", hit, new FileInfo(hit).Length, "", false);
    }

    // ---------------------------------------------------------------- marker

    sealed class Marker
    {
        public string Format { get; set; } = "dscollection-packaged-migration";
        public int FormatVersion { get; set; } = 1;
        public List<PackagedMigrationReport> Sources { get; set; } = [];

        static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        public static Marker Load(string root)
        {
            string p = Path.Combine(root, MarkerFile);
            try
            {
                if (File.Exists(p)) return JsonSerializer.Deserialize<Marker>(File.ReadAllText(p), Json) ?? new Marker();
            }
            catch (Exception ex) when (ex is JsonException or IOException) { }
            return new Marker();
        }

        public void Save(string root)
        {
            Directory.CreateDirectory(root);
            string p = Path.Combine(root, MarkerFile);
            File.WriteAllText(p + ".tmp", JsonSerializer.Serialize(this, Json));
            File.Move(p + ".tmp", p, overwrite: true);
        }
    }

    /// <summary>The reports kept in the real folder's marker (what earlier runs did).</summary>
    public static IReadOnlyList<PackagedMigrationReport> History(string? realRoot = null) => Marker.Load(realRoot ?? AppDataPaths.Root).Sources;
}
