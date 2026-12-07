using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>esd-ints TALKESDBND MIN MAX: every int constant (ESD expression opcode 0x82 + int32) in [MIN, MAX] per talk
/// script, with the next constant after it: finds shop ranges (OpenRegularShop(first, last)) without an ESD decompiler.</summary>
public static class EsdInts
{
    public static int Run(string[] args)
    {
        int min = int.Parse(args[2]), max = int.Parse(args[3]);
        foreach (var f in BND4.Read(args[1]).Files)
        {
            var d = f.Bytes;
            var hits = new List<string>();
            for (int i = 0; i + 5 <= d.Length; i++)
            {
                if (d[i] != 0x82) continue;
                int v = BitConverter.ToInt32(d, i + 1);
                if (v < min || v > max) continue;
                string next = i + 10 <= d.Length && d[i + 5] == 0x82 ? BitConverter.ToInt32(d, i + 6).ToString() : "-";
                hits.Add($"{v}->{next}");
            }
            if (hits.Count > 0) Console.WriteLine($"{Path.GetFileName(f.Name)} ({d.Length} bytes): {string.Join(" ", hits.Distinct())}");
        }
        return 0;
    }
}
