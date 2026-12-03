namespace DSCollection.Launcher.Model.Items;

/// <summary>
/// The "done" marker of an icon cache cut out of game files (icons\dsr-v1): it records the source files' signature (full
/// path, size, last write time), so a cache built before a mod changed or added a source (GearPort's ported DSR icons)
/// is rebuilt instead of being trusted forever. A marker without a signature (the old "950 icons from …" line) is stale.
/// </summary>
public static class IconCacheMarker
{
    const string Header = "dscollection-icon-cache 2";

    /// <summary>One line per file, in the given order: path|size|ticks, or path|missing.</summary>
    public static string Signature(IEnumerable<string> files) => string.Join("\n", files.Select(f =>
    {
        var info = new FileInfo(f);
        return info.Exists ? $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}" : $"{info.FullName}|missing";
    }));

    /// <summary>True when <paramref name="markerPath"/> exists and was written for exactly this <paramref name="signature"/>.</summary>
    public static bool IsCurrent(string markerPath, string signature)
    {
        try { return File.Exists(markerPath) && SignatureIn(File.ReadAllText(markerPath)) == signature; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static void Write(string markerPath, string signature, string summary) =>
        File.WriteAllText(markerPath, $"{Header}\n{signature}\n\n{summary}\n");

    static string? SignatureIn(string text)
    {
        text = text.Replace("\r\n", "\n");
        if (!text.StartsWith(Header + "\n", StringComparison.Ordinal)) return null;
        int end = text.IndexOf("\n\n", Header.Length, StringComparison.Ordinal);
        return end < 0 ? null : text[(Header.Length + 1)..end];
    }
}
