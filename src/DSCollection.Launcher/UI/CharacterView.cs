using DSCollection.Launcher.Model.Models;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// The 3D character in the middle of the inventory screen: a SubViewport with its own world, lights, a floor,
/// and the parts of an <see cref="AssembledCharacter"/>. Drag to turn the character, scroll to zoom,
/// double-click to reset. Without DS3 data it shows a plain mannequin and says why.
/// </summary>
public partial class CharacterView : SubViewportContainer
{
    const float DefaultDistance = 3.1f, MinDistance = 1.2f, MaxDistance = 6f;
    static readonly Color Skin = new("b9967e");

    SubViewport _viewport = null!;
    Node3D _turntable = null!;
    Node3D _character = null!;
    Camera3D _camera = null!;
    Label _status = null!;
    float _yaw, _distance = DefaultDistance, _height = 1.05f;
    bool _dragging;

    // Textures are shared between rebuilds: switching a helmet must not decode every DDS again.
    readonly Dictionary<string, Texture2D?> _textures = new();

    public override void _Ready()
    {
        Stretch = true;
        MouseFilter = MouseFilterEnum.Stop;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;

        _viewport = new SubViewport
        {
            OwnWorld3D = true,
            Msaa3D = Viewport.Msaa.Msaa4X,
            HandleInputLocally = false,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
        };
        AddChild(_viewport);

        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color("0d0c0a"),
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color("8a8170"),
            AmbientLightEnergy = 0.55f,
            TonemapMode = Godot.Environment.ToneMapper.Filmic,
            GlowEnabled = true,
            GlowIntensity = 0.4f,
            FogEnabled = true,
            FogLightColor = new Color("0d0c0a"),
            FogDensity = 0.04f,
        };
        _viewport.AddChild(new WorldEnvironment { Environment = env });

        // Bonfire-like warm key light from the front left, cool rim from behind, soft fill.
        _viewport.AddChild(new DirectionalLight3D
        {
            LightColor = new Color("ffd9a8"), LightEnergy = 1.6f, ShadowEnabled = true,
            RotationDegrees = new Vector3(-35, -30, 0),
        });
        _viewport.AddChild(new DirectionalLight3D
        {
            LightColor = new Color("8fa6c8"), LightEnergy = 0.9f,
            RotationDegrees = new Vector3(-20, 160, 0),
        });
        _viewport.AddChild(new OmniLight3D
        {
            LightColor = new Color("ff9a4a"), LightEnergy = 0.8f, OmniRange = 4f,
            Position = new Vector3(0.6f, 0.25f, 1.1f),
        });

        var floor = new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 1.4f, BottomRadius = 1.4f, Height = 0.02f, RadialSegments = 64 },
            Position = new Vector3(0, -0.011f, 0),
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color("1a1714"), Roughness = 0.95f },
        };
        _viewport.AddChild(floor);

        _turntable = new Node3D();
        _viewport.AddChild(_turntable);
        // DS3 characters face -Z in their own space; turn them to face the camera on +Z.
        _character = new Node3D { RotationDegrees = new Vector3(0, 180, 0) };
        _turntable.AddChild(_character);

        _camera = new Camera3D { Fov = 35, Current = true };
        _viewport.AddChild(_camera);
        UpdateCamera();

        _status = new Label
        {
            ThemeTypeVariation = "DimLabel",
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            AnchorLeft = 0, AnchorRight = 1, AnchorTop = 1, AnchorBottom = 1,
            OffsetTop = -54, OffsetBottom = -12, OffsetLeft = 16, OffsetRight = -16,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        AddChild(_status);
    }

    public void SetStatus(string text) => _status.Text = text;

    public override void _GuiInput(InputEvent e)
    {
        switch (e)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } b:
                _dragging = b.Pressed;
                if (b.DoubleClick) { _yaw = 0; _distance = DefaultDistance; _height = 1.05f; UpdateCamera(); }
                AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp, Pressed: true }:
                _distance = Mathf.Clamp(_distance * 0.9f, MinDistance, MaxDistance); UpdateCamera(); AcceptEvent();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelDown, Pressed: true }:
                _distance = Mathf.Clamp(_distance * 1.1f, MinDistance, MaxDistance); UpdateCamera(); AcceptEvent();
                break;
            case InputEventMouseMotion m when _dragging:
                _yaw += m.Relative.X * 0.01f;
                _height = Mathf.Clamp(_height + m.Relative.Y * 0.004f, 0.3f, 1.8f);
                UpdateCamera();
                AcceptEvent();
                break;
        }
    }

    void UpdateCamera()
    {
        _turntable.Rotation = new Vector3(0, _yaw, 0);
        _camera.Position = new Vector3(0, _height, _distance);
        _camera.LookAt(new Vector3(0, Mathf.Lerp(0.95f, _height, 0.5f), 0));
    }

    void Clear()
    {
        foreach (var child in _character.GetChildren()) child.QueueFree();
    }

    /// <summary>A plain stand-in figure, for when no DS3 data is available.</summary>
    public void ShowMannequin(string why)
    {
        Clear();
        var mat = new StandardMaterial3D { AlbedoColor = new Color("4a443b"), Roughness = 0.8f };
        void Piece(Mesh mesh, Vector3 at, Vector3? rot = null) =>
            _character.AddChild(new MeshInstance3D { Mesh = mesh, Position = at, RotationDegrees = rot ?? Vector3.Zero, MaterialOverride = mat });
        Piece(new SphereMesh { Radius = 0.11f, Height = 0.24f }, new Vector3(0, 1.62f, 0));
        Piece(new CapsuleMesh { Radius = 0.19f, Height = 0.66f }, new Vector3(0, 1.22f, 0));
        Piece(new CapsuleMesh { Radius = 0.07f, Height = 0.62f }, new Vector3(0.36f, 1.17f, 0), new Vector3(0, 0, 45));
        Piece(new CapsuleMesh { Radius = 0.07f, Height = 0.62f }, new Vector3(-0.36f, 1.17f, 0), new Vector3(0, 0, -45));
        Piece(new CapsuleMesh { Radius = 0.09f, Height = 0.9f }, new Vector3(0.11f, 0.46f, 0));
        Piece(new CapsuleMesh { Radius = 0.09f, Height = 0.9f }, new Vector3(-0.11f, 0.46f, 0));
        SetStatus(why);
    }

    /// <summary>Replaces the shown character. Call on the main thread; the parts are already decoded.</summary>
    public void ShowCharacter(AssembledCharacter character)
    {
        Clear();
        foreach (var part in character.Parts)
        {
            var mesh = new ArrayMesh();
            foreach (int i in part.VisibleMeshes)
            {
                var m = part.Model.Meshes[i];
                var arrays = new Godot.Collections.Array();
                arrays.Resize((int)Mesh.ArrayType.Max);
                arrays[(int)Mesh.ArrayType.Vertex] = ToVector3(m.Positions);
                arrays[(int)Mesh.ArrayType.Normal] = ToVector3(m.Normals);
                arrays[(int)Mesh.ArrayType.TexUV] = ToVector2(m.Uvs);
                arrays[(int)Mesh.ArrayType.Index] = m.Indices;
                mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
                mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, MaterialFor(part.Model, m.Material));
            }
            if (mesh.GetSurfaceCount() == 0) continue;
            var t = part.Transform;
            _character.AddChild(new MeshInstance3D
            {
                Name = part.Role,
                Mesh = mesh,
                Transform = new Transform3D(
                    new Basis(new Vector3(t.M11, t.M12, t.M13), new Vector3(t.M21, t.M22, t.M23), new Vector3(t.M31, t.M32, t.M33)),
                    new Vector3(t.M41, t.M42, t.M43)),
            });
        }
        SetStatus(character.Notes.Count == 0 ? "Drag to turn · scroll to zoom · double-click to reset" : string.Join("\n", character.Notes.Take(3)));
    }

    Material MaterialFor(PartModel model, int materialIndex)
    {
        var info = materialIndex < model.Materials.Count ? model.Materials[materialIndex] : null;
        var mat = new StandardMaterial3D
        {
            Roughness = 0.72f,
            Metallic = 0.15f,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
        };
        var albedo = info?.Albedo is string a ? Texture(model, a) : null;
        if (albedo != null)
        {
            mat.AlbedoTexture = albedo;
            mat.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
            mat.AlphaScissorThreshold = 0.5f;
        }
        else
        {
            bool skin = info?.Mtd.Contains("Skin", StringComparison.OrdinalIgnoreCase) == true;
            bool hair = info?.Mtd.Contains("Hair", StringComparison.OrdinalIgnoreCase) == true;
            mat.AlbedoColor = skin ? Skin : hair ? new Color("2b2420") : new Color("6b6457");
        }
        return mat;
    }

    Texture2D? Texture(PartModel model, string name)
    {
        string key = model.Name + "/" + name;
        if (_textures.TryGetValue(key, out var cached)) return cached;
        // Browsing many armor sets would keep every texture on the GPU; start over past a few hundred.
        if (_textures.Count > 400) _textures.Clear();
        Texture2D? tex = null;
        if (model.Textures.TryGetValue(name, out var dds))
        {
            var image = new Image();
            if (image.LoadDdsFromBuffer(dds) == Error.Ok)
            {
                if (!image.HasMipmaps() && !image.IsCompressed()) image.GenerateMipmaps();
                tex = ImageTexture.CreateFromImage(image);
            }
        }
        _textures[key] = tex;
        return tex;
    }

    static Vector3[] ToVector3(float[] f)
    {
        var v = new Vector3[f.Length / 3];
        for (int i = 0; i < v.Length; i++) v[i] = new Vector3(f[i * 3], f[i * 3 + 1], f[i * 3 + 2]);
        return v;
    }

    static Vector2[] ToVector2(float[] f)
    {
        var v = new Vector2[f.Length / 2];
        for (int i = 0; i < v.Length; i++) v[i] = new Vector2(f[i * 2], f[i * 2 + 1]);
        return v;
    }
}
