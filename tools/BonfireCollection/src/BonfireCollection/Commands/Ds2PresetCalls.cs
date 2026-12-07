using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-preset-calls TARGET [--data DIR]: the backbone of the DS2 map-logic port. DS2 runs map logic as event state
/// machines (ezstate\event_MAP.esd, names in the .edd); 383 of the 406 map-level machines in the Majula group only call
/// a library preset ("【プリセット】…", "【Lib】…") with literal arguments - object instance IDs, point IDs, flags,
/// generator IDs. This lists every call site per member: machine, preset (EDD name), and its arguments with the EDD's
/// parameter names, evaluated from the ESD expression bytecode (literals only: small ints b-64, 0x82 int32, 0x80 float).
/// Writes Rules\ds2-preset-calls.tsv (map, machine, machine name, preset id, preset name, args as name=value) for the
/// preset templates (ds2-events) and prints a census: per preset, calls and whether every argument was a literal.
/// </summary>
public static class Ds2PresetCalls
{
    public static int Run(string[] args)
    {
        string target = args[1], data = Ds2Collision.DefaultData;
        for (int i = 2; i < args.Length; i++) if (args[i] == "--data") data = args[++i];
        var members = Ds2Group.Members(target);
        var rows = new List<string> { "# DS2 event preset call sites (ds2-preset-calls)", "# map\tmachine\tmachineName\tpreset\tpresetName\targs\towner (object instance, 0 = none)" };
        var census = new SortedDictionary<string, (int Calls, int NonLiteral)>();
        int sites = 0, other = 0;
        var store = Lordran.Tools.Formats.ParamStore.LoadDs2(ExtractDs2.DefaultGame, data);
        foreach (string map in members)
        {
            // eventparam_MAP: machine -> the object instance it belongs to (ownerType 1 = object), e.g. a key door's
            // machine 4000 -> door 10040410
            var owners = store.Params.TryGetValue($"eventparam_{map}", out var ep) ? ep.Rows.ToDictionary(r => (long)r.ID, r => Convert.ToInt32(r["ownerType"]!.Value) == 1 ? Convert.ToInt32(r["ownerId"]!.Value) : 0) : new();
            string esdPath = Path.Combine(data, "ezstate", $"event_{map}.esd");
            if (!File.Exists(esdPath)) continue;
            var esd = ESD.Read(esdPath); var edd = EDD.Read(Path.ChangeExtension(esdPath, ".edd"));
            var desc = edd.Machines.ToDictionary(m => (long)(uint)m.ID, m => m);
            foreach (var (id, g) in esd.StateGroups.Where(x => x.Key < 0x7F000000).OrderBy(x => x.Key))
            {
                string mname = desc.TryGetValue(id, out var md) ? md.Name : "";
                bool any = false;
                foreach (var c in g.Values.SelectMany(s => s.EntryCommands.Concat(s.WhileCommands).Concat(s.ExitCommands)).Where(c => c.CommandBank == 6))
                {
                    long pid = (uint)c.CommandID;
                    var pd = desc.GetValueOrDefault(pid);
                    string pname = pd?.Name ?? $"#{pid}";
                    var values = c.Arguments.Select(Literal).ToList();
                    var named = values.Select((v, i) => $"{(pd != null && i < pd.ParamNames.Length && !string.IsNullOrEmpty(pd.ParamNames[i]) ? pd.ParamNames[i] : $"arg{i}")}={(v?.ToString() ?? "?")}");
                    rows.Add($"{map}\t{id}\t{mname}\t{pid}\t{pname}\t{string.Join(";", named)}\t{owners.GetValueOrDefault(id)}");
                    var cur = census.GetValueOrDefault(pname);
                    census[pname] = (cur.Calls + 1, cur.NonLiteral + (values.Any(v => v == null) ? 1 : 0));
                    sites++; any = true;
                }
                if (!any) other++;
            }
        }
        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "Rules", "ds2-preset-calls.tsv"), rows);
        File.WriteAllLines(@"C:\Modding\BonfireCollection\src\BonfireCollection\Rules\ds2-preset-calls.tsv", rows);
        Console.WriteLine($"{target}: {sites} preset call sites in {members.Count} maps ({census.Count} presets); {other} machines with logic of their own");
        foreach (var (n, v) in census.OrderByDescending(x => x.Value.Calls)) Console.WriteLine($"{v.Calls,5} {n}{(v.NonLiteral > 0 ? $"  ({v.NonLiteral} with computed args)" : "")}");
        return 0;
    }

    /// <summary>An ESD argument expression's value when it is a single literal (else null).</summary>
    public static double? Literal(byte[] e)
    {
        // a literal then 0xA1 (end)
        if (e.Length == 2 && e[0] < 0x80 && e[1] == 0xA1) return e[0] - 64;
        if (e.Length == 6 && e[0] == 0x82 && e[5] == 0xA1) return BitConverter.ToInt32(e, 1);
        if (e.Length == 6 && e[0] == 0x80 && e[5] == 0xA1) return BitConverter.ToSingle(e, 1);
        if (e.Length == 10 && e[0] == 0x81 && e[9] == 0xA1) return BitConverter.ToDouble(e, 1);
        return null;
    }
}
