using System.Numerics;

namespace BonfireCollection.Model;

/// <summary>
/// Engine-neutral collision mesh (the Lordran model's collision layer): triangles in the body's own frame, each with a
/// DS1 hit material (HitMtrlParam id; hundreds = variant). Written by the DS1 reader, read by the DS3 writer
/// (BonfireHavok ds3-collision). Binary, little-endian: "LTRI", u32 version 1, u32 count, then per triangle 9 floats
/// (A, B, C) and an i32 material.
/// </summary>
public static class TriFile
{
    public readonly record struct Tri(Vector3 A, Vector3 B, Vector3 C, int Material);

    public static void Write(string path, IReadOnlyCollection<Tri> tris)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var w = new BinaryWriter(File.Create(path));
        w.Write("LTRI"u8); w.Write(1); w.Write(tris.Count);
        foreach (var t in tris)
        {
            foreach (var v in new[] { t.A, t.B, t.C }) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
            w.Write(t.Material);
        }
    }

    public static List<Tri> Read(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        if (new string(r.ReadChars(4)) != "LTRI" || r.ReadInt32() != 1) throw new InvalidDataException($"{path}: not an LTRI v1 file");
        int n = r.ReadInt32();
        var list = new List<Tri>(n);
        for (int i = 0; i < n; i++)
        {
            Vector3 V() => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            list.Add(new Tri(V(), V(), V(), r.ReadInt32()));
        }
        return list;
    }
}
