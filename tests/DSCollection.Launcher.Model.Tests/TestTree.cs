namespace DSCollection.Launcher.Model.Tests;

/// <summary>Deleting a test's temp tree when it may still hold junctions or symbolic links.</summary>
public static class TestTree
{
    /// <summary>
    /// Removes every link in <paramref name="root"/> first (the link only, never what it points at), then the tree.
    /// Directory.Delete(recursive) alone fails on Windows without admin when the tree holds a junction: it unmounts each
    /// junction with DeleteVolumeMountPoint, which needs admin ("Access to the path 'lordran' is denied").
    /// </summary>
    public static void Delete(string root)
    {
        if (!Directory.Exists(root)) return;
        RemoveLinks(root);
        Directory.Delete(root, recursive: true);
    }

    static void RemoveLinks(string dir)
    {
        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            if (new DirectoryInfo(sub).Attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(sub, recursive: false);
            else RemoveLinks(sub);
        }
    }
}
