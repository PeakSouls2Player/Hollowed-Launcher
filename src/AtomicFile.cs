namespace GearPort;

/// <summary>
/// Writes for out\dsr, whose files the DSCollection launcher hard-links into the DSR install for a Collection boot
/// (docs/research/mod-mount-wiring.md in DSCollection): a file is written to "path.tmp" and renamed over the old one, so
/// a mounted game file (the other link) is never changed in place. <see cref="Building"/> holds out\dsr\.building for
/// the length of a build; the mount refuses to start while it is there.
/// </summary>
public static class AtomicFile
{
    public static void Save(string path, Action<string> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string tmp = path + ".tmp";
        write(tmp);
        File.Move(tmp, path, overwrite: true);
    }

    public static void WriteAllBytes(string path, byte[] bytes) => Save(path, t => File.WriteAllBytes(t, bytes));

    /// <summary>out\dsr\.building for the length of a DSR build. Deleting can be refused in the device VM, so the marker
    /// is moved aside to out\_markers instead when a delete fails.</summary>
    public sealed class Building : IDisposable
    {
        readonly string marker;
        public Building(string outDsr)
        {
            Directory.CreateDirectory(outDsr);
            marker = Path.Combine(outDsr, ".building");
            File.WriteAllText(marker, $"GearPort build started {DateTime.Now:yyyy-MM-dd HH:mm:ss} pid {Environment.ProcessId}\n");
        }

        public void Dispose()
        {
            if (!File.Exists(marker)) return;
            try { File.Delete(marker); }
            catch (Exception) { }
            if (!File.Exists(marker)) return;
            string aside = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(marker)!)!, "_markers");
            Directory.CreateDirectory(aside);
            File.Move(marker, Path.Combine(aside, $".building-{DateTime.Now:yyyyMMdd-HHmmss-fff}"));
        }
    }
}
