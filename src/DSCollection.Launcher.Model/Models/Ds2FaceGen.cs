using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Numerics;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Models;

/// <summary>What a DS2 save says about the player's head (Ds2Look): sex, FaceGen face and skin, and the parts chosen.</summary>
/// <param name="Hair">The save's hairstyle id (DS2: 1-9, 11 a man's, 20-28, 30 a woman's): parts\face\fg_70NN.</param>
/// <param name="Brow">The save's eyebrow index (0 based): fg_4001 + it.</param>
/// <param name="Beard">The save's beard index (0 based; Ds2Look.NoBeard none): fg_5001 + it.</param>
public sealed record Ds2Head(bool Female, float[]? Face, float[]? Texture, int Hair, int Brow, int Beard);

/// <summary>
/// DS2's player head as DS2 builds it, in DS2's own parts (model\parts\face): the FaceGen face (fg_1001_m/f: the front of
/// the head, reshaped by the save's 50 geometry coefficients with FG_1001_*.egm on .tri), the rest of the head and ears
/// (fg_2001), the eyes (fg_3001_a), the brows (fg_4xxx), a beard (fg_5xxx) and the hairstyle (fg_70NN). DS2 generates the
/// face's colour at run time from face.egt (facegen_fg.bnd) over the mean face FG_1001_*_1_d.bmp; the binder's own
/// FG_1001_*_1_d is a placeholder. That colour is made here as the face's albedo; the back of the head (no texture of its
/// own) takes the face's mean tone. Before, the DS2 world was drawn on DS3's head (a DS3 FaceGen face in DS2's colours: flat,
/// plastic, angular at the neck) or on DS2's stock NPC head (FC_8100_M, one fixed face).
/// </summary>
public sealed class Ds2FaceGen
{
    readonly string _dir;
    readonly ConcurrentDictionary<string, PartModel?> _parts = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<bool, (PartModel Face, PartModel? Back, FaceMorph? Morph, FaceMorph? BackMorph, FaceGenSkin? Skin, byte[]? Mean)?> _heads = new();
    readonly ConcurrentDictionary<string, IReadOnlyList<PartModel>> _built = new();
    readonly Lazy<byte[]?> _egt;

    Ds2FaceGen(string dir)
    {
        _dir = dir;
        _egt = new(() => Files("facegen_fg.bnd") is { } f ? f.FirstOrDefault(x => x.Name.EndsWith("face.egt", StringComparison.OrdinalIgnoreCase))?.Bytes.ToArray() : null);
    }

    /// <summary>DS2's FaceGen head from a DS2 model folder's parts\face; null when its face parts are not there.</summary>
    public static Ds2FaceGen? Read(IEnumerable<string> modelDirs)
    {
        foreach (var dir in modelDirs)
        {
            string face = Path.Combine(dir, "parts", "face");
            if (File.Exists(Path.Combine(face, "fg_1001_m.bnd")) && File.Exists(Path.Combine(face, "fg_1001_m_fg.bnd"))) return new Ds2FaceGen(face);
        }
        return null;
    }

    IReadOnlyList<BinderFile>? Files(string bnd)
    {
        string path = Path.Combine(_dir, bnd);
        if (!File.Exists(path)) return null;
        try { return BND4.Is(path) ? BND4.Read(path).Files : BND3.Read(path).Files; }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException) { return null; }
    }

    /// <summary>One of DS2's face parts (fg_3001_a, fg_4001_m ...) with its own textures; null when it is not there.</summary>
    PartModel? Part(string name, IReadOnlyDictionary<string, byte[]>? extra = null) => _parts.GetOrAdd(name, n =>
    {
        if (Files(n.ToLowerInvariant() + ".bnd") is not { } files || files.FirstOrDefault(f => f.Name.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)) is not { } flv)
            return null;
        var textures = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files.Where(f => f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)))
            foreach (var t in TPF.Read(f.Bytes).Textures) textures[t.Name.ToLowerInvariant()] = t.Bytes;
        if (extra != null) foreach (var (k, v) in extra) textures[k] = v;
        try { return PartModel.FromFlver(n.ToUpperInvariant(), FLVER2.Read(flv.Bytes), textures); }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException or IndexOutOfRangeException) { return null; }
    });

    (PartModel Face, PartModel? Back, FaceMorph? Morph, FaceMorph? BackMorph, FaceGenSkin? Skin, byte[]? Mean)? Head(bool female) => _heads.GetOrAdd(female, f =>
    {
        string s = f ? "f" : "m";
        // The fine normal map is in fg_1001_*_1.bnd (the base binder's is a placeholder like its albedo).
        var fine = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (Files($"fg_1001_{s}_1.bnd") is { } detail)
            foreach (var x in detail.Where(x => x.Name.EndsWith("_n.tpf", StringComparison.OrdinalIgnoreCase)))
                foreach (var t in TPF.Read(x.Bytes).Textures) fine[t.Name.ToLowerInvariant()] = t.Bytes;
        if (Part($"fg_1001_{s}", fine) is not { } face) return null;
        var fg = Files($"fg_1001_{s}_fg.bnd");
        byte[]? F(string end) => fg?.FirstOrDefault(x => x.Name.EndsWith(end, StringComparison.OrdinalIgnoreCase))?.Bytes.ToArray();
        var egm = F(".egm"); var tri = F(".tri");
        var morph = egm != null && tri != null ? FaceMorph.Build(egm, tri, face) : null;
        var back = Part($"fg_2001_{s}");
        var backMorph = back != null && egm != null && tri != null ? FaceMorph.Build(egm, tri, back) : null;
        var mean = F("_1_d.bmp");
        var skin = _egt.Value is { } egt ? FaceGenSkin.From(egt, mean, meanIsSkin: true) : null;
        return (face, back, morph, backMorph, skin, mean);
    });

    /// <summary>The name the generated face colour is kept under (in the face part's textures); a DS2 skin texture (BakedSkin).</summary>
    public static string FaceAlbedo(bool female) => female ? "fg_1001_f_gen_d" : "fg_1001_m_gen_d";

    /// <summary>The head's parts for a DS2 look, in bind pose (DS2's skeleton); empty when DS2's face parts are missing.</summary>
    public IReadOnlyList<PartModel> For(Ds2Head look)
    {
        string key = string.Join('|', look.Female, look.Hair, look.Brow, look.Beard,
            look.Face == null ? "" : string.Join(',', look.Face.Select(c => MathF.Round(c, 3))),
            look.Texture == null ? "" : string.Join(',', look.Texture.Select(c => MathF.Round(c, 3))));
        if (_built.Count > 32) _built.Clear();
        return _built.GetOrAdd(key, _ => Build(look));
    }

    IReadOnlyList<PartModel> Build(Ds2Head look)
    {
        if (Head(look.Female) is not { } head) return [];
        string s = look.Female ? "f" : "m";
        var parts = new List<PartModel>();
        float[] none = [];
        // The face's colour: FaceGen's mean face times the texture coefficients' change (FaceGenSkin.Map, over the coloured mean).
        var albedo = Colour(head.Skin, head.Mean, look.Texture);
        string albedoName = FaceAlbedo(look.Female);
        PartModel Reshaped(PartModel p, FaceMorph? morph, string? albedoFor)
        {
            var textures = new Dictionary<string, byte[]>(p.Textures, StringComparer.OrdinalIgnoreCase);
            if (albedo != null) textures[albedoName] = albedo;
            var materials = albedoFor == null ? p.Materials
                : p.Materials.Select(m => m with { Albedo = albedo != null ? albedoName : m.Albedo }).ToList();
            var meshes = look.Face is { } face && morph != null ? p.Meshes.Select((m, i) => morph.Apply(i, m, face, none)).ToList() : p.Meshes;
            return new PartModel { Name = p.Name, Meshes = meshes, Materials = materials, Textures = textures, NodeNames = p.NodeNames, NodeParents = p.NodeParents };
        }
        parts.Add(Reshaped(head.Face, head.Morph, albedoName));
        // The back of the head and the ears have no texture of its own: plain skin in the face's tone (a flat grey, drawn as
        // DS2's skin: BakedSkin). The face's texture on its UVs drew pale streaks over the ears.
        if (head.Back is { } back)
        {
            var plain = Reshaped(back, head.BackMorph, null);
            var textures = new Dictionary<string, byte[]>(plain.Textures, StringComparer.OrdinalIgnoreCase) { [BackAlbedo] = Flat };
            parts.Add(new PartModel
            {
                Name = plain.Name, Meshes = plain.Meshes, Textures = textures, NodeNames = plain.NodeNames, NodeParents = plain.NodeParents,
                Materials = plain.Materials.Select(m => m with { Albedo = BackAlbedo }).ToList(),
            });
        }
        // The face and the rest of the head are two meshes meeting in front of the ear: their border vertices share places but
        // not normals, which drew a seam line from temple to jaw. Their normals are averaged where they meet.
        if (parts.Count == 2) WeldNormals(parts[0], parts[1]);
        if (Part("fg_3001_a") is { } eyes) parts.Add(eyes);
        if (Part($"fg_{4001 + Math.Clamp(look.Brow, 0, 98):D4}_m") is { } brow) parts.Add(brow);
        if (look.Beard is >= 0 and < 0xFF && !look.Female && Part($"fg_{5001 + look.Beard:D4}_m") is { } beard) parts.Add(beard);
        if ((Part($"fg_{7000 + look.Hair:D4}_{s}") ?? Part($"fg_{7000 + look.Hair:D4}_m")) is { } hair) parts.Add(hair);
        return parts;
    }

    const string BackAlbedo = "fg_2001_gen_d";
    static readonly byte[] Flat = Dds(4, 4, Enumerable.Range(0, 16).SelectMany(_ => new byte[] { 128, 128, 128, 255 }).ToArray());

    /// <summary>Averages the normals of vertices of <paramref name="a"/> and <paramref name="b"/> that lie within a millimetre.</summary>
    static void WeldNormals(PartModel a, PartModel b)
    {
        var grid = new Dictionary<(int, int, int), List<(float[] N, int I)>>();
        static (int, int, int) Key(float[] p, int v) => ((int)MathF.Round(p[v * 3] * 1000), (int)MathF.Round(p[v * 3 + 1] * 1000), (int)MathF.Round(p[v * 3 + 2] * 1000));
        foreach (var m in a.Meshes.Concat(b.Meshes))
            for (int v = 0; v < m.VertexCount; v++)
            {
                var k = Key(m.Positions, v);
                if (!grid.TryGetValue(k, out var l)) grid[k] = l = [];
                l.Add((m.Normals, v));
            }
        foreach (var l in grid.Values.Where(l => l.Count > 1))
        {
            var sum = Vector3.Zero;
            foreach (var (n, i) in l) sum += new Vector3(n[i * 3], n[i * 3 + 1], n[i * 3 + 2]);
            if (sum.LengthSquared() < 1e-12f) continue;
            sum = Vector3.Normalize(sum);
            foreach (var (n, i) in l) { n[i * 3] = sum.X; n[i * 3 + 1] = sum.Y; n[i * 3 + 2] = sum.Z; }
        }
    }

    /// <summary>The face's colour as a DDS (BGRA8, rows top-down): FaceGen's mean face times the coefficients' change.</summary>
    static byte[]? Colour(FaceGenSkin? skin, byte[]? bmp, float[]? tex)
    {
        if (bmp == null || bmp.Length < 54 || bmp[0] != 'B' || bmp[1] != 'M') return null;
        int w = BinaryPrimitives.ReadInt32LittleEndian(bmp.AsSpan(18)), h = BinaryPrimitives.ReadInt32LittleEndian(bmp.AsSpan(22));
        int off = BinaryPrimitives.ReadInt32LittleEndian(bmp.AsSpan(10)), bpp = BinaryPrimitives.ReadInt16LittleEndian(bmp.AsSpan(28));
        if (w <= 0 || h <= 0 || bpp != 24 || bmp.Length < off + 3 * w * h) return null;
        var ratio = tex is { Length: > 0 } && skin is { MapSize: > 0 } && skin.MapSize == w ? skin.Map(tex, relative: false) : null;
        var px = new byte[4 * w * h];
        int stride = (3 * w + 3) & ~3;
        static float Lin(float v) => MathF.Pow(v / 255f, 2.2f);
        static byte Srgb(float v) => (byte)Math.Clamp(MathF.Round(MathF.Pow(Math.Clamp(v, 0, 1), 1 / 2.2f) * 255f), 0, 255);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int src = off + (h - 1 - y) * stride + 3 * x, i = y * w + x;
                var c = new Vector3(Lin(bmp[src + 2]), Lin(bmp[src + 1]), Lin(bmp[src]));
                if (ratio != null) c *= new Vector3(ratio[3 * i], ratio[3 * i + 1], ratio[3 * i + 2]) / 127.5f;
                px[4 * i] = Srgb(c.Z); px[4 * i + 1] = Srgb(c.Y); px[4 * i + 2] = Srgb(c.X); px[4 * i + 3] = 255;
            }
        return Dds(w, h, px);
    }

    /// <summary>An uncompressed BGRA8 DDS (no mipmaps).</summary>
    static byte[] Dds(int w, int h, byte[] bgra)
    {
        var d = new byte[128 + bgra.Length];
        "DDS "u8.CopyTo(d);
        void I(int at, int v) => BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(at), v);
        I(4, 124); I(8, 0x1 | 0x2 | 0x4 | 0x1000 | 0x8); I(12, h); I(16, w); I(20, 4 * w); I(28, 1);
        I(76, 32); I(80, 0x41); I(88, 32); I(92, 0x00FF0000); I(96, 0x0000FF00); I(100, 0x000000FF); unchecked { I(104, (int)0xFF000000); }
        I(108, 0x1000);
        bgra.CopyTo(d, 128);
        return d;
    }
}
