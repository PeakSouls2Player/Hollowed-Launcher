using System.Text.Json;
using DSCollection.Core.Model;

namespace DSCollection.Core.Launch;

/// <summary>One file the first run brought back to stock (&lt;data&gt;\mount\baseline-dsr.json).</summary>
/// <param name="GameFolder">The install it was done in (null in records written before the audit of 2026-10-30: any folder).</param>
public sealed record BaselineFile(string Rel, string StockSha256, string StockFrom, string WasSha256, string Backup, DateTime WhenUtc, string? GameFolder = null);

public sealed partial class ModMount
{
    /// <summary>
    /// SHA-256 prefixes of patched DSR files (mod-mount-wiring.md 1.2, observed). A "stock" backup with one of these is
    /// not stock (for example a .before-items file, which is the spells-only state), so the baseline refuses it.
    /// </summary>
    public static readonly IReadOnlyList<string> KnownPatchedDsr =
    [
        "07ecc175e54961bf", // GameParam, item standard (spells + items): inferred live in the install now
        "e2292ae923a500e2", // GameParam, spells only (= *.before-items)
        "d8d36bbdd2cc42ef", // GameParam, GearPort out\dsr 10-30 05:33
        "f7ed609efd762b8d", // GameParam, GearPort _old\dlc
        "e7c252730298f579", // GameParam, GearPort _old\behaviour2
        "dd967435012166fd", // item.msgbnd, item standard
        "0d345219653ffdcf", // item.msgbnd, GearPort out\dsr
        "c3a9322bbbe35094", // item.msgbnd, GearPort _old
    ];

    /// <summary>What earlier first runs recorded (empty when none, or when the record cannot be parsed).</summary>
    List<BaselineFile> ReadBaselineRecord(Game game)
    {
        string record = BaselineRecordPath(game);
        if (!File.Exists(record)) return [];
        try { return JsonSerializer.Deserialize<List<BaselineFile>>(ModMountFileSystem.ReadAllTextShared(record), MountJournal.Json) ?? []; }
        catch (JsonException) { return []; }
    }

    string BaselineRecordPath(Game game) => Path.Combine(_dataDir, "mount", "baseline-" + game.ToString().ToLowerInvariant() + ".json");

    /// <summary>
    /// The one-time "make the resting state vanilla" for DSR, whose patch tools edited GameParam and item.msgbnd in place.
    /// For each: the stock copy is the first of *.before-spells, *.before-items; if the live file differs, the live (patched)
    /// file is first copied to &lt;data&gt;\mount\first-run\dsr\&lt;stamp&gt;\ and checked, then the stock copy replaces it
    /// (temp file, rename, re-hash). Copies only: the *.before-* files stay. Idempotent: a stock install is left alone.
    /// Refuses while DSR runs, while a mount is open, or when the stock candidate looks patched. Other games: nothing to do.
    /// </summary>
    public BaselineResult EnsureBaseline(Game game, string gameFolder)
    {
        var log = new List<string>();
        try { return EnsureBaselineCore(game, gameFolder, log); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A locked or access-denied file (Steam's common folder without admin): refuse, never throw out of the launch step.
            string m = $"The DSR install could not be brought to stock ({e.Message}). The patched files, if any were replaced, are in {Path.Combine(_dataDir, "mount", "first-run", "dsr")}.";
            log.Add(m);
            return new BaselineResult(false, m, log);
        }
    }

    BaselineResult EnsureBaselineCore(Game game, string gameFolder, List<string> log)
    {
        if (game != Game.Dsr) return new BaselineResult(true, "Nothing to bring to stock for this game.", log);
        gameFolder = Path.GetFullPath(gameFolder);
        BaselineResult Refuse(string m) { log.Add(m); return new BaselineResult(false, m, log); }
        const string verify = "Verify integrity of game files in Steam (Properties, Installed files), then start again.";

        if (_isRunning(game)) return Refuse("Dark Souls Remastered is running; its files are brought to stock after it exits.");
        try
        {
            var j = LoadJournal(game, gameFolder);
            if (j is not null && j.Phase != MountPhase.Mounted)
                return Refuse("A DSR mount is still open; recover it first.");
            if (j is not null)
                return new BaselineResult(true, "DSR is mounted; its stock files are parked.", log);
        }
        catch (InvalidDataException e) { return Refuse(e.Message); }

        var earlier = ReadBaselineRecord(game);
        var pending = new List<(string Rel, string Live, string Stock, string LiveSha, string StockSha)>();
        foreach (var (rel, backups) in ModSources.DsrStockBackups)
        {
            string live = Abs(gameFolder, rel);
            if (!_fs.IsFile(live)) return Refuse($"The DSR install has no {rel}. {verify}");
            string? stock = backups.Select(ext => live + ext).FirstOrDefault(_fs.IsFile);
            string liveSha = _fs.Sha256(live);
            if (stock is null)
            {
                log.Add($"{rel}: no *.before-* backup; the live file ({liveSha[..16]}…) is taken as stock.");
                if (KnownPatchedDsr.Any(k => liveSha.StartsWith(k, StringComparison.Ordinal)))
                    return Refuse($"{rel} is a patched file ({liveSha[..16]}…) and there is no stock backup next to it. {verify}");
                continue;
            }
            string stockSha = _fs.Sha256(stock);
            if (KnownPatchedDsr.Any(k => stockSha.StartsWith(k, StringComparison.Ordinal)))
                return Refuse($"The stock candidate {Path.GetFileName(stock)} is a patched file ({stockSha[..16]}…), not stock. Nothing was changed. {verify}");
            if (_sources.SourceOf(game, rel) is { } src && _fs.IsFile(src))
            {
                if (_fs.Sha256(src) == stockSha)
                    return Refuse($"The stock candidate {Path.GetFileName(stock)} is the mod's own file. Nothing was changed. {verify}");
                if (_fs.IdOf(src) is { } sid && _fs.IdOf(live) == sid)
                    return Refuse($"{rel} in the install is a link to the mod source, but no mount journal is open. Nothing was changed: run recovery or remove the link by hand.");
            }
            if (StockCheck?.Invoke(rel, stock) is { } bad)
                return Refuse($"The stock candidate {Path.GetFileName(stock)} does not look stock: {bad}. Nothing was changed. {verify}");
            if (liveSha == stockSha)
            {
                log.Add($"{rel}: already stock ({stockSha[..16]}…).");
                continue;
            }
            // The first run is one-time. Once it brought this file to stock, a live file that is neither the stock copy, nor
            // a known patched build, nor a patched file the first run saw before, is most likely a Steam update of DSR: the
            // old *.before-* copy must not go over the new official file (on every launch). Refused, nothing changed: the way
            // out is a verify (a patch tool wrote it again) or moving the old stock copy aside (Steam updated it). Accepting it
            // as stock instead would let a patch tool's new build through to Classic online (audit 2026-10-30).
            var done = earlier.Where(b => string.Equals(b.Rel, rel, StringComparison.OrdinalIgnoreCase)
                && (b.GameFolder is null || SamePath(b.GameFolder, gameFolder))).ToList();
            if (done.Count > 0 && !KnownPatchedDsr.Any(k => liveSha.StartsWith(k, StringComparison.Ordinal))
                && !done.Any(b => string.Equals(b.WasSha256, liveSha, StringComparison.OrdinalIgnoreCase)))
                return Refuse($"{rel} ({liveSha[..16]}…) is not the stock copy {Path.GetFileName(stock)} ({stockSha[..16]}…) and not a patched build " +
                    $"this launcher knows, and the first run already brought it to stock on {done[^1].WhenUtc:u}. Either a patch tool wrote it again, or " +
                    $"Steam updated DSR and {Path.GetFileName(stock)} is the old version's stock file. Nothing was changed. {verify} " +
                    $"If this message comes back after the verify, Steam updated DSR: move {string.Join(" and ", backups.Select(ext => Path.GetFileName(live) + ext).Where(n => _fs.IsFile(Path.Combine(Path.GetDirectoryName(live)!, n))))} " +
                    $"out of {Path.GetDirectoryName(live)}, then start again.");
            pending.Add((rel, live, stock, liveSha, stockSha));
        }
        if (pending.Count == 0) return new BaselineResult(true, "The DSR install is at stock.", log);

        // Back up every patched file first, all checked, before any change.
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        string backupRoot = Path.Combine(_dataDir, "mount", "first-run", "dsr", stamp);
        // Two runs in the same millisecond (a patch tool rewrote the file right after a run) get their own folder,
        // so the "already exists" check below only ever meets a real collision (integration 2026-10-30).
        for (int n = 2; _fs.Exists(backupRoot); n++)
            backupRoot = Path.Combine(_dataDir, "mount", "first-run", "dsr", $"{stamp}-{n}");
        var placed = new List<BaselineFile>();
        foreach (var p in pending)
        {
            string backup = Abs(backupRoot, p.Rel);
            _fs.CreateDirectory(Path.GetDirectoryName(backup)!);
            if (_fs.Exists(backup)) return Refuse($"The backup {backup} already exists. Nothing was changed.");
            _fs.CopyFile(p.Live, backup);
            if (_fs.Sha256(backup) != p.LiveSha) return Refuse($"The backup copy {backup} does not match the live file. Nothing was changed.");
            log.Add($"{p.Rel}: patched file ({p.LiveSha[..16]}…) backed up to {backup}.");
        }
        foreach (var p in pending)
        {
            string tmp = p.Live + TmpSuffix;
            try
            {
                if (_fs.IsFile(tmp)) _fs.DeleteFile(tmp);
                _fs.CopyFile(p.Stock, tmp);
                if (_fs.Sha256(tmp) != p.StockSha) { _fs.DeleteFile(tmp); return Refuse($"Copying {p.Stock} failed its check. {p.Rel} was not changed."); }
                Retry(() => File.Move(tmp, p.Live, overwrite: true));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                try { if (_fs.IsFile(tmp)) _fs.DeleteFile(tmp); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
                throw;
            }
            if (_fs.Sha256(p.Live) != p.StockSha) return Refuse($"{p.Rel} does not have the stock SHA-256 after the copy. The patched file is in {backupRoot}.");
            log.Add($"{p.Rel}: stock file from {Path.GetFileName(p.Stock)} ({p.StockSha[..16]}…) put in place.");
            placed.Add(new BaselineFile(p.Rel, p.StockSha, p.Stock, p.LiveSha, Abs(backupRoot, p.Rel), DateTime.UtcNow, gameFolder));
        }
        var all = new List<BaselineFile>(earlier);
        all.AddRange(placed);
        _fs.WriteAllTextAtomic(BaselineRecordPath(game), JsonSerializer.Serialize(all, MountJournal.Json));
        string m = $"The DSR install is back at stock ({placed.Count} file(s)); the patched copies are kept in {backupRoot}.";
        log.Add(m);
        return new BaselineResult(true, m, log);
    }
}
