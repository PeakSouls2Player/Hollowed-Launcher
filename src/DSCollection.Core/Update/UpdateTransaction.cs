namespace DSCollection.Core.Update;

/// <summary>One file the swap touches: <see cref="HadOld"/> says a file was there before and was moved to the rollback folder.</summary>
public sealed record SwapOp(string Path, bool HadOld, bool Remove);

/// <summary>A swap in progress (journal.json) or the last finished one (last-update.json, what Roll back undoes).</summary>
public sealed record SwapJournal(string Product, string From, string To, List<SwapOp> Ops, bool Committed);

/// <summary>
/// Puts a staged version in place, all or nothing. Every old file is moved (never copied or deleted) into
/// .dsc-update\rollback and every new one moved in from staging, on the same volume, so each step is a rename. The
/// journal is written before the first rename: if the process dies half-way, <see cref="Recover"/> (run at the next
/// start) moves every old file back. After a finished swap the old files stay in rollback until the next update, so
/// <see cref="RollBack"/> can return to the previous version.
/// </summary>
public static class UpdateTransaction
{
    public static int Retries { get; set; } = 10;
    public static TimeSpan RetryDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    public static void Commit(UpdateFolder f, UpdatePlan plan)
    {
        if (File.Exists(f.JournalPath)) throw new UpdateException("an earlier update was interrupted; restart the launcher first so it can be undone");
        string staging = f.StagingDir(plan.To.Version);
        foreach (var file in plan.Changes)
            if (!File.Exists(Path.Combine(staging, file.Path.Replace('/', Path.DirectorySeparatorChar))))
                throw new UpdateException($"{file.Path} is not downloaded yet");

        // The previous rollback set is dropped: one step back is kept.
        DeleteTree(f.RollbackDir);
        if (File.Exists(f.LastCommitPath)) File.Delete(f.LastCommitPath);
        if (File.Exists(f.InstalledPath)) File.Copy(f.InstalledPath, f.PreviousPath, true);
        else if (File.Exists(f.PreviousPath)) File.Delete(f.PreviousPath);

        var ops = plan.Changes.Select(c => new SwapOp(c.Path, File.Exists(f.Local(c.Path)), false))
            .Concat(plan.Removes.Select(r => new SwapOp(r, true, true))).ToList();
        var journal = new SwapJournal(plan.Product, plan.FromVersion ?? "", plan.To.Version, ops, false);
        UpdateFolder.Write(f.JournalPath, journal);
        f.AppendLog($"swap {plan.Product} {journal.From} -> {journal.To}: {ops.Count} files");
        try
        {
            foreach (var op in ops)
            {
                string live = f.Local(op.Path), back = Backup(f, op.Path);
                if (op.HadOld && File.Exists(live) && !File.Exists(back)) Move(live, back);
                if (!op.Remove) Move(Path.Combine(staging, op.Path.Replace('/', Path.DirectorySeparatorChar)), live);
            }
            UpdateFolder.Write(f.InstalledPath, new InstalledRecord(plan.To, WriteTimes(f, plan.To)));
            UpdateFolder.Write(f.LastCommitPath, journal with { Committed = true });
            File.Delete(f.JournalPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            f.AppendLog($"swap failed ({e.Message}); undoing");
            Undo(f, journal);
            throw new UpdateException($"the update could not replace {e.Message}; nothing was changed", e);
        }
        DeleteTree(Path.Combine(f.Dir, "staging"));
        DeleteTree(f.CacheDir);
        f.AppendLog($"swap {plan.Product} -> {journal.To} done");
    }

    /// <summary>Undoes a swap a crash left half-done. True when there was one.</summary>
    public static bool Recover(UpdateFolder f)
    {
        if (UpdateFolder.Read<SwapJournal>(f.JournalPath) is not { } j) return false;
        f.AppendLog($"recovering interrupted swap {j.Product} {j.From} -> {j.To}");
        Undo(f, j);
        return true;
    }

    /// <summary>Returns to the version before the last update. The version rolled back from is not offered again until a newer one appears.</summary>
    public static SwapJournal RollBack(UpdateFolder f)
    {
        if (File.Exists(f.JournalPath)) Recover(f);
        if (UpdateFolder.Read<SwapJournal>(f.LastCommitPath) is not { Committed: true } j) throw new UpdateException("there is no update to roll back");
        if (f.ReadInstalled() is { } now && now.Manifest.Version != j.To) throw new UpdateException($"installed is {now.Manifest.Version}, not {j.To}; nothing to roll back");
        UpdateFolder.Write(f.JournalPath, j with { Committed = false });
        Undo(f, j);
        if (File.Exists(f.PreviousPath)) File.Move(f.PreviousPath, f.InstalledPath, true);
        else if (File.Exists(f.InstalledPath)) File.Delete(f.InstalledPath);
        File.Delete(f.LastCommitPath);
        var st = f.ReadState();
        var skipped = new Dictionary<string, string>(st.Skipped ?? []) { [j.Product] = j.To };
        f.WriteState(st with { Skipped = skipped });
        f.AppendLog($"rolled back {j.Product} {j.To} -> {j.From}");
        return j;
    }

    static void Undo(UpdateFolder f, SwapJournal j)
    {
        string staging = f.StagingDir(j.To);
        for (int i = j.Ops.Count - 1; i >= 0; i--)
        {
            var op = j.Ops[i];
            string live = f.Local(op.Path), back = Backup(f, op.Path);
            if (op.HadOld)
            {
                if (!File.Exists(back)) continue;   // never moved: the live file is still the old one
                if (File.Exists(live)) Delete(live);
                Move(back, live);
            }
            else if (!op.Remove && File.Exists(live))
            {
                // A new file: back to staging if that is still there (a retry can reuse it), else gone.
                string st = Path.Combine(staging, op.Path.Replace('/', Path.DirectorySeparatorChar));
                if (Directory.Exists(staging) && !File.Exists(st)) Move(live, st); else Delete(live);
            }
        }
        File.Delete(f.JournalPath);
    }

    public static Dictionary<string, long> WriteTimes(UpdateFolder f, UpdateManifest m)
    {
        var d = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in m.Files)
        {
            var fi = new FileInfo(f.Local(file.Path));
            if (fi.Exists) d[file.Path] = fi.LastWriteTimeUtc.Ticks;
        }
        return d;
    }

    static string Backup(UpdateFolder f, string rel) => Path.Combine(f.RollbackDir, rel.Replace('/', Path.DirectorySeparatorChar));

    static void Move(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        Retry(() => File.Move(from, to, false));
    }

    static void Delete(string p) => Retry(() => File.Delete(p));

    /// <summary>Antivirus and indexers hold new files for a moment; a few retries ride that out.</summary>
    static void Retry(Action a)
    {
        for (int i = 1; ; i++)
        {
            try { a(); return; }
            catch (Exception e) when (i < Retries && e is IOException or UnauthorizedAccessException && e is not FileNotFoundException and not DirectoryNotFoundException)
            {
                Thread.Sleep(RetryDelay);
            }
        }
    }

    /// <summary>Deletes a folder of plain files (the updater's own folders never hold junctions).</summary>
    public static void DeleteTree(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        }
        Directory.Delete(dir, true);
    }
}
