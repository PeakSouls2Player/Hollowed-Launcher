using System.IO.Compression;
using System.Numerics;

namespace DSCollection.Core.Maps;

/// <summary>
/// Height layers seen from above: per pixel up to <see cref="Layers"/> surfaces, highest first (depth peeling with
/// surfaces closer than <see cref="MergeGap"/> metres merged). Layer 0 is the plain top-down view; the lower layers let a
/// minimap cut away everything above the player (roofs, bridges, the floor above).
/// </summary>
public sealed class TopDown
{
    public const int Layers = 4;
    const float MergeGap = 2.5f;
    public const float Empty = float.NegativeInfinity;

    public float MinX { get; }
    public float MaxZ { get; }
    public float MetresPerPixel { get; }
    public int Width { get; }
    public int Height { get; }
    /// <summary>[layer][y * Width + x] surface height (world y), <see cref="Empty"/> where nothing.</summary>
    public float[][] Heights { get; }

    public TopDown(float minX, float minZ, float maxX, float maxZ, float metresPerPixel)
    {
        MinX = minX;
        MaxZ = maxZ;
        MetresPerPixel = metresPerPixel;
        Width = Math.Max(1, (int)MathF.Ceiling((maxX - minX) / metresPerPixel));
        Height = Math.Max(1, (int)MathF.Ceiling((maxZ - minZ) / metresPerPixel));
        Heights = Enumerable.Range(0, Layers).Select(_ => Enumerable.Repeat(Empty, Width * Height).ToArray()).ToArray();
    }

    /// <summary>A copy of the area between the given world corners (clamped to this picture).</summary>
    public TopDown Crop(float minX, float minZ, float maxX, float maxZ)
    {
        int x0 = Math.Clamp((int)((minX - MinX) / MetresPerPixel), 0, Width), x1 = Math.Clamp((int)MathF.Ceiling((maxX - MinX) / MetresPerPixel), 0, Width);
        int y0 = Math.Clamp((int)((MaxZ - maxZ) / MetresPerPixel), 0, Height), y1 = Math.Clamp((int)MathF.Ceiling((MaxZ - minZ) / MetresPerPixel), 0, Height);
        int w = Math.Max(1, x1 - x0), h = Math.Max(1, y1 - y0);
        var c = new TopDown(MinX + x0 * MetresPerPixel, MaxZ - (y0 + h) * MetresPerPixel, MinX + (x0 + w) * MetresPerPixel, MaxZ - y0 * MetresPerPixel, MetresPerPixel);
        for (int k = 0; k < Layers; k++)
            for (int y = 0; y < Math.Min(h, c.Height); y++)
                for (int x = 0; x < Math.Min(w, c.Width); x++)
                    if (y0 + y < Height && x0 + x < Width)
                        c.Heights[k][y * c.Width + x] = Heights[k][(y0 + y) * Width + x0 + x];
        return c;
    }

    /// <summary>World (x, z) to image pixel: x to the right, +z up the image.</summary>
    public Vector2 ToPixel(float x, float z) => new((x - MinX) / MetresPerPixel, (MaxZ - z) / MetresPerPixel);

    public static TopDown For(IEnumerable<MapGeometry> maps, float metresPerPixel, float margin = 8)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var m in maps)
        {
            var (a, b) = m.Bounds();
            min = Vector3.Min(min, a);
            max = Vector3.Max(max, b);
        }
        var td = new TopDown(min.X - margin, min.Z - margin, max.X + margin, max.Z + margin, metresPerPixel);
        foreach (var m in maps) td.Add(m);
        return td;
    }

    /// <summary>Rasterizes every triangle (scanline over its pixel box, barycentric height).</summary>
    public void Add(MapGeometry map)
    {
        var t = map.Triangles;
        for (int i = 0; i + 8 < t.Length; i += 9)
            Add(new Vector3(t[i], t[i + 1], t[i + 2]), new Vector3(t[i + 3], t[i + 4], t[i + 5]), new Vector3(t[i + 6], t[i + 7], t[i + 8]));
    }

    /// <summary>A streamed map, drawn at <paramref name="metresPerPixel"/> and trimmed to what it holds.</summary>
    public static TopDown For(MapSource map, float metresPerPixel, float margin = 8)
    {
        var td = new TopDown(map.MinX - margin, map.MinZ - margin, map.MaxX + margin, map.MaxZ + margin, metresPerPixel);
        map.Stream(td.Add);
        return td.Trim(margin);
    }

    /// <summary>Cut down to the pixels that hold something, plus <paramref name="margin"/> metres.</summary>
    public TopDown Trim(float margin)
    {
        int x0 = Width, y0 = Height, x1 = -1, y1 = -1;
        var top = Heights[0];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                if (top[y * Width + x] != Empty) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); }
        if (x1 < 0) return Crop(MinX, MaxZ - MetresPerPixel, MinX + MetresPerPixel, MaxZ);
        return Crop(MinX + x0 * MetresPerPixel - margin, MaxZ - (y1 + 1) * MetresPerPixel - margin,
            MinX + (x1 + 1) * MetresPerPixel + margin, MaxZ - y0 * MetresPerPixel + margin);
    }

    /// <summary>Lowest and highest surface held, for the atlas.</summary>
    public (float Min, float Max) HeightRange()
    {
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var layer in Heights)
            foreach (var h in layer)
                if (h != Empty) { lo = MathF.Min(lo, h); hi = MathF.Max(hi, h); }
        return lo > hi ? (0, 0) : (lo, hi);
    }

    /// <summary>
    /// The map's floors: height bands separated where stacked ground (a place with something above or below it) has a
    /// gap of at least <paramref name="gap"/> metres. A map with no stacked ground is one floor. Floors come lowest
    /// first, at most <paramref name="maxFloors"/> (the closest bands are merged).
    /// </summary>
    public IReadOnlyList<(float Min, float Max)> Floors(float gap = 4, int maxFloors = 6)
    {
        var (lo, hi) = HeightRange();
        if (hi <= lo) return [(lo, hi)];
        int bins = (int)MathF.Ceiling(hi - lo) + 1;
        var stacked = new int[bins];
        int covered = 0, stackedPixels = 0;
        for (int i = 0; i < Width * Height; i++)
        {
            if (Heights[0][i] == Empty) continue;
            covered++;
            if (Heights[1][i] == Empty) continue;
            stackedPixels++;
            for (int k = 0; k < Layers && Heights[k][i] != Empty; k++) stacked[(int)(Heights[k][i] - lo)]++;
        }
        // Too little stacking to matter (a stray bridge): one floor.
        if (stackedPixels < Math.Max(200, covered / 50)) return [(lo, hi)];
        int floorCount = Math.Max(20, stacked.Max() / 200);
        var bands = new List<(float Min, float Max)>();
        int start = -1, lastFull = -1;
        for (int b = 0; b < bins; b++)
        {
            if (stacked[b] < floorCount) continue;
            if (start < 0) start = b;
            else if (b - lastFull > gap) { bands.Add((lo + start, lo + lastFull + 1)); start = b; }
            lastFull = b;
        }
        if (start >= 0) bands.Add((lo + start, lo + lastFull + 1));
        if (bands.Count == 0) return [(lo, hi)];
        while (bands.Count > maxFloors)
        {
            int best = 0;
            for (int i = 1; i + 1 < bands.Count; i++)
                if (bands[i + 1].Min - bands[i].Max < bands[best + 1].Min - bands[best].Max) best = i;
            bands[best] = (bands[best].Min, bands[best + 1].Max);
            bands.RemoveAt(best + 1);
        }
        // Stretch the bands over the whole height range, splitting each gap in the middle.
        var result = new List<(float, float)>();
        for (int i = 0; i < bands.Count; i++)
        {
            float min = i == 0 ? lo : (bands[i - 1].Max + bands[i].Min) / 2;
            float max = i == bands.Count - 1 ? hi : (bands[i].Max + bands[i + 1].Min) / 2;
            result.Add((min, max));
        }
        return result;
    }

    /// <summary>The floor a player standing at height <paramref name="y"/> is on (the nearest band).</summary>
    public static int FloorOf(IReadOnlyList<(float Min, float Max)> floors, float y)
    {
        int best = 0;
        float bestDist = float.MaxValue;
        for (int i = 0; i < floors.Count; i++)
        {
            float d = y < floors[i].Min ? floors[i].Min - y : y > floors[i].Max ? y - floors[i].Max : 0;
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    /// <summary>Copies another picture's surfaces into this one (a world picture built map by map).</summary>
    public void Merge(TopDown src)
    {
        for (int y = 0; y < src.Height; y++)
            for (int x = 0; x < src.Width; x++)
            {
                var p = ToPixel(src.MinX + (x + 0.5f) * src.MetresPerPixel, src.MaxZ - (y + 0.5f) * src.MetresPerPixel);
                int px = (int)p.X, py = (int)p.Y;
                if (px < 0 || py < 0 || px >= Width || py >= Height) continue;
                for (int k = 0; k < Layers; k++)
                {
                    float h = src.Heights[k][y * src.Width + x];
                    if (h == Empty) break;
                    Insert(py * Width + px, h);
                }
            }
    }

    public void Add(Vector3 a, Vector3 b, Vector3 c)
    {
        {
            var p0 = ToPixel(a.X, a.Z);
            var p1 = ToPixel(b.X, b.Z);
            var p2 = ToPixel(c.X, c.Z);
            float h0 = a.Y, h1 = b.Y, h2 = c.Y;
            float area = (p1.X - p0.X) * (p2.Y - p0.Y) - (p2.X - p0.X) * (p1.Y - p0.Y);
            if (MathF.Abs(area) < 1e-6f) return; // vertical walls: seen edge-on from above
            int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(p0.X, MathF.Min(p1.X, p2.X))));
            int x1 = Math.Min(Width - 1, (int)MathF.Ceiling(MathF.Max(p0.X, MathF.Max(p1.X, p2.X))));
            int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(p0.Y, MathF.Min(p1.Y, p2.Y))));
            int y1 = Math.Min(Height - 1, (int)MathF.Ceiling(MathF.Max(p0.Y, MathF.Max(p1.Y, p2.Y))));
            float inv = 1f / area;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float w0 = ((p1.X - px) * (p2.Y - py) - (p2.X - px) * (p1.Y - py)) * inv;
                    float w1 = ((p2.X - px) * (p0.Y - py) - (p0.X - px) * (p2.Y - py)) * inv;
                    float w2 = 1 - w0 - w1;
                    if (w0 < -1e-4f || w1 < -1e-4f || w2 < -1e-4f) continue;
                    Insert(y * Width + x, w0 * h0 + w1 * h1 + w2 * h2);
                }
        }
    }

    void Insert(int px, float h)
    {
        var L = Heights;
        for (int k = 0; k < Layers; k++)
        {
            float cur = L[k][px];
            if (cur == Empty) { L[k][px] = h; return; }
            if (MathF.Abs(cur - h) < MergeGap) { if (h > cur) L[k][px] = h; return; }
            if (h > cur)
            {
                for (int j = Layers - 1; j > k; j--) L[j][px] = L[j - 1][px];
                L[k][px] = h;
                return;
            }
        }
    }

    /// <summary>
    /// The surface a viewer standing at <paramref name="ceiling"/> sees from above: the highest layer below it (no
    /// ceiling = layer 0, the plain top-down view). Where every layer is above the ceiling (a slope or stairs rising
    /// away from the player) the lowest one stays, so only roofs and floors above other ground are cut away.
    /// </summary>
    public float SurfaceAt(int px, float ceiling = float.PositiveInfinity)
    {
        float lowest = Empty;
        for (int k = 0; k < Layers; k++)
        {
            float h = Heights[k][px];
            if (h == Empty) break;
            if (h <= ceiling) return h;
            lowest = h;
        }
        return lowest;
    }

    /// <summary>
    /// Draws the map in the launcher's look: dark umber lowlands to pale bone heights, hill shading from the north-west,
    /// ink lines where the ground drops away. RGBA, transparent where there is nothing.
    /// </summary>
    public byte[] Render(float ceiling = float.PositiveInfinity, float? lowest = null, float? highest = null)
    {
        int w = Width, hgt = Height;
        var surf = new float[w * hgt];
        float lo = float.MaxValue, hi = float.MinValue;
        for (int i = 0; i < surf.Length; i++)
        {
            float s = SurfaceAt(i, ceiling);
            surf[i] = s;
            if (s != Empty) { lo = MathF.Min(lo, s); hi = MathF.Max(hi, s); }
        }
        lo = lowest ?? lo;
        hi = highest ?? hi;
        float span = MathF.Max(1, hi - lo);
        var rgba = new byte[w * hgt * 4];
        // Palette stops: low ground to high ground.
        Vector3[] ramp = [new(0.24f, 0.19f, 0.14f), new(0.42f, 0.34f, 0.24f), new(0.64f, 0.55f, 0.40f), new(0.90f, 0.84f, 0.70f)];
        var light = Vector3.Normalize(new Vector3(-1, 1.6f, -1));
        float mpp = MetresPerPixel;
        for (int y = 0; y < hgt; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                float h = surf[i];
                if (h == Empty) continue;
                float Hs(int dx, int dy)
                {
                    int xx = Math.Clamp(x + dx, 0, w - 1), yy = Math.Clamp(y + dy, 0, hgt - 1);
                    float v = surf[yy * w + xx];
                    return v == Empty ? h - 8 : v;
                }
                float hl = Hs(-1, 0), hr = Hs(1, 0), hu = Hs(0, -1), hd = Hs(0, 1);
                // Normal from the height field; y of the image grows southwards (world -z).
                var n = Vector3.Normalize(new Vector3((hl - hr) / (2 * mpp), 1, (hd - hu) / (2 * mpp)));
                float shade = 0.55f + 0.6f * MathF.Max(0, Vector3.Dot(n, light)) - 0.25f * (1 - n.Y);
                float t = Math.Clamp((h - lo) / span, 0, 1) * (ramp.Length - 1);
                int k = Math.Min((int)t, ramp.Length - 2);
                var c = Vector3.Lerp(ramp[k], ramp[k + 1], t - k) * shade;
                // Ink where a neighbour sits well below (a ledge or wall seen from above).
                float drop = h - MathF.Min(MathF.Min(hl, hr), MathF.Min(hu, hd));
                if (drop > 1.5f) c *= MathF.Max(0.25f, 1 - drop / 6f);
                rgba[i * 4] = (byte)(Math.Clamp(c.X, 0, 1) * 255);
                rgba[i * 4 + 1] = (byte)(Math.Clamp(c.Y, 0, 1) * 255);
                rgba[i * 4 + 2] = (byte)(Math.Clamp(c.Z, 0, 1) * 255);
                rgba[i * 4 + 3] = 255;
            }
        return rgba;
    }

    /// <summary>Minimal PNG (RGBA8, zlib) so the generator needs no image library.</summary>
    public static void WritePng(string path, byte[] rgba, int width, int height)
    {
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
            for (int y = 0; y < height; y++)
            {
                z.WriteByte(0);
                z.Write(rgba, y * width * 4, width * 4);
            }
        using var f = File.Create(path);
        f.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8; ihdr[9] = 6;
        Chunk(f, "IHDR", ihdr);
        Chunk(f, "IDAT", raw.ToArray());
        Chunk(f, "IEND", []);
    }

    static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        uint crc = Crc(Crc(0xFFFFFFFF, typeBytes), data) ^ 0xFFFFFFFF;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(len, crc);
        s.Write(len);
    }

    static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    static uint Crc(uint crc, byte[] data)
    {
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }
}
