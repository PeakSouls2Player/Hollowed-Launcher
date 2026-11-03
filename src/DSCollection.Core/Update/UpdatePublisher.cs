using System.Security.Cryptography;
using System.Text.Json;

namespace DSCollection.Core.Update;

/// <summary>
/// Builds a release into a feed folder: the manifest of every file under a build folder, the blobs it needs (only new
/// bytes are written: files unchanged since any earlier version, or identical to another file, reuse their blobs), and
/// a new signed channel index. The feed folder is then uploaded as-is to the host.
/// </summary>
public sealed class UpdatePublisher(string feedDir, string channel)
{
    /// <summary>Pieces of big files and packs of small files are at most this big (one request each).</summary>
    public const long MaxBlob = 16L << 20;
    /// <summary>Files smaller than this are packed together, so 20,000 small mod files are not 20,000 downloads.</summary>
    public const long SmallFile = 4L << 20;

    public TextWriter? Log { get; init; }

    public sealed record Result(UpdateManifest Manifest, ChannelProduct Entry, long NewBlobBytes, int NewBlobs, int ReusedFiles);

    /// <param name="exclude">Top-level relative paths (folders or files) to leave out, e.g. "mods" for the launcher.</param>
    public Result Publish(string product, string version, string buildDir, string privateKeyPem, string? minLauncher = null, IEnumerable<string>? exclude = null)
    {
        if (!UpdateFormat.IsValidName(product)) throw new UpdateException($"bad product name '{product}'");
        if (!UpdateFormat.IsValidName(channel)) throw new UpdateException($"bad channel name '{channel}'");
        UpdateVersion.Parse(version);
        if (minLauncher != null) UpdateVersion.Parse(minLauncher);
        var skip = new HashSet<string>((exclude ?? []).Append(UpdateFormat.StateFolder), StringComparer.OrdinalIgnoreCase);
        var channelData = ReadChannel();
        if (channelData?.Products.TryGetValue(product, out var cur) == true && UpdateVersion.Compare(version, cur.Version) <= 0)
            throw new UpdateException($"{product} {version} is not newer than the channel's {cur.Version}");

        // Parts already in the feed, by file SHA-256: every earlier manifest of this product.
        var known = new Dictionary<string, IReadOnlyList<UpdatePart>>();
        string manDir = Path.Combine(feedDir, "manifests");
        if (Directory.Exists(manDir))
            foreach (var m in Directory.GetFiles(manDir, product + "-*.json"))
                try
                {
                    var old = JsonSerializer.Deserialize<UpdateManifest>(File.ReadAllBytes(m), UpdateFormat.Json);
                    if (old?.Product != product) continue;
                    foreach (var f in old.Files) if (f.Parts.All(p => File.Exists(BlobPath(p.Blob)))) known.TryAdd(f.Sha256, f.Parts);
                }
                catch (JsonException) { }

        var files = new List<UpdateFile>();
        long newBytes = 0; int newBlobs = 0, reused = 0;
        var pack = new MemoryStream();
        var packMembers = new List<(int Index, long Offset, long Length, string Sha)>();

        void FlushPack()
        {
            if (pack.Length == 0) return;
            var bytes = pack.ToArray();
            string blob = Hex(SHA256.HashData(bytes));
            if (WriteBlob(blob, bytes)) { newBytes += bytes.Length; newBlobs++; }
            foreach (var (i, off, len, sha) in packMembers)
                files[i] = files[i] with { Parts = [new UpdatePart(blob, off, len, sha)] };
            pack.SetLength(0); packMembers.Clear();
        }

        var buildFull = Path.GetFullPath(buildDir);
        var paths = Directory.EnumerateFiles(buildFull, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(buildFull, p).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(rel => !skip.Contains(rel.Split('/')[0]) && !skip.Contains(rel))
            .OrderBy(rel => rel, StringComparer.Ordinal).ToList();
        foreach (var rel in paths)
        {
            if (UpdateFormat.PathProblem(rel) is { } why) throw new UpdateException($"{rel}: {why}");
            string full = Path.Combine(buildFull, rel.Replace('/', Path.DirectorySeparatorChar));
            long size = new FileInfo(full).Length;
            string sha;
            using (var fs = File.OpenRead(full)) sha = Hex(SHA256.HashData(fs));
            if (known.TryGetValue(sha, out var parts)) { files.Add(new UpdateFile(rel, size, sha, parts)); reused++; continue; }
            if (size == 0) { files.Add(new UpdateFile(rel, 0, sha, [])); continue; }
            if (size < SmallFile)
            {
                var bytes = File.ReadAllBytes(full);
                if (pack.Length + bytes.Length > MaxBlob) FlushPack();
                files.Add(new UpdateFile(rel, size, sha, []));
                packMembers.Add((files.Count - 1, pack.Length, bytes.Length, sha));
                pack.Write(bytes);
                continue;
            }
            var list = new List<UpdatePart>();
            using (var fs = File.OpenRead(full))
            {
                var buf = new byte[MaxBlob];
                while (true)
                {
                    int n = fs.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false);
                    if (n == 0) break;
                    var piece = buf.AsSpan(0, n).ToArray();
                    string h = Hex(SHA256.HashData(piece));
                    if (WriteBlob(h, piece)) { newBytes += n; newBlobs++; }
                    list.Add(new UpdatePart(h, 0, n, h));
                }
            }
            files.Add(new UpdateFile(rel, size, sha, list));
            known.TryAdd(sha, list);
        }
        FlushPack();

        var manifest = new UpdateManifest(UpdateFormat.Schema, product, version, files, minLauncher);
        manifest.Validate(product);
        var manBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, UpdateFormat.Json);
        string manRel = UpdateFormat.ManifestFile(product, version);
        WriteFile(manRel, manBytes);
        var entry = new ChannelProduct(version, manRel, Hex(SHA256.HashData(manBytes)), manBytes.LongLength, manifest.TotalBytes);

        var products = channelData?.Products ?? new Dictionary<string, ChannelProduct>();
        products[product] = entry;
        var next = new UpdateChannel(UpdateFormat.Schema, channel, (channelData?.Sequence ?? 0) + 1, DateTimeOffset.UtcNow, products);
        var chBytes = JsonSerializer.SerializeToUtf8Bytes(next, UpdateFormat.Json);
        string sig = UpdateSignature.Sign(chBytes, privateKeyPem);
        // Signature first, then the index: a reader never sees a new index with an old signature for long.
        WriteFile(UpdateFormat.ChannelFile(channel) + ".sig.new", System.Text.Encoding.ASCII.GetBytes(sig));
        WriteFile(UpdateFormat.ChannelFile(channel) + ".new", chBytes);
        File.Move(Path.Combine(feedDir, UpdateFormat.ChannelFile(channel) + ".sig.new"), Path.Combine(feedDir, UpdateFormat.ChannelFile(channel) + ".sig"), true);
        File.Move(Path.Combine(feedDir, UpdateFormat.ChannelFile(channel) + ".new"), Path.Combine(feedDir, UpdateFormat.ChannelFile(channel)), true);
        Log?.WriteLine($"{product} {version}: {files.Count} files, {manifest.TotalBytes:N0} bytes; {newBlobs} new blobs ({newBytes:N0} bytes), {reused} files reused; channel {channel} #{next.Sequence}");
        return new Result(manifest, entry, newBytes, newBlobs, reused);
    }

    UpdateChannel? ReadChannel()
    {
        string p = Path.Combine(feedDir, UpdateFormat.ChannelFile(channel));
        return File.Exists(p) ? JsonSerializer.Deserialize<UpdateChannel>(File.ReadAllBytes(p), UpdateFormat.Json) : null;
    }

    string BlobPath(string sha) => Path.Combine(feedDir, UpdateFormat.BlobFile(sha).Replace('/', Path.DirectorySeparatorChar));

    bool WriteBlob(string sha, byte[] bytes)
    {
        string p = BlobPath(sha);
        if (File.Exists(p) && new FileInfo(p).Length == bytes.Length) return false;
        WriteFile(UpdateFormat.BlobFile(sha), bytes);
        return true;
    }

    void WriteFile(string rel, byte[] bytes)
    {
        string p = Path.Combine(feedDir, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p + ".tmp", bytes);
        File.Move(p + ".tmp", p, true);
    }

    public static string Hex(byte[] h) => Convert.ToHexStringLower(h);
}
