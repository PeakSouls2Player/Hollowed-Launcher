using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>fmg-find TEXT: every DS3 English text entry containing TEXT (msgbnd, FMG id/name, entry id).</summary>
public static class FmgFind
{
    public static int Run(string[] args)
    {
        foreach (string path in Directory.GetFiles(Path.Combine(Program.DataDir, "msg", "engus"), "*.msgbnd.dcx"))
            foreach (var f in BND4.Read(path).Files)
                // "#ID" looks an entry up by ID instead of text
                foreach (var e in FMG.Read(f.Bytes).Entries.Where(e => e.Text != null && (args[1].StartsWith('#') ? e.ID.ToString() == args[1][1..] : e.Text.Contains(args[1], StringComparison.OrdinalIgnoreCase))).Take(5))
                    Console.WriteLine($"{Path.GetFileName(path)} fmg {f.ID} {Path.GetFileName(f.Name)} entry {e.ID}: {e.Text.Replace("\n", " ")}");
        return 0;
    }
}
