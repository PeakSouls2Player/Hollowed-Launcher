using System.Security.Cryptography;
using System.Text;

namespace DSCollection.Core.Online;

/// <summary>
/// Derives the Seamless Co-op session password from the exact Collection build, so players
/// only find sessions of people running the same mod files. It is visible in the ini, so it
/// stops accidental mixing with vanilla or older builds, not a determined player.
/// </summary>
public static class CollectionPassword
{
    public const string Prefix = "DSCollection";

    /// <summary>
    /// Hashes every file under <paramref name="modRoot"/> (paths relative, sorted, separators
    /// normalised) so the result is the same on every PC with the same files.
    /// </summary>
    public static string FromModFiles(string collectionVersion, string modRoot)
    {
        if (!Directory.Exists(modRoot))
            throw new DirectoryNotFoundException(modRoot);

        var files = Directory.EnumerateFiles(modRoot, "*", SearchOption.AllDirectories)
            .Select(f => (Full: f, Relative: Path.GetRelativePath(modRoot, f).Replace('\\', '/')))
            .OrderBy(f => f.Relative, StringComparer.Ordinal)
            .ToList();

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (full, relative) in files)
        {
            sha.AppendData(Encoding.UTF8.GetBytes(relative));
            sha.AppendData(new byte[] { 0 });
            using var stream = File.OpenRead(full);
            sha.AppendData(SHA256.HashData(stream));
        }

        return Build(collectionVersion, sha.GetHashAndReset());
    }

    public static string Build(string collectionVersion, ReadOnlySpan<byte> modHash)
    {
        var version = new string(collectionVersion.Where(char.IsAsciiLetterOrDigit).ToArray());
        if (version.Length == 0)
            throw new ArgumentException("Version must contain letters or digits.", nameof(collectionVersion));
        return $"{Prefix}-{version}-{Convert.ToHexStringLower(modHash[..6])}";
    }
}
