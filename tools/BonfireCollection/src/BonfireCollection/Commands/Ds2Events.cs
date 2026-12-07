using System.Numerics;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-events MAP: DS2 map logic as DS3 events, preset by preset (Rules\ds2-preset-calls.tsv from ds2-preset-calls;
/// DS2 presets are DS3 common events in all but name). Runs after ds2-msb on the built MSB and EMEVD: adds the MSB
/// ObjAct events the presets need, one DS3 event per call site (53005000 + n, started from event 0 with Initialize
/// Event), and reports every call site it could not translate yet, per preset. Objects are addressed by their DS3
/// entity from the DS2 instance ID (Ds2Group.ObjectEntity, given to animated objects by ds2-msb).
/// Presets translated:
/// - lever doors (【プリセット】ギミック扉に連動して開く扉, 【プリセット】マデューラ～巨人の森間ギミック扉,
///   【プリセット】マデューラ～ハイデ大火塔間ギミック扉, 【プリセット】稼働橋): each lever gets an ObjAct (param 5390001 =
///   DS3's lever 300500 with the DS2 lever's pull clip 10001 and stand point dummy 190, ds2-object-params); pulling
///   it sets the ObjAct flag, the event plays the gate/bridge's DS2 opening clip 10001 (on reload too, so it ends open).
/// </summary>
public static class Ds2Events
{
    public const int LeverObjAct = 5390001;

    sealed record Call(string Map, long Machine, string MachineName, long Preset, string PresetName, Dictionary<string, double?> Args, List<double?> Values, int Owner);

    /// <summary>ObjActParam rows of DS2 key doors: 5391000 + n = DS3's key door (300311: needs an item) asking for the
    /// DS2 key's goods (ds2-goods). Rules\ds2-key-doors.tsv (row, goods) is written here, the rows by ds2-object-params.</summary>
    public const int KeyDoorObjAct = 5391000;

    public static int Run(string[] args)
    {
        string map = args[1];
        string target = MapIds.Target("ds2-" + map);
        var members = Ds2Group.Members(target);
        if (members.Count == 0) members.Add(map);
        var calls = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-preset-calls.tsv")).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t'))
            .Where(c => members.Contains(c[0]))
            .Select(c =>
            {
                var kv = c[5].Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).ToList();
                return new Call(c[0], long.Parse(c[1]), c[2], long.Parse(c[3]), c[4],
                    kv.GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.First()[1] == "?" ? (double?)null : double.Parse(g.First()[1])),
                    kv.Select(p => p[1] == "?" ? (double?)null : double.Parse(p[1])).ToList(), c.Length > 6 && int.TryParse(c[6], out int ow) ? ow : 0);
            }).ToList();

        string msbPath = Path.Combine(Program.BuildDir, "map", "mapstudio", $"{target}.msb.dcx");
        var msb = MSB3.Read(msbPath);
        string evPath = Path.Combine(Program.BuildDir, "event", $"{target}.emevd.dcx");
        var emevd = EMEVD.Read(evPath);
        var ev0 = emevd.Events.First(e => e.ID == 0);
        var m30 = MSB3.Read(Path.Combine(Program.DataDir, "map", "mapstudio", "m30_00_00_00.msb.dcx"));
        var vAct = m30.Events.ObjActs.First(a => a.ObjActEntityID == 3003304);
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

        var entityPart = msb.Parts.Objects.Where(o => o.EntityID > 0).GroupBy(o => o.EntityID).ToDictionary(g => g.Key, g => g.First());
        int E(double? ds2Instance) => ds2Instance is double d ? Ds2Group.ObjectEntity((int)d, members) : -1;
        int area = int.Parse(target[1..3]), block = int.Parse(target[4..6]);
        int nextEvent = (1000 + area * 10 + block) * 10000 + 5000, nextFlag = (1000 + area * 10 + block) * 10000 + 5500, nextAct = area * 100000 + block * 10000 + 5500;
        // a rerun replaces our own ObjActs and events (event IDs 1TTU5000+ like every vanilla map: m30 uses 13000200..13005899;
        // the earlier 53005000+ IDs broke the convention and are swept too)
        emevd.Events.RemoveAll(e => e.ID >= area * 1000000 + block * 100000 + 5000 && e.ID < area * 1000000 + block * 100000 + 6000);
        ev0.Instructions.RemoveAll(i => i.Bank == 2000 && i.ID == 0 && BitConverter.ToInt32(i.ArgData, 4) is int old && old >= area * 1000000 + block * 100000 + 5000 && old < area * 1000000 + block * 100000 + 6000);
        msb.Events.ObjActs.RemoveAll(a => a.Name.StartsWith("ds2ev_"));
        emevd.Events.RemoveAll(e => e.ID >= nextEvent && e.ID < nextEvent + 1000);
        ev0.Instructions.RemoveAll(i => i.Bank == 2000 && i.ID == 0 && BitConverter.ToInt32(i.ArgData, 4) is int id && id >= nextEvent && id < nextEvent + 1000);

        var done = new SortedDictionary<string, int>(); var todo = new SortedDictionary<string, int>(); var notes = new List<string>();
        void Event(params EMEVD.Instruction[] body)
        {
            var e = new EMEVD.Event(nextEvent, EMEVD.Event.RestBehaviorType.Default);
            e.Instructions.AddRange(body);
            emevd.Events.Add(e);
            ev0.Instructions.Add(Ins("Initialize Event", 0, nextEvent, 0));
            nextEvent++;
        }
        int Lever(int lever)
        {
            // a DS3 ObjAct on the lever: pulling it sets the returned flag
            var part = entityPart[lever];
            int flag = nextFlag++;
            msb.Events.ObjActs.Add(new MSB3.Event.ObjAct
            {
                Name = $"ds2ev_lever_{part.Name}", EventID = vAct.EventID, ObjActEntityID = nextAct++, ObjActPartName = part.Name, ObjActParamID = LeverObjAct,
                ObjActStateType = vAct.ObjActStateType, EventFlagID = flag, PartName = part.Name, EntityID = -1,
            });
            return flag;
        }

        // DS2 key items as DS3 goods (ds2-goods)
        string goodsRules = Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-goods-rows.tsv");
        var goods = File.Exists(goodsRules) ? File.ReadLines(goodsRules).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).ToDictionary(c => int.Parse(c[0]), c => int.Parse(c[1])) : new();
        var keyRows = new List<string> { "# DS2 key doors: ObjActParam row -> DS3 goods it asks for (ds2-events; rows by ds2-object-params)", "# row\tgoods\tdoor" };
        var keyRowOf = new Dictionary<int, int>();
        var mapEvent = FMG.Read(Path.Combine(Ds2Collision.DefaultData, "menu", "text", "english", "mapevent.fmg"));
        var messages = new SortedDictionary<int, string>();   // DS3 event text (menu FMG 30) our events show
        foreach (var c in calls)
        {
            string p = c.PresetName;
            if (p.Contains("アイテム指定扉開錠"))
            {
                // a locked door: its machine's owner is the door; the door's DS3 ObjAct now asks for the key
                int door = Ds2Group.ObjectEntity(c.Owner, members);
                int item = (int)(c.Args.FirstOrDefault(kv => kv.Key == "アイテム").Value ?? 0);
                var act = msb.Events.ObjActs.FirstOrDefault(a => msb.Parts.Objects.FirstOrDefault(o => o.Name == a.ObjActPartName)?.EntityID == door);
                string why = $"{p} (door {door} without ObjAct or key {item} not a DS3 good)";
                if (act == null || !goods.TryGetValue(item, out int g)) { todo[why] = todo.GetValueOrDefault(why) + 1; continue; }
                if (!keyRowOf.TryGetValue(g, out int row)) { keyRowOf[g] = row = KeyDoorObjAct + keyRowOf.Count; keyRows.Add($"{row}\t{g}\t{door}"); }
                // the door common event (event 0, 20005611: flag, ObjAct entity, door entity, ObjAct param) carries the param too
                foreach (var ins in ev0.Instructions.Where(i => i.Bank == 2000 && i.ID == 6 && i.ArgData.Length >= 20 && BitConverter.ToInt32(i.ArgData, 12) == door))
                    BitConverter.TryWriteBytes(ins.ArgData.AsSpan(16), row);
                act.ObjActParamID = row;
                done[p] = done.GetValueOrDefault(p) + 1;
                notes.Add($"{c.Map} {c.MachineName}: door {door} needs goods {g}");
                continue;
            }
            if (p.Contains("テキスト石碑"))
            {
                // a readable tablet: "Examine" at the tablet shows DS2's text (menu\text\english\mapevent.fmg) as a DS3
                // message (menu FMG 30, 53050000 + n), again on every examine
                int tab = E(c.Args.FirstOrDefault(kv => kv.Key.Contains("インスタンス")).Value);
                int textId = (int)(c.Args.FirstOrDefault(kv => kv.Key.Contains("テキスト")).Value ?? 0);
                string? text = mapEvent.Entries.FirstOrDefault(e => e.ID == textId)?.Text;
                string why = $"{p} (tablet {tab} not an object or text {textId} missing)";
                if (!entityPart.ContainsKey(tab) || string.IsNullOrWhiteSpace(text)) { todo[why] = todo.GetValueOrDefault(why) + 1; continue; }
                // DS2 writes controller buttons as circled numbers (⑦: Attack); DS3's font has none
                text = System.Text.RegularExpressions.Regex.Replace(text, @"[①-⑳]\s*[：:]\s*", "");
                int msgId = 53050000 + messages.Count;
                messages[msgId] = text;
                Event(Ins("IF Action Button", 0, 0, tab, 180, -1, 2.5f, 10010100, 0, 0),
                    Ins("Display Generic Dialog", msgId, 1, 6, tab, 3.0f),
                    Ins("END Unconditionally", 1));
                done[p] = done.GetValueOrDefault(p) + 1;
                continue;
            }
            if (p.Contains("回転扉スイッチ") && !p.Contains("フラグ"))
            {
                // Majula's rotunda: using the switch with the Rotunda Lockstone turns the rotunda (DS2 clips 2000/2001,
                // ~9 s each, one per direction) and back on the next use. The switch's ObjAct asks for the item (an
                // item-gated row like the key doors, the player standing at the switch's dummy 190); the events reset
                // its flag after each turn so it can be used again
                int sw = E(c.Args.FirstOrDefault(kv => kv.Key.Contains("スイッチ")).Value), rot = E(c.Args.FirstOrDefault(kv => kv.Key.Contains("回転扉")).Value);
                int item = (int)(c.Args.FirstOrDefault(kv => kv.Key.Contains("アイテム")).Value ?? 0);
                string why = $"{p} (switch {sw} / rotunda {rot} not objects, or item {item} not a DS3 good)";
                if (!entityPart.ContainsKey(sw) || !entityPart.ContainsKey(rot) || !goods.TryGetValue(item, out int g)) { todo[why] = todo.GetValueOrDefault(why) + 1; continue; }
                int row = KeyDoorObjAct + 900;   // its own row: dummy 190
                keyRows.Add($"{row}\t{g}\t{sw}\t190");
                var swPart = entityPart[sw];
                int act = nextFlag++, turned = nextFlag++;
                msb.Events.ObjActs.Add(new MSB3.Event.ObjAct
                {
                    Name = $"ds2ev_switch_{swPart.Name}", EventID = vAct.EventID, ObjActEntityID = nextAct++, ObjActPartName = swPart.Name, ObjActParamID = row,
                    ObjActStateType = vAct.ObjActStateType, EventFlagID = act, PartName = swPart.Name, EntityID = -1,
                });
                foreach (var (state, clip) in new[] { (0, 2000), (1, 2001) })
                    Event(Ins("IF Event Flag", 1, 1, 0, act), Ins("IF Event Flag", 1, (byte)state, 0, turned), Ins("IF Condition Group", 0, 1, 1),
                        Ins("Force Animation Playback", rot, clip, 0, 1, 0),   // wait for the turn
                        Ins("Set Event Flag", turned, (byte)(1 - state)), Ins("Set Event Flag", act, 0),
                        Ins("END Unconditionally", 1));   // restart: usable again
                done[p] = done.GetValueOrDefault(p) + 1;
                notes.Add($"{c.Map} {c.MachineName}: switch {sw} with goods {g} turns rotunda {rot}");
                continue;
            }
            bool leverDoor = (p.Contains("ギミック扉") || p.Contains("稼働橋")) && !p.Contains("フラグ") && !p.Contains("連動して開く");   // not the flag bookkeeping presets
            if (leverDoor)
            {
                // the gate/bridge: the argument naming 扉 (door) or 橋 (bridge); the levers: those naming レバー (lever)
                var door = c.Args.Where(kv => (kv.Key.Contains("扉") || kv.Key.Contains("橋")) && kv.Key.Contains("インスタンス") && !kv.Key.Contains("レバー")).Select(kv => E(kv.Value)).FirstOrDefault(e => entityPart.ContainsKey(e));
                var levers = c.Args.Where(kv => kv.Key.Contains("レバー") && kv.Key.Contains("インスタンス")).Select(kv => E(kv.Value)).Where(e => entityPart.ContainsKey(e)).ToList();
                if (door == 0 || levers.Count == 0) { todo[$"{p} (objects not animated: door {door}, levers {levers.Count})"] = todo.GetValueOrDefault($"{p} (objects not animated: door {door}, levers {levers.Count})") + 1; continue; }
                var flags = levers.Select(Lever).ToList();
                // wait for any lever, then open
                var body = new List<EMEVD.Instruction>();
                foreach (int f in flags) body.Add(Ins("IF Event Flag", -1, 1, 0, f));   // OR group 1
                body.Add(Ins("IF Condition Group", 0, 1, -1));
                foreach (int f in flags) body.Add(Ins("Set Event Flag", f, 1));
                body.Add(Ins("Force Animation Playback", door, 10001, 0, 0, 0));
                Event(body.ToArray());
                done[p] = done.GetValueOrDefault(p) + 1;
                notes.Add($"{c.Map} {c.MachineName}: lever(s) {string.Join(",", levers)} open {door}");
                continue;
            }
            todo[p] = todo.GetValueOrDefault(p) + 1;
        }

        // event texts into menu FMG 30 (イベントテキスト) of menu_dlc1/dlc2, on top of what earlier steps wrote there
        string msgOut = Path.Combine(Program.BuildDir, "msg", "engus"); Directory.CreateDirectory(msgOut);
        foreach (string bnd in new[] { "menu_dlc1.msgbnd.dcx", "menu_dlc2.msgbnd.dcx" })
        {
            string srcBnd = File.Exists(Path.Combine(msgOut, bnd)) ? Path.Combine(msgOut, bnd) : Path.Combine(Program.DataDir, "msg", "engus", bnd);
            var b = BND4.Read(srcBnd);
            var f = b.Files.First(x => x.ID == 30);
            var fmg = FMG.Read(f.Bytes);
            fmg.Entries.RemoveAll(e => e.ID >= 53050000 && e.ID < 53060000);
            foreach (var (id, t) in messages) fmg.Entries.Add(new FMG.Entry(id, t));
            fmg.Entries.Sort((a, b2) => a.ID.CompareTo(b2.ID));
            f.Bytes = fmg.Write();
            b.Write(Path.Combine(msgOut, bnd), new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
        }
        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-key-doors.tsv"), keyRows);
        File.WriteAllLines(@"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-key-doors.tsv", keyRows);
        msb.Write(msbPath, new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
        emevd.Write(evPath, new DCX.DcxDfltCompressionInfo(DCX.DfltCompressionPreset.DCX_DFLT_10000_44_9));
        Console.WriteLine($"{target}: {done.Values.Sum()} of {calls.Count} DS2 preset calls translated ({done.Count} presets), {todo.Values.Sum()} still to do");
        foreach (var (k, v) in done) Console.WriteLine($"  done {v,3} {k}");
        foreach (var n in notes) Console.WriteLine($"    {n}");
        foreach (var (k, v) in todo.OrderByDescending(x => x.Value).Take(25)) Console.WriteLine($"  todo {v,3} {k}");
        return 0;
    }
}
