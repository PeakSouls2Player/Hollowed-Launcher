using System.Collections.Concurrent;
using System.Numerics;
using DSCollection.Core.Model;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// The 3D models of the bosses on the Bosses page, read from the player's own game data (nothing ships with the
/// launcher). data/bosses/models.tsv names each boss's chr model(s), from Smithbox's character aliases; a fight with
/// several bosses (Ornstein and Smough) lists them all and they stand side by side.
/// </summary>
/// <remarks>
/// Where each game keeps them: DSR's install, chr\cXXXX.chrbnd.dcx with its textures in chr\cXXXX.chrtpfbdt (header
/// .chrtpfbhd inside the chrbnd); DS2's unpacked model\chr\cXXXX.bnd (cXXXX.flv) with cXXXX.texbnd beside it; DS3's
/// unpacked chr\cXXXX.chrbnd.dcx with cXXXX.texbnd.dcx (DLC bosses come from DLC1/DLC2, unpacked to data\ds3-dlc).
/// Models are drawn in their bind pose.
/// </remarks>
public sealed partial class BossModels
{
    readonly IReadOnlyDictionary<Game, IReadOnlyList<string>> _chrDirs;
    readonly Dictionary<(Game, string), BossModelEntry> _table;
    readonly ConcurrentDictionary<(Game, string), PartModel?> _chrCache = new();
    readonly ConcurrentDictionary<(Game, string), IReadOnlyDictionary<string, byte[]>> _texCache = new();
    readonly Func<Game, NpcDisplayMasks?> _masks;
    readonly string?[] _poseDirs;

    /// <param name="chrDirs">Per game, folders that hold the chr files directly (…\chr), searched in order.</param>
    /// <param name="tablePath">data/bosses/models.tsv.</param>
    /// <param name="masks">Each game's NpcParam display masks (which #NN# meshes a boss shows), when known.</param>
    /// <param name="poseDir">data/ref/poses/bosses: mid-attack poses per chr; null draws the bind pose.</param>
    /// <param name="fallbackPoseDir">Searched when <paramref name="poseDir"/> has no table for a chr (the Codex's own
    /// poses first, then a boss's).</param>
    public BossModels(IReadOnlyDictionary<Game, IReadOnlyList<string>> chrDirs, string? tablePath, Func<Game, NpcDisplayMasks?>? masks = null, string? poseDir = null,
        string? fallbackPoseDir = null)
    {
        _chrDirs = chrDirs;
        _masks = masks ?? (_ => null);
        _poseDirs = [poseDir, fallbackPoseDir];
        _table = tablePath != null && File.Exists(tablePath) ? ReadTable(tablePath) : new();
    }

    public BossModelEntry? Entry(Game game, string bossId) => _table.TryGetValue((game, bossId), out var e) ? e : null;

    /// <summary>
    /// The boss (or the fight's bosses side by side) as one part, feet on Y = 0, centred, facing -Z like the player
    /// models. Null when the table has no model for it or the game data is missing.
    /// </summary>
    public BossModel? Load(Game game, string bossId) =>
        Entry(game, bossId) is { } entry ? LoadModels(game, $"{game}_{bossId}", entry.Models) : null;

    /// <summary>Any chr models side by side, shown, textured and posed as a boss's are (the Codex's enemies). Null when none load.</summary>
    /// <remarks>
    /// A chr may name the #NN# mesh groups it shows, overriding NpcParam: "c5020[0]" and "c5020[9]" are the Demon in Pain
    /// and the Demon from Below (one model, one group each); "c5250[0]" is Lorian with Lothric on his back (phase two).
    /// </remarks>
    public BossModel? LoadModels(Game game, string name, IReadOnlyList<string> chrs)
    {
        var parts = chrs.Select(m => (Part: LoadChr(game, ChrOf(m)), Groups: GroupsOf(m))).Where(x => x.Part != null)
            .Select(x => Posed(game, Textured(Shown(game, x.Part!, x.Groups)))).ToList();
        if (parts.Count == 0) return null;
        var merged = SideBySide(name, parts);
        var (min, max) = Bounds(merged);
        return new BossModel(merged, max - min, parts.Count < chrs.Count);
    }

    /// <summary>The chr of a models.tsv entry: "c5020[9]" is c5020.</summary>
    static string ChrOf(string entry) => entry.IndexOf('[') is int at and > 0 ? entry[..at] : entry;

    /// <summary>The mesh groups a models.tsv entry names ("c5020[0,2]"), or null to follow NpcParam.</summary>
    static IReadOnlySet<int>? GroupsOf(string entry)
    {
        int at = entry.IndexOf('[');
        if (at < 0 || !entry.EndsWith(']')) return null;
        return entry[(at + 1)..^1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(g => int.TryParse(g, out int n) ? n : -1).Where(n => n >= 0).ToHashSet();
    }

    /// <summary>One chr model, in its bind pose, with every texture its files hold.</summary>
    public PartModel? LoadChr(Game game, string chr)
    {
        // Boss textures run to tens of MB each; keep the last few bosses, not all ninety.
        if (_chrCache.Count > CacheLimit) _chrCache.Clear();
        if (_texCache.Count > CacheLimit) _texCache.Clear();
        return _chrCache.GetOrAdd((game, chr), _ => ReadChrSafe(game, chr));
    }

    const int CacheLimit = 12;

    PartModel? ReadChrSafe(Game game, string chr)
    {
        try { return ReadChr(game, chr); }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException
                                       or IndexOutOfRangeException or ArgumentOutOfRangeException or IOException) { return null; }
    }

    /// <summary>
    /// The boss caught mid-attack: data/ref/poses/bosses/&lt;game&gt;-&lt;chr&gt;.tsv (tools/BossPoses samples each boss's
    /// own first attack clip) skins the bind-pose vertices. Without a table the model stays in its bind pose.
    /// </summary>
    PartModel Posed(Game game, PartModel p)
    {
        var pose = PoseTable(game, p.Name);
        if (pose == null) return p;
        // The table is in FromSoftware space; the meshes are mirrored on X (PartMesh), so mirror the matrices too.
        var mirror = Matrix4x4.CreateScale(-1, 1, 1);
        var byNode = p.NodeNames.Select(n => pose.TryGetValue(n.Trim(), out var m) ? mirror * m * mirror : (Matrix4x4?)null).ToArray();
        // A bone the clip's skeleton does not have (cloth, hood and armour-plate bones the model adds) moves with its
        // nearest posed ancestor; left at its bind place, a crouching boss's hood or pauldrons floated above it.
        // Bones hung straight off the root that the clip leaves exactly where the root is (Iudex Gundyr's "XXX_" pauldrons
        // and waist plates, which the game's cloth and constraints tie to his arms and hips) count as unposed: kept with
        // the root, they stood where the bind pose stood, a metre above a crouching boss.
        for (int i = 0; i < byNode.Length; i++)
        {
            int up = i < p.NodeParents.Count ? p.NodeParents[i] : -1;
            if (byNode[i] is { } mine && up >= 0 && up < byNode.Length && byNode[up] is { } root
                && (up >= p.NodeParents.Count || p.NodeParents[up] < 0) && Same(mine, root))
                byNode[i] = null;
        }
        var own = (Matrix4x4?[])byNode.Clone();
        var centre = new Lazy<Vector3?[]>(() => BoneCentres(p));
        for (int i = 0; i < byNode.Length; i++)
        {
            if (own[i] != null) continue;
            int j = i < p.NodeParents.Count ? p.NodeParents[i] : -1;
            for (int d = 0; j >= 0 && j < own.Length && d < 256; j = j < p.NodeParents.Count ? p.NodeParents[j] : -1, d++)
                if (own[j] is { } up) { byNode[i] = up; break; }
            // Hung straight off the root: follow the posed bone whose skin sits nearest instead.
            bool rootOnly = j < 0 || (j < p.NodeParents.Count && p.NodeParents[j] < 0);
            if (rootOnly && centre.Value[i] is { } c)
            {
                float best = float.MaxValue;
                for (int k = 0; k < own.Length; k++)
                {
                    if (own[k] is not { } m || centre.Value[k] is not { } ck || (k < p.NodeParents.Count && p.NodeParents[k] < 0)) continue;
                    float dist = Vector3.DistanceSquared(c, ck);
                    if (dist < best) { best = dist; byNode[i] = m; }
                }
            }
        }
        var meshes = p.Meshes.Select(m =>
        {
            var pos = new float[m.Positions.Length];
            var nrm = new float[m.Normals.Length];
            var tan = (float[])m.Tangents.Clone();
            for (int i = 0; i < m.VertexCount; i++)
            {
                var v = new Vector3(m.Positions[i * 3], m.Positions[i * 3 + 1], m.Positions[i * 3 + 2]);
                var n = new Vector3(m.Normals[i * 3], m.Normals[i * 3 + 1], m.Normals[i * 3 + 2]);
                var t = new Vector3(m.Tangents[i * 4], m.Tangents[i * 4 + 1], m.Tangents[i * 4 + 2]);
                Vector3 pv = Vector3.Zero, pn = Vector3.Zero, pt = Vector3.Zero;
                float used = 0;
                for (int k = 0; k < 4; k++)
                {
                    int b = m.Bones[i * 4 + k];
                    float w = m.Weights[i * 4 + k];
                    if (w <= 0 || b < 0 || b >= byNode.Length || byNode[b] is not { } mat) continue;
                    pv += w * Vector3.Transform(v, mat);
                    pn += w * Vector3.TransformNormal(n, mat);
                    pt += w * Vector3.TransformNormal(t, mat);
                    used += w;
                }
                // Bones the table does not know keep their share of the bind position.
                if (used < 1) { pv += (1 - used) * v; pn += (1 - used) * n; pt += (1 - used) * t; }
                pos[i * 3] = pv.X; pos[i * 3 + 1] = pv.Y; pos[i * 3 + 2] = pv.Z;
                var nn = pn.LengthSquared() > 1e-12f ? Vector3.Normalize(pn) : n;
                nrm[i * 3] = nn.X; nrm[i * 3 + 1] = nn.Y; nrm[i * 3 + 2] = nn.Z;
                if (pt.LengthSquared() > 1e-12f) { var tt = Vector3.Normalize(pt); tan[i * 4] = tt.X; tan[i * 4 + 1] = tt.Y; tan[i * 4 + 2] = tt.Z; }
            }
            return m with { Positions = pos, Normals = nrm, Tangents = tan };
        }).ToList();
        return new PartModel { Name = p.Name, Meshes = meshes, Materials = p.Materials, Textures = p.Textures, NodeNames = p.NodeNames, NodeParents = p.NodeParents };
    }

    static bool Same(Matrix4x4 a, Matrix4x4 b)
    {
        for (int r = 0; r < 4; r++)
            for (int c = 0; c < 3; c++)
                if (MathF.Abs(a[r, c] - b[r, c]) > 1e-3f) return false;
        return true;
    }

    /// <summary>
    /// The weighted centre of the bind-pose skin each node mostly carries, for a node whose skin is a small piece of the
    /// model (a pauldron, a waist plate): null for a node that carries none, or a whole body (a rigid mesh's own node).
    /// </summary>
    static Vector3?[] BoneCentres(PartModel p)
    {
        int n = p.NodeNames.Count;
        var sum = new Vector3[n];
        var weight = new float[n];
        var min = Enumerable.Repeat(new Vector3(float.MaxValue), n).ToArray();
        var max = Enumerable.Repeat(new Vector3(float.MinValue), n).ToArray();
        Vector3 all0 = new(float.MaxValue), all1 = new(float.MinValue);
        foreach (var m in p.Meshes)
            for (int i = 0; i < m.VertexCount; i++)
            {
                var v = new Vector3(m.Positions[i * 3], m.Positions[i * 3 + 1], m.Positions[i * 3 + 2]);
                all0 = Vector3.Min(all0, v); all1 = Vector3.Max(all1, v);
                for (int k = 0; k < 4 && i * 4 + k < m.Weights.Length; k++)
                {
                    int b = m.Bones[i * 4 + k];
                    float w = m.Weights[i * 4 + k];
                    if (w < 0.5f || b < 0 || b >= n) continue;
                    sum[b] += w * v;
                    weight[b] += w;
                    min[b] = Vector3.Min(min[b], v); max[b] = Vector3.Max(max[b], v);
                }
            }
        var whole = all1 - all0;
        float largest = MathF.Max(whole.X, MathF.Max(whole.Y, whole.Z));
        return sum.Select((s, i) =>
        {
            if (weight[i] <= 0) return (Vector3?)null;
            var size = max[i] - min[i];
            return MathF.Max(size.X, MathF.Max(size.Y, size.Z)) < largest * 0.4f ? s / weight[i] : null;
        }).ToArray();
    }

    readonly ConcurrentDictionary<(Game, string), Dictionary<string, Matrix4x4>?> _poses = new();

    Dictionary<string, Matrix4x4>? PoseTable(Game game, string chr) => _poses.GetOrAdd((game, chr), _ =>
    {
        string file = $"{(game == Game.Dsr ? "dsr" : game == Game.Ds2 ? "ds2" : "ds3")}-{chr}.tsv";
        string? path = _poseDirs.OfType<string>().Select(d => Path.Combine(d, file)).FirstOrDefault(File.Exists);
        if (path == null) return null;
        var table = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        foreach (var line in File.ReadLines(path))
        {
            if (line.StartsWith('#') || line.Length == 0) continue;
            var f = line.Split('\t');
            if (f.Length < 2) continue;
            var v = f[1].Split(' ').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            if (v.Length < 12) continue;
            table[f[0]] = new Matrix4x4(v[0], v[1], v[2], 0, v[3], v[4], v[5], 0, v[6], v[7], v[8], 0, v[9], v[10], v[11], 1);
        }
        return table;
    });

    /// <summary>
    /// The stage's starting turn (degrees) that tools/BossPoses suggested for a chr's pose, from its table's
    /// "readability: ... view_yaw N" line (a 3/4 view where the face reads better); 0 when it has none.
    /// </summary>
    public float PoseViewYaw(Game game, string chr)
    {
        string file = $"{(game == Game.Dsr ? "dsr" : game == Game.Ds2 ? "ds2" : "ds3")}-{chr}.tsv";
        string? path = _poseDirs.OfType<string>().Select(d => Path.Combine(d, file)).FirstOrDefault(File.Exists);
        if (path == null) return 0;
        foreach (var line in File.ReadLines(path))
        {
            if (!line.StartsWith('#')) break;
            int at = line.IndexOf("view_yaw ", StringComparison.Ordinal);
            if (at >= 0 && float.TryParse(line[(at + 9)..].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float yaw))
                return yaw;
        }
        return 0;
    }

    /// <summary>
    /// Drops the #NN# meshes the boss does not show: alternate weapons and phase pieces (Soul of Cinder's five weapon
    /// forms, Midir's crystal beam). NpcParam's modelDispMaskNN says which show; without it, only the lowest group.
    /// </summary>
    PartModel Shown(Game game, PartModel p, IReadOnlySet<int>? groups = null)
    {
        if (!p.Meshes.Any(m => m.MaskGroup >= 0)) return p;
        IReadOnlySet<int>? visible = groups ?? (int.TryParse(p.Name.AsSpan(1), out int chr) ? _masks(game)?.Visible(chr) : null);
        visible ??= new HashSet<int> { p.Meshes.Where(m => m.MaskGroup >= 0).Min(m => m.MaskGroup) };
        var meshes = p.Meshes.Where(m => m.MaskGroup < 0 || visible.Contains(m.MaskGroup)).ToList();
        // A default row that shows nothing at all (Demon Prince's) is not what the fight shows: take the lowest group.
        if (meshes.Count == 0)
        {
            int lowest = p.Meshes.Where(m => m.MaskGroup >= 0).Min(m => m.MaskGroup);
            meshes = p.Meshes.Where(m => m.MaskGroup == lowest).ToList();
        }
        return new PartModel { Name = p.Name, Meshes = meshes, Materials = p.Materials, Textures = p.Textures, NodeNames = p.NodeNames, NodeParents = p.NodeParents };
    }

    /// <summary>
    /// Drops meshes whose albedo is in none of the game's files while the rest of the model has its own: effect layers
    /// the game's shaders draw (the Ancient Wyvern's spirit body, c3140_jarei_*), which would otherwise draw flat grey.
    /// </summary>
    static PartModel Textured(PartModel p)
    {
        bool Bare(PartMesh m) => m.Material >= p.Materials.Count || p.Materials[m.Material].Albedo == null;
        if (!p.Meshes.Any(Bare) || p.Meshes.All(Bare)) return p;
        return new PartModel { Name = p.Name, Meshes = p.Meshes.Where(m => !Bare(m)).ToList(), Materials = p.Materials, Textures = p.Textures, NodeNames = p.NodeNames, NodeParents = p.NodeParents };
    }

    /// <summary>The binder holding a chr's model: DSR and DS3 .chrbnd.dcx, DS2 .bnd.</summary>
    IBinder? ReadChrbnd(Game game, string chr) => game switch
    {
        Game.Dsr => Find(game, chr + ".chrbnd.dcx") is { } p ? BND3.Read(p) : null,
        Game.Ds2 => Find(game, chr + ".bnd") is { } p ? BND4.Read(p) : null,
        _ => Find(game, chr + ".chrbnd.dcx") is { } p ? BND4.Read(p) : null,
    };

    /// <summary>
    /// Every texture a chr's own files hold: TPFs inside its chrbnd, DSR's external .chrtpfbdt (header in the
    /// chrbnd), DS2's .texbnd and DS3's .texbnd.dcx. Some chrs only carry textures (DSR c2239 for the Asylum,
    /// Stray and Firesage demons; DS3 c5019 for the Nameless King).
    /// </summary>
    IReadOnlyDictionary<string, byte[]> ReadTextures(Game game, string chr) => _texCache.GetOrAdd((game, chr), _ =>
    {
        var textures = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (ReadChrbnd(game, chr) is { } bnd)
            {
                AddTpfs(bnd, textures);
                var bhd = bnd.Files.FirstOrDefault(f => f.Name.EndsWith(".chrtpfbhd", StringComparison.OrdinalIgnoreCase));
                if (bhd != null && Find(game, chr + ".chrtpfbdt") is { } bdt) AddTpfs(BXF3.Read(bhd.Bytes, bdt), textures);
            }
            string? tex = game switch { Game.Ds2 => Find(game, chr + ".texbnd"), Game.Ds3 => Find(game, chr + ".texbnd.dcx"), _ => null };
            if (tex != null) AddTpfs(BND4.Read(tex), textures);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException or IOException) { }
        return textures;
    });

    static readonly System.Text.RegularExpressions.Regex ChrInPath = new(@"[\\/]chr[\\/](c\d{4})[\\/]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    PartModel? ReadChr(Game game, string chr)
    {
        if (ReadChrbnd(game, chr) is not { } bnd) return null;
        // The full model is cXXXX.flver (DS2: .flv); skip other FLVERs in the binder (DS2's _s shadow mesh).
        var file = bnd.Files.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f.Name.Replace('\\', '/')).Equals(chr, StringComparison.OrdinalIgnoreCase)
                                                 && (f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)))
                   ?? PartModel.FlverOf(bnd);
        if (file == null) return null;
        var flver = FLVER2.Read(file.Bytes);
        BakeRigidMeshes(flver);
        // Its own textures first, then those of every other chr its materials point at (…\chr\c5019\tex\…).
        var textures = new Dictionary<string, byte[]>(ReadTextures(game, chr), StringComparer.OrdinalIgnoreCase);
        var others = flver.Materials.SelectMany(m => m.Textures).Select(t => ChrInPath.Match(t.Path ?? ""))
            .Where(m => m.Success).Select(m => m.Groups[1].Value.ToLowerInvariant()).Where(c => c != chr).Distinct();
        foreach (var other in others)
            foreach (var (k, v) in ReadTextures(game, other)) textures.TryAdd(k, v);
        // A few skins live in no chr at all. DS2's NPC faces (Vendrick's FG_2001_A_Z2) are in the shared
        // parts\common.commonbnd.dcx; DS3's Ancient Wyvern (c3141) wears the dead wyvern object's (o302595_c3140_*,
        // in map\m33\m33_0003.tpfbhd). Whatever the chr files lack is looked up there.
        var missing = flver.Materials.SelectMany(m => m.Textures)
            .Where(t => SurfaceParams.Any(p => t.ParamName.Contains(p, StringComparison.OrdinalIgnoreCase)))
            .Select(t => Path.GetFileNameWithoutExtension((t.Path ?? "").Replace('\\', '/')).ToLowerInvariant())
            .Where(k => k.Length > 0 && !k.StartsWith("systex_") && !k.StartsWith("dummy") && !textures.ContainsKey(k)).Distinct().ToList();
        if (missing.Count > 0 && Beside(game, Path.Combine("parts", "common.commonbnd.dcx")).Where(File.Exists).FirstOrDefault() is { } common)
        {
            try
            {
                var shared = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                AddTpfs(BND4.Read(common), shared);
                foreach (var k in missing) if (shared.TryGetValue(k, out var v)) textures.TryAdd(k, v);
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException or IOException) { }
            missing.RemoveAll(textures.ContainsKey);
        }
        if (missing.Count > 0 && MapTextureBanks(game) is { Count: > 0 } banks)
        {
            try
            {
                using var archive = new Hubs.HubMaps.TextureArchive(banks);
                foreach (var (k, v) in archive.Get(missing)) textures.TryAdd(k.ToLowerInvariant(), v);
            }
            // A bank that will not read costs only its textures, never the model.
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException or IOException) { }
        }
        return PartModel.FromFlver(chr, flver, textures);
    }

    static readonly string[] SurfaceParams = ["Diffuse", "Albedo", "Bumpmap", "Normal", "Specular", "Reflectance"];

    /// <summary>A path beside each chr folder (in its parent), per chr folder of the game.</summary>
    IEnumerable<string> Beside(Game game, string relative) => _chrDirs.TryGetValue(game, out var dirs)
        ? dirs.Select(d => Path.Combine(Path.GetDirectoryName(d.TrimEnd('\\', '/')) ?? d, relative))
        : [];

    /// <summary>The map texture archives beside each chr folder (…\map\mNN\*.tpfbhd), baked-light ones left out.</summary>
    IReadOnlyList<string> MapTextureBanks(Game game) => Beside(game, "map").Where(Directory.Exists)
        .SelectMany(m => Directory.GetFiles(m, "*.tpfbhd", SearchOption.AllDirectories))
        .Where(f => !Path.GetFileName(f).StartsWith("gi_", StringComparison.OrdinalIgnoreCase))
        .GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

    static void AddTpfs(IBinder bnd, Dictionary<string, byte[]> textures)
    {
        foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".tpf.dcx", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                foreach (var t in TPF.Read(f.Bytes).Textures) textures.TryAdd(t.Name.ToLowerInvariant(), t.Bytes);
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException) { }
        }
    }

    /// <summary>
    /// Meshes without bone weights store their vertices in their bone's space (DS1 mostly; armour plates and
    /// rigid props in the others). Move them into model space so the bind pose draws whole.
    /// </summary>
    static void BakeRigidMeshes(FLVER2 flver)
    {
        var world = new Matrix4x4[flver.Nodes.Count];
        for (int i = 0; i < flver.Nodes.Count; i++)
        {
            var m = Matrix4x4.Identity;
            int d = 0;
            for (int j = i; j >= 0 && j < flver.Nodes.Count && d < 256; j = flver.Nodes[j].ParentIndex, d++)
                m *= flver.Nodes[j].ComputeLocalTransform();
            world[i] = m;
        }
        foreach (var mesh in flver.Meshes)
        {
            if (mesh.UseBoneWeights) continue;
            foreach (var v in mesh.Vertices)
            {
                int b = v.BoneIndices[0];
                if (mesh.BoneIndices.Count > 0 && b >= 0 && b < mesh.BoneIndices.Count) b = mesh.BoneIndices[b];
                else if (mesh.BoneIndices.Count == 0) b = mesh.NodeIndex;
                if (b < 0 || b >= world.Length) continue;
                var t = world[b];
                v.Position = Vector3.Transform(v.Position, t);
                // Now skinned to that bone, so a pose moves it with the bone.
                if (mesh.BoneIndices.Count > 0)
                {
                    var w = v.BoneWeights;
                    w[0] = 1; w[1] = 0; w[2] = 0; w[3] = 0;
                    v.BoneWeights = w;
                }
                v.Normal = Vector3.Normalize(Vector3.TransformNormal(v.Normal, t));
                for (int k = 0; k < v.Tangents.Count; k++)
                {
                    var tg = v.Tangents[k];
                    var dir = Vector3.TransformNormal(new Vector3(tg.X, tg.Y, tg.Z), t);
                    v.Tangents[k] = new Vector4(Vector3.Normalize(dir), tg.W);
                }
            }
        }
    }

    /// <summary>Several models in one part: each centred on its own footprint, then laid out left to right.</summary>
    static PartModel SideBySide(string name, IReadOnlyList<PartModel> parts)
    {
        if (parts.Count == 1) return Grounded(parts[0], 0, name);
        float total = parts.Sum(p => Width(p)) + 0.6f * (parts.Count - 1);
        float x = -total / 2;
        var meshes = new List<PartMesh>();
        var materials = new List<PartMaterial>();
        var textures = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in parts)
        {
            float w = Width(p);
            var g = Grounded(p, x + w / 2, p.Name);
            int offset = materials.Count;
            materials.AddRange(g.Materials);
            meshes.AddRange(g.Meshes.Select(m => m with { Material = m.Material + offset }));
            foreach (var (k, v) in g.Textures) textures.TryAdd(k, v);
            x += w + 0.6f;
        }
        return new PartModel { Name = name, Meshes = meshes, Materials = materials, Textures = textures };
    }

    static float Width(PartModel p)
    {
        var (min, max) = Bounds(p);
        return Math.Max(0.2f, max.X - min.X);
    }

    /// <summary>A copy moved so its feet sit on Y = 0 and its footprint is centred on (x, 0).</summary>
    static PartModel Grounded(PartModel p, float x, string name)
    {
        var (min, max) = Bounds(p);
        var shift = new Vector3(x - (min.X + max.X) / 2, -min.Y, -(min.Z + max.Z) / 2);
        var meshes = p.Meshes.Select(m =>
        {
            var pos = (float[])m.Positions.Clone();
            for (int i = 0; i + 2 < pos.Length; i += 3) { pos[i] += shift.X; pos[i + 1] += shift.Y; pos[i + 2] += shift.Z; }
            return m with { Positions = pos };
        }).ToList();
        return new PartModel { Name = name, Meshes = meshes, Materials = p.Materials, Textures = p.Textures, NodeNames = p.NodeNames, NodeParents = p.NodeParents };
    }

    static (Vector3 Min, Vector3 Max) Bounds(PartModel p)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var m in p.Meshes)
            for (int i = 0; i + 2 < m.Positions.Length; i += 3)
            {
                var v = new Vector3(m.Positions[i], m.Positions[i + 1], m.Positions[i + 2]);
                min = Vector3.Min(min, v);
                max = Vector3.Max(max, v);
            }
        return min.X > max.X ? (Vector3.Zero, Vector3.Zero) : (min, max);
    }

    string? Find(Game game, string file)
    {
        if (!_chrDirs.TryGetValue(game, out var dirs)) return null;
        foreach (var dir in dirs)
        {
            string p = Path.Combine(dir, file);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    static Dictionary<(Game, string), BossModelEntry> ReadTable(string path)
    {
        var table = new Dictionary<(Game, string), BossModelEntry>();
        var lines = File.ReadAllLines(path);
        var header = lines.FirstOrDefault()?.Split('\t') ?? [];
        int Col(string name) => Array.IndexOf(header, name);
        int game = Col("game"), id = Col("boss_id"), models = Col("models"), note = Col("note"), yaw = Col("view_yaw"), focus = Col("focus");
        foreach (var line in lines.Skip(1))
        {
            var f = line.Split('\t');
            string Get(int i) => i >= 0 && i < f.Length ? f[i].Trim() : "";
            Game? g = Get(game) switch { "dsr" => Game.Dsr, "ds2" => Game.Ds2, "ds3" => Game.Ds3, _ => null };
            if (g == null || Get(id).Length == 0) continue;
            var chrs = Get(models).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(m => m.StartsWith('c')).ToList();
            float viewYaw = float.TryParse(Get(yaw), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0;
            table[(g.Value, Get(id))] = new BossModelEntry(Get(id), chrs, Get(note), viewYaw, Get(focus));
        }
        return table;
    }
}

/// <summary>
/// Which #NN# mesh groups each chr shows, from NpcParam's modelDispMask0..31 (DSR and DS3). A chr's default row is
/// the lowest id in chr*100 .. chr*100+99 (Soul of Cinder c5280 is 528000).
/// </summary>
public sealed class NpcDisplayMasks
{
    readonly Dictionary<int, HashSet<int>> _byChr = new();

    readonly Dictionary<int, HashSet<int>> _byRow = new();

    public NpcDisplayMasks(PARAM npcParam)
    {
        foreach (var row in npcParam.Rows.OrderBy(r => r.ID))
        {
            int chr = row.ID / 100;
            var shown = new HashSet<int>();
            bool any = false;
            foreach (var c in row.Cells)
            {
                if (!c.Def.InternalName.StartsWith("modelDispMask", StringComparison.Ordinal)
                    || !int.TryParse(c.Def.InternalName.AsSpan(13), out int g)) continue;
                any = true;
                if (Convert.ToInt32(c.Value) != 0) shown.Add(g);
            }
            if (!any) continue;
            _byRow[row.ID] = shown;
            _byChr.TryAdd(chr, shown);
        }
    }

    public IReadOnlySet<int>? Visible(int chr) => _byChr.GetValueOrDefault(chr);

    /// <summary>The groups one NpcParam row shows (Champion Gundyr, 511100, against Iudex Gundyr's 511000).</summary>
    public IReadOnlySet<int>? VisibleForRow(int npcId) => _byRow.GetValueOrDefault(npcId);

    /// <summary>DS3's NpcParam from a regulation (Data0.bdt), laid out by data/ref/paramdefs/DS3/NpcParam.xml.</summary>
    public static NpcDisplayMasks? FromDs3Regulation(string regulation, string paramdefDir)
    {
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regulation);
        var file = reg.Files.FirstOrDefault(f => f.Name.EndsWith("NpcParam.param", StringComparison.OrdinalIgnoreCase));
        string def = Path.Combine(paramdefDir, "NpcParam.xml");
        if (file == null || !File.Exists(def)) return null;
        var p = PARAM.Read(file.Bytes);
        p.ApplyParamdef(PARAMDEF.XmlDeserialize(def));
        return new NpcDisplayMasks(p);
    }

    /// <summary>DSR's NpcParam from the install (param\GameParam\GameParam.parambnd.dcx and paramdef\paramdef.paramdefbnd.dcx).</summary>
    public static NpcDisplayMasks? FromDsrInstall(string gameParam, string paramdefBnd)
    {
        if (!File.Exists(gameParam) || !File.Exists(paramdefBnd)) return null;
        var def = BND3.Read(paramdefBnd).Files.Select(f => PARAMDEF.Read(f.Bytes)).FirstOrDefault(d => d.ParamType == "NPC_PARAM_ST");
        var file = BND3.Read(gameParam).Files.FirstOrDefault(f => f.Name.EndsWith("NpcParam.param", StringComparison.OrdinalIgnoreCase));
        if (def == null || file == null) return null;
        var p = PARAM.Read(file.Bytes);
        p.ApplyParamdef(def);
        return new NpcDisplayMasks(p);
    }
}

/// <summary>
/// A boss's row in data/bosses/models.tsv: its chr models (none for armoured human NPCs), a note, and the stage's
/// starting turn in degrees (view_yaw, the turntable's; positive brings the camera round to the boss's right): the
/// Looking Glass Knight's mirror shield, held out in front, hides him from straight ahead. Focus, when set, is a regex of
/// bones the stage frames and turns about instead of the whole model, then how much room to leave round them
/// ("^King_(?!.*Weapon) 3": the Nameless King, his sword left out, with room for his dragon's head and wings).
/// </summary>
public sealed record BossModelEntry(string BossId, IReadOnlyList<string> Models, string Note, float ViewYaw = 0, string Focus = "");

/// <summary>A loaded boss: the merged part, its real size in metres, and whether some of its models were missing.</summary>
public sealed record BossModel(PartModel Part, Vector3 Size, bool Partial)
{
    /// <summary>
    /// A copy whose largest side is <paramref name="largest"/> metres (feet stay on Y = 0), so any boss fits a stage
    /// framed for a person. <see cref="Size"/> keeps the real size.
    /// </summary>
    public BossModel ScaledTo(float largest)
    {
        float big = Math.Max(Size.X, Math.Max(Size.Y, Size.Z));
        if (big <= 0) return this;
        float k = largest / big;
        var meshes = Part.Meshes.Select(m => m with { Positions = m.Positions.Select(v => v * k).ToArray() }).ToList();
        // Bone names stay: the Bosses page's effects find a weapon by the bone carrying it.
        return this with { Part = new PartModel { Name = Part.Name, Meshes = meshes, Materials = Part.Materials, Textures = Part.Textures, NodeNames = Part.NodeNames, NodeParents = Part.NodeParents } };
    }
}
