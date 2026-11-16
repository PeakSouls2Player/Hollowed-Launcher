using Lordran.Tools.Formats;
using Lordran.Tools.Textures;
using SoulsFormats;
using static GearPort.Cells;

namespace GearPort;

/// <summary>
/// port-rings-ds2 --pack PACK --sandbox DIR (2026-11-10): DS3 rings as Collection DS2 rings, from Rules/ring-ports-ds2.tsv.
/// DS2 keeps a ring's effect as an EMEVD event in the regulation script SpEffectRing (event id = item id); each rule line
/// lists that event's instructions (bank:id:hex args), chosen from vanilla DS2 rings with the same effect (GearPort
/// ds2-script-dump SpEffectRing). ItemParam + RingParam are cloned from the line's DS2 template ring, the name and long
/// description come from DS3 (FMG 13 / 27), the icon is the DS3 icon on the template's DS2 icon canvas (like port-ds2-icons).
/// Writes a sandbox pack (title\enc_regulation.bnd.dcx = PACK's + the rings, gamedata\menu\text\english\itemname /
/// detailedexplanation.fmg = PACK's + the rings, gamedata\menu\tex\icon\ic_*.tpf); nothing in PACK changes. Check and
/// install it with Lordran.Tools collection-ds1-merge PACK INSTALL DIR (only added rows), then copy INSTALL over PACK.
/// </summary>
public static class RingPortsDs2
{
    public sealed record Line(string StdId, string Name, int Ds3Id, int ToId, int Template, string Events, string Why, string NoEffect = "", string Note = "");

    public static List<Line> Load() =>
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ring-ports-ds2.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t')).Where(c => c[0] != "std_id")
            .Select(c => new Line(c[0], c[1], int.Parse(c[2]), int.Parse(c[3]), int.Parse(c[4]), c[5], c[6], c.Length > 7 ? c[7].Trim() : "", c.Length > 8 ? c[8].Trim() : "")).ToList();

    public static int Run()
    {
        if (!Program.Paths.TryGetValue("pack", out var pack) || !Program.Paths.TryGetValue("sandbox", out var sandbox))
        { Console.Error.WriteLine("port-rings-ds2 needs --pack PACK --sandbox DIR"); return 1; }
        if (Directory.Exists(sandbox) && Directory.EnumerateFileSystemEntries(sandbox).Any()) { Console.Error.WriteLine($"{sandbox} is not empty"); return 1; }
        var lines = Load();
        string regPath = Path.Combine(pack, "title", "enc_regulation.bnd.dcx");
        byte[] encrypted = File.ReadAllBytes(regPath);
        var reg = BND4.Read(Ds2RegulationCipher.Decrypt(encrypted));
        var ds2 = GameParams.LoadDs2(reg, Program.Paths["smithbox"]);
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var ds3Text = ItemText.FromBinders(Program.Paths["ds3-msg"]);
        string knowledge = Path.Combine(Program.Paths["data"], "ds3", "menu", "knowledge");
        string iconDir = Path.Combine(sandbox, "gamedata", "menu", "tex", "icon");
        Directory.CreateDirectory(iconDir);
        var scriptFile = reg.Files.First(f => Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')).Equals("SpEffectRing", StringComparison.OrdinalIgnoreCase));
        var script = EMEVD.Read(scriptFile.Bytes);
        var names = new Dictionary<int, string>();
        var descriptions = new Dictionary<int, string>();
        var log = new List<string> { "std_id\tname\tds3Id\tds2Id\ttemplate\tresult\tnotes" };
        int failed = 0;
        foreach (var l in lines)
        {
            string Log(string result, string notes) => $"{l.StdId}\t{l.Name}\t{l.Ds3Id}\t{l.ToId}\t{l.Template}\t{result}\t{notes}";
            try
            {
                // 2026-11-16: a row already at the line's id is this step's own (44M-45M is GearPort's DS3-ring scheme, nothing
                // else writes there) and is rebuilt from the line, so a revised effect reaches a pack that has the ring already
                bool replaced = false;
                if (ds2["ItemParam"][l.ToId] != null)
                {
                    if (l.ToId is < 44_000_000 or >= 46_000_000) { log.Add(Log("kept", "the pack already has this id")); continue; }
                    ds2["ItemParam"].Rows.RemoveAll(r => r.ID == l.ToId); ds2["RingParam"].Rows.RemoveAll(r => r.ID == l.ToId);
                    replaced = true;
                }
                var tItem = ds2["ItemParam"][l.Template] ?? throw new InvalidDataException($"template ring {l.Template} not in the pack");
                var tRing = ds2["RingParam"][l.Template] ?? throw new InvalidDataException($"template RingParam {l.Template} not in the pack");
                var item = Add(ds2["ItemParam"], tItem, l.ToId, $"[GearPort ring] {l.Name}");
                Add(ds2["RingParam"], tRing, l.ToId, $"[GearPort ring] {l.Name}");
                Set(item, "ringParamId", l.ToId);
                Set(item, "sortId", 2000 + (l.Ds3Id - 20000) / 10);   // after DS2's rings and the DS1 rings (1000+)
                var ev = new EMEVD.Event(l.ToId);
                foreach (string ins in l.Events.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var p = ins.Split(':');
                    ev.Instructions.Add(new EMEVD.Instruction(int.Parse(p[0]), int.Parse(p[1]), Convert.FromHexString(p[2])));
                }
                Set(item, "specialEffectId", ev.Instructions.Count > 0 ? l.ToId : -1);
                script.Events.RemoveAll(e => e.ID == l.ToId);
                if (ev.Instructions.Count > 0) script.Events.Add(ev);
                string name = ds3Text.GetDs3(13, l.Ds3Id);
                names[l.ToId] = name.Length > 0 ? name : l.Name;
                string desc = ds3Text.GetDs3(27, l.Ds3Id);
                // an inert carry (no_effect column, 2026-11-15): no event, and the reason under the DS3 text
                if (l.NoEffect.Length > 0) desc = RingPorts.NoEffectText(desc, "ds2", l.NoEffect);
                else if (l.Note.Length > 0) desc = RingPorts.NoteText(desc, "ds2", l.Note);
                if (desc.Length > 0) descriptions[l.ToId] = desc;
                string iconNote = Icon(ds3["EquipParamAccessory"][l.Ds3Id] is { } acc ? I(acc, "iconId") : 0, I(tItem, "iconId"), l.ToId, knowledge, pack, iconDir);
                Set(item, "iconId", iconNote.StartsWith("icon:") ? l.ToId : I(tItem, "iconId"));
                log.Add(Log(replaced ? "replaced" : "ok", $"{ev.Instructions.Count} instructions; {iconNote}; {l.Why}"));
            }
            catch (Exception e) { log.Add(Log("FAILED", e.Message)); failed++; }
        }
        script.Events.Sort((a, b) => a.ID.CompareTo(b.ID));
        scriptFile.Bytes = script.Write();
        foreach (var f in reg.Files)
            if (Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')) is "ItemParam" or "RingParam") f.Bytes = ds2[Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/'))].Write();
        Directory.CreateDirectory(Path.Combine(sandbox, "title"));
        byte[] plainReg = Ds2RegulationCipher.WriteBnd(reg);
        // DS2 copies the decompressed regulation into a fixed heap (MergeDs2.Ds2RegulationLimit): refuse what it cannot load
        long regSize = plainReg.AsSpan(0, 4).SequenceEqual("DCX\0"u8) ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(plainReg.AsSpan(0x1C)) : plainReg.Length;
        Console.WriteLine($"DS2 regulation: {regSize:N0} bytes decompressed (limit {MergeDs2.Ds2RegulationLimit:N0} with the Echoes loader's 14 MiB heap, 10,485,728 without)");
        if (regSize > MergeDs2.Ds2RegulationLimit) { Console.Error.WriteLine("the regulation is too large for DS2: nothing written"); return 1; }
        File.WriteAllBytes(Path.Combine(sandbox, "title", "enc_regulation.bnd.dcx"), Ds2RegulationCipher.Encrypt(plainReg, encrypted));
        string textDir = Path.Combine("gamedata", "menu", "text", "english");
        Directory.CreateDirectory(Path.Combine(sandbox, textDir));
        foreach (var (fmgName, values) in new[] { ("itemname", names), ("detailedexplanation", descriptions) })
        {
            var fmg = FMG.Read(Path.Combine(pack, textDir, fmgName + ".fmg"));
            fmg.Entries.RemoveAll(e => values.ContainsKey(e.ID));
            fmg.Entries.AddRange(values.Select(v => new FMG.Entry(v.Key, v.Value)));
            fmg.Entries.Sort((a, b) => a.ID.CompareTo(b.ID));
            File.WriteAllBytes(Path.Combine(sandbox, textDir, fmgName + ".fmg"), fmg.Write());
        }
        File.WriteAllLines(Path.Combine(sandbox, "..", "ring-ports-ds2.tsv"), log);
        foreach (string x in log.Skip(1)) Console.WriteLine(x);
        Console.WriteLine($"DS2 rings: {lines.Count - failed} done, {failed} failed -> {sandbox}");
        return failed > 0 ? 2 : 0;
    }

    /// <summary>ds2-ring-events --pack PACK (2026-11-15, read-only): every ring of the pack's ItemParam (40M-49M) with its
    /// SpEffectRing event instructions (bank:id:hex args) and its English name: the evidence table for ring-ports-ds2.tsv.</summary>
    public static int Dump()
    {
        if (!Program.Paths.TryGetValue("pack", out var pack)) { Console.Error.WriteLine("ds2-ring-events needs --pack PACK"); return 1; }
        byte[] dcx = Ds2RegulationCipher.Decrypt(File.ReadAllBytes(Path.Combine(pack, "title", "enc_regulation.bnd.dcx")));
        if (dcx.AsSpan(0, 4).SequenceEqual("DCX\0"u8)) Console.Error.WriteLine($"regulation: {System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(dcx.AsSpan(0x1C)):N0} bytes decompressed");
        var reg = BND4.Read(dcx);
        var ds2 = GameParams.LoadDs2(reg, Program.Paths["smithbox"]);
        var script = EMEVD.Read(reg.Files.First(f => Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')).Equals("SpEffectRing", StringComparison.OrdinalIgnoreCase)).Bytes);
        string namePath = Path.Combine(pack, "gamedata", "menu", "text", "english", "itemname.fmg");
        var names = File.Exists(namePath) ? FMG.Read(namePath).Entries.GroupBy(e => e.ID).ToDictionary(g => g.Key, g => g.First().Text ?? "") : [];
        string shortPath = Path.Combine(Program.Paths["data"], "ds2", "menu", "text", "english", "simpleexplanation.fmg");
        var shorts = File.Exists(shortPath) ? FMG.Read(shortPath).Entries.GroupBy(e => e.ID).ToDictionary(g => g.Key, g => (g.First().Text ?? "").Replace('\n', ' ')) : [];
        foreach (var r in ds2["ItemParam"].Rows.Where(r => r.ID is >= 40_000_000 and < 50_000_000))
        {
            int ev = I(r, "specialEffectId");
            var e = script.Events.FirstOrDefault(x => x.ID == ev);
            string ins = e == null ? "" : string.Join(";", e.Instructions.Select(i => $"{i.Bank}:{i.ID}:{Convert.ToHexString(i.ArgData)}"));
            Console.WriteLine($"{r.ID}\t{names.GetValueOrDefault(r.ID, "")}\t{ev}\t{ins}\t{shorts.GetValueOrDefault(r.ID, "")}");
        }
        return 0;
    }

    static PARAM.Row Add(PARAM p, PARAM.Row template, int id, string name)
    {
        var r = new PARAM.Row(id, name, p.AppliedParamdef);
        for (int i = 0; i < template.Cells.Count; i++) r.Cells[i].Value = template.Cells[i].Value;
        int at = p.Rows.FindIndex(x => x.ID > id);
        p.Rows.Insert(at < 0 ? p.Rows.Count : at, r);
        return r;
    }

    /// <summary>The DS3 icon on the DS2 template icon's canvas as ic_ID.tpf (Ds2Icons' rule), or why not.</summary>
    static string Icon(int ds3Icon, int templateIcon, int id, string knowledge, string pack, string outDir)
    {
        string src = Path.Combine(knowledge, $"menu_knowledge_{ds3Icon:D5}.tpf.dcx");
        if (ds3Icon <= 0 || !File.Exists(src)) return $"no DS3 icon {ds3Icon}: template's";
        string tPath = Path.Combine(pack, "gamedata", "menu", "tex", "icon", $"ic_{templateIcon:D10}.tpf");
        if (!File.Exists(tPath)) tPath = Path.Combine(Program.Paths["data"], "ds2", "menu", "tex", "icon", $"ic_{templateIcon:D10}.tpf");
        if (!File.Exists(tPath)) return $"no DS2 template icon {templateIcon}: template's";
        var tpf = TPF.Read(tPath);
        var tex = tpf.Textures[0];
        var size = Dds.Read(tex.Bytes);
        var icon = Dds.Read(TPF.Read(src).Textures[0].Bytes).DecodeTop();
        int width = size.Width, height = (int)Math.Round(icon.Height * (double)size.Width / icon.Width);
        if (height > size.Height) (width, height) = ((int)Math.Round(icon.Width * (double)size.Height / icon.Height), size.Height);
        tex.Name = tex.Name.Replace($"{templateIcon:D10}", $"{id:D10}");
        tex.Bytes = Dds.Encode(icon.ResizeArea(width, height).PadTo(size.Width, size.Height), BcFormat.BC3, mipmaps: false);
        tex.Format = 5;
        tex.Mipmaps = 1;
        File.WriteAllBytes(Path.Combine(outDir, $"ic_{id:D10}.tpf"), tpf.Write());
        return $"icon: DS3 {ds3Icon}";
    }
}
