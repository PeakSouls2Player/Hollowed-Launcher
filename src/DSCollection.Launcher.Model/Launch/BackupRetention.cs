using System.Globalization;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>
/// The rolling history of save backups (<see cref="SaveBackups"/>): which backups in one folder are kept when a new one
/// is made. Kept for good: the oldest (the save as it was before the launcher first wrote it) and every backup the player
/// pinned ("Keep forever" on the Saves page, a &lt;backup&gt;.keep marker). Besides those, the newest <c>keep</c> backups,
/// then, thinning out with age, the newest of each day for <see cref="Days"/> days and the newest of each week for
/// <see cref="Weeks"/> weeks, so a long session of travels never pushes last week's save out of reach. Each save file
/// name is thinned on its own (DS3's folder holds BonfireCollection.sl2 and, rarely, DS30000.sl2).
/// </summary>
public static class BackupRetention
{
    /// <summary>Days for which the newest backup of each day is kept.</summary>
    public const int Days = 14;

    /// <summary>Weeks for which the newest backup of each week is kept.</summary>
    public const int Weeks = 8;

    /// <summary>The backups of <paramref name="oldestFirst"/> (backup paths, oldest first, as <see cref="SaveBackups.List"/>
    /// returns them) that the history no longer keeps, as of <paramref name="nowUtc"/>.</summary>
    public static IReadOnlyList<string> ToDelete(IReadOnlyList<string> oldestFirst, int keep, DateTime nowUtc, Func<string, bool>? pinned = null)
    {
        pinned ??= SaveBackups.IsPinned;
        var kept = new HashSet<string>(StringComparer.Ordinal);
        if (oldestFirst.Count > 0) kept.Add(oldestFirst[0]);
        foreach (var b in oldestFirst.Skip(Math.Max(0, oldestFirst.Count - keep))) kept.Add(b);
        foreach (var b in oldestFirst.Where(pinned)) kept.Add(b);

        var today = nowUtc.Date;
        foreach (var byName in oldestFirst.Select(b => (Path: b, Utc: StampOf(b))).Where(x => x.Utc != null).GroupBy(x => SaveNameOf(x.Path), StringComparer.OrdinalIgnoreCase))
        {
            // Newest first: the first one seen in a day or a week is that day's or week's newest.
            var seenDays = new HashSet<DateTime>();
            var seenWeeks = new HashSet<DateTime>();
            foreach (var (path, utc) in byName.OrderByDescending(x => x.Utc))
            {
                var day = utc!.Value.Date;
                double age = (today - day).TotalDays;
                if (age < Days && seenDays.Add(day)) kept.Add(path);
                var week = day.AddDays(-(((int)day.DayOfWeek + 6) % 7)); // Monday
                if (age < Weeks * 7 && seenWeeks.Add(week)) kept.Add(path);
            }
        }
        return oldestFirst.Where(b => !kept.Contains(b)).ToList();
    }

    /// <summary>The UTC moment in a backup's name (&lt;yyyyMMdd-HHmmss-fffffff&gt;_&lt;save&gt;), or null.</summary>
    public static DateTime? StampOf(string backup)
    {
        string n = Path.GetFileName(backup);
        return n.Length > 24 && DateTime.TryParseExact(n[..23], "yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc) ? utc : null;
    }

    static string SaveNameOf(string backup)
    {
        string n = Path.GetFileName(backup);
        return n.Length > 24 ? n[24..] : n;
    }
}
