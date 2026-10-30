using System.Collections.Concurrent;

namespace DSCollection.Core.Common;

/// <summary>
/// Process-wide cache for the reference tables the item-name classes load from data/ref (Smithbox row-name JSON, Michael's
/// TSVs). Every reader and writer used to parse the same files again on construction (the default constructors build their
/// own tables). Tables are loaded once per (folder, file set, file sizes and modification times), so a changed file on disk
/// is still picked up. The callers never change a table after loading it (they only read), so instances and threads
/// can share them. (FrozenDictionary was measured and not used: building it cost more on the first, cold load
/// than its faster lookups save over a whole dsc run; docs/performance.md.)
/// </summary>
internal static class RowNameCache
{
    static readonly ConcurrentDictionary<string, Lazy<object>> Cache = new(StringComparer.Ordinal);

    /// <summary>The tables built by <paramref name="load"/> from <paramref name="files"/>, loaded at most once per version
    /// of those files. <paramref name="kind"/> keeps different loaders of the same files apart.</summary>
    public static T Get<T>(string kind, IEnumerable<string> files, Func<T> load) where T : class
    {
        var key = new System.Text.StringBuilder(kind);
        foreach (var f in files)
        {
            var fi = new FileInfo(f);
            key.Append('|').Append(fi.FullName);
            if (fi.Exists) key.Append(':').Append(fi.Length).Append(':').Append(fi.LastWriteTimeUtc.Ticks);
            else key.Append(":-");
        }
        var lazy = Cache.GetOrAdd(key.ToString(), _ => new Lazy<object>(() => load(), LazyThreadSafetyMode.ExecutionAndPublication));
        return (T)lazy.Value;
    }

    static class EmptyOf<TValue> { public static readonly Dictionary<int, TValue> Value = []; }

    /// <summary>A shared empty table (no row-name folder found). Never written, like every cached table.</summary>
    public static Dictionary<int, TValue> Empty<TValue>() => EmptyOf<TValue>.Value;
}
