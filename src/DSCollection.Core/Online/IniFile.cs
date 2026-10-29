namespace DSCollection.Core.Online;

/// <summary>
/// Minimal line-preserving ini editor. Seamless Co-op settings files are heavily commented,
/// so we only rewrite the value of the keys we set and leave every other line untouched.
/// </summary>
public sealed class IniFile
{
    private readonly List<string> _lines;

    private IniFile(List<string> lines) => _lines = lines;

    public static IniFile Parse(string text) =>
        new(text.Replace("\r\n", "\n").Split('\n').ToList());

    public static IniFile Load(string path) => Parse(File.ReadAllText(path));

    public string? Get(string section, string key)
    {
        var index = FindKey(section, key);
        return index < 0 ? null : ValueOf(_lines[index]);
    }

    /// <summary>Sets a value, adding the key (and section) when it does not exist yet.</summary>
    public void Set(string section, string key, string value)
    {
        if (value.Contains('\n') || value.Contains('\r'))
            throw new ArgumentException("Ini values cannot contain line breaks.", nameof(value));

        var index = FindKey(section, key);
        if (index >= 0)
        {
            _lines[index] = $"{key} = {value}";
            return;
        }

        var (start, end) = FindSection(section);
        if (start < 0)
        {
            if (_lines.Count > 0 && _lines[^1].Length > 0)
                _lines.Add("");
            _lines.Add($"[{section}]");
            _lines.Add($"{key} = {value}");
            return;
        }

        // Insert after the last non-blank line of the section so blank separators stay put.
        var insertAt = end;
        while (insertAt > start + 1 && _lines[insertAt - 1].Trim().Length == 0)
            insertAt--;
        _lines.Insert(insertAt, $"{key} = {value}");
    }

    public override string ToString() => string.Join("\r\n", _lines);

    public void Save(string path)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, ToString());
        File.Move(temp, path, overwrite: true);
    }

    private int FindKey(string section, string key)
    {
        var (start, end) = FindSection(section);
        if (start < 0)
            return -1;
        for (var i = start + 1; i < end; i++)
        {
            var line = _lines[i].Trim();
            if (line.StartsWith(';') || line.StartsWith('#'))
                continue;
            var eq = line.IndexOf('=');
            if (eq > 0 && line[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    /// <summary>Returns the header line index and the exclusive end of the section.</summary>
    private (int Start, int End) FindSection(string section)
    {
        var start = -1;
        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i].Trim();
            if (!line.StartsWith('[') || !line.EndsWith(']'))
                continue;
            if (start >= 0)
                return (start, i);
            if (line[1..^1].Trim().Equals(section, StringComparison.OrdinalIgnoreCase))
                start = i;
        }
        return (start, start < 0 ? -1 : _lines.Count);
    }

    private static string ValueOf(string line)
    {
        var eq = line.IndexOf('=');
        return line[(eq + 1)..].Trim();
    }
}
