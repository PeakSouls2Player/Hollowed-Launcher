namespace DSCollection.Core.Games.Ds2;

/// <summary>
/// data/ref/ds2-item-types.tsv: every ItemParam id of the Collection's DS2 pack (vanilla DS2 + GearPort) with its
/// ItemTypeParam.itemCateType. An id that is not listed is not in this game: the writer never puts it in a save and the
/// migrator leaves it on the launcher character (the DS2 vault). Type 1 is the key pool: DS2 files each inventory record by
/// its type on load, whatever list the save holds it in, so a key-typed record in the main list corrupts the inventory and
/// crashes the load (MASTER, 2026-11-03). Generated from the pack's regulation by
/// tests/DSCollection.Launcher.Model.Tests/Health/Ds2ItemTypesTableTests.cs.
/// </summary>
public static class Ds2ItemTypes
{
    public const string RelativePath = "data/ref/ds2-item-types.tsv";
    /// <summary>ItemTypeParam.itemCateType of a key item.</summary>
    public const byte KeyCate = 1;

    static readonly Lazy<IReadOnlyDictionary<int, byte>?> Default = new(() =>
        Common.RepoPaths.FindUp(Path.Combine("data", "ref", "ds2-item-types.tsv"), Common.RepoPaths.Kind.File) is { } path ? Load(path) : null);

    /// <summary>id -> itemCateType, or null when the table is missing (then nothing is checked against it).</summary>
    public static IReadOnlyDictionary<int, byte>? Table => Default.Value;

    public static IReadOnlyDictionary<int, byte> Load(string path) => Parse(File.ReadLines(path));

    public static IReadOnlyDictionary<int, byte> Parse(IEnumerable<string> lines)
    {
        var t = new Dictionary<int, byte>();
        foreach (var line in lines)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var f = line.Split('\t');
            if (f.Length >= 2 && int.TryParse(f[0], out int id) && byte.TryParse(f[1], out byte cate)) t[id] = cate;
        }
        return t;
    }

    /// <summary>True when the table is missing or lists <paramref name="id"/>.</summary>
    public static bool InGame(int id) => Table is not { } t || t.ContainsKey(id);

    /// <summary>Whether the table types <paramref name="id"/> as a key item; null when the table is missing or does not list it.</summary>
    public static bool? IsKey(int id) => Table is { } t && t.TryGetValue(id, out byte c) ? c == KeyCate : null;
}
