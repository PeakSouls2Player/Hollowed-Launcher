using System.Numerics;

namespace Lordran.Tools.Build.Maps;

/// <summary>
/// DS2 `pointcloud.btpb` (GI light probes, in the map's gibhd) for a converted map, session 7. Objects (and anything not
/// lightmapped) are lit from these probes; our maps had Things Betwixt's, whose positions are map-local to TB (MSB
/// position minus TB's MapOffset (-498, 30, -260)) and so nowhere near our geometry: every object rendered black.
///
/// Format (decoded by a session-7 subagent; its Python parser rewrites 5 vanilla files byte-identically):
/// header 15 × u32 (2, 1, nodeCount, blobSize, 0, 64 node size, 28 record size, 8 × 0); data blob at 0x3C; node table
/// after it (nodeCount × 64 bytes: u32 blockOff, u32 type, u32 count, u32 dims[3], f32 cell[3], f32 bbox min[3] max[3],
/// u32 recordsOff; offsets from 0x3C). Type 3 = grid leaf (cell (3, 1.5, 3), count = dims product), type 2 = coarse root
/// grid (cell (150, 100, 150), always last), type 1 = navmesh leaf (not written here). Record 28 bytes: 12 × s16 = four
/// RGB triplets of first-order spherical harmonics (DC, then directional; the third ≈ light from above), u16, u16 0.
/// Here: a regular grid over the map's box, every probe one neutral sky-lit payload (TB node 1357 record 23). DS1's own
/// lighting isn't baked into probes yet (later: sample DS1's lightmaps).
/// </summary>
public static class LightProbes
{
    static readonly short[] Payload = [316, 338, 336, 12, 13, 13, 364, 389, 387, 7, 7, 7];
    static readonly Vector3 Cell = new(3f, 1.5f, 3f), RootCell = new(150f, 100f, 150f);
    /// <summary>Payload scale: TB's probe as is left characters darker than before (run s7-7); 1.6 brighter.</summary>
    public static float Brightness = 1.6f;

    public static byte[] Make(Vector3 lo, Vector3 hi, int chunk = 4)
    {
        var nodes = new List<(int Type, int[] Dims, Vector3 Cell, Vector3 Min, Vector3 Max)>();
        int[] n = [Ceil((hi.X - lo.X) / Cell.X), Ceil((hi.Y - lo.Y) / Cell.Y), Ceil((hi.Z - lo.Z) / Cell.Z)];
        for (int cz = 0; cz < n[2]; cz += chunk)
            for (int cy = 0; cy < n[1]; cy += chunk)
                for (int cx = 0; cx < n[0]; cx += chunk)
                {
                    int[] d = [Math.Min(chunk, n[0] - cx), Math.Min(chunk, n[1] - cy), Math.Min(chunk, n[2] - cz)];
                    var mn = lo + new Vector3(cx * Cell.X, cy * Cell.Y, cz * Cell.Z);
                    nodes.Add((3, d, Cell, mn, mn + new Vector3(d[0] * Cell.X, d[1] * Cell.Y, d[2] * Cell.Z)));
                }
        int[] rd = [Math.Max(1, (int)MathF.Round((hi.X - lo.X) / RootCell.X)), Math.Max(1, (int)MathF.Round((hi.Y - lo.Y) / RootCell.Y)), Math.Max(1, (int)MathF.Round((hi.Z - lo.Z) / RootCell.Z))];
        nodes.Add((2, rd, RootCell, lo, hi));

        var blob = new MemoryStream();
        var bw = new BinaryWriter(blob);
        var table = new MemoryStream();
        var tw = new BinaryWriter(table);
        foreach (var (type, dims, cell, min, max) in nodes)
        {
            int count = dims[0] * dims[1] * dims[2];
            int off = (int)blob.Length;
            for (int i = 0; i < count; i++)
            {
                foreach (var v in Payload) bw.Write((short)Math.Clamp((int)MathF.Round(v * Brightness), short.MinValue, short.MaxValue));
                bw.Write((ushort)0); bw.Write((ushort)0);
            }
            tw.Write(0); tw.Write(type); tw.Write(count);
            foreach (var x in dims) tw.Write(x);
            tw.Write(cell.X); tw.Write(cell.Y); tw.Write(cell.Z);
            tw.Write(min.X); tw.Write(min.Y); tw.Write(min.Z); tw.Write(max.X); tw.Write(max.Y); tw.Write(max.Z);
            tw.Write(off);
        }
        var o = new MemoryStream();
        var w = new BinaryWriter(o);
        foreach (int v in new[] { 2, 1, nodes.Count, (int)blob.Length, 0, 64, 28, 0, 0, 0, 0, 0, 0, 0, 0 }) w.Write(v);
        w.Write(blob.ToArray());
        w.Write(table.ToArray());
        return o.ToArray();
    }

    static int Ceil(float x) => Math.Max(1, (int)MathF.Ceiling(x));
}
