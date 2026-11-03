using System.Globalization;
using System.Numerics;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Hubs;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// One row of data/codex/seats.tsv (tools/NpcSeats): an NPC the game seats on a map object, the object's archive and its
/// placement relative to the NPC's root (FromSoftware space), and the sitting clip whose first frame
/// data/ref/poses/seats holds.
/// </summary>
/// <param name="Crop">A seat built into a map piece (a throne): only the piece's triangles within <c>Radius</c> m (X/Z) of the
/// NPC's root and between <c>Low</c> and <c>High</c> m over it are drawn. Null for an object, drawn whole.</param>
public sealed record CodexSeat(Game Game, string Chr, int? CharaInit, string Map, string Model, string File, Vector3 Translation,
    Vector3 RotationDegrees, float Scale, string Clip, (float Radius, float Low, float High)? Crop = null)
{
    /// <summary>Sitting on the ground, no seat ("-"): the sitting pose alone, so the body rests on the floor instead of standing.</summary>
    public bool OnGround => Model == "-";

    /// <summary>The sitting pose's table in data/ref/poses/seats: per chr, or per clip for armoured humans (all c0000).</summary>
    public string PoseFile => $"{Game.ToString().ToLowerInvariant()}-{Chr}{(Chr == "c0000" ? "-" + new string(Clip.Split('_').Last().TakeWhile(char.IsDigit).ToArray()).TrimStart('0') : "")}.tsv";

    /// <summary>
    /// The seat's model placed in the NPC's root space (Godot axes), cut down to <see cref="Crop"/> for a map piece, and
    /// hanging from no bone (it stays put however the body is skinned).
    /// </summary>
    public PartModel Place(PartModel seat)
    {
        var placement = Placement;
        var meshes = new List<PartMesh>();
        foreach (var m in seat.Meshes)
        {
            var pos = (float[])m.Positions.Clone();
            var nrm = (float[])m.Normals.Clone();
            var tan = (float[])m.Tangents.Clone();
            for (int i = 0; i < m.VertexCount; i++)
            {
                var p = Vector3.Transform(new Vector3(pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]), placement);
                pos[i * 3] = p.X; pos[i * 3 + 1] = p.Y; pos[i * 3 + 2] = p.Z;
                if (i * 3 + 2 < nrm.Length)
                {
                    var n = Vector3.TransformNormal(new Vector3(nrm[i * 3], nrm[i * 3 + 1], nrm[i * 3 + 2]), placement);
                    if (n.LengthSquared() > 1e-12f) n = Vector3.Normalize(n);
                    nrm[i * 3] = n.X; nrm[i * 3 + 1] = n.Y; nrm[i * 3 + 2] = n.Z;
                }
                if (i * 4 + 3 < tan.Length)
                {
                    var t = Vector3.TransformNormal(new Vector3(tan[i * 4], tan[i * 4 + 1], tan[i * 4 + 2]), placement);
                    if (t.LengthSquared() > 1e-12f) t = Vector3.Normalize(t);
                    tan[i * 4] = t.X; tan[i * 4 + 1] = t.Y; tan[i * 4 + 2] = t.Z;
                }
            }
            var indices = m.Indices;
            if (Crop is var (r, low, high))
            {
                bool Inside(int v) => pos[v * 3] * pos[v * 3] + pos[v * 3 + 2] * pos[v * 3 + 2] <= r * r && pos[v * 3 + 1] >= low && pos[v * 3 + 1] <= high;
                var kept = new List<int>();
                for (int t = 0; t + 2 < indices.Length; t += 3)
                    if (Inside(indices[t]) && Inside(indices[t + 1]) && Inside(indices[t + 2])) kept.AddRange(indices.AsSpan(t, 3).ToArray());
                if (kept.Count == 0) continue;
                // Only the vertices the kept triangles use: the rest of the piece would still count in the mesh's bounds,
                // and the stage would frame the whole map piece around a speck of an NPC.
                var used = kept.Distinct().Order().ToArray();
                var remap = new Dictionary<int, int>();
                for (int i = 0; i < used.Length; i++) remap[used[i]] = i;
                float[] Take(float[] a, int width) => a.Length < m.VertexCount * width ? a
                    : used.SelectMany(v => a.AsSpan(v * width, width).ToArray()).ToArray();
                meshes.Add(m with
                {
                    Positions = Take(pos, 3), Normals = Take(nrm, 3), Tangents = Take(tan, 4), Uvs = Take(m.Uvs, 2),
                    LightUvs = m.LightUvs == null ? null : Take(m.LightUvs, 2), LayerUvs = m.LayerUvs == null ? null : Take(m.LayerUvs, 2),
                    Colors = m.Colors == null ? null : Take(m.Colors, 4),
                    Indices = kept.Select(v => remap[v]).ToArray(),
                    Bones = Enumerable.Repeat(-1, used.Length * 4).ToArray(), Weights = new float[used.Length * 4],
                });
                continue;
            }
            meshes.Add(m with
            {
                Positions = pos, Normals = nrm, Tangents = tan, Indices = indices,
                Bones = Enumerable.Repeat(-1, m.VertexCount * 4).ToArray(), Weights = new float[m.VertexCount * 4],
            });
        }
        return new PartModel { Name = seat.Name, Meshes = meshes, Materials = seat.Materials, Textures = seat.Textures };
    }

    /// <summary>The seat's placement in the NPC's root space, Godot's axes (X mirrored, as <see cref="PartMesh"/> is).</summary>
    public Matrix4x4 Placement
    {
        get
        {
            const float rad = MathF.PI / 180f;
            var r = RotationDegrees * rad;
            // As the MSB places it: scale, then X, Z and Y turns, then the position.
            var fs = Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateRotationX(r.X) * Matrix4x4.CreateRotationZ(r.Z)
                     * Matrix4x4.CreateRotationY(r.Y) * Matrix4x4.CreateTranslation(Translation);
            var flip = Matrix4x4.CreateScale(-1, 1, 1);
            return flip * fs * flip;
        }
    }
}

/// <summary>data/codex/seats.tsv: the NPCs the Codex stage seats, by game and chr (or CharaInit row for humans).</summary>
public sealed class CodexSeats
{
    readonly Dictionary<(Game, string), CodexSeat> _byChr = new();
    readonly Dictionary<(Game, int), CodexSeat> _byInit = new();

    public CodexSeats(string? tablePath)
    {
        if (tablePath == null || !File.Exists(tablePath)) return;
        foreach (var line in File.ReadLines(tablePath).Skip(1))
        {
            var f = line.Split('\t');
            if (f.Length < 15 || f[0].StartsWith('#')) continue;
            Game? game = f[0] switch { "dsr" => Game.Dsr, "ds2" => Game.Ds2, "ds3" => Game.Ds3, _ => null };
            if (game == null) continue;
            static float F(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
            var seat = new CodexSeat(game.Value, f[1].Trim(), int.TryParse(f[2], out int init) ? init : null, f[4].Trim(), f[5].Trim(), f[6].Trim(),
                new Vector3(F(f[7]), F(f[8]), F(f[9])), new Vector3(F(f[10]), F(f[11]), F(f[12])), f[13].Trim() is { Length: > 0 } s ? F(s) : 1, f[14].Trim(),
                f.Length > 15 && f[15].Split(' ') is { Length: 3 } c ? (F(c[0]), F(c[1]), F(c[2])) : null);
            if (seat.CharaInit is int i) _byInit.TryAdd((seat.Game, i), seat);
            else _byChr.TryAdd((seat.Game, seat.Chr), seat);
        }
    }

    public int Count => _byChr.Count + _byInit.Count;

    public IEnumerable<CodexSeat> All => _byChr.Values.Concat(_byInit.Values);

    /// <summary>The seat of a creature NPC (its chr), or null.</summary>
    public CodexSeat? ForChr(Game game, string chr) => _byChr.TryGetValue((game, chr), out var s) ? s : null;

    /// <summary>
    /// The seat of an armoured human (their CharaInitParam row), or null. An NPC's later looks are the rows after their
    /// first (DS3's Siegward: 26200 on his Codex page, 26201 where he sits), so a row of the same ten counts too.
    /// </summary>
    public CodexSeat? ForHuman(Game game, int charaInit) =>
        _byInit.TryGetValue((game, charaInit), out var s) ? s
        : _byInit.Where(kv => kv.Key.Item1 == game && kv.Key.Item2 / 10 == charaInit / 10).OrderBy(kv => kv.Key.Item2).Select(kv => kv.Value).FirstOrDefault();

    /// <summary>
    /// The seat object's model, textured as the map draws it: DS3's object binders carry their textures; DSR's and DS2's
    /// take theirs from the map's texture archives (DSR map\mAA\*.tpfbhd, DS2 model\map\tAA_BB_00_00.tpfbhd).
    /// <paramref name="dataDirs"/>: the game's data folders (DS3 unpacked folders, DSR install, DS2 unpacked folders).
    /// Null when the files are missing.
    /// </summary>
    public static PartModel? LoadModel(CodexSeat seat, IEnumerable<string> dataDirs)
    {
        if (seat.OnGround) return null;
        var dirs = dataDirs.ToList();
        string? file = dirs.Select(d => Path.Combine(d, seat.File.Replace('\\', Path.DirectorySeparatorChar))).FirstOrDefault(File.Exists);
        if (file == null) return null;
        try
        {
            // DS3 objects keep most textures in their map area's archives (map\m30\m30_*.tpfbhd), the object's own area
            // (o30xxxx: m30) as well as the map's.
            var headers = seat.Game switch
            {
                Game.Ds3 => new[] { seat.Map[..3], "m" + seat.Model.Substring(1, 2) }.Distinct()
                    .SelectMany(a => dirs.Select(d => Path.Combine(d, "map", a)).Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, $"{a}_*.tpfbhd"))),
                Game.Dsr => dirs.Select(d => Path.Combine(d, "map", seat.Map[..3])).Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.tpfbhd")),
                _ => dirs.Select(d => Path.Combine(d, "model", "map", "t" + seat.Map[1..] + ".tpfbhd")).Where(File.Exists),
            };
            using var textures = new HubMaps.TextureArchive(headers.GroupBy(Path.GetFileName).Select(g => g.First()));
            // DSR's map pieces are loose .flver.dcx files; everything else is a binder.
            bool loose = file.EndsWith(".flver.dcx", StringComparison.OrdinalIgnoreCase);
            var flver = loose ? FLVER2.Read(file) : FLVER2.Read((PartModel.FlverOf(PartModel.ReadBinder(file)) ?? throw new InvalidDataException("no .flver")).Bytes);
            var wanted = flver.Materials.SelectMany(m => m.Textures)
                .Select(t => Path.GetFileNameWithoutExtension((t.Path ?? "").Replace('\\', '/')).ToLowerInvariant()).Where(n => n.Length > 0);
            return loose ? PartModel.FromFlver(seat.Model, flver, textures.Get(wanted)) : PartModel.ReadPartsbnd(file, textures.Get(wanted), rigidInModelSpace: true);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException or IndexOutOfRangeException)
        {
            return null;
        }
    }
}
