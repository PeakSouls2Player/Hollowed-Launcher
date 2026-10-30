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
public sealed record HubSpec(string Title, string MapId, string BonfirePart, float Radius);

public static class HubMaps
{
    /// <summary>DS3's Firelink Shrine: m40_00_00_00, the shrine's own bonfire (entity 4001950).</summary>
    public static readonly HubSpec Ds3Firelink = new("Firelink Shrine", "m40_00_00_00", "o400100_1000", 42f);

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
        float slack = spec.Radius * 1.8f;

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
            if (Vector3.Distance(part.Position, bonfire.Position) > slack) continue;
            bool isObject = part is MSB3.Part.Object;
            string? file = isObject
                ? Find("obj", $"{part.ModelName}.objbnd.dcx")
                : Find("map", spec.MapId, $"{spec.MapId}_{part.ModelName[1..]}.mapbnd.dcx");
            if (file == null) continue;
            var model = Model(file, () => isObject
                ? PartModel.ReadPartsbnd(file)
                : ReadMapPiece(file, textures));
            if (model == null || model.Meshes.Count == 0) continue;
            var world = Placement(part) * origin;
            if (!Near(model, world, spec.Radius)) continue;
            pieces.Add(new HubPiece(model, Mirror(world)));
        }
        return new HubMap
        {
            Name = spec.Title,
            Pieces = pieces,
            BonfireYaw = -bonfire.Rotation.Y * MathF.PI / 180f,
            Notes = notes,
        };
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
