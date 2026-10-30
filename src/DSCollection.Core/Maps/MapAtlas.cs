using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Core.Maps;

/// <summary>One map file's picture in the atlas: where it sits in the world and its files.</summary>
public sealed record AtlasMap(string Id, string Name, IReadOnlyList<string> Areas, string Image, string Heights,
    float MinX, float MaxZ, int Width, int Height, float MetresPerPixel, float MinY, float MaxY);

/// <summary>A bonfire's place: the id the save uses for "last rested at" (DSR: object entity + 1000).</summary>
public sealed record AtlasBonfire(int Id, string Map, float X, float Y, float Z);

/// <summary>
/// A world's top-down maps, built on the player's PC from their own install (nothing from the games ships with the
/// launcher). atlas.json lists a whole-world picture for zoomed-out views, one sharper picture per map file, height
/// layers for the minimap's ceiling cut, and the bonfires.
/// </summary>
public sealed record MapAtlas(int Version, Game Game, AtlasMap World, IReadOnlyList<AtlasMap> Maps, IReadOnlyList<AtlasBonfire> Bonfires)
{
    /// <summary>Raised when the drawing changes, so old caches are rebuilt.</summary>
    public const int CurrentVersion = 1;
    public const string FileName = "atlas.json";

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static MapAtlas? Load(string dir)
    {
        string path = Path.Combine(dir, FileName);
        if (!File.Exists(path)) return null;
        try
        {
            var atlas = JsonSerializer.Deserialize<MapAtlas>(File.ReadAllText(path), Json);
            return atlas?.Version == CurrentVersion ? atlas : null;
        }
        catch (JsonException) { return null; }
    }

    public AtlasBonfire? Bonfire(int id) => Bonfires.FirstOrDefault(b => b.Id == id);

    /// <summary>The map whose picture covers (x, z) at a ground height nearest y.</summary>
    public AtlasMap? MapAt(float x, float y, float z) =>
        Maps.Where(m => x >= m.MinX && x <= m.MinX + m.Width * m.MetresPerPixel && z <= m.MaxZ && z >= m.MaxZ - m.Height * m.MetresPerPixel)
            .OrderBy(m => y < m.MinY ? m.MinY - y : y > m.MaxY ? y - m.MaxY : 0).FirstOrDefault();

    /// <summary>Reads the stored height layers of one map (see <see cref="TopDown"/>).</summary>
    public static TopDown ReadHeights(string dir, AtlasMap map)
    {
        var td = new TopDown(map.MinX, map.MaxZ - map.Height * map.MetresPerPixel, map.MinX + map.Width * map.MetresPerPixel, map.MaxZ, map.MetresPerPixel);
        using var z = new ZLibStream(File.OpenRead(Path.Combine(dir, map.Heights)), CompressionMode.Decompress);
        using var br = new BinaryReader(z);
        foreach (var layer in td.Heights)
            for (int i = 0; i < layer.Length; i++)
            {
                short dm = br.ReadInt16();
                layer[i] = dm == short.MinValue ? TopDown.Empty : dm / 10f;
            }
        return td;
    }

    static void WriteHeights(string path, TopDown td)
    {
        using var z = new ZLibStream(File.Create(path), CompressionLevel.Optimal);
        using var bw = new BinaryWriter(z);
        foreach (var layer in td.Heights)
            foreach (var h in layer)
                bw.Write(h == TopDown.Empty ? short.MinValue : (short)Math.Clamp(MathF.Round(h * 10), short.MinValue + 1, short.MaxValue));
    }

    public sealed record MapEntry(string Id, string Name, IReadOnlyList<string> Areas, float? ClipMaxX);

    /// <summary>data/map/&lt;game&gt;-maps.tsv.</summary>
    public static IReadOnlyList<MapEntry> Entries(string tsvPath)
    {
        var list = new List<MapEntry>();
        string[]? header = null;
        foreach (var line in File.ReadLines(tsvPath))
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var f = line.Split('\t');
            if (header == null) { header = f; continue; }
            string Get(string n) => Array.IndexOf(header, n) is int i and >= 0 && i < f.Length ? f[i] : "";
            list.Add(new MapEntry(Get("map"), Get("name"), Get("areas").Split(';', StringSplitOptions.RemoveEmptyEntries),
                float.TryParse(Get("clip_max_x"), System.Globalization.CultureInfo.InvariantCulture, out var c) ? c : null));
        }
        return list;
    }

    /// <summary>
    /// Builds Lordran's atlas from a DSR install's map folder into <paramref name="outDir"/>. Takes a minute or two and
    /// a few hundred MB of memory; <paramref name="progress"/> gets one line per map.
    /// </summary>
    public static MapAtlas BuildDsr(string mapDir, string mapsTsv, string outDir, Action<string>? progress = null,
        float metresPerPixel = 0.5f, float worldMetresPerPixel = 1.5f)
    {
        Directory.CreateDirectory(outDir);
        var maps = new List<AtlasMap>();
        var geometry = new List<MapGeometry>();
        var bonfires = new List<AtlasBonfire>();
        foreach (var e in Entries(mapsTsv))
        {
            if (!File.Exists(Path.Combine(mapDir, "MapStudio", e.Id + ".msb"))) { progress?.Invoke($"{e.Name}: not in this install, skipped"); continue; }
            var g = MapPieces.ReadDsr(mapDir, e.Id);
            if (e.ClipMaxX is float clip) g = g.Clip(maxX: clip);
            if (g.TriangleCount == 0) continue;
            geometry.Add(g);
            var td = TopDown.For([g], metresPerPixel);
            var (lo, hi) = g.Bounds();
            string image = e.Id + ".png", heights = e.Id + ".heights";
            TopDown.WritePng(Path.Combine(outDir, image), td.Render(), td.Width, td.Height);
            WriteHeights(Path.Combine(outDir, heights), td);
            maps.Add(new AtlasMap(e.Id, e.Name, e.Areas, image, heights, td.MinX, td.MaxZ, td.Width, td.Height, metresPerPixel, lo.Y, hi.Y));

            // Bonfires: o0200 objects (not the disabled Dummy copies); the save's "last bonfire" is their entity id + 1000.
            var msb = MSB1.Read(Path.Combine(mapDir, "MapStudio", e.Id + ".msb"));
            foreach (var o in msb.Parts.Objects.Where(o => o.ModelName == "o0200" && o.EntityID > 0))
                if (e.ClipMaxX is not float cx || o.Position.X <= cx)
                    bonfires.Add(new AtlasBonfire(o.EntityID + 1000, e.Id, o.Position.X, o.Position.Y, o.Position.Z));
            progress?.Invoke($"{e.Name}: {g.TriangleCount:N0} triangles, {td.Width}x{td.Height}");
        }
        var world = TopDown.For(geometry, worldMetresPerPixel);
        TopDown.WritePng(Path.Combine(outDir, "world.png"), world.Render(), world.Width, world.Height);
        var worldEntry = new AtlasMap("world", "Lordran", [], "world.png", "", world.MinX, world.MaxZ, world.Width, world.Height, worldMetresPerPixel,
            geometry.Min(g => g.Bounds().Min.Y), geometry.Max(g => g.Bounds().Max.Y));
        var atlas = new MapAtlas(CurrentVersion, Game.Dsr, worldEntry, maps, bonfires);
        File.WriteAllText(Path.Combine(outDir, FileName), JsonSerializer.Serialize(atlas, Json));
        return atlas;
    }
}
