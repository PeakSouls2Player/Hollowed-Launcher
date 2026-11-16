using System.Collections.Concurrent;
using System.Numerics;

namespace DSCollection.Core.Maps;

/// <summary>
/// The tilted map: a <see cref="TopDown"/>'s height layers drawn as a relief seen from the south, the view leaned back
/// <see cref="TiltDegrees"/> from straight down. High ground stands up the picture, its south faces show as walls, tall
/// things cast a shadow, and where the ground ends it falls away into the dark. One projection for every picture of a
/// world (<see cref="Up"/>), so the maps keep their places beside and above each other.
/// </summary>
public static class Relief
{
    /// <summary>How far the view leans back from straight down.</summary>
    public const float TiltDegrees = 15f;
    /// <summary>Heights are drawn taller than true, so stairs and ledges still read at this small a tilt.</summary>
    public const float HeightScale = 1.5f;
    /// <summary>The fall-away under ground that ends (metres).</summary>
    public const float Skirt = 10f;
    /// <summary>The tallest wall drawn whole (metres); a longer drop fades out below this.</summary>
    public const float MaxWall = 16f;
    /// <summary>Part of the pictures' file names: raise it when the drawing changes, so old pictures are drawn again.</summary>
    public const int Version = 1;

    /// <summary>Metres up the view per metre north.</summary>
    public static readonly float North = MathF.Cos(TiltDegrees * MathF.PI / 180);
    /// <summary>Metres up the view per metre of height.</summary>
    public static readonly float Rise = MathF.Sin(TiltDegrees * MathF.PI / 180) * HeightScale;

    /// <summary>How far up the view a world point lies (metres; x is unchanged by the tilt).</summary>
    public static float Up(float y, float z) => z * North + y * Rise;

    /// <summary>The north (z) of a point seen at <paramref name="up"/> when it is at height <paramref name="y"/>.</summary>
    public static float NorthOf(float up, float y) => (up - y * Rise) / North;

    /// <summary>The tilted picture's file for a flat one ("m10_01_00_00.png" gives "m10_01_00_00.relief1.png").</summary>
    public static string FileFor(string image) => Path.ChangeExtension(image, null) + $".relief{Version}.png";

    /// <summary>
    /// Rows of the tilted picture of a map whose flat picture is <paramref name="height"/> rows and whose ground lies
    /// between <paramref name="minY"/> and <paramref name="maxY"/>: row 0 is the map's north edge at its highest.
    /// </summary>
    public static int Rows(int height, float metresPerPixel, float minY, float maxY) =>
        (int)MathF.Ceiling(height * North + (maxY - minY + Skirt) * Rise / metresPerPixel) + 2;

    public static int Rows(AtlasMap m) => Rows(m.Height, m.MetresPerPixel, m.MinY, m.MaxY);

    /// <summary>The picture row of a surface at flat row <paramref name="py"/> and height <paramref name="h"/>.</summary>
    public static float Row(float py, float h, float maxY, float metresPerPixel) => py * North - (h - maxY) * Rise / metresPerPixel;

    static readonly Vector3[] Ramp = [new(0.24f, 0.19f, 0.14f), new(0.42f, 0.34f, 0.24f), new(0.64f, 0.55f, 0.40f), new(0.90f, 0.84f, 0.70f)];
    static readonly Vector3 Light = Vector3.Normalize(new Vector3(-1, 1.6f, -1));

    static Vector3 Tint(float t)
    {
        t = Math.Clamp(t, 0, 1) * (Ramp.Length - 1);
        int k = Math.Min((int)t, Ramp.Length - 2);
        return Vector3.Lerp(Ramp[k], Ramp[k + 1], t - k);
    }

    /// <summary>
    /// Draws the relief: RGBA, <see cref="TopDown.Width"/> wide and <see cref="Rows(int, float, float, float)"/> high,
    /// transparent where there is nothing. <paramref name="minY"/> / <paramref name="maxY"/> are the map's height range
    /// (they place the picture); <paramref name="lowest"/> / <paramref name="highest"/> the heights of the palette's ends
    /// (the world's, so neighbouring maps match). With a <paramref name="ceiling"/> everything above it is cut away,
    /// except ground that has nothing below it (as <see cref="TopDown.SurfaceAt"/>).
    /// </summary>
    public static byte[] Render(TopDown td, float minY, float maxY, float lowest, float highest, float ceiling = float.PositiveInfinity)
    {
        int w = td.Width, h = td.Height, rows = Rows(h, td.MetresPerPixel, minY, maxY);
        float mpp = td.MetresPerPixel, span = MathF.Max(1, highest - lowest);
        var L = td.Heights;
        var colour = new Vector4[w * rows];
        var depth = new float[w * rows];
        Array.Fill(depth, float.NegativeInfinity);
        int reach = Math.Max(4, (int)(20 / mpp)); // shadows fall up to 20 m (along each axis)

        // The first layer drawn at a pixel: the highest under the ceiling, or the lowest of all when none is.
        int First(int i)
        {
            int last = -1;
            for (int k = 0; k < TopDown.Layers; k++)
            {
                float v = L[k][i];
                if (v == TopDown.Empty) break;
                if (v <= ceiling) return k;
                last = k;
            }
            return last;
        }

        // The neighbour's surface that carries this one on, else the highest below it, else a drop.
        float Near(int x, int y, float at)
        {
            if (x < 0 || y < 0 || x >= w || y >= h) return at - 8;
            int i = y * w + x;
            float below = TopDown.Empty;
            for (int k = Math.Max(0, First(i)); k < TopDown.Layers; k++)
            {
                float v = L[k][i];
                if (v == TopDown.Empty) break;
                if (MathF.Abs(v - at) < 2.5f) return v;
                if (v < at && below == TopDown.Empty) below = v;
            }
            return below == TopDown.Empty ? at - 8 : below;
        }

        void Put(int x, int row, Vector3 c, float alpha, float d)
        {
            if (row < 0 || row >= rows) return;
            int o = row * w + x;
            if (d <= depth[o]) return;
            if (alpha >= 1) { colour[o] = new Vector4(c, 1); depth[o] = d; return; }
            // The fading fall-away: over whatever is behind it, never hiding it.
            var old = colour[o];
            float a = alpha + old.W * (1 - alpha);
            if (a <= 0) return;
            var rgb = (c * alpha + new Vector3(old.X, old.Y, old.Z) * old.W * (1 - alpha)) / a;
            colour[o] = new Vector4(rgb, a);
        }

        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                int first = First(i);
                if (first < 0) continue;
                for (int k = first; k < TopDown.Layers; k++)
                {
                    float s = L[k][i];
                    if (s == TopDown.Empty) break;
                    float hl = Near(x - 1, y, s), hr = Near(x + 1, y, s), hu = Near(x, y - 1, s), hd = Near(x, y + 1, s);
                    var n = Vector3.Normalize(new Vector3((hl - hr) / (2 * mpp), 1, (hd - hu) / (2 * mpp)));
                    float shade = 0.55f + 0.6f * MathF.Max(0, Vector3.Dot(n, Light)) - 0.25f * (1 - n.Y);
                    var tint = Tint((s - lowest) / span);
                    var c = tint * shade;
                    float drop = s - MathF.Min(MathF.Min(hl, hr), MathF.Min(hu, hd));
                    if (drop > 1.5f) c *= MathF.Max(0.25f, 1 - drop / 6f);
                    if (k > first) c *= 0.72f; // under a roof
                    else
                    {
                        // In the shadow of something tall to the north-west (where the light comes from).
                        for (int st = 1; st <= reach; st++)
                        {
                            int sx = x - st, sy = y - st;
                            if (sx < 0 || sy < 0) break;
                            int si = sy * w + sx, sk = First(si);
                            if (sk < 0 || L[sk][si] <= s + st * mpp * 1.1f + 1) continue;
                            float far = (float)st / reach;
                            c *= 0.62f + 0.38f * far * far;
                            break;
                        }
                    }
                    float row = Row(y, s, maxY, mpp);
                    Put(x, (int)row, c, 1, s * North + y * mpp * Rise);

                    // The south face: down to the ground in front, or falling away where the ground ends. A slab with
                    // room under it (a bridge, a roof over a floor) only shows its rim.
                    bool solid = k == TopDown.Layers - 1 || L[k + 1][i] == TopDown.Empty;
                    float front = TopDown.Empty;
                    if (y + 1 < h)
                    {
                        int fi = i + w;
                        for (int fk = Math.Max(0, First(fi)); fk < TopDown.Layers; fk++)
                        {
                            float v = L[fk][fi];
                            if (v == TopDown.Empty) break;
                            if (v <= s + 0.01f) { front = v; break; }
                        }
                    }
                    // A cliff taller than MaxWall fades out like an edge, or one drop would hang a curtain down the map.
                    bool edge = front == TopDown.Empty || s - front > MaxWall;
                    float foot = edge ? s - (front == TopDown.Empty ? Skirt : MaxWall) : front;
                    if (!solid) foot = MathF.Max(foot, s - 3);
                    if (s - foot <= 0.6f) continue;
                    float r0 = row, r1 = Row(y + 1, foot, maxY, mpp);
                    for (int r = (int)r0 + 1; r <= (int)r1; r++)
                    {
                        float f = Math.Clamp((r - r0) / MathF.Max(1e-3f, r1 - r0), 0, 1);
                        float below = (s - foot) * f; // metres under the top of the wall
                        bool fades = edge || !solid;
                        var wall = tint * 0.5f * (fades ? 1 - 0.5f * f : 1 - 0.6f * MathF.Min(1, below / 20));
                        float alpha = fades ? MathF.Pow(1 - f, 1.5f) : 1;
                        Put(x, r, wall, alpha >= 0.999f ? 1 : alpha, (s - below) * North + (y + 1) * mpp * Rise - 0.01f);
                    }
                }
            }

        var rgba = new byte[w * rows * 4];
        for (int o = 0; o < colour.Length; o++)
        {
            var c = colour[o];
            if (c.W <= 0) continue;
            rgba[o * 4] = (byte)(Math.Clamp(c.X, 0, 1) * 255);
            rgba[o * 4 + 1] = (byte)(Math.Clamp(c.Y, 0, 1) * 255);
            rgba[o * 4 + 2] = (byte)(Math.Clamp(c.Z, 0, 1) * 255);
            rgba[o * 4 + 3] = (byte)(Math.Clamp(c.W, 0, 1) * 255);
        }
        return rgba;
    }

    /// <summary>
    /// The ground shown at a point of the tilted picture (column <paramref name="px"/>, row <paramref name="row"/>): its
    /// flat row and height, or null when the column is empty. Of the surfaces drawn within half a pixel of the row the one
    /// nearest the viewer wins; off the ground (on a wall, in the fall-away) the surface drawn nearest the row does.
    /// </summary>
    public static (int Py, float Height)? Locate(TopDown td, float maxY, int px, float row, float ceiling = float.PositiveInfinity)
    {
        if (px < 0 || px >= td.Width) return null;
        (int Py, float Height)? best = null;
        float bestOff = float.MaxValue, bestDepth = float.NegativeInfinity;
        for (int y = 0; y < td.Height; y++)
        {
            int i = y * td.Width + px;
            bool any = false;
            float lowest = TopDown.Empty;
            for (int k = 0; k < TopDown.Layers; k++)
            {
                float s = td.Heights[k][i];
                if (s == TopDown.Empty) break;
                lowest = s;
                if (s > ceiling) continue;
                any = true;
                Consider(y, s);
            }
            if (!any && lowest != TopDown.Empty) Consider(y, lowest);
        }
        return best;

        void Consider(int y, float s)
        {
            float off = MathF.Max(0, MathF.Abs(Row(y, s, maxY, td.MetresPerPixel) - row) - 0.5f);
            float d = s * North + y * td.MetresPerPixel * Rise;
            if (off < bestOff || (off == bestOff && d > bestDepth)) { bestOff = off; bestDepth = d; best = (y, s); }
        }
    }

    static readonly ConcurrentDictionary<string, object> Locks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Makes sure the tilted picture of a map (<paramref name="floor"/> -1: all of it; else that floor, the storeys
    /// above cut away) is in the atlas folder, drawing it from the map's stored heights when it is not. Returns its file
    /// name, or null when it could not be drawn. Safe to call from several threads.
    /// </summary>
    public static string? Ensure(string dir, MapAtlas atlas, AtlasMap map, int floor = -1)
    {
        bool world = map.Id == atlas.World.Id;
        string file = FileFor(!world && floor >= 0 && floor < map.Floors.Count ? map.Floors[floor].Image : map.Image);
        string path = Path.Combine(dir, file);
        if (File.Exists(path)) return file;
        lock (Locks.GetOrAdd(path, _ => new object()))
        {
            if (File.Exists(path)) return file;
            try
            {
                TopDown td;
                float lo = atlas.World.MinY, hi = atlas.World.MaxY, ceiling = float.PositiveInfinity;
                if (world)
                {
                    // The whole world at its own (coarser) scale, filled map by map like the flat world picture.
                    td = new TopDown(map.MinX, map.MaxZ - map.Height * map.MetresPerPixel, map.MinX + map.Width * map.MetresPerPixel, map.MaxZ, map.MetresPerPixel);
                    foreach (var m in atlas.Maps) td.Merge(MapAtlas.ReadHeights(dir, m));
                }
                else
                {
                    td = MapAtlas.ReadHeights(dir, map);
                    if (floor >= 0 && floor < map.Floors.Count)
                    {
                        // The flat floor pictures' cut and colours (MapAtlas.Build).
                        var f = map.Floors[floor];
                        ceiling = f.MaxY + 2;
                        lo = f.MinY - 15;
                        hi = f.MaxY + 4;
                    }
                }
                if (td.Width != map.Width || td.Height != map.Height) return null;
                var rgba = Render(td, map.MinY, map.MaxY, lo, hi, ceiling);
                string tmp = path + "." + Environment.CurrentManagedThreadId + ".tmp";
                TopDown.WritePng(tmp, rgba, td.Width, Rows(map));
                File.Move(tmp, path, overwrite: true);
                return file;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
        }
    }
}
