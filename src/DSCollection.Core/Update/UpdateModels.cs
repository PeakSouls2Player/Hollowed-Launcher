using System.Text.Json;
using System.Text.Json.Serialization;

namespace DSCollection.Core.Update;

/// <summary>
/// The update feed's data (docs/research/auto-update.md). A feed is a folder of static files on any host:
/// <code>
/// channel-&lt;name&gt;.json        signed index: the current version of each product and its manifest's hash
/// channel-&lt;name&gt;.json.sig    ECDSA P-256 / SHA-256 signature of those exact bytes (base64)
/// manifests/&lt;product&gt;-&lt;version&gt;.json   every file of that version: size, SHA-256 and where its bytes are
/// blobs/&lt;h2&gt;/&lt;sha256&gt;       content-addressed bytes: a piece (up to 16 MiB) of a big file, or a pack of small files
/// </code>
/// One signature covers everything: the channel names each manifest's SHA-256, a manifest names each part's and each
/// file's SHA-256. Unchanged files keep their blobs from version to version, so an update downloads only what changed.
/// </summary>
public static class UpdateFormat
{
    public const int Schema = 1;
    public const string Launcher = "launcher";
    public const string Mods = "mods";
    /// <summary>The folder inside a product's root that holds the updater's own state (never part of a product).</summary>
    public const string StateFolder = ".dsc-update";

    public static string ChannelFile(string channel) => $"channel-{channel}.json";
    public static string ManifestFile(string product, string version) => $"manifests/{product}-{version}.json";
    public static string BlobFile(string sha256) => $"blobs/{sha256[..2]}/{sha256}";

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Product names are lower-case words (they become file names).</summary>
    public static bool IsValidName(string s) =>
        s.Length is > 0 and <= 40 && s.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '.' or '+') && s[0] != '.';

    public static bool IsSha256(string s) => s.Length == 64 && s.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    /// <summary>
    /// Why a manifest path is unsafe to write under a product root, or null when it is fine. Paths are relative, use '/',
    /// and never climb out, name a drive or stream, or touch the updater's own folder.
    /// </summary>
    public static string? PathProblem(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 400) return "empty or too long";
        if (path.Contains('\\') || path.Contains(':') || path.Contains('\0')) return "has \\, : or NUL";
        if (path.StartsWith('/') || path.EndsWith('/')) return "starts or ends with /";
        foreach (var seg in path.Split('/'))
        {
            if (seg is "" or "." or "..") return "has an empty, . or .. segment";
            if (seg.EndsWith('.') || seg.EndsWith(' ')) return "a segment ends with . or space";
            if (seg.Any(c => c < 32 || "<>\"|?*".Contains(c))) return "has a character Windows refuses";
        }
        if (path.Split('/')[0].Equals(StateFolder, StringComparison.OrdinalIgnoreCase)) return "is inside " + StateFolder;
        return null;
    }
}

/// <summary>Bytes <see cref="Offset"/>..+<see cref="Length"/> of blob <see cref="Blob"/>; their SHA-256 is <see cref="Sha256"/>.</summary>
public sealed record UpdatePart(string Blob, long Offset, long Length, string Sha256);

/// <summary>One file of a product version: its parts, in order, make the whole file.</summary>
public sealed record UpdateFile(string Path, long Size, string Sha256, IReadOnlyList<UpdatePart> Parts);

/// <summary>Every file of one version of a product.</summary>
public sealed record UpdateManifest(int Schema, string Product, string Version, IReadOnlyList<UpdateFile> Files, string? MinLauncher = null)
{
    public long TotalBytes => Files.Sum(f => f.Size);

    /// <summary>Throws <see cref="UpdateException"/> when the manifest is malformed or would write outside its root.</summary>
    public void Validate(string expectProduct)
    {
        if (Schema != UpdateFormat.Schema) throw new UpdateException($"manifest schema {Schema} is not supported (this launcher reads {UpdateFormat.Schema}); update the launcher first");
        if (Product != expectProduct) throw new UpdateException($"manifest is for '{Product}', expected '{expectProduct}'");
        if (!UpdateVersion.TryParse(Version, out _)) throw new UpdateException($"manifest version '{Version}' is not a version");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Files)
        {
            if (UpdateFormat.PathProblem(f.Path) is { } why) throw new UpdateException($"manifest path '{f.Path}' {why}");
            if (!seen.Add(f.Path)) throw new UpdateException($"manifest lists '{f.Path}' twice");
            if (!UpdateFormat.IsSha256(f.Sha256) || f.Size < 0) throw new UpdateException($"manifest entry '{f.Path}' is malformed");
            long sum = 0;
            foreach (var p in f.Parts)
            {
                if (!UpdateFormat.IsSha256(p.Blob) || !UpdateFormat.IsSha256(p.Sha256) || p.Offset < 0 || p.Length <= 0 || p.Length > UpdatePublisher.MaxBlob)
                    throw new UpdateException($"manifest entry '{f.Path}' has a malformed part");
                sum += p.Length;
            }
            if (sum != f.Size) throw new UpdateException($"manifest entry '{f.Path}' parts add up to {sum}, not {f.Size}");
        }
        // A file and a folder of the same name cannot both exist.
        foreach (var f in Files)
            for (int i = f.Path.IndexOf('/'); i > 0; i = f.Path.IndexOf('/', i + 1))
                if (seen.Contains(f.Path[..i])) throw new UpdateException($"manifest has both a file and a folder '{f.Path[..i]}'");
    }
}

/// <summary>A product's current version in a channel.</summary>
public sealed record ChannelProduct(string Version, string Manifest, string Sha256, long Size, long TotalBytes);

/// <summary>The signed index of a channel. <see cref="Sequence"/> only ever grows, so an old index replayed is refused.</summary>
public sealed record UpdateChannel(int Schema, string Channel, long Sequence, DateTimeOffset Published, Dictionary<string, ChannelProduct> Products);

public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);
