using System.Text.Json;

namespace DSCollection.Core.Update;

/// <summary>What is installed under a product root, as the updater last left it: the manifest plus each file's size and write time when it was checked, so the next check re-hashes only files that changed since.</summary>
public sealed record InstalledRecord(UpdateManifest Manifest, Dictionary<string, long> WriteTimes);

/// <summary>Channel replay guard and versions the player rolled back from (not offered again until a newer one appears).</summary>
public sealed record UpdateStateFile(long SeenSequence = 0, Dictionary<string, string>? Skipped = null);

/// <summary>The updater's folder inside one product root (<c>&lt;root&gt;\.dsc-update</c>).</summary>
public sealed class UpdateFolder(string root)
{
    public string Root { get; } = Path.GetFullPath(root);
    public string Dir => Path.Combine(Root, UpdateFormat.StateFolder);
    public string InstalledPath => Path.Combine(Dir, "installed.json");
    public string PreviousPath => Path.Combine(Dir, "installed.previous.json");
    public string JournalPath => Path.Combine(Dir, "journal.json");
    public string LastCommitPath => Path.Combine(Dir, "last-update.json");
    public string StatePath => Path.Combine(Dir, "state.json");
    public string RollbackDir => Path.Combine(Dir, "rollback");
    public string CacheDir => Path.Combine(Dir, "cache");
    public string StagingDir(string version) => Path.Combine(Dir, "staging", version);
    public string LockPath => Path.Combine(Dir, "lock");
    public string LogPath => Path.Combine(Dir, "update.log");

    public string Local(string rel) => Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));

    public InstalledRecord? ReadInstalled() => Read<InstalledRecord>(InstalledPath);
    public UpdateStateFile ReadState() => Read<UpdateStateFile>(StatePath) ?? new UpdateStateFile();
    public void WriteState(UpdateStateFile s) => Write(StatePath, s);

    public static T? Read<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), UpdateFormat.Json) : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>Writes through a temp file, flushed to disk, then renamed over the old one.</summary>
    public static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(fs, value, UpdateFormat.Json);
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, true);
    }

    public void AppendLog(string line)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 1 << 20) File.Move(LogPath, LogPath + ".1", true);
            File.AppendAllText(LogPath, $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z {line}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Holds the root's update lock (one updater at a time, across processes) until disposed.</summary>
    public IDisposable Lock()
    {
        Directory.CreateDirectory(Dir);
        try { return new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (IOException) { throw new UpdateException("another update is already running"); }
    }
}
