using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Core.Maps;

/// <summary>One map file's picture in the atlas: where it sits in the world and its files.</summary>
public sealed record AtlasMap(string Id, string Name, IReadOnlyList<string> Areas, string Image, string Heights,
    float MinX, float MaxZ, int Width, int Height, float MetresPerPixel, float MinY, float MaxY)
{
    /// <summary>Height bands with stacked ground (lowest first); one picture each with everything above cut away.</summary>
    public IReadOnlyList<AtlasFloor> Floors { get; init; } = [];

    /// <summary>
    /// How far this map was moved for the atlas (maps in their own frame, laid out beside the world): atlas position =
    /// game position + offset. The bonfires are stored moved; the overlay's minimap.txt keeps game positions.
    /// </summary>
    public float OffsetX { get; init; }
    public float OffsetZ { get; init; }

    /// <summary>The floor a player at height <paramref name="y"/> stands on, or null when the map has one level.</summary>
    public AtlasFloor? FloorAt(float y) =>
        Floors.Count < 2 ? null : Floors[TopDown.FloorOf(Floors.Select(f => (f.MinY, f.MaxY)).ToList(), y)];
}

/// <summary>One floor of a map: its height band and its picture (same size and place as the map's).</summary>
public sealed record AtlasFloor(int Index, float MinY, float MaxY, string Image);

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
    public const int CurrentVersion = 2;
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

    /// <summary>
    /// The in-game overlay's description of one map (plain text for the DLL): "map id minX maxZ metresPerPixel width
    /// height", then "floor index minY maxY png" per floor. Pixel = ((x - minX) / mpp, (maxZ - z) / mpp).
    /// </summary>
    static void WriteMinimapText(string path, AtlasMap m)
    {
        static string F(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        var lines = new List<string> { $"map {m.Id} {F(m.MinX - m.OffsetX)} {F(m.MaxZ - m.OffsetZ)} {F(m.MetresPerPixel)} {m.Width} {m.Height}" };
        lines.AddRange(m.Floors.Select(f => $"floor {f.Index} {F(f.MinY)} {F(f.MaxY)} {f.Image}"));
        File.WriteAllLines(path, lines);
    }

    public sealed record MapEntry(string Id, string Name, IReadOnlyList<string> Areas, float? ClipMaxX, bool Apart = false);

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
                float.TryParse(Get("clip_max_x"), System.Globalization.CultureInfo.InvariantCulture, out var c) ? c : null,
                Get("apart").Equals("yes", StringComparison.OrdinalIgnoreCase)));
        }
        return list;
    }

    /// <summary>
    /// Builds Lordran's atlas from a DSR install's map folder into <paramref name="outDir"/>. Takes a minute or two and
    /// a few hundred MB of memory; <paramref name="progress"/> gets one line per map.
    /// </summary>
    public static MapAtlas BuildDsr(string mapDir, string mapsTsv, string outDir, Action<string>? progress = null,
        float metresPerPixel = 0.5f, float worldMetresPerPixel = 1.5f) =>
        Build(Game.Dsr, "Lordran", mapsTsv, outDir, progress, metresPerPixel, worldMetresPerPixel,
            id => File.Exists(Path.Combine(mapDir, "MapStudio", id + ".msb")),
            id => MapPieces.ReadDsr(mapDir, id),
            id => MSB1.Read(Path.Combine(mapDir, "MapStudio", id + ".msb")).Parts.Objects
                .Where(o => o.ModelName == "o0200" && o.EntityID > 0).Select(o => (o.EntityID, o.Position)));

    /// <summary>
    /// Lothric from an unpacked DS3 map folder (UXM, or Bonfire Collection's data\ds3\map). Bonfires are the o000100
    /// objects, plus Firelink's coiled sword (o400100, 4001950) and the Kiln's (o410100, 4101952); the save's last bonfire
    /// is their entity id + 1000, as in DSR (checked on Michael's saves: 3002955, 4002950).
    /// </summary>
    public static MapAtlas BuildDs3(string mapDir, string mapsTsv, string outDir, Action<string>? progress = null,
        float metresPerPixel = 0.5f, float worldMetresPerPixel = 1.5f) =>
        Build(Game.Ds3, "Lothric", mapsTsv, outDir, progress, metresPerPixel, worldMetresPerPixel,
            id => File.Exists(Path.Combine(mapDir, "mapstudio", id + ".msb.dcx")),
            id => MapPieces.ReadDs3(mapDir, id),
            id => MSB3.Read(Path.Combine(mapDir, "mapstudio", id + ".msb.dcx")).Parts.Objects
                .Where(o => o.ModelName is "o000100" or "o400100" or "o410100" && o.EntityID > 0 && o.Position.Y > -900).Select(o => (o.EntityID, o.Position)));

    /// <summary>
    /// Drangleic from an unpacked DS2 SotFS (Bonfire Collection's data\ds2). Bonfires are the o00_0100 objects; their
    /// MapObjectInstanceParam row (objCtrlType 7) names the bonfire id the save keeps as its last bonfire.
    /// </summary>
    public static MapAtlas BuildDs2(string dataDir, string mapsTsv, string outDir, Action<string>? progress = null,
        float metresPerPixel = 0.5f, float worldMetresPerPixel = 1.5f) =>
        Build(Game.Ds2, "Drangleic", mapsTsv, outDir, progress, metresPerPixel, worldMetresPerPixel,
            id => File.Exists(Path.Combine(dataDir, "map", id, id + ".msb")),
            id => MapPieces.ReadDs2(dataDir, id),
            id => Ds2Bonfires(dataDir, id), bonfireIdOffset: 0);

    /// <summary>DS2 bonfire objects and their bonfire ids (row u32 objCtrlId at +0, u8 objCtrlType at +28 = 7).</summary>
    static IEnumerable<(int Id, Vector3 Position)> Ds2Bonfires(string dataDir, string mapId)
    {
        var rows = new Dictionary<int, int>();
        string param = Path.Combine(dataDir, "param", $"mapobjectinstanceparam_{mapId}.param");
        if (File.Exists(param))
        {
            var d = File.ReadAllBytes(param);
            int n = BitConverter.ToUInt16(d, 0xA);
            for (int i = 0; i < n && 0x40 + 24 * i + 16 <= d.Length; i++)
            {
                int rowId = BitConverter.ToInt32(d, 0x40 + 24 * i);
                long off = BitConverter.ToInt64(d, 0x40 + 24 * i + 8);
                if (off + 29 <= d.Length && d[off + 28] == 7) rows[rowId] = BitConverter.ToInt32(d, (int)off);
            }
        }
        int bb = int.Parse(mapId.Substring(4, 2));
        foreach (var o in MSB2.Read(Path.Combine(dataDir, "map", mapId, mapId + ".msb")).Parts.Objects)
            if (o.ModelName == "o00_0100" && o.MapObjectInstanceParamID > 0)
                yield return (rows.TryGetValue(o.MapObjectInstanceParamID, out var bonfire) ? bonfire : bb * 1000 + o.MapObjectInstanceParamID % 1000, o.Position);
    }

    static MapAtlas Build(Game game, string worldName, string mapsTsv, string outDir, Action<string>? progress,
        float metresPerPixel, float worldMetresPerPixel, Func<string, bool> exists, Func<string, MapSource> read,
        Func<string, IEnumerable<(int Entity, Vector3 Position)>> bonfireObjects, int bonfireIdOffset = 1000)
    {
        Directory.CreateDirectory(outDir);
        // The tilted pictures (Relief.Ensure) are drawn from the heights written below: the old ones go.
        foreach (var old in Directory.EnumerateFiles(outDir, "*.relief*.png")) File.Delete(old);
        var maps = new List<AtlasMap>();
        var bonfires = new List<AtlasBonfire>();
        var sources = new List<(MapEntry Entry, MapSource Source)>();
        foreach (var e in Entries(mapsTsv))
        {
            if (!exists(e.Id)) { progress?.Invoke($"{e.Name}: not in this install, skipped"); continue; }
            var src = read(e.Id);
            sources.Add((e, e.ClipMaxX is float clip ? src.Clip(clip) : src));
        }
        if (sources.Count == 0) throw new InvalidDataException("none of the maps were found in this folder");

        // Maps in their own frame (memories, DLC) would land on top of the world: lay them out in a row east of it.
        var offsets = new Dictionary<string, (float X, float Z)>();
        if (sources.Any(s => !s.Entry.Apart) && sources.Any(s => s.Entry.Apart))
        {
            var main = sources.Where(s => !s.Entry.Apart).Select(s => s.Source).ToList();
            float x = main.Max(s => s.MaxX) + 120, top = main.Max(s => s.MaxZ);
            for (int i = 0; i < sources.Count; i++)
            {
                var (e, src) = sources[i];
                if (!e.Apart) continue;
                var off = (X: x - src.MinX, Z: top - src.MaxZ);
                offsets[e.Id] = off;
                sources[i] = (e, src.Shift(off.X, off.Z));
                x += src.MaxX - src.MinX + 80;
            }
        }

        // The world picture is filled map by map, so only one map's triangles are ever in memory.
        const float pad = 8;
        var world = new TopDown(sources.Min(s => s.Source.MinX) - pad, sources.Min(s => s.Source.MinZ) - pad,
            sources.Max(s => s.Source.MaxX) + pad, sources.Max(s => s.Source.MaxZ) + pad, worldMetresPerPixel);
        foreach (var (e, src) in sources)
        {
            var td = TopDown.For(src, metresPerPixel);
            var (lo, hi) = td.HeightRange();
            if (lo == hi) { progress?.Invoke($"{e.Name}: nothing to draw"); continue; }
            string image = e.Id + ".png", heights = e.Id + ".heights";
            WriteHeights(Path.Combine(outDir, heights), td);
            // Floors: each band drawn with what lies above it cut away (in-game minimap and the Map page's levels).
            var floors = new List<AtlasFloor>();
            var bands = td.Floors();
            for (int f = 0; f < bands.Count; f++)
            {
                string floorImage = $"{e.Id}.floor{f}.png";
                var (fmin, fmax) = bands[f];
                TopDown.WritePng(Path.Combine(outDir, floorImage), td.Render(ceiling: fmax + 2, lowest: fmin - 15, highest: fmax + 4), td.Width, td.Height);
                floors.Add(new AtlasFloor(f, fmin, fmax, floorImage));
            }
            var (ox, oz) = offsets.GetValueOrDefault(e.Id);
            var entry = new AtlasMap(e.Id, e.Name, e.Areas, image, heights, td.MinX, td.MaxZ, td.Width, td.Height, metresPerPixel, lo, hi)
                { Floors = floors, OffsetX = ox, OffsetZ = oz };
            maps.Add(entry);
            WriteMinimapText(Path.Combine(outDir, e.Id + ".minimap.txt"), entry);
            world.Merge(td);

            // Bonfires (not the disabled Dummy copies); DSR/DS3 saves keep their entity id + 1000, DS2 its bonfire id.
            foreach (var (entity, pos) in bonfireObjects(e.Id))
                if (e.ClipMaxX is not float cx || pos.X <= cx)
                    bonfires.Add(new AtlasBonfire(entity + bonfireIdOffset, e.Id, pos.X + ox, pos.Y, pos.Z + oz));
            progress?.Invoke($"{e.Name}: {td.Width}x{td.Height}");
        }
        world = world.Trim(pad);
        var (wlo, whi) = world.HeightRange();
        TopDown.WritePng(Path.Combine(outDir, "world.png"), world.Render(), world.Width, world.Height);
        // Each map's own picture again on the world's height colours, so neighbouring maps match where they meet.
        foreach (var m in maps)
        {
            var td = ReadHeights(outDir, m);
            TopDown.WritePng(Path.Combine(outDir, m.Image), td.Render(lowest: wlo, highest: whi), td.Width, td.Height);
        }
        var worldEntry = new AtlasMap("world", worldName, [], "world.png", "", world.MinX, world.MaxZ, world.Width, world.Height, worldMetresPerPixel, wlo, whi);
        var atlas = new MapAtlas(CurrentVersion, game, worldEntry, maps, bonfires);
        File.WriteAllText(Path.Combine(outDir, FileName), JsonSerializer.Serialize(atlas, Json));
        return atlas;
    }
}
