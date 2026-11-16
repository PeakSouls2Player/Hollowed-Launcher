using SoulsFormats;
namespace BonfireCollection.Commands;
/// <summary>lua-info LUABND [filter]: files in a luabnd with their bytecode header (signature, version byte, format).</summary>
public static class LuaInfo
{
    public static int Run(string[] args)
    {
        IBinder bnd; try { bnd = BND4.Read(args[1]); } catch { bnd = BND3.Read(args[1]); }
        Console.WriteLine($"{Path.GetFileName(args[1])}: {bnd.Files.Count} files");
        foreach (var f in bnd.Files.Where(f => args.Length < 3 || f.Name.Contains(args[2])).Take(8))
        {
            var b = f.Bytes;
            string head = b.Length > 12 ? $"{(char)b[1]}{(char)b[2]}{(char)b[3]} ver 0x{b[4]:x2} fmt {b[5]} " + BitConverter.ToString(b, 6, 6) : "";
            Console.WriteLine($"  {f.ID} {Path.GetFileName(f.Name)} {b.Length} B  {head}");
        }
        // the goal registry (which battle/logic goals the map's AI can use)
        var info = bnd.Files.FirstOrDefault(f => f.Name.EndsWith(".luainfo"));
        if (info != null) Console.WriteLine("  luainfo goals: " + string.Join(" ", LUAINFO.Read(info.Bytes).Goals.Select(g => $"{g.ID}{(g.BattleInterrupt ? "b" : "")}")));
        return 0;
    }
}
