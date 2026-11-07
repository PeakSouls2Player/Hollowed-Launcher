using Godot;

namespace DSCollection.Launcher.UI.Shell;

public partial class BonfireScene
{
    /// <summary>The render layer of the hub's shadow twins (<see cref="CastThroughTwins"/>): the lights see it, the camera never does.</summary>
    public const uint ShadowTwinLayer = 1u << 19;

    // Godot's own default material: cull back, opaque, no vertex or discard work, so its shadows go through the shared
    // depth-only pipeline. The twins' double-sided casting turns the culling off.
    static readonly StandardMaterial3D PlainCaster = new();
    static readonly Dictionary<ulong, bool> PlainShaders = new(), DoubleSidedShaders = new();

    /// <summary>
    /// The hub's map pieces cast their shadows through twins: the same mesh on a layer only the lights see, cast
    /// double-sided, with a plain material. The pieces' own shaders are double-sided and may cut out, which kept Godot
    /// from drawing their shadows with its shared depth-only material: every shadow view (the sun's splits, the fire's
    /// faces, the key light) drew each of about two thousand pieces with its own pipeline and textures, three to four
    /// times what the camera itself draws. A twin's shadow has the same shape: the same vertices, both faces, and a
    /// surface that may cut out keeps its own material. Spread over frames; a piece casts its own shadow until its twin
    /// takes over in the same frame, so every frame looks the same.
    /// </summary>
    async Task CastThroughTwins(Node3D content)
    {
        // Without the camera to hide them from, the twins would be drawn: leave the pieces as they are.
        if (GetViewport()?.GetCamera3D() is not { } camera) return;
        camera.CullMask &= ~ShadowTwinLayer;
        ulong started = Time.GetTicksMsec(), first = started;
        int twins = 0, pieces = 0;
        foreach (var node in content.GetChildren())
        {
            if (node is MeshInstance3D { Mesh: { } mesh } piece && piece.CastShadow == GeometryInstance3D.ShadowCastingSetting.On
                && piece.Layers != ShadowTwinLayer && Twin(piece, mesh) is { } twin)
            {
                piece.AddChild(twin);
                piece.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                twins++;
            }
            pieces++;
            if (Time.GetTicksMsec() - started > 4)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (!IsInstanceValid(content) || !content.IsInsideTree() || camera.GetViewport() != GetViewport()) return;
                started = Time.GetTicksMsec();
            }
        }
        PerfProbe.Note($"hub shadow twins {twins} of {pieces} nodes (done {Time.GetTicksMsec() - first} ms after the first)", 0);
        ShadowCheck(); // DIAGNOSTIC (to be reverted)
    }

    /// <summary>The piece's shadow twin, or null when a twin would not cast exactly the same shadow (or would gain nothing).</summary>
    static MeshInstance3D? Twin(MeshInstance3D piece, Mesh mesh)
    {
        int count = mesh.GetSurfaceCount();
        var materials = new Material[count];
        bool plain = false;
        for (int s = 0; s < count; s++)
        {
            var m = piece.GetActiveMaterial(s);
            if (m is ShaderMaterial { Shader: { } shader } sm && IsPlainMapShader(shader) && !sm.GetShaderParameter("cutout").AsBool())
            {
                materials[s] = PlainCaster;
                plain = true;
            }
            // Keeps its own material: it already casts both faces, as the twin does.
            else if (m is ShaderMaterial { Shader: { } other } && IsDoubleSided(other)) materials[s] = m;
            else if (m is BaseMaterial3D { CullMode: BaseMaterial3D.CullModeEnum.Disabled }) materials[s] = m;
            else return null;
        }
        if (!plain) return null;
        var twin = new MeshInstance3D
        {
            Name = "ShadowTwin", Mesh = mesh, Layers = ShadowTwinLayer,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.DoubleSided,
            ExtraCullMargin = piece.ExtraCullMargin, LodBias = piece.LodBias,
        };
        for (int s = 0; s < count; s++) twin.SetSurfaceOverrideMaterial(s, materials[s]);
        return twin;
    }

    /// <summary>The map pieces' opaque shader (PartMeshes.Map's MapShader without BLEND): same depth as the plain material.</summary>
    static bool IsPlainMapShader(Shader shader)
    {
        ulong id = shader.GetInstanceId();
        if (PlainShaders.TryGetValue(id, out bool known)) return known;
        string code = shader.Code;
        // Its vertex() only passes varyings on (never moves a vertex); its one discard is the cutout, off here.
        return PlainShaders[id] = code.StartsWith("shader_type spatial;\nrender_mode cull_disabled;\n", StringComparison.Ordinal)
            && !code.Contains("#define BLEND", StringComparison.Ordinal) && code.Contains("uniform float direct", StringComparison.Ordinal)
            && !code.Contains("VERTEX", StringComparison.Ordinal);
    }

    static bool IsDoubleSided(Shader shader)
    {
        ulong id = shader.GetInstanceId();
        if (DoubleSidedShaders.TryGetValue(id, out bool known)) return known;
        string code = shader.Code;
        int start = code.IndexOf("render_mode", StringComparison.Ordinal);
        int end = start < 0 ? -1 : code.IndexOf(';', start);
        return DoubleSidedShaders[id] = end > start && code[start..end].Contains("cull_disabled", StringComparison.Ordinal);
    }
}
