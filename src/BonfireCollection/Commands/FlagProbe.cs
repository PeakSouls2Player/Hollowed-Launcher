using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// flag-probe TARGET LITFLAG CANDIDATE...: an in-game diagnostic written INTO THE PACKAGE (rebuild with params.cmd to
/// remove it). Which event flag ranges does a map slot actually keep? At map load each candidate flag is set ON;
/// 3 s later, for every candidate that reads back ON a dialog "PROBE n: FLAG kept" shows (n-th one 4 s apart), and a
/// "PROBE LIT: FLAG" dialog shows whenever LITFLAG (a bonfire's Register Bonfire flag) is ON, so lighting it tells
/// whether the engine's write sticks. (2026-10-29: the relight loop - the second interact lights the bonfire again -
/// means the bonfire's lit flag reads OFF right after lighting, with both 1530 5950+k and 1300 5950+k.)
/// </summary>
public static class FlagProbe
{
    public static int Run(string[] args)
    {
        string target = args[1];
        int lit = int.Parse(args[2]);
        var cands = args.Skip(3).Select(int.Parse).ToList();
        string pkg = Path.Combine(Program.BuildDir, "package", "bonfire");
        string evPath = Path.Combine(pkg, "event", $"{target}.emevd.dcx");
        var emevd = EMEVD.Read(evPath);
        var d3 = new Emedf("ds3");
        var byName = d3.ByKey.Values.GroupBy(i => i.Name).ToDictionary(g => g.Key, g => g.First());
        EMEVD.Instruction Ins(string name, params object[] values)
        {
            var def = byName[name];
            var off = Emedf.Offsets(def);
            int size = def.Args.Count == 0 ? 0 : (off[^1] + Emedf.Size(def.Args[^1].Type) + 3) / 4 * 4;
            var a = new byte[size];
            for (int i = 0; i < def.Args.Count && i < values.Length; i++)
            {
                var span = a.AsSpan(off[i]);
                switch (def.Args[i].Type)
                {
                    case 0: span[0] = Convert.ToByte(values[i]); break;
                    case 3: span[0] = unchecked((byte)Convert.ToSByte(values[i])); break;
                    case 1: BitConverter.TryWriteBytes(span, Convert.ToUInt16(values[i])); break;
                    case 4: BitConverter.TryWriteBytes(span, Convert.ToInt16(values[i])); break;
                    case 2: BitConverter.TryWriteBytes(span, Convert.ToUInt32(values[i])); break;
                    case 6: BitConverter.TryWriteBytes(span, Convert.ToSingle(values[i])); break;
                    default: BitConverter.TryWriteBytes(span, Convert.ToInt32(values[i])); break;
                }
            }
            return new EMEVD.Instruction(def.Bank, def.Id, a);
        }
        var ev0 = emevd.Events.First(e => e.ID == 0);
        int baseId = int.Parse(target[1..3]) * 0 + 15309900;
        emevd.Events.RemoveAll(e => e.ID >= baseId && e.ID < baseId + 100);
        ev0.Instructions.RemoveAll(i => i.Bank == 2000 && i.ID == 0 && BitConverter.ToInt32(i.ArgData, 4) is int id && id >= baseId && id < baseId + 100);
        var msgs = new Dictionary<int, string>();
        void Add(EMEVD.Event e) { emevd.Events.Add(e); ev0.Instructions.Add(Ins("Initialize Event", 0, e.ID, 0)); }
        var setter = new EMEVD.Event(baseId, EMEVD.Event.RestBehaviorType.Default);
        setter.Instructions.Add(Ins("WAIT Fixed Time (Seconds)", 2.0f));
        foreach (int f in cands) setter.Instructions.Add(Ins("Set Event Flag", f, 1));
        // before Register Bonfire, at the top of event 0
        if (Environment.GetEnvironmentVariable("PROBE_PRELIGHT") is string pl) { var xs = pl.Split(',').Select(int.Parse).ToList(); ev0.Instructions.RemoveAll(i => i.Bank == 2003 && i.ID == 66 && xs.Contains(BitConverter.ToInt32(i.ArgData, 4))); for (int q = xs.Count - 1; q >= 0; q--) ev0.Instructions.Insert(0, Ins("Set Event Flag", xs[q], 1)); }
        Add(setter);
        for (int i = 0; i < cands.Count; i++)
        {
            int msg = 53059900 + i; msgs[msg] = $"PROBE {i + 1}: flag {cands[i]} kept";
            var e = new EMEVD.Event(baseId + 1 + i, EMEVD.Event.RestBehaviorType.Default);
            // shown only next to bonfire 5301951 + i (dialogs are modal: one place each, teleport between them)
            e.Instructions.Add(Ins("WAIT Fixed Time (Seconds)", 5.0f));
            e.Instructions.Add(Ins("IF Event Flag", 1, 1, 0, cands[i]));
            e.Instructions.Add(Ins("IF Entity In/Outside Radius Of Entity", 1, 1, 10000, 5301951 + i, 6.0f, 1));
            e.Instructions.Add(Ins("IF Condition Group", 0, 1, 1));
            e.Instructions.Add(Ins("Display Generic Dialog", msg, 1, 6, 5301951 + i, 8.0f));
            Add(e);
        }
        {
            int msg = 53059990; msgs[msg] = $"PROBE LIT: bonfire flag {lit} is ON";
            var e = new EMEVD.Event(baseId + 90, EMEVD.Event.RestBehaviorType.Default);
            e.Instructions.Add(Ins("WAIT Fixed Time (Seconds)", 5.0f));
            e.Instructions.Add(Ins("IF Event Flag", 1, 1, 0, lit));
            e.Instructions.Add(Ins("IF Entity In/Outside Radius Of Entity", 1, 1, 10000, 5301965, 6.0f, 1));
            e.Instructions.Add(Ins("IF Condition Group", 0, 1, 1));
            e.Instructions.Add(Ins("Display Generic Dialog", msg, 1, 6, 5301965, 8.0f));
            Add(e);
        }
        emevd.Write(evPath, new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
        foreach (string bnd in new[] { "menu_dlc1.msgbnd.dcx", "menu_dlc2.msgbnd.dcx" })
        {
            string p = Path.Combine(pkg, "msg", "engus", bnd);
            var b = BND4.Read(p);
            var f = b.Files.First(x => x.ID == 30);
            var fmg = FMG.Read(f.Bytes);
            fmg.Entries.RemoveAll(e => e.ID >= 53059900 && e.ID < 53060000);
            foreach (var (id, t) in msgs) fmg.Entries.Add(new FMG.Entry(id, t));
            fmg.Entries.Sort((a, c) => a.ID.CompareTo(c.ID));
            f.Bytes = fmg.Write();
            b.Write(p, new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
            Console.WriteLine($"  {bnd}: probe texts into {f.Name} (ID {f.ID})");
        }
        Console.WriteLine($"flag probe in the PACKAGE: candidates {string.Join(", ", cands)}; lit flag {lit}. Remove with params.cmd (package).");
        return 0;
    }
}
