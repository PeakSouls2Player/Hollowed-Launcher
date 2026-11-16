using SoulsFormats;
namespace BonfireCollection.Commands;
/// <summary>warp-survey: DS3 BonfireWarpParam rows (unlock flag, entity, name text id, picture, list group) and where
/// the names live in DS3's menu text.</summary>
public static class WarpSurvey
{
    public static int Run(string[] args)
    {
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(Path.Combine(Program.DefaultDs3Root, "Data0.bdt"));
        var p = PARAM.Read(reg.Files.First(f => f.Name.Contains("BonfireWarpParam")).Bytes);
        p.ApplyParamdef(PARAMDEF.XmlDeserialize(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\BonfireWarpParam.xml"));
        foreach (var r in p.Rows.Take(int.Parse(args.Length > 1 ? args[1] : "12")))
            Console.WriteLine($"{r.ID}: flag {r["eventflagId"]!.Value} entity {r["bonfireEntityId"]!.Value} name {r["BonfireNameId"]!.Value} picture {r["PictureId"]!.Value} list {r["ListId"]!.Value} quickwarpOff {r["IsDisableQuickwarp"]!.Value}");
        Console.WriteLine("list ids: " + string.Join(" ", p.Rows.GroupBy(r => r["ListId"]!.Value).Select(g => $"{g.Key}x{g.Count()}")));
        var nameIds = p.Rows.Select(r => Convert.ToInt32(r["BonfireNameId"]!.Value)).ToHashSet();
        foreach (var path in Directory.GetFiles(Path.Combine(Program.DataDir, "msg", "engus"), "*.msgbnd.dcx"))
            foreach (var f in BND4.Read(path).Files)
            {
                var fmg = FMG.Read(f.Bytes);
                int hits = fmg.Entries.Count(e => nameIds.Contains(e.ID) && e.Text != null);
                if (hits > 5) Console.WriteLine($"names in {Path.GetFileName(path)} / {f.ID} {Path.GetFileName(f.Name)}: {hits}, e.g. {fmg.Entries.First(e => nameIds.Contains(e.ID) && e.Text != null).ID}={fmg.Entries.First(e => nameIds.Contains(e.ID) && e.Text != null).Text}");
            }
        return 0;
    }
}
