using System.Globalization;
using System.Numerics;
using System.Text;
using DSCollection.Launcher.Model.Models;

namespace DSCollection.Launcher.Model.Hubs;

/// <summary>
/// Diagnostic: DSC_HUB_DUMP=&lt;dir&gt; writes what a hub is made of, for checking its sky, light, fog and distant pieces
/// against the game. &lt;game&gt;-pieces.tsv: one row per placed piece and mesh (model, Far, distance and size of its placed
/// bounds, MTD, every texture slot with its size and DDS format, the light atlas spot, tiling, vertex colours and the
/// shader path the launcher drew it with). &lt;game&gt;-skipped.tsv: every MSB part the loader left out and why.
/// &lt;game&gt;-raw.tsv: the FLVER's own texture list for unlit, sky, cloud and painted-view (enkei) materials.
/// </summary>
public static class HubDump
{
    public static string? Dir => System.Environment.GetEnvironmentVariable("DSC_HUB_DUMP") is { Length: > 0 } d ? d : null;
    public static bool Enabled => Dir != null;

    /// <summary>A skipped part as the loaders note it (tab separated: part, model, reason, distance from the bonfire).</summary>
    public const string SkipPrefix = "skip\t";

    public static string Skip(string part, string model, string reason, float distance = float.NaN) =>
        SkipPrefix + string.Join('\t', part, model, reason, float.IsNaN(distance) ? "" : distance.ToString("0.0", CultureInfo.InvariantCulture));

    /// <summary>How a mesh was drawn: the shader path, and whether its lightmap was left off for being 32 px or less.</summary>
    public readonly record struct Drawn(string Path, bool LightSkippedSmall);

    /// <summary>Writes the three files for <paramref name="game"/>. <paramref name="drawnOf"/>: how each mesh was drawn (null: not drawn).</summary>
    public static void Write(string game, HubMap map, Func<PartModel, PartMesh, Drawn?> drawnOf)
    {
        if (Dir is not { } dir) return;
        Directory.CreateDirectory(dir);
        static string F(float v) => float.IsFinite(v) ? v.ToString("0.###", CultureInfo.InvariantCulture) : "";
        static string Clean(string? s) => (s ?? "").Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

        var sb = new StringBuilder();
        sb.AppendLine(string.Join('\t', "piece", "model", "far", "dist", "centre_x", "centre_y", "centre_z", "size_x", "size_y", "size_z",
            "mesh", "verts", "material", "mtd", "shader", "light_skipped_small", "albedo", "albedo2", "normal", "mask", "lightmap", "lightmap2",
            "reflectance", "emissive", "shininess", "lightmap_rect", "tiling", "vcolor", "light_uv", "layer_uv", "raw_textures"));
        var raw = new StringBuilder();
        raw.AppendLine(string.Join('\t', "model", "material", "mtd", "param", "path", "found", "size_format", "tiling_scale", "tiling_u", "tiling_v"));
        var rawSeen = new HashSet<(string, string)>();
        int index = 0;
        foreach (var piece in map.Pieces)
        {
            var m = piece.Model;
            var (lo, hi) = Bounds(m, piece.Transform);
            var centre = (lo + hi) * 0.5f;
            var size = hi - lo;
            for (int mi = 0; mi < m.Meshes.Count; mi++)
            {
                var mesh = m.Meshes[mi];
                var mat = mesh.Material < m.Materials.Count ? m.Materials[mesh.Material] : null;
                var drawn = drawnOf(m, mesh);
                string Tex(string? key) => key == null ? "" : $"{key} ({Describe(m, key)})";
                sb.AppendLine(string.Join('\t',
                    index, m.Name, piece.Far ? 1 : 0, F(centre.Length()), F(centre.X), F(centre.Y), F(centre.Z), F(size.X), F(size.Y), F(size.Z),
                    mi, mesh.VertexCount, Clean(mat?.Name), Clean(mat?.MtdFile), drawn?.Path ?? "not-drawn", drawn?.LightSkippedSmall == true ? 1 : 0,
                    Tex(mat?.Albedo), Tex(mat?.Albedo2), Tex(mat?.Normal), Tex(mat?.BlendMask), Tex(mat?.Lightmap), Tex(mat?.Lightmap2),
                    Tex(mat?.Reflectance), Tex(mat?.Emissive), Tex(mat?.Shininess),
                    mat?.LightmapRect is { } r ? string.Join(',', r.Select(F)) : "",
                    mat?.Tiling is { } t ? string.Join(',', t.Select(F)) : "",
                    mesh.Colors != null ? 1 : 0, mesh.LightUvs != null ? 1 : 0, mesh.LayerUvs != null ? 1 : 0,
                    Clean(string.Join(" | ", (mat?.RawTextures ?? []).Select(x => $"{x.Param}={x.Path}")))));
                if (mat == null || !IsSkyLike(mat) || !rawSeen.Add((m.Name, mat.Name))) continue;
                foreach (var x in mat.RawTextures ?? [])
                {
                    string key = Path.GetFileNameWithoutExtension(x.Path.Replace('\\', '/')).ToLowerInvariant();
                    bool found = key.Length > 0 && m.Textures.ContainsKey(key);
                    raw.AppendLine(string.Join('\t', m.Name, Clean(mat.Name), Clean(mat.Mtd), x.Param, Clean(x.Path), found ? 1 : 0,
                        found ? Describe(m, key) : "", $"{F(x.Scale.X)},{F(x.Scale.Y)}", x.Unk10, x.Unk11));
                }
            }
            index++;
        }
        File.WriteAllText(Path.Combine(dir, $"{game}-pieces.tsv"), sb.ToString());
        File.WriteAllText(Path.Combine(dir, $"{game}-raw.tsv"), raw.ToString());

        var skipped = new StringBuilder();
        skipped.AppendLine(string.Join('\t', "part", "model", "reason", "dist_from_bonfire"));
        foreach (var n in map.Notes)
            skipped.AppendLine(n.StartsWith(SkipPrefix, StringComparison.Ordinal) ? n[SkipPrefix.Length..] : $"(note)\t\t{Clean(n)}\t");
        File.WriteAllText(Path.Combine(dir, $"{game}-skipped.tsv"), skipped.ToString());
    }

    static bool IsSkyLike(PartMaterial m) =>
        m.MtdFile.StartsWith("NoLit", StringComparison.OrdinalIgnoreCase)
        || m.Mtd.Contains("Sky", StringComparison.OrdinalIgnoreCase) || m.Mtd.Contains("cloud", StringComparison.OrdinalIgnoreCase)
        || m.Mtd.Contains("enkei", StringComparison.OrdinalIgnoreCase)
        || (m.RawTextures ?? []).Any(t => t.Path.Contains("enkei", StringComparison.OrdinalIgnoreCase) || t.Path.Contains("sky", StringComparison.OrdinalIgnoreCase)
                                          || t.Path.Contains("cloud", StringComparison.OrdinalIgnoreCase));

    /// <summary>The placed model's bounding box in hub space (bonfire at the origin), from a sample of its vertices.</summary>
    static (Vector3 Lo, Vector3 Hi) Bounds(PartModel model, Matrix4x4 transform)
    {
        var lo = new Vector3(float.MaxValue);
        var hi = new Vector3(float.MinValue);
        foreach (var mesh in model.Meshes)
        {
            var p = mesh.Positions;
            int step = Math.Max(1, p.Length / 3 / 2000) * 3;
            for (int i = 0; i + 2 < p.Length; i += step)
            {
                var v = Vector3.Transform(new Vector3(p[i], p[i + 1], p[i + 2]), transform);
                lo = Vector3.Min(lo, v);
                hi = Vector3.Max(hi, v);
            }
        }
        return lo.X == float.MaxValue ? (Vector3.Zero, Vector3.Zero) : (lo, hi);
    }

    /// <summary>"512x512 BC1" for a texture of the part, or MISSING.</summary>
    static string Describe(PartModel model, string key) =>
        model.Textures.TryGetValue(key, out var dds) ? DdsInfo(dds) : "MISSING";

    /// <summary>A DDS file's size and pixel format from its header (DX10 headers by DXGI format number).</summary>
    public static string DdsInfo(byte[] dds)
    {
        if (dds.Length < 128 || dds[0] != 'D' || dds[1] != 'D' || dds[2] != 'S') return $"not-dds({dds.Length} B)";
        int height = BitConverter.ToInt32(dds, 12), width = BitConverter.ToInt32(dds, 16), mips = BitConverter.ToInt32(dds, 28);
        int pfFlags = BitConverter.ToInt32(dds, 80);
        string four = Encoding.ASCII.GetString(dds, 84, 4);
        string format;
        if ((pfFlags & 4) != 0)
        {
            format = four == "DX10" && dds.Length >= 148 ? $"DXGI{BitConverter.ToInt32(dds, 128)}" : four.TrimEnd('\0');
            if (format.Length == 0 || format.Any(c => c < 32)) format = $"fourcc{BitConverter.ToUInt32(dds, 84)}";
        }
        else format = $"rgb{BitConverter.ToInt32(dds, 88)}bit";
        int caps2 = BitConverter.ToInt32(dds, 112);
        string cube = (caps2 & 0x200) != 0 ? " cube" : "";
        return $"{width}x{height} {format} mips{mips}{cube}";
    }
}
