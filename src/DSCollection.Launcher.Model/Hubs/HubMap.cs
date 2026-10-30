using System.Numerics;
using DSCollection.Launcher.Model.Models;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Hubs;

/// <summary>One placed model of a hub: the part and where it stands, both already in Godot's space.</summary>
public sealed record HubPiece(PartModel Model, Matrix4x4 Transform);

/// <summary>
/// A game's hub (Firelink Shrine, Majula) around its bonfire, read from the game's own map files: the map pieces and
/// objects within a radius, in Godot's space with the bonfire at the origin. No Godot types.
/// </summary>
public sealed class HubMap
{
    public required string Name { get; init; }
    public required IReadOnlyList<HubPiece> Pieces { get; init; }
    /// <summary>The bonfire object's own turn about Y (radians, Godot space), so a scene can face it.</summary>
    public float BonfireYaw { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>Which map, which bonfire and how far around it to draw.</summary>
/// <param name="DisplayGroup">
/// The draw-group bit the game turns on while the player stands at this bonfire (the DispGroups bit of the collision
/// under it). Only parts drawn in that group are loaded, as the game would show them; -1 = any group the bonfire is in.
/// </param>
public sealed record HubSpec(string Title, string MapId, string BonfirePart, float Radius, int DisplayGroup = -1);

public static class HubMaps
{
    /// <summary>DS3's Firelink Shrine: m40_00_00_00, the shrine's own bonfire (entity 4001950).</summary>
    public static readonly HubSpec Ds3Firelink = new("Firelink Shrine", "m40_00_00_00", "o400100_1000", 42f, DisplayGroup: 26);  // h002600, the shrine hall

    /// <summary>
    /// Reads a DS3 hub from an unpacked data folder (map\, obj\). Map pieces and objects whose placement lies within
    /// <see cref="HubSpec.Radius"/> of the bonfire are kept (with some slack for large pieces whose origin is
    /// further off); everything is moved so the bonfire stands at the origin.
    /// </summary>
    public static HubMap? LoadDs3(IEnumerable<string> dataDirs, HubSpec spec, CancellationToken cancel = default)
    {
        var dirs = dataDirs.ToList();
        // A file is taken from the first folder that has it (a mod build first, the full unpack after).
        string? Find(params string[] relative)
        {
            foreach (var d in dirs)
            {
                string f = Path.Combine([d, .. relative]);
                if (File.Exists(f)) return f;
            }
            return null;
        }
        string? msbPath = Find("map", "mapstudio", $"{spec.MapId}.msb.dcx");
        if (msbPath == null) return null;
        var msb = MSB3.Read(msbPath);
        var bonfire = msb.Parts.GetEntries().FirstOrDefault(p => p.Name == spec.BonfirePart);
        if (bonfire == null) return null;
        var notes = new List<string>();
        string area = spec.MapId[..3];  // m40
        using var textures = new TextureArchive(dirs.Select(d => Path.Combine(d, "map", area)).Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, $"{area}_*.tpfbhd")).GroupBy(Path.GetFileName).Select(g => g.First()));

        // Everything is placed relative to the bonfire, then mirrored into Godot's space.
        var origin = Matrix4x4.CreateTranslation(-bonfire.Position);
        var models = new Dictionary<string, PartModel?>(StringComparer.OrdinalIgnoreCase);
        var pieces = new List<HubPiece>();
        // Only what is drawn together with the bonfire: m40 also holds the Untended Graves copy of the shrine in the same
        // place, shown in other draw groups.
        bool SameScene(MSB3.Part p) => spec.DisplayGroup >= 0
            ? spec.DisplayGroup / 32 < p.DrawGroups.Length && (p.DrawGroups[spec.DisplayGroup / 32] & (1u << spec.DisplayGroup % 32)) != 0
            : p.DrawGroups.Zip(bonfire.DrawGroups).Any(g => (g.First & g.Second) != 0);

        PartModel? Model(string file, Func<PartModel> read)
        {
            if (models.TryGetValue(file, out var m)) return m;
            try { m = read(); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or IndexOutOfRangeException)
            {
                notes.Add($"{Path.GetFileName(file)}: {ex.Message}");
                m = null;
            }
            return models[file] = m;
        }

        IEnumerable<MSB3.Part> parts = msb.Parts.MapPieces.Cast<MSB3.Part>().Concat(msb.Parts.Objects);
        foreach (var part in parts)
        {
            cancel.ThrowIfCancellationRequested();
            if (!SameScene(part)) continue;
            bool isObject = part is MSB3.Part.Object;
            // Objects are small and stand at their position. Map pieces are often modelled far from their own origin
            // (a floor placed at the map's corner), so they are judged by their FLVER bounds placed in the map.
            if (isObject && Vector3.Distance(part.Position, bonfire.Position) > spec.Radius + 10) continue;
            if (!isObject && part.ModelName.StartsWith("m9", StringComparison.OrdinalIgnoreCase)) continue;  // sky and far LOD
            string? file = isObject
                ? Find("obj", $"{part.ModelName}.objbnd.dcx")
                : Find("map", spec.MapId, $"{spec.MapId}_{part.ModelName[1..]}.mapbnd.dcx");
            if (file == null) continue;
            if (!isObject && !BoundsNear(file, Placement(part), bonfire.Position, spec.Radius)) continue;
            var model = Model(file, () => isObject
                ? PartModel.ReadPartsbnd(file)
                : ReadMapPiece(file, textures));
            if (model == null || model.Meshes.Count == 0) continue;
            var world = Placement(part) * origin;
            if (!Near(model, world, spec.Radius)) continue;
            var placed = new HubPiece(model, Mirror(world));
            // The same model in the same place twice (a scene's two states sharing a draw group) is drawn once.
            if (pieces.Any(p => p.Model == model && p.Transform == placed.Transform)) continue;
            pieces.Add(placed);
        }
        pieces = FixNormals(pieces);
        return new HubMap
        {
            Name = spec.Title,
            Pieces = pieces,
            BonfireYaw = -bonfire.Rotation.Y * MathF.PI / 180f,
            Notes = notes,
        };
    }

    /// <summary>
    /// Some map meshes (DS3's MultiBlend floors among them) come out with vertex normals facing away from their
    /// triangles, so a floor lit from above renders black. Each mesh is compared with the convention most of the map
    /// follows (vertex normals against triangle winding, weighted by area) and the odd ones get their normals turned.
    /// </summary>
    static List<HubPiece> FixNormals(List<HubPiece> pieces)
    {
        static double Agreement(PartMesh m)
        {
            double sum = 0;
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                Vector3 P(int i) => new(m.Positions[i * 3], m.Positions[i * 3 + 1], m.Positions[i * 3 + 2]);
                Vector3 N(int i) => new(m.Normals[i * 3], m.Normals[i * 3 + 1], m.Normals[i * 3 + 2]);
                int a = m.Indices[t], b = m.Indices[t + 1], c = m.Indices[t + 2];
                var face = Vector3.Cross(P(b) - P(a), P(c) - P(a));
                sum += Vector3.Dot(face, N(a) + N(b) + N(c));
            }
            return sum;
        }
        var models = pieces.Select(p => p.Model).Distinct().ToList();
        var agreement = models.SelectMany(m => m.Meshes).Where(m => m.Normals.Length == m.Positions.Length).ToDictionary(m => m, Agreement);
        double total = agreement.Values.Sum();
        if (total == 0) return pieces;
        var fixedModels = new Dictionary<PartModel, PartModel>();
        foreach (var model in models)
        {
            if (!model.Meshes.Any(m => agreement.TryGetValue(m, out var a) && Math.Sign(a) == -Math.Sign(total))) continue;
            fixedModels[model] = new PartModel
            {
                Name = model.Name, Materials = model.Materials, Textures = model.Textures,
                NodeNames = model.NodeNames, NodeParents = model.NodeParents,
                Meshes = model.Meshes.Select(m => agreement.TryGetValue(m, out var a) && Math.Sign(a) == -Math.Sign(total)
                    ? m with { Normals = m.Normals.Select(v => -v).ToArray() } : m).ToList(),
            };
        }
        return pieces.Select(p => fixedModels.TryGetValue(p.Model, out var f) ? p with { Model = f } : p).ToList();
    }

    static readonly Dictionary<string, (Vector3 Min, Vector3 Max)?> BoundsCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a map piece's bounding box, placed, comes within <paramref name="radius"/> of <paramref name="centre"/>.</summary>
    static bool BoundsNear(string file, Matrix4x4 placement, Vector3 centre, float radius)
    {
        if (FlverBounds(file) is not var (min, max)) return false;
        var size = max - min;
        if (!float.IsFinite(size.X + size.Y + size.Z) || size.X > 1500 || size.Y > 1500 || size.Z > 1500) return false;
        var lo = new Vector3(float.MaxValue);
        var hi = new Vector3(float.MinValue);
        for (int i = 0; i < 8; i++)
        {
            var corner = Vector3.Transform(new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z), placement);
            lo = Vector3.Min(lo, corner);
            hi = Vector3.Max(hi, corner);
        }
        return Vector3.Distance(Vector3.Clamp(centre, lo, hi), centre) < radius;
    }

    /// <summary>
    /// The bounding box in a FLVER's header (at 0x28 and 0x34, little-endian floats), without reading the meshes.
    /// Kept per file, also on disk (%LocalAppData%\DSCollection\hubs\bounds.tsv), so a hub opens quickly after the first time.
    /// </summary>
    static (Vector3 Min, Vector3 Max)? FlverBounds(string file)
    {
        lock (BoundsCache)
        {
            if (BoundsCache.Count == 0) LoadBoundsCache();
            var info = new FileInfo(file);
            string key = $"{file}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            if (BoundsCache.TryGetValue(key, out var known)) return known;
            (Vector3, Vector3)? bounds = null;
            try
            {
                var flver = PartModel.FlverOf(PartModel.ReadBinder(file))?.Bytes;
                if (flver is { Length: > 0x40 } && flver[0] == 'F' && flver[1] == 'L')
                    bounds = (new Vector3(BitConverter.ToSingle(flver, 0x28), BitConverter.ToSingle(flver, 0x2C), BitConverter.ToSingle(flver, 0x30)),
                        new Vector3(BitConverter.ToSingle(flver, 0x34), BitConverter.ToSingle(flver, 0x38), BitConverter.ToSingle(flver, 0x3C)));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { }
            BoundsCache[key] = bounds;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(BoundsCachePath)!);
                File.AppendAllText(BoundsCachePath, bounds is var (a, b)
                    ? FormattableString.Invariant($"{key}\t{a.X}\t{a.Y}\t{a.Z}\t{b.X}\t{b.Y}\t{b.Z}\n")
                    : $"{key}\tnone\n");
            }
            catch (IOException) { }
            return bounds;
        }
    }

    static string BoundsCachePath => Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "DSCollection", "hubs", "bounds.tsv");

    static void LoadBoundsCache()
    {
        if (!File.Exists(BoundsCachePath)) return;
        foreach (var line in File.ReadLines(BoundsCachePath))
        {
            var f = line.Split('\t');
            if (f.Length == 2) BoundsCache[f[0]] = null;
            else if (f.Length == 7 && f.Skip(1).All(x => float.TryParse(x, System.Globalization.CultureInfo.InvariantCulture, out _)))
            {
                var v = f.Skip(1).Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                BoundsCache[f[0]] = (new Vector3(v[0], v[1], v[2]), new Vector3(v[3], v[4], v[5]));
            }
        }
    }

    /// <summary>A map piece: the mapbnd's FLVER with its textures from the area's texture archives.</summary>
    static PartModel ReadMapPiece(string file, TextureArchive textures)
    {
        var bnd = PartModel.ReadBinder(file);
        var flverFile = PartModel.FlverOf(bnd) ?? throw new InvalidDataException("no .flver");
        var flver = FLVER2.Read(flverFile.Bytes);
        var wanted = flver.Materials.SelectMany(m => m.Textures)
            .Select(t => Path.GetFileNameWithoutExtension((t.Path ?? "").Replace('\\', '/')).ToLowerInvariant())
            .Where(n => n.Length > 0);
        return PartModel.FromFlver(Path.GetFileName(file).Split('.')[0], flver, textures.Get(wanted));
    }

    /// <summary>
    /// An MSB placement as a matrix in FromSoftware's space (row vectors): scale, then X, Z and Y turns (the order the
    /// map editors use), then the position.
    /// </summary>
    static Matrix4x4 Placement(MSB3.Part part)
    {
        const float rad = MathF.PI / 180f;
        var r = part.Rotation * rad;
        return Matrix4x4.CreateScale(part.Scale) * Matrix4x4.CreateRotationX(r.X) * Matrix4x4.CreateRotationZ(r.Z)
               * Matrix4x4.CreateRotationY(r.Y) * Matrix4x4.CreateTranslation(part.Position);
    }

    static readonly Matrix4x4 FlipX = Matrix4x4.CreateScale(-1, 1, 1);

    /// <summary>The same placement in Godot's space, where X is mirrored (PartModel's vertices already are).</summary>
    static Matrix4x4 Mirror(Matrix4x4 m) => FlipX * m * FlipX;

    /// <summary>Whether any of the model's vertices, placed, come within <paramref name="radius"/> of the bonfire.</summary>
    static bool Near(PartModel model, Matrix4x4 world, float radius)
    {
        var mirrored = Mirror(world);
        float r2 = radius * radius;
        foreach (var mesh in model.Meshes)
        {
            var p = mesh.Positions;
            // Sampling every few vertices is enough to tell near from far.
            int step = Math.Max(1, p.Length / 3 / 400) * 3;
            for (int i = 0; i + 2 < p.Length; i += step)
                if (Vector3.Transform(new Vector3(p[i], p[i + 1], p[i + 2]), mirrored).LengthSquared() < r2) return true;
        }
        return false;
    }

    /// <summary>
    /// An area's split texture archives (m40_0000.tpfbhd/.tpfbdt ...): one TPF per texture inside. Opens each archive's
    /// header once and reads only the textures asked for.
    /// </summary>
    sealed class TextureArchive : IDisposable
    {
        readonly List<(BXF4Reader Reader, Dictionary<string, BinderFileHeader> Files)> _archives = new();
        readonly Dictionary<string, byte[]?> _cache = new(StringComparer.OrdinalIgnoreCase);

        public TextureArchive(IEnumerable<string> headers)
        {
            foreach (var bhd in headers.OrderBy(h => h, StringComparer.OrdinalIgnoreCase))
            {
                string bdt = Path.ChangeExtension(bhd, ".tpfbdt");
                if (!File.Exists(bdt)) continue;
                var reader = new BXF4Reader(bhd, bdt);
                var files = new Dictionary<string, BinderFileHeader>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in reader.Files)
                    files.TryAdd(Path.GetFileName(f.Name.Replace('\\', '/')).Split('.')[0], f);
                _archives.Add((reader, files));
            }
        }

        public void Dispose()
        {
            foreach (var (reader, _) in _archives) reader.Dispose();
        }

        public IReadOnlyDictionary<string, byte[]> Get(IEnumerable<string> names)
        {
            var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!_cache.TryGetValue(name, out var dds))
                {
                    dds = null;
                    foreach (var (reader, files) in _archives)
                    {
                        if (!files.TryGetValue(name, out var f)) continue;
                        var tpf = TPF.Read(reader.ReadFile(f));
                        dds = tpf.Textures.FirstOrDefault()?.Bytes;
                        break;
                    }
                    _cache[name] = dds;
                }
                if (dds != null) result[name] = dds;
            }
            return result;
        }
    }
}
