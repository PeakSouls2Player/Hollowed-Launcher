using System.Numerics;
using DSCollection.Launcher.Model.Models;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Hubs;

/// <summary>One placed model of a hub: the part and where it stands, both already in Godot's space.</summary>
/// <summary>A placed model. <see cref="Far"/>: sky dome, sea or distant backdrop, drawn however far away it is.</summary>
public sealed record HubPiece(PartModel Model, Matrix4x4 Transform, bool Far = false);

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
    /// <summary>DS2's Majula: m10_04_00_00, the Far Fire bonfire (object o00_0100_0000).</summary>
    public static readonly HubSpec Ds2Majula = new("Majula", "m10_04_00_00", "o00_0100_0000", 130f);  // wide: the whole bowl, the obelisk and the cliffs

    /// <summary>DSR's Firelink Shrine: m10_02_00_00, the shrine's bonfire.</summary>
    public static readonly HubSpec DsrFirelink = new("Firelink Shrine", "m10_02_00_00", "o0200_0000", 150f);  // entity 1021960; wide: the whole shrine, the cliffs and the aqueduct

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
        // The area's textures, then its baked light (gi_env_m40: the DOL maps the pieces' g_DOLTexture1/2 name).
        using var textures = new TextureArchive(dirs.Select(d => Path.Combine(d, "map", area)).Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, $"{area}_*.tpfbhd").Concat(Directory.GetFiles(d, $"gi_env_{area}.tpfbhd")))
            .GroupBy(Path.GetFileName).Select(g => g.First()));
        // Pieces placed many times share light atlases; the map's .btab files say where each placement's light lies.
        var atlas = new Dictionary<string, List<BTAB.Entry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var btab in dirs.Select(d => Path.Combine(d, "map", spec.MapId)).Where(Directory.Exists)
                     .SelectMany(d => Directory.GetFiles(d, "*.btab.dcx")).GroupBy(Path.GetFileName).Select(g => g.First()))
        {
            try
            {
                foreach (var e in BTAB.Read(btab).Entries)
                {
                    if (!atlas.TryGetValue(e.PartName, out var list)) atlas[e.PartName] = list = new();
                    list.Add(e);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException) { notes.Add($"{Path.GetFileName(btab)}: {ex.Message}"); }
        }
        string lightPrefix = spec.MapId[1..].Replace("_", "");  // m40_00_00_00 → 40000000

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
            try { m = WithoutHelpers(read(), HubDump.Enabled ? notes : null); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or IndexOutOfRangeException)
            {
                notes.Add($"{Path.GetFileName(file)}: {ex.Message}");
                m = null;
            }
            return models[file] = m;
        }

        IEnumerable<MSB3.Part> parts = msb.Parts.MapPieces.Cast<MSB3.Part>().Concat(msb.Parts.Objects);
        bool dump = HubDump.Enabled;
        void Skip(MSB3.Part p, string reason) { if (dump) notes.Add(HubDump.Skip(p.Name, p.ModelName, reason, Vector3.Distance(p.Position, bonfire.Position))); }
        // What the hall looks out on, drawn far: the sky dome (m009000), the land far below (m8xxxxx tiles) and the
        // low-detail stand-ins for the castle, cliffs and mountains (m9xxxxx) that the game shows in the same draw group.
        var farLods = new List<(HubPiece Piece, MSB3.Part Part)>();
        foreach (var part in parts)
        {
            cancel.ThrowIfCancellationRequested();
            if (!SameScene(part)) { Skip(part, "other draw group"); continue; }
            bool isObject = part is MSB3.Part.Object;
            // Objects are small and stand at their position. Map pieces are often modelled far from their own origin
            // (a floor placed at the map's corner), so they are judged by their FLVER bounds placed in the map.
            if (isObject && Vector3.Distance(part.Position, bonfire.Position) > spec.Radius + 10) { Skip(part, "object out of radius"); continue; }
            bool sky = !isObject && part.ModelName.Equals("m009000", StringComparison.OrdinalIgnoreCase);
            bool land = !isObject && part.ModelName.StartsWith("m8", StringComparison.OrdinalIgnoreCase);
            bool lod = !isObject && part.ModelName.StartsWith("m9", StringComparison.OrdinalIgnoreCase);
            string? file = isObject
                ? Find("obj", $"{part.ModelName}.objbnd.dcx")
                : Find("map", spec.MapId, $"{spec.MapId}_{part.ModelName[1..]}.mapbnd.dcx");
            if (file == null) { Skip(part, "file missing"); continue; }
            if (sky || land || lod)
            {
                var farModel = Model(file, () => ReadMapPiece(file, textures));
                if (farModel == null || farModel.Meshes.Count == 0) { Skip(part, "far piece: no meshes"); continue; }
                // The land tiles reach kilometres out: only those under the view (within 3 km) are kept.
                var farWorld = Placement(part) * origin;
                if (land && !Near(farModel, farWorld, 3000f)) { Skip(part, "far land beyond 3 km"); continue; }
                farLods.Add((new HubPiece(farModel, Mirror(farWorld), Far: true), part));
                continue;
            }
            if (!isObject && !BoundsNear(file, Placement(part), bonfire.Position, spec.Radius)) { Skip(part, "bounds out of radius"); continue; }
            var model = Model(file, () => isObject
                ? PartModel.ReadPartsbnd(file, rigidInModelSpace: true)
                : ReadMapPiece(file, textures));
            if (model == null) { Skip(part, "read failed"); continue; }
            if (model.Meshes.Count == 0) { Skip(part, "no meshes (or only helpers)"); continue; }
            var world = Placement(part) * origin;
            if (!Near(model, world, spec.Radius)) { Skip(part, "vertices out of radius"); continue; }
            if (!isObject && atlas.TryGetValue(part.Name, out var spots)) model = WithDolAtlas(model, lightPrefix, part.ModelName, spots, textures);
            var placed = new HubPiece(model, Mirror(world));
            // The same model in the same place twice (a scene's two states sharing a draw group) is drawn once.
            if (pieces.Any(p => p.Model == model && p.Transform == placed.Transform)) { Skip(part, "duplicate placement"); continue; }
            pieces.Add(placed);
        }
        pieces = FixNormals(pieces);
        // The low-detail stand-ins are kept only where the full-detail pieces are not: their triangles inside the placed
        // bounds of a loaded piece are dropped, so nothing is drawn twice.
        var nearBoxes = pieces.Select(p => PlacedBounds(p.Model, p.Transform)).ToList();
        foreach (var (piece, part) in farLods)
        {
            var clipped = part.ModelName.StartsWith("m9", StringComparison.OrdinalIgnoreCase)
                ? WithoutTrianglesIn(piece.Model, piece.Transform, nearBoxes) : piece.Model;
            if (clipped.Meshes.Count == 0) { Skip(part, "far LOD: all inside the loaded pieces"); continue; }
            pieces.Add(piece with { Model = clipped });
        }
        return new HubMap
        {
            Name = spec.Title,
            Pieces = pieces,
            BonfireYaw = -bonfire.Rotation.Y * MathF.PI / 180f,
            Notes = notes,
        };
    }

    /// <summary>
    /// Reads a DS2 (SotFS) hub from an unpacked data folder: map\mAA_BB_00_00\mAA_BB_00_00.msb places
    /// model\map\mAA_BB_00_00.mapbhd/.mapbdt's {model}.flv.dcx (map pieces, modelled in place) with textures from
    /// model\map\tAA_BB_00_00.tpfbhd, and model\obj\{model}.bnd objects. Everything is moved so the bonfire stands at
    /// the origin.
    /// </summary>
    public static HubMap? LoadDs2(IEnumerable<string> dataDirs, HubSpec spec, CancellationToken cancel = default)
    {
        var dirs = dataDirs.ToList();
        string? Find(params string[] relative) =>
            dirs.Select(d => Path.Combine([d, .. relative])).FirstOrDefault(File.Exists);
        string? msbPath = Find("map", spec.MapId, $"{spec.MapId}.msb");
        string? bhd = Find("model", "map", $"{spec.MapId}.mapbhd");
        if (msbPath == null || bhd == null || !File.Exists(Path.ChangeExtension(bhd, ".mapbdt"))) return null;
        var msb = MSB2.Read(msbPath);
        var bonfire = msb.Parts.GetEntries().FirstOrDefault(p => p.Name == spec.BonfirePart);
        if (bonfire == null) return null;
        var notes = new List<string>();
        string texId = "t" + spec.MapId[1..];
        // The map's textures, then its baked light (g: the GI lightmaps the map pieces' g_GITexture names).
        using var textures = new TextureArchive(new[] { texId + ".tpfbhd", "g" + spec.MapId[1..] + ".gibhd" }
            .Select(f => dirs.Select(d => Path.Combine(d, "model", "map", f)).FirstOrDefault(File.Exists)).OfType<string>());
        using var pieceFiles = new BXF4Reader(bhd, Path.ChangeExtension(bhd, ".mapbdt"));
        // Pieces placed many times share lightmap atlases: atlasinfo.btab gives each placement's atlas and spot in it.
        var atlas = ReadAtlasInfo(dirs.Select(d => Path.Combine(d, "model", "map", "g" + spec.MapId[1..] + ".gibhd")).FirstOrDefault(File.Exists));
        var byModel = pieceFiles.Files.GroupBy(f => Path.GetFileName(f.Name.Replace('\\', '/')).Split('.')[0], StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.FirstOrDefault(f => f.Name.Contains(".flv", StringComparison.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase);

        var origin = Matrix4x4.CreateTranslation(-bonfire.Position);
        var models = new Dictionary<string, PartModel?>(StringComparer.OrdinalIgnoreCase);
        var pieces = new List<HubPiece>();
        PartModel? Model(string key, Func<PartModel> read)
        {
            if (models.TryGetValue(key, out var m)) return m;
            try { m = WithoutHelpers(read(), HubDump.Enabled ? notes : null); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or IndexOutOfRangeException or NotSupportedException)
            {
                notes.Add($"{key}: {ex.Message}");
                m = null;
            }
            return models[key] = m;
        }

        bool dump = HubDump.Enabled;
        void Skip(MSB2.Part p, string reason) { if (dump) notes.Add(HubDump.Skip(p.Name, p.ModelName, reason, Vector3.Distance(p.Position, bonfire.Position))); }
        foreach (var part in msb.Parts.MapPieces.Cast<MSB2.Part>().Concat(msb.Parts.Objects))
        {
            cancel.ThrowIfCancellationRequested();
            bool isObject = part is MSB2.Part.Object;
            if (isObject && Vector3.Distance(part.Position, bonfire.Position) > spec.Radius + 10) { Skip(part, "object out of radius"); continue; }
            PartModel? model;
            if (isObject)
            {
                if (Find("model", "obj", $"{part.ModelName}.bnd") is not { } file) { Skip(part, "file missing"); continue; }
                // DS2's object binders hold only the model; their textures sit in the map's texture archive.
                model = Model(file, () =>
                {
                    var flv = PartModel.FlverOf(PartModel.ReadBinder(file)) ?? throw new InvalidDataException("no .flv");
                    var wanted = FLVER2.Read(flv.Bytes).Materials.SelectMany(m => m.Textures)
                        .Select(t => Path.GetFileNameWithoutExtension((t.Path ?? "").Replace('\\', '/')).ToLowerInvariant())
                        .Where(n => n.Length > 0);
                    return PartModel.ReadPartsbnd(file, textures.Get(wanted));
                });
            }
            else
            {
                if (!byModel.TryGetValue(part.ModelName, out var header) || header == null) { Skip(part, "file missing (not in mapbhd)"); continue; }
                model = Model(part.ModelName, () =>
                {
                    var flver = FLVER2.Read(pieceFiles.ReadFile(header));
                    var wanted = flver.Materials.SelectMany(m => m.Textures)
                        .Select(t => Path.GetFileNameWithoutExtension((t.Path ?? "").Replace('\\', '/')).ToLowerInvariant())
                        .Where(n => n.Length > 0);
                    return PartModel.FromFlver(part.ModelName, flver, textures.Get(wanted));
                });
            }
            if (model == null) { Skip(part, "read failed"); continue; }
            if (model.Meshes.Count == 0) { Skip(part, "no meshes (or only helpers)"); continue; }
            var world = Placement(part.Position, part.Rotation, part.Scale) * origin;
            bool far = !isObject && IsFar(model);
            if (!far && !Near(model, world, spec.Radius)) { Skip(part, "vertices out of radius"); continue; }
            // Objects placed with their own light (Majula's o04_9506 walls) have atlas spots too.
            if (atlas.TryGetValue(part.Name, out var spots)) model = WithAtlasLight(model, part.ModelName, spots, textures);
            var placed = new HubPiece(model, Mirror(world), far);
            if (pieces.Any(p => p.Model == model && p.Transform == placed.Transform)) { Skip(part, "duplicate placement"); continue; }
            pieces.Add(placed);
        }
        return new HubMap
        {
            Name = spec.Title,
            Pieces = FixNormals(pieces),
            BonfireYaw = -bonfire.Rotation.Y * MathF.PI / 180f,
            Notes = notes,
        };
    }

    /// <summary>
    /// Reads a DS1 Remastered hub from the install's DATA folder (loose files): map\MapStudio\mAA_BB_00_00.msb places
    /// map\mAA_BB_00_00\{model}A{AA}.flver.dcx with textures from map\mAA\*.tpfbhd, and obj\{model}.objbnd.dcx objects.
    /// </summary>
    public static HubMap? LoadDsr(IEnumerable<string> dataDirs, HubSpec spec, CancellationToken cancel = default)
    {
        var dirs = dataDirs.ToList();
        string? Find(params string[] relative) =>
            dirs.Select(d => Path.Combine([d, .. relative])).FirstOrDefault(File.Exists);
        string? msbPath = Find("map", "MapStudio", $"{spec.MapId}.msb");
        if (msbPath == null) return null;
        var msb = MSB1.Read(msbPath);
        var bonfire = msb.Parts.GetEntries().FirstOrDefault(p => p.Name == spec.BonfirePart);
        if (bonfire == null) return null;
        var notes = new List<string>();
        string area = spec.MapId[..3];  // m10
        using var textures = new TextureArchive(dirs.Select(d => Path.Combine(d, "map", area)).Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, "*.tpfbhd")).GroupBy(Path.GetFileName).Select(g => g.First()));

        var origin = Matrix4x4.CreateTranslation(-bonfire.Position);
        var models = new Dictionary<string, PartModel?>(StringComparer.OrdinalIgnoreCase);
        var pieces = new List<HubPiece>();
        PartModel? Model(string file, Func<PartModel> read)
        {
            if (models.TryGetValue(file, out var m)) return m;
            try { m = WithoutHelpers(read(), HubDump.Enabled ? notes : null); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or IndexOutOfRangeException or NotSupportedException)
            {
                notes.Add($"{Path.GetFileName(file)}: {ex.Message}");
                m = null;
            }
            return models[file] = m;
        }
        IEnumerable<string> Wanted(FLVER2 flver) => flver.Materials.SelectMany(m => m.Textures)
            .Select(t => Path.GetFileNameWithoutExtension((t.Path ?? "").Replace('\\', '/')).ToLowerInvariant())
            .Where(n => n.Length > 0);

        bool dump = HubDump.Enabled;
        void Skip(MSB1.Part p, string reason) { if (dump) notes.Add(HubDump.Skip(p.Name, p.ModelName, reason, Vector3.Distance(p.Position, bonfire.Position))); }
        foreach (var part in msb.Parts.MapPieces.Cast<MSB1.Part>().Concat(msb.Parts.Objects))
        {
            cancel.ThrowIfCancellationRequested();
            bool isObject = part is MSB1.Part.Object;
            if (isObject && Vector3.Distance(part.Position, bonfire.Position) > spec.Radius + 10) { Skip(part, "object out of radius"); continue; }
            string? file = isObject
                ? Find("obj", $"{part.ModelName}.objbnd.dcx")
                : Find("map", spec.MapId, $"{part.ModelName}A{spec.MapId.Substring(1, 2)}.flver.dcx");
            if (file == null) { Skip(part, "file missing"); continue; }
            var model = Model(file, () =>
            {
                if (isObject)
                {
                    var flv = PartModel.FlverOf(PartModel.ReadBinder(file)) ?? throw new InvalidDataException("no .flver");
                    return PartModel.ReadPartsbnd(file, textures.Get(Wanted(FLVER2.Read(flv.Bytes))));
                }
                var flver = FLVER2.Read(file);
                return PartModel.FromFlver(part.ModelName, flver, textures.Get(Wanted(flver)));
            });
            if (model == null) { Skip(part, "read failed"); continue; }
            if (model.Meshes.Count == 0) { Skip(part, "no meshes (or only helpers)"); continue; }
            var world = Placement(part.Position, part.Rotation, part.Scale) * origin;
            // m9xxx: the sky dome with its clouds and the land far below, kept however far out it reaches.
            bool far = !isObject && (part.ModelName.StartsWith("m9", StringComparison.OrdinalIgnoreCase) || IsFar(model));
            if (!far && !Near(model, world, spec.Radius)) { Skip(part, "vertices out of radius"); continue; }
            var placed = new HubPiece(model, Mirror(world), far);
            if (pieces.Any(p => p.Model == model && p.Transform == placed.Transform)) { Skip(part, "duplicate placement"); continue; }
            pieces.Add(placed);
        }
        return new HubMap
        {
            Name = spec.Title,
            Pieces = FixNormals(pieces),
            BonfireYaw = -bonfire.Rotation.Y * MathF.PI / 180f,
            Notes = notes,
        };
    }

    /// <summary>
    /// Some map meshes (DS3's MultiBlend floors among them) come out with vertex normals facing away from their
    /// triangles, so a floor lit from above renders black. Each mesh is compared with the convention most of the map
    /// follows (vertex normals against triangle winding, weighted by area) and the odd ones get their normals turned.
    /// </summary>
    /// <summary>DS2's atlasinfo.btab in a gib archive: placement name → (material name, atlas number, UV scale and offset).</summary>
    static Dictionary<string, List<BTAB.Entry>> ReadAtlasInfo(string? gibhd)
    {
        var result = new Dictionary<string, List<BTAB.Entry>>(StringComparer.OrdinalIgnoreCase);
        if (gibhd == null || !File.Exists(Path.ChangeExtension(gibhd, ".gibdt"))) return result;
        try
        {
            using var gib = new BXF4Reader(gibhd, Path.ChangeExtension(gibhd, ".gibdt"));
            var file = gib.Files.FirstOrDefault(f => f.Name.Contains("atlasinfo", StringComparison.OrdinalIgnoreCase));
            if (file == null) return result;
            foreach (var e in BTAB.Read(gib.ReadFile(file)).Entries)
            {
                if (!result.TryGetValue(e.PartName, out var list)) result[e.PartName] = list = new();
                list.Add(e);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { }
        return result;
    }

    /// <summary>
    /// One placement of a shared piece with its own baked light: the materials point at its atlas
    /// ({model}_gi_00_atlasNNN) and say where in it this placement's light lies.
    /// </summary>
    static PartModel WithAtlasLight(PartModel model, string modelName, List<BTAB.Entry> spots, TextureArchive textures)
    {
        var names = spots.Select(e => $"{modelName}_gi_00_atlas{e.AtlasID:000}".ToLowerInvariant()).Distinct().ToList();
        var found = textures.Get(names);
        if (found.Count == 0) return model;
        var merged = new Dictionary<string, byte[]>(model.Textures, StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in found) merged[k] = v;
        var materials = model.Materials.Select(m =>
        {
            var e = spots.FirstOrDefault(s => s.MaterialName == m.Name) ?? (spots.Count == 1 ? spots[0] : null);
            string key = e == null ? "" : $"{modelName}_gi_00_atlas{e.AtlasID:000}".ToLowerInvariant();
            return e == null || m.Lightmap == null || !found.ContainsKey(key) ? m
                : m with { Lightmap = key, LightmapRect = [e.UVScale.X, e.UVScale.Y, e.UVOffset.X, e.UVOffset.Y] };
        }).ToList();
        return new PartModel
        {
            Name = model.Name, Meshes = model.Meshes, Materials = materials, Textures = merged,
            NodeNames = model.NodeNames, NodeParents = model.NodeParents,
        };
    }

    /// <summary>
    /// DS3's version of <see cref="WithAtlasLight"/>: one placement's two DOL maps in its atlas
    /// ({map}_{model}_gi_0000_00_dol_00_atlasNNN and _dol_01_atlasNNN) and where in them its light lies.
    /// </summary>
    static PartModel WithDolAtlas(PartModel model, string prefix, string modelName, List<BTAB.Entry> spots, TextureArchive textures)
    {
        string Key(BTAB.Entry e, int map) => $"{prefix}_{modelName}_gi_0000_00_dol_{map:00}_atlas{e.AtlasID:000}".ToLowerInvariant();
        var found = textures.Get(spots.SelectMany(e => new[] { Key(e, 0), Key(e, 1) }).Distinct());
        if (found.Count == 0) return model;
        var merged = new Dictionary<string, byte[]>(model.Textures, StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in found) merged[k] = v;
        var materials = model.Materials.Select(m =>
        {
            var e = spots.FirstOrDefault(s => s.MaterialName == m.Name) ?? (spots.Count == 1 ? spots[0] : null);
            return e == null || !found.ContainsKey(Key(e, 0)) ? m
                : m with
                {
                    Lightmap = Key(e, 0), Lightmap2 = found.ContainsKey(Key(e, 1)) ? Key(e, 1) : null,
                    LightmapRect = [e.UVScale.X, e.UVScale.Y, e.UVOffset.X, e.UVOffset.Y],
                };
        }).ToList();
        return new PartModel
        {
            Name = model.Name, Meshes = model.Meshes, Materials = materials, Textures = merged,
            NodeNames = model.NodeNames, NodeParents = model.NodeParents,
        };
    }

    /// <summary>
    /// Drops the meshes the game never draws: those textured "dummy" (DS2's Majula has two, m2000/m2001, that cover
    /// the sea in a flat tan sheet when drawn), and the unlit fog cards (NoLit fog_*), which the game blends in its own
    /// way and which come out as flat grey slabs across the sky here; the scene's own haze stands in for them.
    /// </summary>
    /// <param name="notes">With <see cref="HubDump"/> on: each dropped mesh is noted as a skip.</param>
    static PartModel WithoutHelpers(PartModel model, List<string>? notes = null)
    {
        bool Helper(PartMesh m) => m.Material < model.Materials.Count && model.Materials[m.Material] is var mat
            && (string.Equals(mat.Albedo, "dummy", StringComparison.OrdinalIgnoreCase)
                || mat.MtdFile.StartsWith("NoLit", StringComparison.OrdinalIgnoreCase) && (mat.Albedo ?? "").StartsWith("fog_", StringComparison.OrdinalIgnoreCase)
                   // A fog layer painted into a second texture is the horizon band of the sky (Majula's m0990: the haze
                   // into the distant mountains, enkei2); dropped, it left holes in the sky behind the cliffs.
                   && mat.Albedo2 == null);
        if (!model.Meshes.Any(Helper)) return model;
        if (notes != null)
            foreach (var (m, i) in model.Meshes.Select((m, i) => (m, i)).Where(x => Helper(x.m)))
                notes.Add(HubDump.Skip($"(mesh {i})", model.Name, $"helper mesh dropped: {model.Materials[m.Material].MtdFile} albedo={model.Materials[m.Material].Albedo}"));
        return new PartModel
        {
            Name = model.Name, Meshes = model.Meshes.Where(m => !Helper(m)).ToList(), Materials = model.Materials, Textures = model.Textures,
            NodeNames = model.NodeNames, NodeParents = model.NodeParents,
        };
    }

    /// <summary>
    /// The sky dome (unlit NoLit materials), the sea (Water/Sea) and the painted distant views (enkei* textures): kept
    /// whatever their distance, since they are what the area looks out on.
    /// </summary>
    static bool IsFar(PartModel model) => model.Materials.Any(m =>
        m.MtdFile.StartsWith("NoLit", StringComparison.OrdinalIgnoreCase) || m.MtdFile.StartsWith("Water", StringComparison.OrdinalIgnoreCase)
        || m.MtdFile.StartsWith("Sea", StringComparison.OrdinalIgnoreCase)
        || (m.Albedo ?? "").Contains("enkei", StringComparison.OrdinalIgnoreCase) || (m.Albedo ?? "").Contains("sky", StringComparison.OrdinalIgnoreCase));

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
        // The sky dome and the sea face inwards or up whatever the rest does; they do not vote.
        var models = pieces.Where(p => !p.Far).Select(p => p.Model).Distinct().ToList();
        var agreement = models.SelectMany(m => m.Meshes).Distinct().Where(m => m.Normals.Length == m.Positions.Length).ToDictionary(m => m, Agreement);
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
                    ? m with { Normals = m.Normals.Select(v => -v).ToArray(), Tangents = FlipHandedness(m.Tangents) } : m).ToList(),
            };
        }
        return pieces.Select(p => fixedModels.TryGetValue(p.Model, out var f) ? p with { Model = f } : p).ToList();
    }

    /// <summary>A placed model's bounding box (Godot space).</summary>
    static (Vector3 Min, Vector3 Max) PlacedBounds(PartModel model, Matrix4x4 transform)
    {
        var lo = new Vector3(float.MaxValue);
        var hi = new Vector3(float.MinValue);
        foreach (var m in model.Meshes)
            for (int i = 0; i + 2 < m.Positions.Length; i += 3)
            {
                var p = Vector3.Transform(new Vector3(m.Positions[i], m.Positions[i + 1], m.Positions[i + 2]), transform);
                lo = Vector3.Min(lo, p);
                hi = Vector3.Max(hi, p);
            }
        return (lo, hi);
    }

    /// <summary>The model without the triangles whose centre, placed, lies inside any of <paramref name="boxes"/> (1 m slack).</summary>
    static PartModel WithoutTrianglesIn(PartModel model, Matrix4x4 transform, IReadOnlyList<(Vector3 Min, Vector3 Max)> boxes)
    {
        var slack = new Vector3(1f);
        bool Inside(Vector3 p) => boxes.Any(b => p.X >= b.Min.X - slack.X && p.Y >= b.Min.Y - slack.Y && p.Z >= b.Min.Z - slack.Z
                                                 && p.X <= b.Max.X + slack.X && p.Y <= b.Max.Y + slack.Y && p.Z <= b.Max.Z + slack.Z);
        var meshes = new List<PartMesh>();
        bool changed = false;
        foreach (var m in model.Meshes)
        {
            Vector3 P(int i) => Vector3.Transform(new Vector3(m.Positions[i * 3], m.Positions[i * 3 + 1], m.Positions[i * 3 + 2]), transform);
            var kept = new List<int>(m.Indices.Length);
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                var c = (P(m.Indices[t]) + P(m.Indices[t + 1]) + P(m.Indices[t + 2])) / 3f;
                if (Inside(c)) continue;
                kept.Add(m.Indices[t]); kept.Add(m.Indices[t + 1]); kept.Add(m.Indices[t + 2]);
            }
            if (kept.Count != m.Indices.Length) changed = true;
            if (kept.Count > 0) meshes.Add(kept.Count == m.Indices.Length ? m : m with { Indices = kept.ToArray() });
        }
        return !changed ? model : new PartModel
        {
            Name = model.Name, Meshes = meshes, Materials = model.Materials, Textures = model.Textures,
            NodeNames = model.NodeNames, NodeParents = model.NodeParents,
        };
    }

    // A turned normal flips the bitangent the tangent's w makes with it; turning w too keeps the normal map's frame.
    static float[] FlipHandedness(float[] tangents)
    {
        var t = (float[])tangents.Clone();
        for (int i = 3; i < t.Length; i += 4) t[i] = -t[i];
        return t;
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

    static string BoundsCachePath => Path.Combine(DSCollection.Core.Common.AppDataPaths.Hubs, "bounds.tsv");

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
    static Matrix4x4 Placement(MSB3.Part part) => Placement(part.Position, part.Rotation, part.Scale);

    static Matrix4x4 Placement(Vector3 position, Vector3 rotationDegrees, Vector3 scale)
    {
        const float rad = MathF.PI / 180f;
        var r = rotationDegrees * rad;
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationX(r.X) * Matrix4x4.CreateRotationZ(r.Z)
               * Matrix4x4.CreateRotationY(r.Y) * Matrix4x4.CreateTranslation(position);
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
    internal sealed class TextureArchive : IDisposable
    {
        readonly List<(BinderReader Reader, Dictionary<string, BinderFileHeader> Files)> _archives = new();
        readonly Dictionary<string, byte[]?> _cache = new(StringComparer.OrdinalIgnoreCase);

        public TextureArchive(IEnumerable<string> headers)
        {
            foreach (var bhd in headers.OrderBy(h => h, StringComparer.OrdinalIgnoreCase))
            {
                // x.tpfbhd → x.tpfbdt, DS2's baked light x.gibhd → x.gibdt.
                string ext = Path.GetExtension(bhd);
                string bdt = Path.ChangeExtension(bhd, ext[..^2] + "dt");
                if (!File.Exists(bdt)) continue;
                // BHF3 (DSR) or BHF4 (DS2, DS3) headers. DS2's *_low banks are not BXF4 at all; those are skipped.
                BinderReader reader;
                try { reader = BXF3.IsHeader(bhd) ? new BXF3Reader(bhd, bdt) : new BXF4Reader(bhd, bdt); }
                catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { continue; }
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
