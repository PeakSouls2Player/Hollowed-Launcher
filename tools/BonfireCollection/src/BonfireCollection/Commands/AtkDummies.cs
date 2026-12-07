using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>atk-dummies VARIATION [CHRBND...]: the dummy-poly IDs a DS3 behaviour variation's attacks place their hit
/// spheres on (BehaviorParam 2VVVVVJJJ -> AtkParam_Npc hit0-15 DmyPoly1/2), and which of them each given character
/// model has: an attack whose dummies the model lacks never touches the player.</summary>
public static class AtkDummies
{
    public static int Run(string[] args)
    {
        int variation = int.Parse(args[1]);
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(File.Exists(Path.Combine(Program.DataDir, "Data0.bdt")) ? Path.Combine(Program.DataDir, "Data0.bdt") : Path.Combine(Program.DefaultDs3Root, "Data0.bdt"));
        PARAM Load(string name, string? def = null)
        {
            var p = PARAM.Read(reg.Files.First(f => Path.GetFileNameWithoutExtension(f.Name) == name).Bytes);
            p.ApplyParamdef(PARAMDEF.XmlDeserialize(Path.Combine(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs", (def ?? name) + ".xml")));
            return p;
        }
        var beh = Load("BehaviorParam"); var atk = Load("AtkParam_Npc", "AtkParam");
        long lo = 200000000L + variation * 1000L, hi = lo + 1000;
        var dummies = new SortedDictionary<int, int>();
        int behaviours = 0;
        foreach (var b in beh.Rows.Where(r => r.ID >= lo && r.ID < hi))
        {
            if (Convert.ToInt32(b["refType"]!.Value) != 0) continue;   // 0 = attack
            var a = atk.Rows.FirstOrDefault(r => r.ID == Convert.ToInt32(b["refId"]!.Value));
            if (a == null) continue;
            behaviours++;
            foreach (var cell in a.Cells.Where(c => c.Def.InternalName.Contains("DmyPoly")))
            {
                int d = Convert.ToInt32(cell.Value);
                if (d > 0) dummies[d] = dummies.GetValueOrDefault(d) + 1;
            }
        }
        Console.WriteLine($"variation {variation}: {behaviours} attack behaviours, hit dummies {string.Join(" ", dummies.Select(d => $"{d.Key}(x{d.Value})"))}");
        foreach (string path in args.Skip(2))
        {
            var fl = FLVER2.Read(BND4.Read(path).Files.First(f => f.ID == 200).Bytes);
            var has = fl.Dummies.Select(x => (int)x.ReferenceID).ToHashSet();
            Console.WriteLine($"  {Path.GetFileName(path)}: has {dummies.Keys.Count(has.Contains)}/{dummies.Count} ({string.Join(" ", dummies.Keys.Where(k => !has.Contains(k)).Take(20))} missing); model dummies {string.Join(" ", has.Order().Take(40))}");
        }
        return 0;
    }
}
