using SoulsFormats;
namespace BonfireCollection.Commands;
/// <summary>chrbnd-survey: which file IDs DS3 enemy chrbnds carry (FLVER 200, ragdoll 300, hkxpwv 500, cloth 700, clm2 1200 ...).</summary>
public static class ChrbndSurvey
{
    public static int Run(string[] args)
    {
        var counts = new SortedDictionary<int, int>(); int total = 0; var noRagdoll = new List<string>();
        foreach (var path in Directory.GetFiles(Path.Combine(Program.DataDir, "chr"), "c*.chrbnd.dcx"))
        {
            total++;
            var ids = BND4.Read(path).Files.Select(f => f.ID).ToHashSet();
            foreach (int id in ids) counts[id] = counts.GetValueOrDefault(id) + 1;
            if (!ids.Contains(300)) noRagdoll.Add(Path.GetFileName(path)[..5]);
        }
        Console.WriteLine($"{total} chrbnds; " + string.Join(", ", counts.Select(c => $"id {c.Key}: {c.Value}")));
        Console.WriteLine("without ragdoll (300): " + string.Join(" ", noRagdoll));
        return 0;
    }
}
