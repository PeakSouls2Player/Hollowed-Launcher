using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using Godot;

namespace DSCollection.Launcher.UI.Render;

/// <summary>
/// 3D-rendered icons for weapons and armor, made from the same DS3 parts as the character: each item is lit and
/// framed in a small offscreen viewport, one per frame, and cached as a PNG in %LocalAppData%\DSCollection\icons
/// (made from the player's own game files, so they never go in the repo). Add one instance to the tree.
/// </summary>
public partial class ItemIcons : Node
{
    public const int Size = 160;

    static readonly string CacheDir = Path.Combine(LauncherSettings.DefaultDirectory, "icons", "v1");
    readonly Dictionary<string, Texture2D?> _memory = new();
    readonly Dictionary<string, List<Action<Texture2D>>> _waiting = new();
    readonly Queue<(string Key, Game Game, InventoryItem Item)> _queue = new();
    bool _busy;

    SubViewport _viewport = null!;
    Node3D _holder = null!;
    Camera3D _camera = null!;

    public static ItemIcons? Instance { get; private set; }

    public override void _Ready()
    {
        Instance = this;
        _viewport = new SubViewport
        {
            Size = new Vector2I(Size, Size),
            OwnWorld3D = true,
            TransparentBg = true,
            Msaa3D = Viewport.Msaa.Msaa8X,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
        };
        AddChild(_viewport);
        _viewport.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.ClearColor,
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color("9a9080"),
                AmbientLightEnergy = 0.6f,
                TonemapMode = Godot.Environment.ToneMapper.Agx,
            },
        });
        _viewport.AddChild(new DirectionalLight3D { LightColor = new Color("ffe2bd"), LightEnergy = 1.8f, RotationDegrees = new Vector3(-35, -40, 0) });
        _viewport.AddChild(new DirectionalLight3D { LightColor = new Color("9db4d6"), LightEnergy = 1.2f, RotationDegrees = new Vector3(-10, 145, 0) });
        _holder = new Node3D();
        _viewport.AddChild(_holder);
        _camera = new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Current = true, Position = new Vector3(0, 0, 5) };
        _viewport.AddChild(_camera);
    }

    public override void _ExitTree()
    {
        if (Instance == this) Instance = null;
    }

    /// <summary>Calls <paramref name="ready"/> with the item's icon (now if cached, later if it has to be rendered). Items without a model never call back.</summary>
    public void Request(Game game, InventoryItem item, Action<Texture2D> ready)
    {
        if (item.Category is not (ItemCategory.Weapon or ItemCategory.Armor)) return;
        if (CharacterAssets.Ds3Row(game, item) is not int row) return;
        string key = $"{(item.Category == ItemCategory.Weapon ? "w" : "a")}{row}";
        if (_memory.TryGetValue(key, out var known))
        {
            if (known != null) ready(known);
            return;
        }
        string file = Path.Combine(CacheDir, key + ".png");
        if (File.Exists(file))
        {
            var img = Image.LoadFromFile(file);
            var tex = img == null || img.IsEmpty() ? null : ImageTexture.CreateFromImage(img);
            if (tex != null) tex.ResourceName = "3d:" + key;   // where the picture came from (DSC_ICON_AUDIT)
            _memory[key] = tex;
            if (tex != null) ready(tex);
            return;
        }
        if (_waiting.TryGetValue(key, out var list)) { list.Add(ready); return; }
        _waiting[key] = [ready];
        _queue.Enqueue((key, game, item));
        if (!_busy) _ = Pump();
    }

    async Task Pump()
    {
        _busy = true;
        try
        {
            while (_queue.Count > 0)
            {
                var (key, game, item) = _queue.Dequeue();
                Texture2D? tex = null;
                try { tex = await Render(game, item); if (tex != null) tex.ResourceName = "3d:" + key; }
                catch (Exception ex) { GD.PushWarning($"Item icon {key}: {ex.Message}"); }
                _memory[key] = tex;
                if (tex != null && _waiting.TryGetValue(key, out var callbacks))
                    foreach (var cb in callbacks) cb(tex);
                _waiting.Remove(key);
            }
        }
        finally { _busy = false; }
    }

    async Task<Texture2D?> Render(Game game, InventoryItem item)
    {
        var part = await CharacterAssets.ItemPartAsync(game, item);
        if (part == null || !IsInsideTree()) return null;
        if (CharacterAssets.Meshes.Build(part, part.Meshes) is not { } mesh) return null;

        foreach (var c in _holder.GetChildren()) c.QueueFree();
        var instance = new MeshInstance3D { Mesh = mesh };
        // Weapons lie diagonally like the games' icons; armor faces the viewer (DS3 parts face -Z).
        var pivot = new Node3D
        {
            RotationDegrees = item.Category == ItemCategory.Weapon ? new Vector3(0, 90, 135) : new Vector3(0, 200, 0),
        };
        pivot.AddChild(instance);
        _holder.AddChild(pivot);

        // Frame the rotated bounds.
        var aabb = pivot.Transform * mesh.GetAabb();
        _holder.Position = -aabb.GetCenter();
        _camera.Size = Mathf.Max(aabb.Size.X, aabb.Size.Y) * 1.12f;
        _camera.Position = new Vector3(0, 0, Mathf.Max(5f, aabb.Size.Z * 2f));

        _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var image = _viewport.GetTexture().GetImage();
        if (image == null || image.IsEmpty()) return null;
        try
        {
            Directory.CreateDirectory(CacheDir);
            string key = $"{(item.Category == ItemCategory.Weapon ? "w" : "a")}{CharacterAssets.Ds3Row(game, item)}";
            image.SavePng(Path.Combine(CacheDir, key + ".png"));
        }
        catch (IOException) { }
        return ImageTexture.CreateFromImage(image);
    }
}
