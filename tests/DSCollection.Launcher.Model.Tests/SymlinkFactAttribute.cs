using Xunit;

namespace DSCollection.Launcher.Model.Tests;

/// <summary>
/// A [Fact] for tests that make symbolic links themselves (to stage what a user or another tool might leave behind).
/// Windows allows that only with Developer Mode or admin, so without the right the test is skipped. The launcher itself
/// never needs it: mounts use junctions and hard links.
/// </summary>
public sealed class SymlinkFactAttribute : FactAttribute
{
    public SymlinkFactAttribute()
    {
        if (!CanCreateSymlinks.Value) Skip = "This account cannot create symbolic links (Windows needs Developer Mode or admin)";
    }

    static readonly Lazy<bool> CanCreateSymlinks = new(() =>
    {
        string dir = Directory.CreateTempSubdirectory("dsc-symlink-probe-").FullName;
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(dir, "link"), dir);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        finally
        {
            try { if (Directory.Exists(Path.Combine(dir, "link"))) Directory.Delete(Path.Combine(dir, "link")); Directory.Delete(dir); } catch (IOException) { }
        }
    });
}
