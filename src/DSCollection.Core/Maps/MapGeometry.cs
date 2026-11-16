using System.Numerics;
using SoulsFormats;

namespace DSCollection.Core.Maps;

/// <summary>One map's level geometry in world space: a flat triangle list (x, y, z per corner; y is up).</summary>
public sealed record MapGeometry(string MapId, float[] Triangles)
{
    public int TriangleCount => Triangles.Length / 9;

    /// <summary>Drops triangles whose centre lies east of <paramref name="maxX"/>.</summary>
    public MapGeometry Clip(float maxX)
    {
        var kept = new List<float>(Triangles.Length);
        for (int i = 0; i + 8 < Triangles.Length; i += 9)
            if ((Triangles[i] + Triangles[i + 3] + Triangles[i + 6]) / 3 <= maxX) kept.AddRange(Triangles.AsSpan(i, 9));
        return this with { Triangles = kept.ToArray() };
    }

    public (Vector3 Min, Vector3 Max) Bounds()
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        for (int i = 0; i < Triangles.Length; i += 3)
        {
            var v = new Vector3(Triangles[i], Triangles[i + 1], Triangles[i + 2]);
            min = Vector3.Min(min, v);
            max = Vector3.Max(max, v);
        }
        return (min, max);
    }
}

/// <summary>
/// One map's whole level model in world space, for flying through it (the Map page's Explore view): three corners per
/// triangle, a position (x, y, z; y is up) and a unit normal (x, y, z as signed bytes, 127 = 1) each. Built on the
/// player's PC from their own install and kept beside the atlas (<see cref="FileFor"/>); nothing from the games ships.
/// </summary>
public sealed record MapSolid(float[] Positions, sbyte[] Normals)
{
    /// <summary>Raised when what is kept changes, so old files are read again from the game.</summary>
    public const int Version = 1;

    public int TriangleCount => Positions.Length / 9;

    public static string FileFor(string mapId) => $"{mapId}.solid{Version}";

    public void Save(string path)
    {
        string tmp = path + "." + Environment.CurrentManagedThreadId + ".tmp";
        using (var z = new System.IO.Compression.ZLibStream(File.Create(tmp), System.IO.Compression.CompressionLevel.Fastest))
        {
            z.Write(BitConverter.GetBytes(Positions.Length / 3));
            z.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(Positions.AsSpan()));
            z.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(Normals.AsSpan()));
        }
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>The saved model, or null when the file is missing or cut short.</summary>
    public static MapSolid? Load(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var z = new System.IO.Compression.ZLibStream(File.OpenRead(path), System.IO.Compression.CompressionMode.Decompress);
            Span<byte> head = stackalloc byte[4];
            z.ReadExactly(head);
            int corners = BitConverter.ToInt32(head);
            if (corners < 0 || corners % 3 != 0 || corners > 60_000_000) return null;
            var positions = new float[corners * 3];
            var normals = new sbyte[corners * 3];
            z.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(positions.AsSpan()));
            z.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(normals.AsSpan()));
            return new MapSolid(positions, normals);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { return null; }
    }
}

/// <summary>
/// One map's level geometry, streamed: <see cref="Stream"/> hands every kept triangle to a sink without holding the map
/// in memory (a DS3 map is millions of triangles). <see cref="MinX"/>..<see cref="MaxZ"/> bound where it is played.
/// </summary>
public sealed class MapSource(string mapId, float minX, float minZ, float maxX, float maxZ, Action<Action<Vector3, Vector3, Vector3>> stream)
{
    public string MapId { get; } = mapId;
    public float MinX { get; } = minX;
    public float MinZ { get; } = minZ;
    public float MaxX { get; } = maxX;
    public float MaxZ { get; } = maxZ;

    public void Stream(Action<Vector3, Vector3, Vector3> sink) => stream(sink);

    /// <summary>Only triangles whose centre lies west of <paramref name="maxX"/>.</summary>
    public MapSource Clip(float maxX) =>
        new(MapId, MinX, MinZ, Math.Min(MaxX, maxX), MaxZ, sink => Stream((a, b, c) => { if ((a.X + b.X + c.X) / 3 <= maxX) sink(a, b, c); }));

    /// <summary>The same triangles moved by (dx, dz): lays out maps that sit in their own frame (see MapAtlas apart maps).</summary>
    public MapSource Shift(float dx, float dz) =>
        new(MapId, MinX + dx, MinZ + dz, MaxX + dx, MaxZ + dz, sink => Stream((a, b, c) =>
        {
            var d = new Vector3(dx, 0, dz);
            sink(a + d, b + d, c + d);
        }));

    /// <summary>All triangles in memory (tests and small maps).</summary>
    public MapGeometry Collect()
    {
        var t = new List<float>();
        Stream((a, b, c) => t.AddRange([a.X, a.Y, a.Z, b.X, b.Y, b.Z, c.X, c.Y, c.Z]));
        return new MapGeometry(MapId, t.ToArray());
    }
}

/// <summary>
/// Reads a game's map pieces (the visible level models) from the player's own install and places them as the map's MSB
/// does. Nothing from the games is shipped: the launcher builds its maps from these on the player's PC.
/// </summary>
public static class MapPieces
{
    /// <summary>
    /// DS1 Remastered: map\MapStudio\mAA_BB_00_00.msb places map\mAA_BB_00_00\{model}A{AA}.flver.dcx. Lordran's maps share
    /// one world frame (the Painted World, Kiln, Asylum and Oolacile sit apart from the rest).
    /// </summary>
    public static MapSource ReadDsr(string mapDir, string mapId)
    {
        var msb = MSB1.Read(Path.Combine(mapDir, "MapStudio", mapId + ".msb"));
        var walk = ReadDsrNavmesh(mapDir, mapId, msb);
        return Place(mapId,
            msb.Parts.MapPieces.Where(p => !p.ModelName.StartsWith("m9")) // sky domes
                .Select(p => (p.ModelName, p.Position, p.Rotation, p.Scale)),
            model => Path.Combine(mapDir, mapId, $"{model}A{mapId.Substring(1, 2)}.flver.dcx") is var f && File.Exists(f) ? FLVER2.Read(f) : null,
            msb.Parts.GetEntries().Where(p => p is not MSB1.Part.MapPiece).Select(p => p.Position).Concat(msb.Regions.GetEntries().Select(r => r.Position)),
            walk.TriangleCount > 0 ? new Floors(walk) : null);
    }

    /// <summary>
    /// DS1 Remastered, the whole level model for the Explore view (<see cref="MapSolid"/>): every map piece near where the
    /// map is played, walls and ceilings included, with its own vertex normals. No sky domes, no far backdrop.
    /// </summary>
    public static MapSolid ReadDsrSolid(string mapDir, string mapId, float? clipMaxX = null)
    {
        var msb = MSB1.Read(Path.Combine(mapDir, "MapStudio", mapId + ".msb"));
        var played = msb.Parts.GetEntries().Where(p => p is not MSB1.Part.MapPiece).Select(p => p.Position).Concat(msb.Regions.GetEntries().Select(r => r.Position)).ToList();
        var reach = new PlayArea(played);
        var walk = ReadDsrNavmesh(mapDir, mapId, msb);
        var floors = walk.TriangleCount > 0 ? new Floors(walk) : null;
        // What stands around walkable ground: within two 8 m cells of it, from 30 m under its lowest to 50 m over its
        // highest there. Cliffs and towers further off are backdrop.
        const float cell = 8;
        var around = new Dictionary<(int, int), (float Min, float Max)>();
        for (int i = 0; i + 2 < walk.Triangles.Length; i += 3)
        {
            int cx = (int)MathF.Floor(walk.Triangles[i] / cell), cz = (int)MathF.Floor(walk.Triangles[i + 2] / cell);
            float y = walk.Triangles[i + 1];
            for (int dx = -2; dx <= 2; dx++)
                for (int dz = -2; dz <= 2; dz++)
                    around[(cx + dx, cz + dz)] = around.TryGetValue((cx + dx, cz + dz), out var r) ? (MathF.Min(r.Min, y), MathF.Max(r.Max, y)) : (y, y);
        }
        bool Around(Vector3 p) => around.Count == 0
            || (around.TryGetValue(((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Z / cell)), out var r) && p.Y >= r.Min - 30 && p.Y <= r.Max + 50);
        var positions = new List<float>();
        var normals = new List<sbyte>();
        var models = new Dictionary<string, FLVER2?>();
        var tris = new List<(Vector3 A, Vector3 B, Vector3 C, Vector3 Na, Vector3 Nb, Vector3 Nc)>();
        foreach (var piece in msb.Parts.MapPieces)
        {
            if (piece.ModelName.StartsWith("m9")) continue; // sky domes
            if (!models.TryGetValue(piece.ModelName, out var flver))
                models[piece.ModelName] = flver = Path.Combine(mapDir, mapId, $"{piece.ModelName}A{mapId.Substring(1, 2)}.flver.dcx") is var f && File.Exists(f) ? FLVER2.Read(f) : null;
            if (flver == null) continue;
            var m = Transform(piece.Position, piece.Rotation, piece.Scale);
            tris.Clear();
            int near = 0;
            foreach (var mesh in flver.Meshes)
            {
                var fs = mesh.FaceSets.FirstOrDefault(x => (x.Flags & (FLVER2.FaceSet.FSFlags.LodLevel1 | FLVER2.FaceSet.FSFlags.LodLevel2 | FLVER2.FaceSet.FSFlags.MotionBlur)) == 0)
                    ?? mesh.FaceSets.FirstOrDefault();
                if (fs == null) continue;
                var idx = fs.Triangulate(mesh.Vertices.Count < ushort.MaxValue);
                var pos = mesh.Vertices.Select(v => Vector3.Transform(v.Position, m)).ToArray();
                var nor = mesh.Vertices.Select(v => Vector3.TransformNormal(v.Normal, m)).ToArray();
                // Far scenery (low-detail town, forest, rock) is its own mesh inside a piece: mostly big triangles, off the ground.
                if (floors != null)
                {
                    double total = 0, coarse = 0, ground = 0;
                    for (int i = 0; i + 2 < idx.Count; i += 3)
                    {
                        Vector3 a = pos[idx[i]], b = pos[idx[i + 1]], c = pos[idx[i + 2]];
                        float area = Vector3.Cross(b - a, c - a).Length() / 2;
                        if (!float.IsFinite(area)) continue;
                        total += area;
                        if (area > SolidMaxLooseArea) coarse += area;
                        if (floors.Near((a + b + c) / 3)) ground += area;
                    }
                    if (coarse > total * 0.5 && ground < total * 0.25) continue;
                }
                for (int i = 0; i + 2 < idx.Count; i += 3)
                {
                    Vector3 a = pos[idx[i]], b = pos[idx[i + 1]], c = pos[idx[i + 2]];
                    if (!float.IsFinite(a.X + a.Y + a.Z + b.X + b.Y + b.Z + c.X + c.Y + c.Z)) continue;
                    var mid = (a + b + c) / 3;
                    if (!reach.Contains(mid) || !Around(mid) || (clipMaxX is float clip && mid.X > clip)) continue;
                    // Backdrop (far cliffs, the cloud sea) is a few huge triangles; the level itself is finely cut.
                    if (Vector3.DistanceSquared(a, b) > SolidMaxEdge2 || Vector3.DistanceSquared(b, c) > SolidMaxEdge2 || Vector3.DistanceSquared(c, a) > SolidMaxEdge2) continue;
                    bool onGround = floors == null || floors.Near(mid);
                    if (onGround) near++;
                    // Stand-in scenery inside a level piece (flat house fronts, far rock) is cut coarsely and stands off the ground.
                    else if (Vector3.Cross(b - a, c - a).Length() / 2 > SolidMaxLooseArea) continue;
                    tris.Add((a, b, c, nor[idx[i]], nor[idx[i + 1]], nor[idx[i + 2]]));
                }
            }
            // A piece belongs to the level when some of it lies on ground that can be walked: its walls and roofs come
            // with it, while scenery that only stands in the distance is left out whole.
            if (near < Math.Max(4, tris.Count / 200)) continue;
            foreach (var t in tris)
            {
                // A vertex without a usable normal takes the face's (FromSoftware's winding: this cross product points out).
                var face = Vector3.Cross(t.C - t.A, t.B - t.A);
                face = face.LengthSquared() > 1e-12f ? Vector3.Normalize(face) : Vector3.UnitY;
                Add(t.A, t.Na, face);
                Add(t.B, t.Nb, face);
                Add(t.C, t.Nc, face);
            }
        }
        return new MapSolid(positions.ToArray(), normals.ToArray());

        void Add(Vector3 p, Vector3 n, Vector3 face)
        {
            n = n.LengthSquared() > 1e-8f && float.IsFinite(n.X + n.Y + n.Z) ? Vector3.Normalize(n) : face;
            positions.AddRange([p.X, p.Y, p.Z]);
            normals.AddRange([(sbyte)MathF.Round(n.X * 127), (sbyte)MathF.Round(n.Y * 127), (sbyte)MathF.Round(n.Z * 127)]);
        }
    }

    const float SolidMaxEdge2 = 60f * 60f;
    const float SolidMaxLooseArea = 25f; // square metres

    /// <summary>
    /// DS3: map\mapstudio\mAA_BB_00_00.msb.dcx places map\mAA_BB_00_00\mAA_BB_00_00_{model digits}.mapbnd.dcx (one FLVER
    /// each), from an unpacked game (UXM or Bonfire Collection's data\ds3). DS3's navmeshes are Havok files, so instead of
    /// the walkable-ground test only upward-facing surfaces are kept (ceilings face down, walls sideways).
    /// </summary>
    public static MapSource ReadDs3(string mapDir, string mapId)
    {
        var msb = MSB3.Read(Path.Combine(mapDir, "mapstudio", mapId + ".msb.dcx"));
        return Place(mapId,
            msb.Parts.MapPieces.Select(p => (p.ModelName, p.Position, p.Rotation, p.Scale)),
            model =>
            {
                string f = Path.Combine(mapDir, mapId, $"{mapId}_{model[1..]}.mapbnd.dcx");
                if (!File.Exists(f)) return null;
                var file = BND4.Read(f).Files.FirstOrDefault(x => x.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase));
                return file == null ? null : FLVER2.Read(file.Bytes);
            },
            msb.Parts.GetEntries().Where(p => p is not MSB3.Part.MapPiece).Select(p => p.Position).Concat(msb.Regions.GetEntries().Select(r => r.Position)),
            floors: null, minUp: 0.3f);
    }

    /// <summary>
    /// DS2 SotFS, unpacked (UXM; Bonfire Collection's data\ds2): map\mAA_BB_00_00\mAA_BB_00_00.msb places the models in
    /// model\map\mAA_BB_00_00.mapbhd/.mapbdt ({model}.flv.dcx), and the map's .ngp navmesh is the walkable ground.
    /// </summary>
    public static MapSource ReadDs2(string dataDir, string mapId)
    {
        var msb = MSB2.Read(Path.Combine(dataDir, "map", mapId, mapId + ".msb"));
        string bhd = Path.Combine(dataDir, "model", "map", mapId + ".mapbhd"), bdt = Path.Combine(dataDir, "model", "map", mapId + ".mapbdt");
        var files = File.Exists(bhd) && File.Exists(bdt)
            ? BXF4.Read(bhd, bdt).Files.GroupBy(f => Path.GetFileName(f.Name.Replace('\\', '/')), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase)
            : [];
        var walk = ReadDs2Navmesh(dataDir, mapId, msb);
        return Place(mapId,
            msb.Parts.MapPieces.Select(p => (p.ModelName, p.Position, p.Rotation, p.Scale)),
            model => files.TryGetValue(model + ".flv.dcx", out var f) ? FLVER2.Read(f.Bytes) : null,
            msb.Parts.GetEntries().Where(p => p is not MSB2.Part.MapPiece).Select(p => p.Position).Concat(msb.Regions.GetEntries().Select(r => r.Position)),
            walk.TriangleCount > 0 ? new Floors(walk) : null);
    }

    /// <summary>
    /// DS2's navmesh (map\mAA_BB_00_00\mAA_BB_00_00.ngp). Its vertices are relative to the MSB's navmesh parts, which
    /// all sit at one place per map (e.g. m10_10 at 208, 10, -133), so they are moved by the first part's transform.
    /// </summary>
    public static MapGeometry ReadDs2Navmesh(string dataDir, string mapId, MSB2? msb = null)
    {
        string path = Path.Combine(dataDir, "map", mapId, mapId + ".ngp");
        if (!File.Exists(path)) return new MapGeometry(mapId, []);
        msb ??= MSB2.Read(Path.Combine(dataDir, "map", mapId, mapId + ".msb"));
        var part = msb.Parts.GetEntries().OfType<MSB2.Part.Navmesh>().FirstOrDefault();
        var m = part == null ? Matrix4x4.Identity : Transform(part.Position, part.Rotation, part.Scale);
        var ngp = NGP.Read(path);
        var tris = new List<float>();
        foreach (var mesh in ngp.Meshes)
            foreach (var f in mesh.Faces)
                foreach (var vi in new[] { f.V1, f.V2, f.V3 })
                {
                    var v = Vector3.Transform(mesh.Vertices[vi], m);
                    tris.AddRange([v.X, v.Y, v.Z]);
                }
        return new MapGeometry(mapId, tris.ToArray());
    }

    /// <summary>
    /// Places every map piece's model and keeps the triangles a top-down map wants: near where the area is played (every
    /// placed character, object and region; sky domes and far scenery reach kilometres past it), and either near walkable
    /// ground (<paramref name="floors"/>) or facing up at least <paramref name="minUp"/>.
    /// </summary>
    const float MaxEdge2 = 18f * 18f;

    static MapSource Place(string mapId, IEnumerable<(string Model, Vector3 Position, Vector3 Rotation, Vector3 Scale)> pieces,
        Func<string, FLVER2?> loadModel, IEnumerable<Vector3> playPoints, Floors? floors, float minUp = -2)
    {
        var reach = new PlayArea(playPoints);
        var list = pieces.ToList();
        var (minX, minZ, maxX, maxZ) = reach.Extent();
        return new MapSource(mapId, minX, minZ, maxX, maxZ, sink =>
        {
            // A model is kept in memory only while later pieces still use it.
            var uses = list.GroupBy(p => p.Model).ToDictionary(g => g.Key, g => g.Count());
            var models = new Dictionary<string, List<(Vector3[] Pos, List<int> Tris)>?>();
            foreach (var piece in list)
            {
                if (!models.TryGetValue(piece.Model, out var model))
                    models[piece.Model] = model = loadModel(piece.Model) is { } flver ? Load(flver) : null;
                if (--uses[piece.Model] == 0) models[piece.Model] = null;
                if (model == null) continue;
                var m = Transform(piece.Position, piece.Rotation, piece.Scale);
                foreach (var (pos, idx) in model)
                    for (int i = 0; i + 2 < idx.Count; i += 3)
                    {
                        var a = Vector3.Transform(pos[idx[i]], m);
                        var b = Vector3.Transform(pos[idx[i + 1]], m);
                        var c = Vector3.Transform(pos[idx[i + 2]], m);
                        if (!float.IsFinite(a.X + a.Y + a.Z + b.X + b.Y + b.Z + c.X + c.Y + c.Z)) continue;
                        var mid = (a + b + c) / 3;
                        if (!reach.Contains(mid)) continue;
                        // Only what lies on or just above ground you can walk on: drops ceilings, cliffs and far scenery.
                        if (floors != null && !floors.Near(mid)) continue;
                        if (minUp > -1)
                        {
                            // Backdrop cliffs and far scenery are a few huge triangles; level geometry is finely cut.
                            if (Vector3.DistanceSquared(a, b) > MaxEdge2 || Vector3.DistanceSquared(b, c) > MaxEdge2 || Vector3.DistanceSquared(c, a) > MaxEdge2) continue;
                            // FromSoftware winds faces so that this normal points down on a floor: a ceiling's underside
                            // (same plane, other winding) and walls are dropped.
                            var n = Vector3.Cross(b - a, c - a);
                            float len = n.Length();
                            if (len < 1e-6f || -n.Y / len < minUp) continue;
                        }
                        sink(a, b, c);
                    }
            }
        });
    }

    /// <summary>
    /// The map's navmesh (map\mAA_BB_00_00\mAA_BB_00_00.nvmbnd.dcx, one .nvm per MSB navmesh part): exactly the ground
    /// characters can walk on.
    /// </summary>
    public static MapGeometry ReadDsrNavmesh(string mapDir, string mapId, MSB1? msb = null)
    {
        msb ??= MSB1.Read(Path.Combine(mapDir, "MapStudio", mapId + ".msb"));
        string bndPath = Path.Combine(mapDir, mapId, mapId + ".nvmbnd.dcx");
        var tris = new List<float>();
        if (!File.Exists(bndPath)) return new MapGeometry(mapId, []);
        var bnd = BND3.Read(bndPath);
        // Binder names are Windows paths (N:\FRPG\...\n1000B1A10.nvm), so split on the backslash on every OS.
        var files = bnd.Files.GroupBy(f => Path.GetFileNameWithoutExtension(f.Name[(f.Name.LastIndexOf('\\') + 1)..]), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var part in msb.Parts.Navmeshes)
        {
            string key = $"{part.ModelName}A{mapId.Substring(1, 2)}";
            if (!files.TryGetValue(key, out var file)) continue;
            var nvm = NVM.Read(file.Bytes);
            var m = Transform(part.Position, part.Rotation, part.Scale);
            foreach (var t in nvm.Triangles)
                foreach (var vi in new[] { t.VertexIndex1, t.VertexIndex2, t.VertexIndex3 })
                {
                    var v = Vector3.Transform(nvm.Vertices[vi], m);
                    tris.AddRange([v.X, v.Y, v.Z]);
                }
        }
        return new MapGeometry(mapId, tris.ToArray());
    }

    /// <summary>Highest-detail face set of every mesh.</summary>
    static List<(Vector3[], List<int>)> Load(FLVER2 flver)
    {
        var meshes = new List<(Vector3[], List<int>)>();
        foreach (var mesh in flver.Meshes)
        {
            var fs = mesh.FaceSets.FirstOrDefault(f => (f.Flags & (FLVER2.FaceSet.FSFlags.LodLevel1 | FLVER2.FaceSet.FSFlags.LodLevel2 | FLVER2.FaceSet.FSFlags.MotionBlur)) == 0)
                ?? mesh.FaceSets.FirstOrDefault();
            if (fs == null) continue;
            meshes.Add((mesh.Vertices.Select(v => v.Position).ToArray(), fs.Triangulate(mesh.Vertices.Count < ushort.MaxValue)));
        }
        return meshes;
    }

    /// <summary>MSB part transform: scale, then rotations X, Z, Y in degrees, then position (as DSMapStudio places parts).</summary>
    public static Matrix4x4 Transform(Vector3 position, Vector3 rotationDeg, Vector3 scale)
    {
        const float r = MathF.PI / 180f;
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationX(rotationDeg.X * r) * Matrix4x4.CreateRotationZ(rotationDeg.Z * r)
            * Matrix4x4.CreateRotationY(rotationDeg.Y * r) * Matrix4x4.CreateTranslation(position);
    }

    /// <summary>Cells of <see cref="Cell"/> metres (x/z) around the given points, grown by <see cref="Margin"/> cells.</summary>
    sealed class PlayArea
    {
        const float Cell = 10f;
        const int Margin = 6;
        readonly HashSet<(int, int)> _cells = [];

        public PlayArea(IEnumerable<Vector3> points)
        {
            foreach (var p in points)
            {
                if (!float.IsFinite(p.X + p.Z) || p == Vector3.Zero) continue;
                int cx = (int)MathF.Floor(p.X / Cell), cz = (int)MathF.Floor(p.Z / Cell);
                for (int dx = -Margin; dx <= Margin; dx++)
                    for (int dz = -Margin; dz <= Margin; dz++)
                        if (dx * dx + dz * dz <= Margin * Margin) _cells.Add((cx + dx, cz + dz));
            }
        }

        public bool Contains(Vector3 p) => _cells.Contains(((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Z / Cell)));

        /// <summary>World x/z rectangle around every cell.</summary>
        public (float MinX, float MinZ, float MaxX, float MaxZ) Extent() => _cells.Count == 0 ? (0, 0, 0, 0) :
            (_cells.Min(c => c.Item1) * Cell, _cells.Min(c => c.Item2) * Cell, (_cells.Max(c => c.Item1) + 1) * Cell, (_cells.Max(c => c.Item2) + 1) * Cell);
    }

    /// <summary>Walkable ground heights on a 1 m grid (grown by two cells), to keep only level geometry near it.</summary>
    sealed class Floors
    {
        const float Cell = 1f, Below = 1.5f, Above = 4f;
        readonly Dictionary<(int, int), List<float>> _cells = new();

        public Floors(MapGeometry walk)
        {
            var td = TopDown.For([walk], Cell, 0);
            for (int y = 0; y < td.Height; y++)
                for (int x = 0; x < td.Width; x++)
                    for (int k = 0; k < TopDown.Layers; k++)
                    {
                        float h = td.Heights[k][y * td.Width + x];
                        if (h == TopDown.Empty) break;
                        float wx = td.MinX + (x + 0.5f) * Cell, wz = td.MaxZ - (y + 0.5f) * Cell;
                        for (int dx = -2; dx <= 2; dx++)
                            for (int dz = -2; dz <= 2; dz++)
                            {
                                var key = (Key(wx) + dx, Key(wz) + dz);
                                if (!_cells.TryGetValue(key, out var list)) _cells[key] = list = [];
                                list.Add(h);
                            }
                    }
        }

        static int Key(float v) => (int)MathF.Floor(v / Cell);

        public bool Near(Vector3 p) =>
            _cells.TryGetValue((Key(p.X), Key(p.Z)), out var list) && list.Exists(h => p.Y >= h - Below && p.Y <= h + Above);
    }
}
