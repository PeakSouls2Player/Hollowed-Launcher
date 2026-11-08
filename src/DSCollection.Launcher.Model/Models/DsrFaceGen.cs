using System.Collections.Concurrent;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// DSR's player head as DSR builds it at run time: its FaceGen head (FaceGen.fgbnd x64\face.flver, the same model as
/// parts\FG_A_0000: the face, mask group 12, the scalp and ears, 13, and the eyes) reshaped with the save's 50 FaceGen face
/// coefficients (face.egm on face.tri, eye.egm on eye.tri) and coloured from its 50 texture coefficients (face.egt over
/// DSR's own mean face, face.bmp). DSR's head material (Ps_FaceGen[DST][M]) blends two texture sets by the vertex
/// colour's alpha: FaceGen's own (the generated colour, FG_m_face_n, FG_face_s) on the first UV set and the head atlas
/// (FG_m_face_org_d, FG_face_org_n) on the second. Drawn here as DS3's FaceGen face is: the atlas albedo at full size on the
/// second set, FaceGen's colour as a per-texel ratio over it on the first (<see cref="FaceGenSkin.Map"/>), the two normal
/// maps blended the same way. FC_M_9000, drawn before, is DSR's stock NPC head: no eyes (blank white), one fixed face.
/// </summary>
public sealed class DsrFaceGen
{
    /// <summary>The part the head is drawn as; DSR's parts\FG_A_0000 is the same model.</summary>
    public const string PartName = "FG_A_0000";

    readonly PartModel _base;
    readonly FaceMorph? _face;
    readonly FaceMorph? _eye;
    readonly int _eyeMesh;
    readonly ConcurrentDictionary<string, PartModel> _built = new();

    /// <summary>FaceGen's texture model on DSR's own mean face (face.egt, face.bmp): the head's per-texel colour.</summary>
    public FaceGenSkin? Skin { get; }

    DsrFaceGen(PartModel @base, FaceMorph? face, FaceMorph? eye, int eyeMesh, FaceGenSkin? skin)
    {
        _base = @base; _face = face; _eye = eye; _eyeMesh = eyeMesh; Skin = skin;
    }

    /// <summary>Reads DSR's facegen\FaceGen.fgbnd; null when it is missing or not as expected.</summary>
    public static DsrFaceGen? Read(string fgbnd)
    {
        try
        {
            if (!File.Exists(fgbnd)) return null;
            var files = PartModel.ReadBinder(fgbnd).Files;
            byte[]? F(string end) => files.FirstOrDefault(f => f.Name.EndsWith(end, StringComparison.OrdinalIgnoreCase))?.Bytes.ToArray();
            if (F(@"\face.flver") is not { } flver || F("facegen.tpf") is not { } tpf) return null;
            var textures = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in TPF.Read(tpf).Textures) textures.TryAdd(t.Name.ToLowerInvariant(), t.Bytes);
            var model = PartModel.FromFlver(PartName, FLVER2.Read(flver), textures);
            int eyeMesh = -1;
            var keep = new List<PartMesh>();
            foreach (var m in model.Meshes)
            {
                string mtd = model.Materials[m.Material].Mtd;
                // The fourth mesh (M[D]_Alp, four points) is no part of the face the creator shows.
                if (!mtd.Contains("FaceGen", StringComparison.OrdinalIgnoreCase) && !mtd.Contains("Eye", StringComparison.OrdinalIgnoreCase)) continue;
                if (mtd.Contains("Eye", StringComparison.OrdinalIgnoreCase)) eyeMesh = keep.Count;
                // The head atlas is the second UV set (LightUvs as read): drawn as DS3's FaceGen face's LayerUvs.
                keep.Add(m.LightUvs != null ? m with { LayerUvs = m.LightUvs, LightUvs = null } : m);
            }
            var head = new PartModel
            {
                Name = PartName, Meshes = keep, Materials = model.Materials, Textures = model.Textures,
                NodeNames = model.NodeNames, NodeParents = model.NodeParents,
            };
            // Morphs map by nearest point on FaceGen's own mesh: the face and scalp on face.tri, the eyes on eye.tri.
            var skinOnly = new PartModel { Name = PartName, Meshes = keep.Where((_, i) => i != eyeMesh).ToList(), Materials = head.Materials, Textures = head.Textures };
            var face = F("face.egm") is { } egm && F("face.tri") is { } tri ? FaceMorph.Build(egm, tri, skinOnly) : null;
            var eyes = eyeMesh >= 0 && F("eye.egm") is { } eegm && F("eye.tri") is { } etri
                ? FaceMorph.Build(eegm, etri, new PartModel { Name = PartName, Meshes = [keep[eyeMesh]], Materials = head.Materials, Textures = head.Textures })
                : null;
            var skin = F("face.egt") is { } egt ? FaceGenSkin.From(egt, F(@"\GameData\face.bmp"), meanIsSkin: true) : null;
            return new DsrFaceGen(head, face, eyes, eyeMesh, skin);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException
                                       or NotSupportedException or ArgumentException or IndexOutOfRangeException) { return null; }
    }

    /// <summary>Whether the face and eye morphs were read (the head is drawn with its mean face otherwise).</summary>
    public bool CanMorph => _face != null;

    /// <summary>
    /// The head for a face (the save's 50 FaceGen geometry coefficients; null: FaceGen's mean face), a man's or a woman's
    /// textures, in bind pose. Materials name their textures for <c>PartMeshes</c>: the atlas albedo, FaceGen's normal map
    /// with the atlas's as <see cref="PartMaterial.Normal2"/>, FaceGen's specular map; the eyes their iris texture.
    /// </summary>
    public PartModel For(float[]? face, bool female)
    {
        string key = (female ? "f" : "m") + (face == null ? "" : string.Join(',', face.Select(c => MathF.Round(c, 3))));
        if (_built.Count > 32) _built.Clear();
        return _built.GetOrAdd(key, _ =>
        {
            string sex = female ? "f" : "m";
            var materials = _base.Materials.Select(m => m.Mtd.Contains("FaceGen", StringComparison.OrdinalIgnoreCase)
                ? m with { Albedo = Have($"fg_{sex}_face_org_d"), Normal = Have($"fg_{sex}_face_n"), Normal2 = Have("fg_face_org_n"), Reflectance = Have("fg_face_s"), Albedo2 = null }
                : m.Mtd.Contains("Eye", StringComparison.OrdinalIgnoreCase)
                    ? m with { Albedo = Have("fg_eye"), Normal = null, Reflectance = null }
                    : m).ToList();
            float[] none = [];
            var meshes = _base.Meshes.Select((m, i) =>
            {
                if (face == null) return m;
                if (i == _eyeMesh) return _eye?.Apply(0, m, face, none) ?? m;
                int j = _eyeMesh >= 0 && i > _eyeMesh ? i - 1 : i;
                return _face?.Apply(j, m, face, none) ?? m;
            }).ToList();
            return new PartModel
            {
                Name = PartName, Meshes = meshes, Materials = materials, Textures = _base.Textures,
                NodeNames = _base.NodeNames, NodeParents = _base.NodeParents,
            };
        });
    }

    string? Have(string name) => _base.Textures.ContainsKey(name) ? name : null;
}
