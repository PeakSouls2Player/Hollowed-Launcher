using System.Globalization;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Models;
using Godot;

namespace DSCollection.Launcher.UI.Render;

/// <summary>One row of data/bosses/fx.tsv: an effect on a boss model, where on it, and how much.</summary>
public sealed record BossFxRow(Game Game, string BossId, string Kind, Color Colour, string Where, float Amount);

/// <summary>
/// The Bosses page's animated effects (data/bosses/fx.tsv): fire sprites rising off a Smelter Demon's molten seams and
/// sword, embers, lightning crackle, dark or poison mist, flickering light and a flickering emissive glow. Emitters are
/// GPU particles spawned from the model's own vertices (picked by bone, mesh or the bright parts of its emissive map),
/// with procedural sprites, a particle cap per stage, paused while the stage is hidden and pre-warmed so the first
/// frame (and a sheet shot) already burns.
/// </summary>
public static partial class BossFx
{
    /// <summary>The most particles one stage draws, all its emitters together.</summary>
    const int StageCap = 900;

    static readonly Lazy<List<BossFxRow>> Rows = new(Read);

    static List<BossFxRow> Read()
    {
        var rows = new List<BossFxRow>();
        if (DataFiles.FindUp(Path.Combine("data", "bosses", "fx.tsv")) is not { } path) return rows;
        foreach (var line in File.ReadLines(path).Skip(1))
        {
            var f = line.Split('\t');
            if (f.Length < 5 || f[0].StartsWith('#')) continue;
            Game? game = f[0] switch { "dsr" => Game.Dsr, "ds2" => Game.Ds2, "ds3" => Game.Ds3, _ => null };
            if (game == null) continue;
            float amount = f.Length > 5 && float.TryParse(f[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var a) ? a : 1;
            rows.Add(new BossFxRow(game.Value, f[1].Trim(), f[2].Trim(), Color.FromString(f[3].Trim(), Colors.Orange), f[4].Trim(), amount));
        }
        return rows;
    }

    public static IReadOnlyList<BossFxRow> Of(Game game, string bossId) => Rows.Value.Where(r => r.Game == game && r.BossId == bossId).ToList();

    /// <summary>
    /// Adds the boss's effects beside the model the stage just showed (<see cref="CharacterView.ItemMesh"/>, built from
    /// <paramref name="part"/>). Nothing when the table has none or the stage shows something else.
    /// </summary>
    public static void Attach(CharacterView stage, Game game, string bossId, PartModel part)
    {
        var rows = Of(game, bossId);
        if (rows.Count == 0 || stage.ItemMesh is not { Mesh: ArrayMesh mesh } shown || shown.GetParent() is not Node3D holder) return;
        var fx = new FxNode(stage);
        float scale = Math.Max(0.3f, Largest(mesh.GetAabb()) / BossAssets.StageSize);
        var sources = rows.Select(r => (Row: r, Points: Pick(part, mesh, r.Where))).Where(s => s.Points.Count > 0).ToList();
        // Shares of the stage's cap: each particle kind's own count times its row's amount.
        float wanted = sources.Where(s => IsParticles(s.Row.Kind)).Sum(s => Base(s.Row.Kind) * s.Row.Amount);
        float share = wanted > StageCap ? StageCap / wanted : 1;
        foreach (var (row, points) in sources)
        {
            switch (row.Kind)
            {
                case "glow": fx.Glow(shown, SurfacesOf(part, points), row.Colour); break;
                case "light": fx.Light(points, row.Colour, row.Amount, scale); break;
                default:
                    if (IsParticles(row.Kind))
                        fx.AddChild(Emitter(row, points, Math.Max(4, (int)(Base(row.Kind) * row.Amount * share)), scale));
                    break;
            }
        }
        holder.AddChild(fx);
    }

    static float Largest(Aabb box) => Math.Max(box.Size.X, Math.Max(box.Size.Y, box.Size.Z));

    static bool IsParticles(string kind) => kind is "flame" or "ember" or "arc" or "mist";

    /// <summary>Particles alive at once at amount 1.</summary>
    static int Base(string kind) => kind switch { "flame" => 220, "ember" => 70, "arc" => 90, "mist" => 50, _ => 0 };

    /// <summary>A vertex the effect comes off: where it is, its normal, and the part mesh it belongs to.</summary>
    readonly record struct Point(Vector3 Position, Vector3 Normal, int Mesh);

    /// <summary>
    /// The vertices a row's "where" picks (every token must hold), thinned to at most 2048. glow reads the material's
    /// emissive map as the stage built it (only the bright marks survive there) at each vertex's UV.
    /// </summary>
    static List<Point> Pick(PartModel part, ArrayMesh mesh, string where)
    {
        var points = Pick(part, mesh, where, sampled: true);
        // An emissive map bright all over is not kept as a glow (PartMeshes.GlowTexture): then its whole mesh counts.
        return points.Count == 0 && where.Split(' ').Contains("glow") ? Pick(part, mesh, where, sampled: false) : points;
    }

    static List<Point> Pick(PartModel part, ArrayMesh mesh, string where, bool sampled)
    {
        var tokens = where.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        System.Text.RegularExpressions.Regex? Rx(string prefix) => tokens.FirstOrDefault(t => t.StartsWith(prefix)) is { } t
            ? new System.Text.RegularExpressions.Regex(t[prefix.Length..], System.Text.RegularExpressions.RegexOptions.IgnoreCase) : null;
        var bone = Rx("bone:");
        var notBone = Rx("not-bone:");
        var meshName = Rx("mesh:");
        bool glow = tokens.Contains("glow");
        var points = new List<Point>();
        for (int s = 0; s < part.Meshes.Count && s < mesh.GetSurfaceCount(); s++)
        {
            var m = part.Meshes[s];
            string material = m.Material < part.Materials.Count ? part.Materials[m.Material].Name : "";
            if (meshName != null && !meshName.IsMatch(material)) continue;
            Image? map = null;
            if (glow && !sampled && (m.Material >= part.Materials.Count || part.Materials[m.Material].Emissive == null)) continue;
            if (glow && sampled)
            {
                if (mesh.SurfaceGetMaterial(s) is not StandardMaterial3D { EmissionEnabled: true, EmissionOperator: BaseMaterial3D.EmissionOperatorEnum.Add, EmissionTexture: ImageTexture tex }) continue;
                map = tex.GetImage();
                if (map == null || map.IsEmpty()) continue;
                if (map.IsCompressed()) map.Decompress();
            }
            int n = m.Positions.Length / 3;
            for (int i = 0; i < n; i++)
            {
                if (bone != null || notBone != null)
                {
                    string name = DominantBone(part, m, i);
                    if (bone != null && !bone.IsMatch(name)) continue;
                    if (notBone != null && notBone.IsMatch(name)) continue;
                }
                if (map != null && i * 2 + 1 < m.Uvs.Length)
                {
                    float u = m.Uvs[i * 2] - MathF.Floor(m.Uvs[i * 2]), v = m.Uvs[i * 2 + 1] - MathF.Floor(m.Uvs[i * 2 + 1]);
                    var c = map.GetPixel(Math.Min(map.GetWidth() - 1, (int)(u * map.GetWidth())), Math.Min(map.GetHeight() - 1, (int)(v * map.GetHeight())));
                    if (c.Luminance < 0.15f) continue;
                }
                points.Add(new Point(new Vector3(m.Positions[i * 3], m.Positions[i * 3 + 1], m.Positions[i * 3 + 2]),
                    i * 3 + 2 < m.Normals.Length ? new Vector3(m.Normals[i * 3], m.Normals[i * 3 + 1], m.Normals[i * 3 + 2]) : Vector3.Up, s));
            }
        }
        if (points.Count <= 2048) return points;
        int step = (points.Count + 2047) / 2048;
        return points.Where((_, i) => i % step == 0).ToList();
    }

    static string DominantBone(PartModel part, PartMesh m, int vertex)
    {
        int best = -1;
        float weight = -1;
        for (int k = 0; k < 4 && vertex * 4 + k < m.Weights.Length; k++)
            if (m.Weights[vertex * 4 + k] > weight) { weight = m.Weights[vertex * 4 + k]; best = m.Bones[vertex * 4 + k]; }
        return best >= 0 && best < part.NodeNames.Count ? part.NodeNames[best].Trim() : "";
    }

    static IReadOnlyList<int> SurfacesOf(PartModel part, List<Point> points) => points.Select(p => p.Mesh).Distinct().ToList();

    /// <summary>A GPU particle emitter spawning off the picked vertices (positions and normals as point textures).</summary>
    static GpuParticles3D Emitter(BossFxRow row, List<Point> points, int amount, float s)
    {
        var pos = new byte[points.Count * 12];
        var nrm = new byte[points.Count * 12];
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i].Position;
            var n = points[i].Normal.LengthSquared() > 1e-6f ? points[i].Normal.Normalized() : Vector3.Up;
            Buffer.BlockCopy(new[] { p.X, p.Y, p.Z }, 0, pos, i * 12, 12);
            Buffer.BlockCopy(new[] { n.X, n.Y, n.Z }, 0, nrm, i * 12, 12);
        }
        var pm = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.DirectedPoints,
            EmissionPointTexture = ImageTexture.CreateFromImage(Image.CreateFromData(points.Count, 1, false, Image.Format.Rgbf, pos)),
            EmissionNormalTexture = ImageTexture.CreateFromImage(Image.CreateFromData(points.Count, 1, false, Image.Format.Rgbf, nrm)),
            EmissionPointCount = points.Count,
            AngleMin = -180, AngleMax = 180,
        };
        var c = row.Colour;
        float size, life;
        Texture2D sprite;
        bool additive = true;
        switch (row.Kind)
        {
            case "flame":
                // Big enough to read on the stage: at 0.11 the Smelter Demon's flames were too small to see.
                life = 0.65f; size = 0.2f * s; sprite = Sprites.Flame;
                pm.Direction = Vector3.Up; pm.Spread = 18;
                pm.InitialVelocityMin = 0.05f * s; pm.InitialVelocityMax = 0.22f * s;
                pm.Gravity = new Vector3(0, 0.9f * s, 0);
                pm.DampingMin = 0.2f; pm.DampingMax = 0.6f;
                pm.ScaleMin = 0.6f; pm.ScaleMax = 1.2f;
                pm.ScaleCurve = Curve((0, 0.35f), (0.2f, 1f), (1, 0.1f));
                // The row's colour as the core (no white push), then a deep tail of its strongest channel: a hundred
                // additive sprites overlapping at near-full alpha summed to white-hot on the Smelter Demon.
                pm.ColorRamp = Ramp((0, Dim(c, 1, 0)), (0.12f, Dim(c, 0.9f, 0.32f)), (0.45f, Tail(c, 0.75f, 0.24f)), (1, Tail(c, 0.4f, 0)));
                break;
            case "ember":
                life = 1.6f; size = 0.028f * s; sprite = Sprites.Spark;
                pm.Direction = Vector3.Up; pm.Spread = 55;
                pm.InitialVelocityMin = 0.08f * s; pm.InitialVelocityMax = 0.35f * s;
                pm.Gravity = new Vector3(0, 0.22f * s, 0);
                pm.ScaleMin = 0.5f; pm.ScaleMax = 1.3f;
                pm.TurbulenceEnabled = true; pm.TurbulenceNoiseStrength = 0.6f; pm.TurbulenceNoiseScale = 2.5f;
                pm.ColorRamp = Ramp((0, Hot(c, 1)), (0.6f, Dim(c, 0.9f, 0.8f)), (1, Dim(c, 0.5f, 0)));
                break;
            case "arc":
                life = 0.16f; size = 0.06f * s; sprite = Sprites.Spark;
                pm.Spread = 180;
                pm.InitialVelocityMin = 0.3f * s; pm.InitialVelocityMax = 1.1f * s;
                pm.DampingMin = 2; pm.DampingMax = 5;
                pm.ScaleMin = 0.3f; pm.ScaleMax = 1.4f;
                pm.ColorRamp = Ramp((0, Hot(c, 1)), (0.5f, Hot(c, 0.8f)), (1, Dim(c, 0.6f, 0)));
                break;
            default: // mist
                life = 2.4f; size = 0.38f * s; sprite = Sprites.Puff; additive = false;
                pm.Direction = Vector3.Up; pm.Spread = 180;
                pm.InitialVelocityMin = 0.02f * s; pm.InitialVelocityMax = 0.08f * s;
                pm.Gravity = new Vector3(0, 0.05f * s, 0);
                pm.ScaleMin = 0.6f; pm.ScaleMax = 1.4f;
                pm.ScaleCurve = Curve((0, 0.4f), (1, 1.2f));
                pm.ColorRamp = Ramp((0, Dim(c, 1, 0)), (0.3f, Dim(c, 1, 0.5f)), (1, Dim(c, 1, 0)));
                break;
        }
        var draw = new QuadMesh
        {
            Size = new Vector2(size, row.Kind == "flame" ? size * 1.5f : size),
            Material = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
                BillboardKeepScale = true,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                BlendMode = additive ? BaseMaterial3D.BlendModeEnum.Add : BaseMaterial3D.BlendModeEnum.Mix,
                VertexColorUseAsAlbedo = true,
                AlbedoTexture = sprite,
                NoDepthTest = false,
                DisableReceiveShadows = true,
            },
        };
        return new GpuParticles3D
        {
            Amount = amount,
            Lifetime = life,
            // Warm from the first frame: a sheet shot taken a moment after the model appears already burns.
            Preprocess = life,
            Randomness = 0.5f,
            Explosiveness = row.Kind == "arc" ? 0.35f : 0,
            ProcessMaterial = pm,
            DrawPass1 = draw,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            VisibilityAabb = new Aabb(new Vector3(-4, -1, -4) * s, new Vector3(8, 8, 8) * s),
        };
    }

    static Color Hot(Color c, float alpha) => new(Math.Min(1, c.R * 1.25f + 0.15f), Math.Min(1, c.G * 1.25f + 0.15f), Math.Min(1, c.B * 1.25f + 0.15f), alpha);
    static Color Dim(Color c, float k, float alpha) => new(c.R * k, c.G * k, c.B * k, alpha);

    /// <summary>A flame's cooling tail: the colour's strongest channel kept, the others sunk (orange to deep red).</summary>
    static Color Tail(Color c, float k, float alpha)
    {
        float top = Math.Max(c.R, Math.Max(c.G, c.B));
        float Keep(float v) => v >= top ? v : v * 0.3f;
        return new Color(Keep(c.R) * k, Keep(c.G) * k, Keep(c.B) * k, alpha);
    }

    static GradientTexture1D Ramp(params (float At, Color Colour)[] stops) => new()
    {
        Gradient = new Gradient { Offsets = stops.Select(s => s.At).ToArray(), Colors = stops.Select(s => s.Colour).ToArray() },
    };

    static CurveTexture Curve(params (float X, float Y)[] points)
    {
        var curve = new Godot.Curve();
        foreach (var (x, y) in points) curve.AddPoint(new Vector2(x, y));
        return new CurveTexture { Curve = curve };
    }

    /// <summary>The effects' sprites, drawn once: a soft teardrop of flame, a round spark, a cloudy puff.</summary>
    static class Sprites
    {
        public static readonly Texture2D Flame = Make(64, (x, y) =>
        {
            // Wider at the base, narrowing to a tip (y = -1 is the top of the sprite).
            float w = 0.45f + 0.4f * (y + 1) / 2;
            float d = MathF.Sqrt(x * x / (w * w) + y * y);
            return Math.Clamp(1 - d, 0, 1) * Math.Clamp(1 - d, 0, 1);
        });

        public static readonly Texture2D Spark = Make(32, (x, y) =>
        {
            float d = MathF.Sqrt(x * x + y * y);
            return MathF.Pow(Math.Clamp(1 - d, 0, 1), 2.5f);
        });

        public static readonly Texture2D Puff = Make(64, (x, y) =>
        {
            float d = MathF.Sqrt(x * x + y * y);
            float wobble = 0.85f + 0.15f * MathF.Sin(MathF.Atan2(y, x) * 5) * MathF.Sin(d * 9);
            return Math.Clamp(1 - d / wobble, 0, 1) * 0.8f;
        });

        static Texture2D Make(int size, Func<float, float, float> alpha)
        {
            var image = Image.CreateEmpty(size, size, true, Image.Format.Rgba8);
            for (int py = 0; py < size; py++)
                for (int px = 0; px < size; px++)
                {
                    float x = (px + 0.5f) / size * 2 - 1, y = (py + 0.5f) / size * 2 - 1;
                    image.SetPixel(px, py, new Color(1, 1, 1, alpha(x, y)));
                }
            image.GenerateMipmaps();
            return ImageTexture.CreateFromImage(image);
        }
    }

    /// <summary>Holds a model's effects: flickers its lights and glow, and pauses everything while the stage is hidden.</summary>
    sealed partial class FxNode : Node3D
    {
        readonly CharacterView _stage;
        readonly List<(OmniLight3D Light, float Energy, float Phase)> _lights = [];
        readonly List<(StandardMaterial3D Material, float Energy, float Phase)> _glows = [];
        float _time;
        bool _running = true;

        public FxNode(CharacterView stage) => _stage = stage;

        public FxNode() : this(null!) { }

        public void Light(List<Point> points, Color colour, float amount, float s)
        {
            var centre = points.Aggregate(Vector3.Zero, (a, p) => a + p.Position) / points.Count;
            var light = new OmniLight3D { Position = centre, LightColor = colour, LightEnergy = 1.2f * amount, OmniRange = 1.6f * s, ShadowEnabled = false };
            AddChild(light);
            _lights.Add((light, light.LightEnergy, GD.Randf() * 10));
        }

        /// <summary>
        /// The surfaces' own emissive maps flicker, tinted by the row's colour: the maps are near white where hottest,
        /// and added at full strength they washed the Smelter Demon's chest pale peach instead of molten orange.
        /// </summary>
        public void Glow(MeshInstance3D shown, IReadOnlyList<int> surfaces, Color colour)
        {
            foreach (int s in surfaces)
            {
                if (shown.Mesh.SurfaceGetMaterial(s) is not StandardMaterial3D { EmissionEnabled: true } mat) continue;
                // Its own copy: the stage's materials are cached and shared with other views.
                var own = (StandardMaterial3D)mat.Duplicate();
                own.Emission = colour;
                own.EmissionOperator = BaseMaterial3D.EmissionOperatorEnum.Multiply;
                own.EmissionEnergyMultiplier *= 0.8f;
                shown.SetSurfaceOverrideMaterial(s, own);
                _glows.Add((own, own.EmissionEnergyMultiplier, GD.Randf() * 10));
            }
        }

        public override void _Process(double delta)
        {
            bool shown = _stage != null && IsInstanceValid(_stage) && _stage.IsVisibleInTree() && _stage.Size.X >= 8 && _stage.Size.Y >= 8;
            if (shown != _running)
            {
                _running = shown;
                foreach (var p in GetChildren().OfType<GpuParticles3D>()) p.SpeedScale = shown ? 1 : 0;
            }
            if (!shown) return;
            _time += (float)delta;
            foreach (var (light, energy, phase) in _lights) light.LightEnergy = energy * Flicker(_time, phase);
            foreach (var (mat, energy, phase) in _glows) mat.EmissionEnergyMultiplier = energy * (1 + 0.6f * (Flicker(_time * 0.6f, phase) - 0.8f));
        }

        /// <summary>Firelight's unsteady brightness: a few sines out of step, about 0.6 to 1.0.</summary>
        static float Flicker(float t, float phase) =>
            0.8f + 0.1f * MathF.Sin(t * 13.1f + phase) + 0.06f * MathF.Sin(t * 29.7f + phase * 1.7f) + 0.04f * MathF.Sin(t * 5.3f + phase * 0.3f);
    }
}
