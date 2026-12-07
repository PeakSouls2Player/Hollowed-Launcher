using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-object-params: an ObjectParam row per converted DS2 object (Rules\ds2-objects.tsv: DS3 model oNNNNNN -> row
/// NNNNNN, a copy of the kind's vanilla template row: ladders o300700, isLadder 1). Run after ds3-params, like the
/// other ds2-*-params steps. Rerunnable.
/// </summary>
public static class Ds2ObjectParams
{
    public static int Run(string[] args)
    {
        var rows = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-objects.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(c => c[3] != "door").ToList();   // doors use vanilla o300310 and its row
        // animated DS2 objects (ds2-anim-objects): the vanilla animated door's row (o300310) as template
        string anim = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-anim-objects.tsv");
        if (File.Exists(anim))
            rows.AddRange(File.ReadLines(anim).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Select(c => new[] { c[0], c[1], c[2], "animated", "300310" }));
        string regPath = Path.Combine(Program.BuildDir, "Data0.bdt");
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regPath);
        var file = reg.Files.First(f => Path.GetFileNameWithoutExtension(f.Name) == "ObjectParam");
        var def = PARAMDEF.XmlDeserialize(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\ObjectParam.xml");
        var p = PARAM.Read(file.Bytes); p.ApplyParamdef(def);
        int added = 0;
        foreach (var c in rows)
        {
            int id = int.Parse(c[2][1..]), templateId = int.Parse(c[4]);
            var template = p.Rows.First(r => r.ID == templateId);
            p.Rows.RemoveAll(r => r.ID == id);
            var row = new PARAM.Row(id, $"DS2 {c[1]} ({c[3]})", def);
            foreach (var cell in row.Cells) cell.Value = template[cell.Def.InternalName]!.Value;
            p.Rows.Add(row); added++;
        }
        p.Rows.Sort((a, b) => a.ID.CompareTo(b.ID));
        file.Bytes = p.Write();
        // ObjActParam for DS2 levers (ds2-events): DS3's lever pull (300500: player anim 60200) playing the DS2 lever's
        // own pull clip 10001, the player standing at DS2's dummy 190
        var actFile = reg.Files.First(f => Path.GetFileNameWithoutExtension(f.Name) == "ObjActParam");
        var actDef = PARAMDEF.XmlDeserialize(@"C:\Modding\BonfireCollection\tools\smithbox\Assets\PARAM\DS3\Defs\ObjActParam.xml");
        var act = PARAM.Read(actFile.Bytes); act.ApplyParamdef(actDef);
        var leverT = act.Rows.First(r => r.ID == 300500);
        act.Rows.RemoveAll(r => r.ID == Ds2Events.LeverObjAct);
        var lever = new PARAM.Row(Ds2Events.LeverObjAct, "DS2 lever", actDef);
        foreach (var cell in lever.Cells) cell.Value = leverT[cell.Def.InternalName]!.Value;
        lever["objAnimId"]!.Value = Convert.ChangeType(10001, lever["objAnimId"]!.Value.GetType());
        lever["objDummyId"]!.Value = Convert.ChangeType(190, lever["objDummyId"]!.Value.GetType());
        act.Rows.Add(lever);
        // DS2 key doors (ds2-events: Rules\ds2-key-doors.tsv): DS3's key door 300311 (spQualifiedType 1 = needs an item)
        // asking for the DS2 key's goods (ds2-goods)
        string keyDoors = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-key-doors.tsv");
        int keys = 0;
        var keyT = act.Rows.First(r => r.ID == 300311);
        if (File.Exists(keyDoors))
            foreach (var kc in File.ReadLines(keyDoors).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')))
            {
                int kid = int.Parse(kc[0]);
                act.Rows.RemoveAll(r => r.ID == kid);
                var kr = new PARAM.Row(kid, $"DS2 key door (goods {kc[1]})", actDef);
                foreach (var cell in kr.Cells) cell.Value = keyT[cell.Def.InternalName]!.Value;
                kr["spQualifiedId"]!.Value = Convert.ChangeType(int.Parse(kc[1]), kr["spQualifiedId"]!.Value.GetType());
                if (kc.Length > 3 && int.TryParse(kc[3], out int dummy)) kr["objDummyId"]!.Value = Convert.ChangeType(dummy, kr["objDummyId"]!.Value.GetType());   // switches: the player stands at this dummy
                act.Rows.Add(kr); keys++;
            }
        act.Rows.Sort((a, b) => a.ID.CompareTo(b.ID));
        Console.WriteLine($"ObjActParam: {keys} DS2 key door rows");
        actFile.Bytes = act.Write();
        SoulsFormats.Cryptography.RegulationDecryptor.EncryptDS3Regulation(regPath, reg);
        Console.WriteLine($"ObjectParam: {added} DS2 object rows; ObjActParam {Ds2Events.LeverObjAct} (DS2 lever) -> {regPath}");
        return 0;
    }
}
