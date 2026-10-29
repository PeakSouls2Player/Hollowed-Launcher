namespace DSCollection.Core.Games.Dsr;

/// <summary>
/// Boss id -> defeat event flag, read from data/bosses/dsr.tsv (columns <c>boss_id</c> and <c>defeat_flag</c>; compiled by
/// another task). Rows whose flag is empty, non-numeric or not addressable by <see cref="DsrEventFlags"/> are listed in
/// <see cref="Skipped"/> rather than guessed.
/// </summary>
public sealed class DsrBossTable
{
    public const string RelativePath = "data/bosses/dsr.tsv";

    public string? SourcePath { get; }
    public IReadOnlyList<(string BossId, int Flag)> Bosses { get; }
    public IReadOnlyList<string> Skipped { get; }

    public DsrBossTable(string? tsvPath = null)
    {
        SourcePath = tsvPath ?? DsrPaths.FindUp(RelativePath);
        var bosses = new List<(string, int)>();
        var skipped = new List<string>();
        if (SourcePath != null && File.Exists(SourcePath))
        {
            var lines = File.ReadAllLines(SourcePath);
            if (lines.Length > 0)
            {
                var header = lines[0].Split('\t');
                int idCol = Array.IndexOf(header, "boss_id"), flagCol = Array.IndexOf(header, "defeat_flag");
                if (idCol < 0 || flagCol < 0) skipped.Add($"{RelativePath}: no boss_id/defeat_flag columns");
                else
                    foreach (var line in lines.Skip(1))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var c = line.Split('\t');
                        if (c.Length <= Math.Max(idCol, flagCol)) continue;
                        if (int.TryParse(c[flagCol].Trim(), out int flag) && DsrEventFlags.IsAddressable(flag)) bosses.Add((c[idCol].Trim(), flag));
                        else skipped.Add($"{c[idCol].Trim()} (flag '{c[flagCol].Trim()}')");
                    }
            }
        }
        else SourcePath = null;
        Bosses = bosses;
        Skipped = skipped;
    }

    public bool Loaded => Bosses.Count > 0;
}
