namespace GearPort;

/// <summary>row PARAM id...: print a DS3 row's cells (diagnostics). row ds2 PARAM id...: the same for DS2 (the regulation
/// Ds3From2Spells reads), e.g. row ds2 BulletParam 35080000. row dsr PARAM id...: DSR, from GearPort's out\dsr GameParam
/// (vanilla rows plus the ports).</summary>
public static class RowDump
{
    public static int Run(string[] args)
    {
        string which = args.Length > 1 && args[1] is "ds2" or "dsr" ? args[1] : "ds3";
        bool other = which != "ds3";
        var game = which switch
        {
            "ds2" => Path.GetFileName(Program.Paths["ds2-reg"]).StartsWith("enc_", StringComparison.OrdinalIgnoreCase)
                ? GameParams.LoadDs2(SoulsFormats.BND4.Read(Lordran.Tools.Formats.Ds2RegulationCipher.Decrypt(File.ReadAllBytes(Program.Paths["ds2-reg"]))), Program.Paths["smithbox"])
                : GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]),
            "dsr" => GameParams.LoadDsr(DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx"), Program.Paths["smithbox"]),
            _ => GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]),
        };
        string param = args[other ? 2 : 1];
        foreach (string id in args.Skip(other ? 3 : 2).TakeWhile(a => !a.StartsWith("--")))
            if (game[param][int.Parse(id)] is { } r)
                Console.WriteLine($"{id}: " + string.Join(" ", r.Cells.Where(c => !c.Def.InternalName.StartsWith("pad") && !c.Def.InternalName.Contains("Rate") ).Select(c => $"{c.Def.InternalName}={c.Value}")));
            else
                Console.WriteLine($"{id}: no row");
        return 0;
    }
}
