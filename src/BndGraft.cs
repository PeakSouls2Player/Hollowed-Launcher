using SoulsFormats;

namespace GearPort;

/// <summary>
/// bnd-graft A B OUT ID [ID...] (2026-12-03, queue dsr-split-pass): binder A with the files of the listed ids taken from
/// binder B (replaced when A has the id, added otherwise), written to OUT with A's own format and compression. BND3 or BND4,
/// DCX or not; A and B are only read. For staging part of a build on top of the live files (the DSR moveset port's passing
/// categories without the failing ones): every other file of A stays byte-for-byte.
/// </summary>
public static class BndGraft
{
    public static int Run(string[] args)
    {
        var pos = Program.WithoutOptions(args);
        if (pos.Length < 5) { Console.Error.WriteLine("bnd-graft A B OUT ID [ID...]"); return 1; }
        string a = pos[1], b = pos[2], outPath = pos[3];
        if (Path.GetFullPath(outPath).Equals(Path.GetFullPath(a), StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine("bnd-graft: OUT must not be A"); return 1; }
        IBinder A = BND3.Is(a) ? BND3.Read(a) : BND4.Read(a);
        IBinder B = BND3.Is(b) ? BND3.Read(b) : BND4.Read(b);
        foreach (int id in pos[4..].Select(int.Parse))
        {
            var fb = B.Files.SingleOrDefault(f => f.ID == id) ?? throw new InvalidDataException($"{b} has no file {id}");
            var fa = A.Files.SingleOrDefault(f => f.ID == id);
            if (fa != null)
            {
                if (!fa.Name.Equals(fb.Name, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"file {id}: names differ ({fa.Name} / {fb.Name})");
                fa.Bytes = fb.Bytes; Console.WriteLine($"replaced\t{id}\t{fb.Name}\t{fb.Bytes.Length}");
            }
            else { A.Files.Add(new BinderFile(fb.Flags, fb.ID, fb.Name, fb.Bytes)); Console.WriteLine($"added\t{id}\t{fb.Name}\t{fb.Bytes.Length}"); }
        }
        A.Files.Sort((x, y) => x.ID.CompareTo(y.ID));
        if (A is BND3 a3) a3.Write(outPath); else ((BND4)A).Write(outPath);
        return 0;
    }
}
