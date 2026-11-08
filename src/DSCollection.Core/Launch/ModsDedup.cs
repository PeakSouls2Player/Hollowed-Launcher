using System.Security.Cryptography;
using System.Text;

namespace DSCollection.Core.Launch;

/// <summary>
/// The mods pack ships each file once: <c>mods\dedup.tsv</c> lists the files it leaves out, each beside the file it is an
/// exact copy of (DS3's <c>_l</c> armor parts, DS2's low-quality copies, ...; 4.7 GB of the 0.9.0-alpha zip). The installer
/// puts the copies back right after extracting (tools/installer/restore-dups.ps1); this does the same for a pack that was
/// extracted by hand, the first time the launcher finds the mods folder. <c>mods\dedup.done</c> holds the manifest's hash
/// once every copy is in place, so later starts only read that one small file.
/// <code>
/// # comment
/// &lt;copy path&gt;\t&lt;source path&gt;      relative to mods\, '/' separated
/// </code>
/// </summary>
public static class ModsDedup
{
    public const string ManifestName = "dedup.tsv";
    public const string DoneName = "dedup.done";

    /// <summary>Puts back every listed copy that is missing. Returns how many were copied; null when there is nothing to do.</summary>
    /// <exception cref="IOException">A source is missing or a copy failed (the pack is incomplete).</exception>
    public static int? Restore(string modsRoot, Action<string>? log = null)
    {
        string manifest = Path.Combine(modsRoot, ManifestName);
        if (!File.Exists(manifest)) return null;
        byte[] bytes = File.ReadAllBytes(manifest);
        string stamp = Convert.ToHexString(SHA256.HashData(bytes));
        string done = Path.Combine(modsRoot, DoneName);
        try { if (File.Exists(done) && File.ReadAllText(done).Trim() == stamp) return null; }
        catch (IOException) { }

        int copied = 0;
        foreach (var raw in Encoding.UTF8.GetString(bytes).Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0 || line[0] == '#') continue;
            int tab = line.IndexOf('\t');
            if (tab <= 0) throw new IOException($"{ManifestName}: bad line \"{line}\"");
            string copy = Full(modsRoot, line[..tab]), source = Full(modsRoot, line[(tab + 1)..]);
            if (File.Exists(copy)) continue;
            if (!File.Exists(source)) throw new IOException($"{ManifestName}: {line[(tab + 1)..]} is missing, so {line[..tab]} cannot be made");
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            string tmp = copy + ".dedup-tmp";
            File.Copy(source, tmp, overwrite: true);
            File.Move(tmp, copy);
            copied++;
        }
        File.WriteAllText(done, stamp);
        if (copied > 0) log?.Invoke($"Mods: put back {copied} duplicate file(s) listed in {ManifestName}");
        return copied;
    }

    static string Full(string root, string rel)
    {
        string full = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
        string r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(r, StringComparison.OrdinalIgnoreCase)) throw new IOException($"{ManifestName}: {rel} is outside the mods folder");
        return full;
    }
}
