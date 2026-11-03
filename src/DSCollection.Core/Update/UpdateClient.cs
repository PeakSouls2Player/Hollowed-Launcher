using System.Security.Cryptography;
using System.Text.Json;

namespace DSCollection.Core.Update;

/// <summary>A newer (or first) version of a product found in the channel.</summary>
public sealed record UpdateOffer(string Product, string? InstalledVersion, UpdateManifest Manifest, long Sequence)
{
    public string Version => Manifest.Version;
}

/// <summary>What an update changes under one root, and how much of it must be downloaded.</summary>
public sealed record UpdatePlan(string Product, string? FromVersion, UpdateManifest To, IReadOnlyList<UpdateFile> Changes, IReadOnlyList<string> Removes, long DownloadBytes, long WriteBytes)
{
    public bool IsEmpty => Changes.Count == 0 && Removes.Count == 0;
}

/// <summary>Download progress: bytes fetched from the feed and bytes written to staging, out of the plan's totals.</summary>
public readonly record struct UpdateProgress(string Stage, long Done, long Total, string? File = null)
{
    public double Fraction => Total <= 0 ? 1 : Math.Clamp((double)Done / Total, 0, 1);
}

/// <summary>
/// The update client for one product root: check the signed channel, plan against what is on disk, download only the
/// missing bytes into staging (resumable: every verified piece is kept until the swap), then swap with
/// <see cref="UpdateTransaction"/>. The caller makes sure no game is running (<see cref="UpdateGuard"/>).
/// </summary>
public sealed class UpdateClient(UpdateSource source, string channel, string product, string root, IReadOnlyList<string>? trustedKeys = null)
{
    readonly IReadOnlyList<string> _keys = trustedKeys ?? UpdateKeys.Trusted;
    public UpdateFolder Folder { get; } = new(root);
    public int Parallel { get; init; } = 4;

    /// <summary>The channel, after its signature and replay checks. Throws <see cref="UpdateException"/> when it fails them.</summary>
    public async Task<UpdateChannel> ReadChannelAsync(CancellationToken ct = default)
    {
        string rel = UpdateFormat.ChannelFile(channel);
        var bytes = await source.GetAsync(rel, ct).ConfigureAwait(false);
        var sig = System.Text.Encoding.ASCII.GetString(await source.GetAsync(rel + ".sig", ct).ConfigureAwait(false));
        if (!UpdateSignature.Verify(bytes, sig, _keys)) throw new UpdateException("the update feed's signature does not match; nothing was downloaded");
        UpdateChannel ch;
        try { ch = JsonSerializer.Deserialize<UpdateChannel>(bytes, UpdateFormat.Json) ?? throw new UpdateException("empty channel"); }
        catch (JsonException e) { throw new UpdateException("the update feed's index is not readable", e); }
        if (ch.Schema != UpdateFormat.Schema) throw new UpdateException($"the update feed is format {ch.Schema}; this launcher reads {UpdateFormat.Schema}");
        if (ch.Channel != channel) throw new UpdateException($"the feed's index is for channel '{ch.Channel}', not '{channel}'");
        var st = Folder.ReadState();
        if (ch.Sequence < st.SeenSequence) throw new UpdateException($"the update feed is older than one already seen (#{ch.Sequence} < #{st.SeenSequence}); ignoring it");
        return ch;
    }

    /// <summary>The channel's version when it is newer than the installed one (or nothing is recorded as installed), else null.</summary>
    /// <param name="installedFallback">The version to assume when no install record exists yet (the launcher's own version, or the zip's).</param>
    public async Task<UpdateOffer?> CheckAsync(string? installedFallback = null, CancellationToken ct = default)
    {
        var ch = await ReadChannelAsync(ct).ConfigureAwait(false);
        if (!ch.Products.TryGetValue(product, out var entry)) return null;
        string? installed = Folder.ReadInstalled()?.Manifest.Version ?? installedFallback;
        if (installed != null && UpdateVersion.TryParse(installed, out var iv) && UpdateVersion.Parse(entry.Version).CompareTo(iv) <= 0)
        {
            RememberSequence(ch.Sequence);
            return null;
        }
        if (Folder.ReadState().Skipped?.GetValueOrDefault(product) == entry.Version) return null;
        var manBytes = await source.GetAsync(entry.Manifest, ct).ConfigureAwait(false);
        if (!UpdateFormat.IsSha256(entry.Sha256) || Convert.ToHexStringLower(SHA256.HashData(manBytes)) != entry.Sha256)
            throw new UpdateException($"the {product} {entry.Version} manifest does not match the signed index; nothing was downloaded");
        var man = JsonSerializer.Deserialize<UpdateManifest>(manBytes, UpdateFormat.Json) ?? throw new UpdateException("empty manifest");
        man.Validate(product);
        if (man.Version != entry.Version) throw new UpdateException("the manifest's version does not match the index");
        RememberSequence(ch.Sequence);
        return new UpdateOffer(product, installed, man, ch.Sequence);
    }

    void RememberSequence(long seq)
    {
        var st = Folder.ReadState();
        if (seq > st.SeenSequence) Folder.WriteState(st with { SeenSequence = seq });
    }

    /// <summary>
    /// Compares the target version with the disk. A file the install record lists with the same size and write time is
    /// trusted without reading it; anything else of the right size is hashed (the first update after a zip install
    /// reads everything once). Files the target drops are removed only if the install record says they were ours.
    /// </summary>
    public UpdatePlan Plan(UpdateManifest target, IProgress<UpdateProgress>? progress = null)
    {
        var rec = Folder.ReadInstalled();
        var recFiles = rec?.Manifest.Files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase) ?? [];
        var changes = new List<UpdateFile>();
        long total = target.TotalBytes, done = 0;
        foreach (var f in target.Files)
        {
            var fi = new FileInfo(Folder.Local(f.Path));
            bool same;
            if (!fi.Exists || fi.Length != f.Size) same = false;
            else if (recFiles.TryGetValue(f.Path, out var was) && was.Sha256 == f.Sha256 && rec!.WriteTimes.GetValueOrDefault(f.Path) == fi.LastWriteTimeUtc.Ticks) same = true;
            else
            {
                progress?.Report(new UpdateProgress("check", done, total, f.Path));
                using var fs = fi.OpenRead();
                same = Convert.ToHexStringLower(SHA256.HashData(fs)) == f.Sha256;
            }
            done += f.Size;
            if (!same) changes.Add(f);
        }
        var keep = new HashSet<string>(target.Files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        var removes = recFiles.Keys.Where(p => !keep.Contains(p) && File.Exists(Folder.Local(p))).ToList();

        var local = LocalPieces(rec);
        long download = 0;
        var counted = new HashSet<string>();
        foreach (var f in changes)
            foreach (var p in f.Parts)
                if (!local.ContainsKey(p.Sha256) && !File.Exists(CachePath(p.Sha256)) && counted.Add(p.Sha256)) download += p.Length;
        return new UpdatePlan(product, rec?.Manifest.Version, target, changes, removes, download, changes.Sum(c => c.Size));
    }

    /// <summary>Pieces already on disk (unchanged installed files), by SHA-256: an update reuses them instead of downloading.</summary>
    Dictionary<string, (string File, long Offset, long Length)> LocalPieces(InstalledRecord? rec)
    {
        var d = new Dictionary<string, (string, long, long)>();
        if (rec is null) return d;
        foreach (var f in rec.Manifest.Files)
        {
            var fi = new FileInfo(Folder.Local(f.Path));
            if (!fi.Exists || fi.Length != f.Size || rec.WriteTimes.GetValueOrDefault(f.Path) != fi.LastWriteTimeUtc.Ticks) continue;
            long off = 0;
            foreach (var p in f.Parts) { d.TryAdd(p.Sha256, (fi.FullName, off, p.Length)); off += p.Length; }
        }
        return d;
    }

    string CachePath(string sha) => Path.Combine(Folder.CacheDir, sha);

    /// <summary>
    /// Downloads and assembles every changed file into staging, each piece and each whole file checked against its
    /// SHA-256. Safe to cancel and call again: verified pieces and finished files are kept.
    /// </summary>
    public async Task StageAsync(UpdatePlan plan, IProgress<UpdateProgress>? progress = null, CancellationToken ct = default)
    {
        string staging = Folder.StagingDir(plan.To.Version);
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(Folder.CacheDir);
        CheckSpace(plan);
        var local = LocalPieces(Folder.ReadInstalled());
        long fetched = 0;
        var pieceLocks = new Dictionary<string, SemaphoreSlim>();
        SemaphoreSlim LockFor(string sha) { lock (pieceLocks) return pieceLocks.TryGetValue(sha, out var s) ? s : pieceLocks[sha] = new SemaphoreSlim(1, 1); }

        async Task<byte[]> PieceAsync(UpdatePart p)
        {
            var gate = LockFor(p.Sha256);
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                string cache = CachePath(p.Sha256);
                if (File.Exists(cache))
                {
                    var c = await File.ReadAllBytesAsync(cache, ct).ConfigureAwait(false);
                    if (Hash(c) == p.Sha256) return c;
                    File.Delete(cache);
                }
                if (local.TryGetValue(p.Sha256, out var at))
                {
                    var b = new byte[at.Length];
                    await using (var fs = new FileStream(at.File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        fs.Position = at.Offset;
                        await fs.ReadExactlyAsync(b, ct).ConfigureAwait(false);
                    }
                    if (Hash(b) == p.Sha256) return b;
                }
                string blob = UpdateFormat.BlobFile(p.Blob);
                byte[] got = p.Offset == 0 && p.Blob == p.Sha256
                    ? await source.GetAsync(blob, ct).ConfigureAwait(false)
                    : await source.GetRangeAsync(blob, p.Offset, p.Length, ct).ConfigureAwait(false);
                if (got.LongLength != p.Length || Hash(got) != p.Sha256)
                    throw new UpdateException($"a downloaded piece of {plan.Product} {plan.To.Version} is corrupt (hash mismatch); try again later");
                await File.WriteAllBytesAsync(cache + ".part", got, ct).ConfigureAwait(false);
                File.Move(cache + ".part", cache, true);
                Interlocked.Add(ref fetched, got.LongLength);
                progress?.Report(new UpdateProgress("download", Interlocked.Read(ref fetched), plan.DownloadBytes));
                return got;
            }
            finally { gate.Release(); }
        }

        await System.Threading.Tasks.Parallel.ForEachAsync(plan.Changes, new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = ct }, async (f, token) =>
        {
            string dest = Path.Combine(staging, f.Path.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(dest) && new FileInfo(dest).Length == f.Size && HashFile(dest) == f.Sha256) return;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            string tmp = dest + ".part";
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var outFs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
            {
                foreach (var p in f.Parts)
                {
                    var bytes = await PieceAsync(p).ConfigureAwait(false);
                    sha.AppendData(bytes);
                    await outFs.WriteAsync(bytes, token).ConfigureAwait(false);
                }
                await outFs.FlushAsync(token).ConfigureAwait(false);
            }
            if (Convert.ToHexStringLower(sha.GetHashAndReset()) != f.Sha256)
            {
                File.Delete(tmp);
                throw new UpdateException($"{f.Path} did not assemble to its published hash; try again later");
            }
            File.Move(tmp, dest, true);
        }).ConfigureAwait(false);
        progress?.Report(new UpdateProgress("ready", plan.DownloadBytes, plan.DownloadBytes));
    }

    void CheckSpace(UpdatePlan plan)
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Folder.Root)!);
            long need = plan.WriteBytes + plan.DownloadBytes + (256L << 20);
            if (drive.IsReady && drive.AvailableFreeSpace < need)
                throw new UpdateException($"not enough disk space: the update needs {need / (1 << 20):N0} MB free on {drive.Name}, {drive.AvailableFreeSpace / (1 << 20):N0} MB is");
        }
        catch (ArgumentException) { }
    }

    /// <summary>Records the files on disk as this version without changing them (e.g. right after a zip install whose hashes match).</summary>
    public void Adopt(UpdateManifest m) => UpdateFolder.Write(Folder.InstalledPath, new InstalledRecord(m, UpdateTransaction.WriteTimes(Folder, m)));

    static string Hash(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));
    static string HashFile(string p) { using var fs = File.OpenRead(p); return Convert.ToHexStringLower(SHA256.HashData(fs)); }

    /// <summary>Check, plan, download and swap in one go (dsc and tests; the launcher drives the steps itself to show them).</summary>
    public async Task<UpdatePlan?> UpdateAsync(string? installedFallback, Func<string?>? guard = null, IProgress<UpdateProgress>? progress = null, CancellationToken ct = default)
    {
        using var _ = Folder.Lock();
        UpdateTransaction.Recover(Folder);
        if (await CheckAsync(installedFallback, ct).ConfigureAwait(false) is not { } offer) return null;
        var plan = Plan(offer.Manifest, progress);
        if (plan.IsEmpty) { Adopt(offer.Manifest); return plan; }
        await StageAsync(plan, progress, ct).ConfigureAwait(false);
        if (guard?.Invoke() is { } why) throw new UpdateException(why);
        UpdateTransaction.Commit(Folder, plan);
        return plan;
    }
}
